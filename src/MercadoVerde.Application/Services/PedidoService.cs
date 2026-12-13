using System.Linq;
using MercadoVerde.Application.Abstractions;
using MercadoVerde.Application.Dtos;
using MercadoVerde.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MercadoVerde.Application.Services;

public class PedidoService
{
    private const decimal TasaImpuesto = 0.13m; // IVA 13%
    private const int DecimalesMoneda = 2;      // el dinero se persiste y se cobra al centavo

    /// <summary>
    /// Tope de descuento por pedido, independiente del porcentaje del cupón: la regla
    /// comercial no permite regalar más de esto en una sola operación.
    /// </summary>
    private const decimal LimiteDescuentoPorPedido = 15.00m;

    /// <summary>
    /// Resultado del cálculo del cupón: lo que daba el porcentaje y lo que finalmente se
    /// aplica tras el tope. Es un valor puro (sin efectos), para poder probar la regla sin
    /// pasar por el registro del evento.
    /// </summary>
    private readonly record struct DescuentoCupon(decimal Calculado, decimal Aplicado)
    {
        public bool Limitado => Aplicado < Calculado;
    }

    /// <summary>Cómo se concilia la respuesta de la pasarela con el pedido.</summary>
    private enum Conciliacion
    {
        /// <summary>Cobro confirmado: aprobación con referencia de la pasarela.</summary>
        Cobrado,
        /// <summary>La pasarela confirmó explícitamente que no hubo cobro (respuesta con Aprobado = false).</summary>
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
        var cantidadesPorProducto = ValidarLineas(dto.Lineas);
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

        // 1) Construir líneas y subtotal. Los productos se leen una sola vez y quedan
        //    rastreados por este mismo contexto: la reserva de inventario y el pedido se
        //    guardan juntos en el mismo SaveChanges.
        var productosPorId = new Dictionary<int, Producto>();
        foreach (var id in cantidadesPorProducto.Keys)
        {
            productosPorId[id] = _db.Productos.FirstOrDefault(p => p.Id == id)
                ?? throw new InvalidOperationException($"Producto {id} no existe.");
        }

        decimal subtotal = 0m;
        foreach (var l in dto.Lineas)
        {
            var producto = productosPorId[l.ProductoId];
            var linea = new LineaPedido
            {
                ProductoId = producto.Id,
                Cantidad = l.Cantidad,
                PrecioUnitario = producto.Precio
            };
            pedido.Lineas.Add(linea);
            subtotal += producto.Precio * l.Cantidad;
        }

        // 2) Aplicar cupón (si viene). Un código inexistente, inactivo o vencido deja el
        //    pedido sin descuento; la vigencia se compara siempre contra UTC. El tope de
        //    $15.00 se calcula sobre el pedido completo, nunca por línea o producto.
        var descuento = new DescuentoCupon(0m, 0m);
        if (!string.IsNullOrWhiteSpace(dto.CodigoCupon))
        {
            var codigo = dto.CodigoCupon.Trim();
            var cupon = _db.Cupones.FirstOrDefault(c => c.Codigo == codigo);
            descuento = CalcularDescuento(cupon, subtotal, DateTime.UtcNow);
        }

        // 3) Base imponible = subtotal - descuento aplicado (ya topado). El IVA grava lo
        //    que el cliente paga por la mercadería, no el precio de lista: se calcula sobre
        //    la base. Cada importe se redondea una sola vez al centavo para que subtotal -
        //    descuento + impuesto = total exacto, y ese total es el mismo que se persiste,
        //    el que suma el comprobante y el que se envía a la pasarela.
        decimal baseImponible = subtotal - descuento.Aplicado;
        decimal impuesto = RedondearMoneda(baseImponible * TasaImpuesto);
        decimal total = baseImponible + impuesto;

        pedido.Subtotal = subtotal;
        pedido.Descuento = descuento.Aplicado;
        pedido.Impuesto = impuesto;
        pedido.Total = total;

        // 4) Reservar las existencias y registrar el pedido como Pendiente en un único
        //    SaveChanges: pedido e inventario se confirman (o se revierten) en la misma
        //    transacción, y no se retiene ninguna transacción mientras se espera a la
        //    pasarela. Si otro cliente se llevó las unidades, aquí se corta sin cobrar.
        Reservar(pedido, productosPorId, cantidadesPorProducto);

        // 4b) Constancia de soporte: solo tiene sentido con el pedido ya identificado, por
        //     eso se emite después de reservar y antes de cobrar. Una sola entrada, con
        //     importes y sin ningún dato del cliente.
        if (descuento.Limitado && pedido.Id > 0)
        {
            _logger.LogWarning(
                "Descuento limitado en el pedido {PedidoId}: calculado {DescuentoCalculado:F2}, aplicado {DescuentoAplicado:F2}, limite {LimiteDescuento:F2}.",
                pedido.Id, descuento.Calculado, descuento.Aplicado, LimiteDescuentoPorPedido);
        }

        // 5) Cobrar. No hay reintento: un error de comunicación deja el resultado
        //    indeterminado y reintentar a ciegas podría cobrar dos veces.
        var conciliacion = CobrarYConciliar(pedido);

        // 6) Conciliar el estado del pedido con la reserva: el cobro confirmado consume
        //    la reserva, el rechazo la libera y lo indeterminado la mantiene.
        AplicarConciliacion(pedido, conciliacion, productosPorId);

        // 7) Persistir estado y movimiento de inventario en un solo SaveChanges, antes de
        //    cualquier paso que pueda fallar por sí solo (por ejemplo el comprobante).
        PersistirResultado(pedido);

        // 8) Generar el comprobante de confirmación que se envía por correo al cliente.
        GenerarLineaComprobante(pedido);

        return pedido;
    }

    private static Dictionary<int, int> ValidarLineas(List<LineaPedidoDto>? lineas)
    {
        if (lineas is null || lineas.Count == 0)
            throw new InvalidOperationException("El pedido debe incluir al menos una línea.");

        // Una cantidad negativa no puede compensar otra línea del mismo producto.
        foreach (var linea in lineas)
        {
            if (linea is null || linea.ProductoId <= 0)
                throw new InvalidOperationException("Cada línea debe indicar un producto válido.");
            if (linea.Cantidad <= 0)
                throw new ArgumentOutOfRangeException(nameof(linea.Cantidad), "La cantidad debe ser mayor que cero.");
        }

        var cantidades = new Dictionary<int, int>();
        foreach (var linea in lineas)
        {
            var total = (long)cantidades.GetValueOrDefault(linea.ProductoId) + linea.Cantidad;
            if (total > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(linea.Cantidad),
                    $"La cantidad total del producto {linea.ProductoId} supera el máximo de {int.MaxValue}.");
            cantidades[linea.ProductoId] = (int)total;
        }
        return cantidades;
    }

    /// <summary>
    /// Reserva el inventario del pedido completo y lo guarda como Pendiente en un único
    /// SaveChanges. Primero valida todas las líneas (agregadas por producto) para no
    /// descontar nada si a un solo producto le faltan existencias; si otro cliente se
    /// adelantó entre la lectura y el guardado, EF Core lanza DbUpdateConcurrencyException
    /// y el pedido no se registra ni se cobra.
    /// </summary>
    private void Reservar(Pedido pedido, IDictionary<int, Producto> productosPorId,
        IReadOnlyDictionary<int, int> cantidadesPorProducto)
    {
        try
        {
            foreach (var (id, cantidad) in cantidadesPorProducto)
                _inventario.ValidarDisponibilidad(productosPorId[id], cantidad);

            foreach (var linea in pedido.Lineas)
                _inventario.DescontarStock(productosPorId[linea.ProductoId], linea.Cantidad);

            pedido.Estado = EstadoPedido.Pendiente;
            _db.Pedidos.Add(pedido);

            // Una sola llamada: el pedido y todas las líneas de inventario, o nada.
            _db.SaveChanges();
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _logger.LogWarning(ex,
                "Conflicto de inventario al reservar el pedido del cliente {ClienteId}: las existencias " +
                "cambiaron desde la lectura. No se cobra y se pide reintentar.",
                pedido.ClienteId);
            throw new ConflictoInventarioException(
                "Las existencias cambiaron. Actualice el pedido.", ex);
        }
        catch (ConflictoInventarioException ex)
        {
            _logger.LogWarning(
                "Pedido del cliente {ClienteId} sin reserva: {Motivo}. No se cobra.",
                pedido.ClienteId, ex.Message);
            throw;
        }
    }

    /// <summary>
    /// Traduce la conciliación del cobro al estado del pedido y al inventario ya
    /// reservado: aprobado consume la reserva, rechazado la libera una sola vez y
    /// cualquier resultado incierto la mantiene hasta verificar con la pasarela.
    /// </summary>
    private void AplicarConciliacion(Pedido pedido, Conciliacion conciliacion,
        IDictionary<int, Producto> productosPorId)
    {
        switch (conciliacion)
        {
            case Conciliacion.Cobrado:
                pedido.Estado = EstadoPedido.Pagado;
                break;
            case Conciliacion.Rechazado:
                LiberarReserva(pedido, productosPorId);
                break;
            default:
                pedido.Estado = EstadoPedido.Pendiente;
                break;
        }
    }

    /// <summary>
    /// Devuelve al stock las unidades reservadas y marca el pedido como Rechazado. Solo
    /// actúa si la reserva sigue vigente (Pendiente), de modo que un mismo pedido no
    /// pueda devolver inventario dos veces.
    /// </summary>
    private void LiberarReserva(Pedido pedido, IDictionary<int, Producto> productosPorId)
    {
        if (pedido.Estado != EstadoPedido.Pendiente)
            return;

        foreach (var linea in pedido.Lineas)
        {
            if (productosPorId.TryGetValue(linea.ProductoId, out var producto))
                _inventario.DevolverStock(producto, linea.Cantidad);
        }

        pedido.Estado = EstadoPedido.Rechazado;
    }

    /// <summary>
    /// Persiste el estado final del pedido y el movimiento de inventario en un único
    /// SaveChanges. Un conflicto de concurrencia al devolver stock se registra con el id
    /// del pedido (nunca queda invisible) y se propaga como conflicto de inventario: el
    /// pedido conserva su estado anterior y queda para conciliación.
    /// </summary>
    private void PersistirResultado(Pedido pedido)
    {
        try
        {
            _db.SaveChanges();
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _logger.LogError(ex,
                "Pedido {PedidoId}: conflicto de inventario al guardar el resultado del cobro. " +
                "El pedido queda en su estado anterior y requiere conciliación manual.",
                pedido.Id);
            throw new ConflictoInventarioException(
                "Las existencias cambiaron mientras se procesaba el cobro. El pedido requiere conciliación.", ex);
        }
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
        catch (Exception ex)
        {
            // Ninguna excepción prueba por sí sola que no hubo cobro: puede haber
            // ocurrido después de procesar la operación (timeout, respuesta ilegible,
            // falla interna). El resultado es indeterminado: se deja Pendiente, se
            // conserva la reserva y se registra para conciliación manual.
            _logger.LogError(ex,
                "Pedido {PedidoId}: resultado de cobro indeterminado de {Total} ({Motivo}). Queda Pendiente " +
                "hasta verificar con la pasarela. No se reintenta automáticamente.",
                pedido.Id, pedido.Total, ex.GetType().Name);
            return Conciliacion.Indeterminado;
        }
    }

    // Un cupón solo descuenta si existe, está activo y no alcanzó su fecha de expiración
    // (que está almacenada en UTC). Cualquier otro caso deja el descuento en cero.
    private static DescuentoCupon CalcularDescuento(Cupon? cupon, decimal subtotal, DateTime fechaUtc)
    {
        if (cupon is null || !cupon.Activo || cupon.FechaExpiracionUtc <= fechaUtc)
            return new DescuentoCupon(0m, 0m);

        // El descuento porcentual se redondea al centavo con la convención del proyecto y
        // solo después se compara con el tope: así el límite se evalúa sobre el importe
        // real que se cobraría (15.004 se aplica como 15.00 y no dispara la constancia).
        var calculado = RedondearMoneda(subtotal * (cupon.PorcentajeDescuento / 100m));
        var aplicado = Math.Min(calculado, LimiteDescuentoPorPedido);

        return new DescuentoCupon(calculado, aplicado);
    }

    // Convención monetaria del proyecto: decimal de 2 posiciones, redondeo AwayFromZero
    // (la mitad del centavo se aleja de cero, como en la facturación en pesos). Se aplica
    // a cada importe al momento de calcularlo y nunca después, para que lo guardado, lo
    // sumado en el comprobante y lo enviado a la pasarela sean el mismo número.
    private static decimal RedondearMoneda(decimal monto) =>
        Math.Round(monto, DecimalesMoneda, MidpointRounding.AwayFromZero);

    // Envía el comprobante por correo. El email del cliente puede no estar registrado.
    public string GenerarLineaComprobante(Pedido pedido)
    {
        var cliente = _db.Clientes.FirstOrDefault(c => c.Id == pedido.ClienteId);

        if (string.IsNullOrWhiteSpace(cliente?.Email))
        {
            _logger.LogWarning(
                "Pedido {PedidoId}: el cliente {ClienteId} no tiene email registrado; el comprobante no se puede enviar por correo.",
                pedido.Id, pedido.ClienteId);
            return $"Comprobante para cliente {pedido.ClienteId} (sin email) - Total: {pedido.Total:C}";
        }

        return $"Comprobante para {cliente.Email.ToUpper()} - Total: {pedido.Total:C}";
    }
}
