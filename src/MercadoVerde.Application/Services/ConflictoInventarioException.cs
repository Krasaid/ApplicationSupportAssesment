namespace MercadoVerde.Application.Services;

/// <summary>
/// No se pudo reservar el inventario de un pedido: las existencias no alcanzan o
/// cambiaron entre la lectura y el guardado (dos clientes comprando la última unidad).
/// La capa Web la traduce a HTTP 409 Conflict, nunca a un 500.
/// </summary>
public class ConflictoInventarioException : Exception
{
    public ConflictoInventarioException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
