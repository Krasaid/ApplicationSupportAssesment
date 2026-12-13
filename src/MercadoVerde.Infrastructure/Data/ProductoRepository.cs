using System.Linq;
using Microsoft.EntityFrameworkCore;
using MercadoVerde.Application.Abstractions;
using MercadoVerde.Domain;

namespace MercadoVerde.Infrastructure.Data;

public class ProductoRepository : IProductoRepository
{
    private readonly TiendaDbContext _db;

    public ProductoRepository(TiendaDbContext db)
    {
        _db = db;
    }

    // Búsqueda de productos por nombre para el catálogo público.
    // El término de búsqueda llega desde la query string del usuario: se usa como
    // valor de la consulta (parámetro), nunca como fragmento de SQL.
    public List<Producto> BuscarPorNombre(string termino)
    {
        // LINQ parametrizado: EF Core envía el término como parámetro y escapa los
        // comodines, así que una comilla no rompe la consulta y un payload de
        // inyección se busca como texto literal.
        var patron = (termino ?? string.Empty).ToLower();
        return _db.Productos
            .Where(p => p.Activo && p.Nombre.ToLower().Contains(patron))
            .ToList();
    }

    public Producto? ObtenerPorId(int id) => _db.Productos.FirstOrDefault(p => p.Id == id);
}
