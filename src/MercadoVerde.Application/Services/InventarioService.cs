using System.Linq;
using MercadoVerde.Application.Abstractions;
using MercadoVerde.Domain;

namespace MercadoVerde.Application.Services;

/// <summary>
/// Movimientos de existencias. Ningún método de este servicio llama a SaveChanges():
/// el que coordina la operación (PedidoService) guarda el pedido y el inventario en un
/// único SaveChanges, de forma atómica.
/// </summary>
public class InventarioService
{
    private readonly ITiendaDbContext _db;

    public InventarioService(ITiendaDbContext db)
    {
        _db = db;
    }

    /// <summary>
    /// Descuenta 'cantidad' unidades del producto. No guarda: el llamador decide cuándo
    /// persistir, para que el pedido y el inventario se guarden juntos.
    /// </summary>
    public void DescontarStock(int productoId, int cantidad)
    {
        DescontarStock(ObtenerProducto(productoId), cantidad);
    }

    /// <summary>
    /// Descuenta 'cantidad' unidades del producto rastreado por el contexto. Valida la
    /// cantidad y las existencias antes de modificar nada.
    /// </summary>
    public void DescontarStock(Producto producto, int cantidad)
    {
        ArgumentNullException.ThrowIfNull(producto);
        ValidarDisponibilidad(producto, cantidad);
        producto.Stock -= cantidad;
    }

    /// <summary>
    /// Devuelve al stock 'cantidad' unidades reservadas. No guarda: la devolución y el
    /// cambio de estado del pedido se persisten juntos.
    /// </summary>
    public void DevolverStock(int productoId, int cantidad)
    {
        DevolverStock(ObtenerProducto(productoId), cantidad);
    }

    /// <summary>Devuelve al stock 'cantidad' unidades del producto rastreado.</summary>
    public void DevolverStock(Producto producto, int cantidad)
    {
        ArgumentNullException.ThrowIfNull(producto);
        ValidarCantidad(cantidad);

        // checked: una suma que desborde int es un error, no un stock negativo.
        producto.Stock = checked(producto.Stock + cantidad);
    }

    /// <summary>
    /// Comprueba, sin modificar el producto, que la cantidad solicitada es válida y que
    /// hay existencias. Regla única de disponibilidad del inventario.
    /// </summary>
    public void ValidarDisponibilidad(Producto producto, int cantidad)
    {
        ArgumentNullException.ThrowIfNull(producto);
        ValidarCantidad(cantidad);

        if (producto.Stock < cantidad)
        {
            throw new ConflictoInventarioException(
                $"Stock insuficiente para {producto.Nombre}: disponible {producto.Stock}, solicitado {cantidad}.");
        }
    }

    private Producto ObtenerProducto(int productoId)
    {
        // Sin AsNoTracking: la instancia modificada tiene que quedar rastreada por el
        // mismo contexto que guarda el pedido.
        var producto = _db.Productos.FirstOrDefault(p => p.Id == productoId);
        if (producto == null)
            throw new InvalidOperationException($"Producto {productoId} no existe.");

        return producto;
    }

    private static void ValidarCantidad(int cantidad)
    {
        if (cantidad <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(cantidad),
                "La cantidad debe ser mayor que cero.");
        }
    }
}
