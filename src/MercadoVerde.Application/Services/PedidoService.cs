using System.Linq;
using MercadoVerde.Application.Abstractions;
using MercadoVerde.Application.Dtos;
using MercadoVerde.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MercadoVerde.Application.Services;

public class PedidoService
{
    private const decimal TasaImpuesto = 0.13m; // IVA 13%

    /// <summary>Cómo se concilia la respuesta de la pasarela con el pedido.</summary>
    private enum Conciliacion
    {
        /// <summary>Cobro confirmado: aprobación con referencia de la pasarela.</summary>
        Cobrado,
        /// <summary>La pasarela confirmó que no hubo cobro (rechazo explícito o error previo al envío).</summary>
        Rechazado,
        /// <summary>No se sabe si hubo cobro: timeout, caída o aprobación sin referencia.</summary>
        Indeterminado
    }

    private readonly ITiendaDbContext _db;
    private readonly InventarioService _inventario;
    private readonly IPasarelaPagoService _pasarela;
    private readonly ILogger<PedidoService> _logger;

    public PedidoService(ITiendaDbContext db, InventarioService inventario, IPasarelaPagoService pasarela,
        ILogger<PedidoService>? logger = null)
    {
        _db = db;
        _inventario = inventario;
        _pasarela = pasarela;
        _logger = logger ?? NullLogger<PedidoService>.Instance;
    }

    public Pedido CrearPedido(CrearPedidoDto dto)
    {
        var cliente = _db.Clientes.FirstOrDefault(c => c.Id == dto.ClienteId);
        if (cliente == null)
            throw new InvalidOperationException("Cliente no encontrado.");

        var pedido = new Pedido
        {
            ClienteId = cliente.Id,
            FechaUtc = DateTime.UtcNow,
            CodigoCupon = dto.CodigoCupon,
            Estado = EstadoPedido.Pendiente
        };

        // 1) Construir líneas y subtotal
        decimal subtotal = 0m;
        foreach (var l in dto.Lineas)
        {
            var producto = _db.Productos.FirstOrDefault(p => p.Id == l.ProductoId);
            if (producto == null)
                throw new InvalidOperationException($"Producto {l.ProductoId} no existe.");

            var linea = new LineaPedido
            {
                ProductoId = producto.Id,
                Cantidad = l.Cantidad,
                PrecioUnitario = producto.Precio
            };
            pedido.Lineas.Add(linea);
            subtotal += producto.Precio * l.Cantidad;
        }

        // 2) Aplicar cupón (si viene)
        decimal descuento = 0m;
        if (!string.IsNullOrWhiteSpace(dto.CodigoCupon))
        {
            var cupon = _db.Cupones.FirstOrDefault(c => c.Codigo == dto.CodigoCupon);

            // Validar vigencia del cupón
            if (cupon.FechaExpiracionUtc >= DateTime.Now && cupon.Activo)
            {
                descuento = subtotal * (cupon.PorcentajeDescuento / 100m);
            }
        }

        // 3) Calcular impuesto y total
        decimal impuesto = subtotal * TasaImpuesto;
        decimal total = subtotal - descuento + impuesto;

        pedido.Subtotal = subtotal;
        pedido.Descuento = descuento;
        pedido.Impuesto = impuesto;
        pedido.Total = total;

        // 4) Registrar el pedido como Pendiente antes de cobrar: si el resultado del
        //    cobro queda indeterminado, la operación tiene que dejar rastro auditable.
        _db.Pedidos.Add(pedido);
        _db.SaveChanges();

        // 5) Cobrar. No hay reintento: un error de comunicación deja el resultado
        //    indeterminado y reintentar a ciegas podría cobrar dos veces.
        var conciliacion = CobrarYConciliar(pedido);

        // 6) Decidir el estado del pedido a partir de la conciliación.
        pedido.Estado = conciliacion switch
        {
            Conciliacion.Cobrado => EstadoPedido.Pagado,
            Conciliacion.Rechazado => EstadoPedido.Rechazado,
            _ => EstadoPedido.Pendiente
        };

        // 7) Inventario: solo se descuenta con el cobro confirmado. Rechazado libera la
        //    reserva (nunca se descontó) y Pendiente la mantiene hasta verificar.
        if (conciliacion == Conciliacion.Cobrado)
        {
            foreach (var linea in pedido.Lineas)
                _inventario.DescontarStock(linea.ProductoId, linea.Cantidad);
        }

        // 8) Generar el comprobante de confirmación que se envía por correo al cliente.
        GenerarLineaComprobante(pedido);

        // 9) Persistir el estado final del pedido
        _db.SaveChanges();

        return pedido;
    }

    /// <summary>
    /// Llama a la pasarela una sola vez y traduce su respuesta (o su excepción) a una
    /// de las tres conciliaciones posibles. Regla única y centralizada de TICK-205.
    /// </summary>
    private Conciliacion CobrarYConciliar(Pedido pedido)
    {
        try
        {
            var resultado = _pasarela.Cobrar(pedido.Total, $"Pedido cliente {pedido.ClienteId}");

            if (resultado is null)
            {
                _logger.LogWarning(
                    "Pedido {PedidoId}: la pasarela devolvió una respuesta vacía. Queda Pendiente hasta verificar.",
                    pedido.Id);
                return Conciliacion.Indeterminado;
            }

            if (!resultado.Aprobado)
            {
                _logger.LogWarning(
                    "Pedido {PedidoId}: cobro rechazado por la pasarela ({Motivo}). Se libera la reserva.",
                    pedido.Id, resultado.MotivoRechazo);
                return Conciliacion.Rechazado;
            }

            if (string.IsNullOrWhiteSpace(resultado.Referencia))
            {
                // TICK-205: una aprobación sin referencia no prueba que el dinero entró.
                _logger.LogError(
                    "Pedido {PedidoId}: la pasarela aprobó el cobro de {Total} SIN referencia. " +
                    "Queda Pendiente hasta conciliar; no se descuenta inventario.",
                    pedido.Id, pedido.Total);
                return Conciliacion.Indeterminado;
            }

            _logger.LogInformation(
                "Pedido {PedidoId}: cobro aprobado por {Total}, referencia {Referencia}.",
                pedido.Id, pedido.Total, resultado.Referencia);
            return Conciliacion.Cobrado;
        }
        catch (Exception ex) when (ConfirmaQueNoHuboCobro(ex))
        {
            _logger.LogWarning(ex,
                "Pedido {PedidoId}: la pasarela rechazó la petición antes de enviarla ({Tipo}). Se marca Rechazado.",
                pedido.Id, ex.GetType().Name);
            return Conciliacion.Rechazado;
        }
        catch (Exception ex)
        {
            // Timeout, caída del proveedor o cualquier falla no clasificable: el resultado
            // es indeterminado. Se deja Pendiente y se registra para conciliación manual.
            _logger.LogError(ex,
                "Pedido {PedidoId}: resultado de cobro indeterminado de {Total}. Queda Pendiente hasta verificar " +
                "con la pasarela. No se reintenta automáticamente.",
                pedido.Id, pedido.Total);
            return Conciliacion.Indeterminado;
        }
    }

    // Solo los errores de validación local de la petición prueban que no hubo cobro.
    // Cualquier otro error (timeout, red, respuesta ilegible) deja el resultado abierto.
    private static bool ConfirmaQueNoHuboCobro(Exception ex) =>
        ex is ArgumentException or FormatException or NotSupportedException;

    // Envía el comprobante por correo. El email del cliente puede no estar registrado.
    public string GenerarLineaComprobante(Pedido pedido)
    {
        var cliente = _db.Clientes.FirstOrDefault(c => c.Id == pedido.ClienteId);
        return $"Comprobante para {cliente.Email.ToUpper()} - Total: {pedido.Total:C}";
    }
}
