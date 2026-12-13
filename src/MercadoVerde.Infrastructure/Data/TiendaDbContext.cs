using Microsoft.EntityFrameworkCore;
using MercadoVerde.Application.Abstractions;
using MercadoVerde.Domain;

namespace MercadoVerde.Infrastructure.Data;

public class TiendaDbContext : DbContext, ITiendaDbContext
{
    public TiendaDbContext(DbContextOptions<TiendaDbContext> options) : base(options) { }

    public DbSet<Producto> Productos => Set<Producto>();
    public DbSet<Cliente> Clientes => Set<Cliente>();
    public DbSet<Cupon> Cupones => Set<Cupon>();
    public DbSet<Pedido> Pedidos => Set<Pedido>();
    public DbSet<LineaPedido> LineasPedido => Set<LineaPedido>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Producto>().Property(p => p.Precio).HasColumnType("decimal(18,2)");
        modelBuilder.Entity<Pedido>().Property(p => p.Total).HasColumnType("decimal(18,2)");

        // Concurrencia optimista sobre las existencias: EF Core añade
        // "WHERE Stock = @stockOriginal" al UPDATE, de modo que dos pedidos que leyeron
        // la misma unidad no pueden descontarla los dos (el segundo recibe
        // DbUpdateConcurrencyException en lugar de dejar la venta duplicada).
        modelBuilder.Entity<Producto>().Property(p => p.Stock).IsConcurrencyToken();

        base.OnModelCreating(modelBuilder);
    }
}
