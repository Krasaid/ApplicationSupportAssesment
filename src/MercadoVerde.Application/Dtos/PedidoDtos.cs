using System.Text.Json.Serialization;

namespace MercadoVerde.Application.Dtos;

public class CrearPedidoDto
{
    public int ClienteId { get; set; }
    // Opcional para clientes anteriores. Solo sirve para detectar cambios antes de cobrar.
    public decimal? TotalCotizado { get; set; }
    public string? CodigoCupon { get; set; }
    public List<LineaPedidoDto> Lineas { get; set; } = new();
}

public class LineaPedidoDto
{
    public int ProductoId { get; set; }
    public int Cantidad { get; set; }
}

[JsonConverter(typeof(JsonStringEnumConverter<EstadoCupon>))]
public enum EstadoCupon
{
    SinCupon, Aplicado, Inexistente, Vencido, Inactivo
}

public record CotizacionPedidoDto(
    decimal[] ImportesLineas,
    decimal Subtotal,
    decimal Descuento,
    decimal Impuesto,
    decimal Total,
    EstadoCupon EstadoCupon,
    decimal DescuentoCalculado)
{
    public bool DescuentoLimitado => Descuento < DescuentoCalculado;
}
