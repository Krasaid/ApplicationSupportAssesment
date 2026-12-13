using System.Linq;
using MercadoVerde.Application.Abstractions;
using MercadoVerde.Domain;
using Microsoft.EntityFrameworkCore;

namespace MercadoVerde.Application.Services;

public class ReporteService
{
    private readonly ITiendaDbContext _db;

    public ReporteService(ITiendaDbContext db)
    {
        _db = db;
    }

    public class FilaReporte
    {
        public int PedidoId { get; set; }
        public string Cliente { get; set; } = string.Empty;
        public int CantidadArticulos { get; set; }
        public decimal Total { get; set; }
    }

    // Genera el reporte de ventas de un rango de fechas.
    // En producción la tabla Pedidos tiene cientos de miles de filas.
    //
    // Ventas efectivamente cobradas: solo los pedidos Pagado entran al reporte
    // (Pendiente = cobro sin confirmar, Rechazado/Cancelado = no hubo ingreso).
    //
    // Una sola consulta SQL: el filtro por fecha y estado, el nombre del cliente,
    // la suma de cantidades y el orden se resuelven en la base de datos. La
    // proyección devuelve únicamente los cuatro campos del DTO, sin materializar
    // entidades completas ni consultar dentro del bucle (antes: 1 + 2N consultas).
    public List<FilaReporte> GenerarReporteVentas(DateTime desdeUtc, DateTime hastaUtc)
    {
        return _db.Pedidos
            .AsNoTracking()
            .Where(p => p.FechaUtc >= desdeUtc
                        && p.FechaUtc <= hastaUtc
                        && p.Estado == EstadoPedido.Pagado)
            .OrderBy(p => p.Id)
            .Select(p => new FilaReporte
            {
                PedidoId = p.Id,
                Cliente = p.Cliente != null ? p.Cliente.Nombre : "(desconocido)",
                // Suma agregada en SQL; (int?) + ?? evita el NULL de SUM sobre un pedido sin líneas.
                CantidadArticulos = p.Lineas.Sum(l => (int?)l.Cantidad) ?? 0,
                Total = p.Total
            })
            .ToList();
    }
}
