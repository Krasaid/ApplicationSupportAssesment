using FluentAssertions;
using MercadoVerde.Application.Abstractions;
using MercadoVerde.Application.Dtos;
using MercadoVerde.Application.Services;
using MercadoVerde.Domain;
using MercadoVerde.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using System.Data.Common;
using System.Text.Json;

namespace MercadoVerde.Application.UnitTests;

/// <summary>
/// Tests que describen el comportamiento CORRECTO esperado tras corregir cada
/// defecto. Están en <c>Skip</c> a propósito: con los bugs presentes fallarían.
/// Criterio objetivo de corrección: el candidato quita el <c>Skip</c> del ticket
/// que resolvió y el test debe pasar (sin romper los demás).
/// </summary>
public class FixesEsperadosTests
{
    // ---------- helpers ----------

    private static TiendaDbContext NuevaBdEnMemoria()
    {
        var options = new DbContextOptionsBuilder<TiendaDbContext>()
            .UseInMemoryDatabase($"mv-{Guid.NewGuid()}")
            .Options;
        return new TiendaDbContext(options);
    }

    private static PedidoService NuevoServicio(TiendaDbContext db, IPasarelaPagoService pasarela)
        => new(db, new InventarioService(db), pasarela);

    // ====================================================================
    // TICK-202 — El impuesto debe calcularse sobre (subtotal - descuento)
    // ====================================================================
    [Fact]
    public void TICK202_Impuesto_SeCalculaSobreSubtotalConDescuento()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 100m, Stock = 10, Activo = true });
        db.Cupones.Add(new Cupon { Id = 1, Codigo = "DESC10", PorcentajeDescuento = 10m,
            FechaExpiracionUtc = DateTime.UtcNow.AddYears(1), Activo = true });
        db.SaveChanges();

        var pedido = NuevoServicio(db, new PasarelaAprueba()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "DESC10",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        // subtotal 100 · descuento 10 · base imponible 90 · impuesto 90*0.13 = 11.70
        pedido.Subtotal.Should().Be(100m);
        pedido.Descuento.Should().Be(10m);
        pedido.Impuesto.Should().Be(11.70m);   // bug actual: 13.00
        pedido.Total.Should().Be(101.70m);      // bug actual: 103.00
    }

    // ====================================================================
    // TICK-203 — Un cupón inexistente no debe reventar con NullReference (500)
    // ====================================================================
    [Fact]
    public void TICK203_CuponInexistente_NoLanzaNullReference()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 50m, Stock = 10, Activo = true });
        db.SaveChanges();

        var act = () => NuevoServicio(db, new PasarelaAprueba()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "PROMO50", // no existe en la base
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        // Aceptable: ignorar el cupón inválido (descuento 0) o un error de dominio
        // controlado. Lo que NO es aceptable es la NullReferenceException actual.
        act.Should().NotThrow<NullReferenceException>();
    }

    [Fact]
    public void TICK203_CuponVencidoEnUtc_NoAplicaDescuento()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 100m, Stock = 10, Activo = true });
        // Venció hace una hora según UTC. La hora local del servidor puede ir por
        // detrás de UTC: comparar contra DateTime.Now aceptaría el cupón vencido.
        db.Cupones.Add(new Cupon
        {
            Id = 1, Codigo = "VENCIDO", PorcentajeDescuento = 20m,
            FechaExpiracionUtc = DateTime.UtcNow.AddHours(-1), Activo = true
        });
        db.SaveChanges();

        var pedido = NuevoServicio(db, new PasarelaAprueba()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "VENCIDO",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        pedido.Descuento.Should().Be(0m);
    }

    [Fact]
    public void TICK203_CuponInactivo_NoAplicaDescuento()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 100m, Stock = 10, Activo = true });
        db.Cupones.Add(new Cupon
        {
            Id = 1, Codigo = "APAGADO", PorcentajeDescuento = 20m,
            FechaExpiracionUtc = DateTime.UtcNow.AddDays(1), Activo = false
        });
        db.SaveChanges();

        var pedido = NuevoServicio(db, new PasarelaAprueba()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "APAGADO",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        pedido.Descuento.Should().Be(0m);
    }

    [Fact]
    public void TICK203_CuponVigente_AplicaElDescuento()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 100m, Stock = 10, Activo = true });
        db.Cupones.Add(new Cupon
        {
            Id = 1, Codigo = "BIENVENIDA10", PorcentajeDescuento = 10m,
            FechaExpiracionUtc = DateTime.UtcNow.AddHours(1), Activo = true
        });
        db.SaveChanges();

        // Con espacios alrededor: se recorta el código antes de buscar.
        var pedido = NuevoServicio(db, new PasarelaAprueba()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "  BIENVENIDA10  ",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        pedido.Descuento.Should().Be(10m);
    }

    [Fact]
    public void TICK203_ClienteSinEmail_NoRompeLaCreacionDelPedido()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 2, Nombre = "Bruno Díaz", Email = null });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 50m, Stock = 10, Activo = true });
        db.SaveChanges();

        var pedido = NuevoServicio(db, new PasarelaAprueba()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 2,
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        // El pedido se crea igual: la falta de email es un aviso, no un 500.
        pedido.Id.Should().BePositive();
        db.Pedidos.Should().ContainSingle();
    }

    // ====================================================================
    // TICK-205 — Si el cobro falla, el pedido NO puede quedar "Pagado"
    // ====================================================================
    [Fact]
    public void TICK205_CobroQueFalla_NoDejaPedidoPagado()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 50m, Stock = 10, Activo = true });
        db.SaveChanges();

        var pedido = NuevoServicio(db, new PasarelaCae()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        // bug actual: el catch marca Pagado. Tras el fix debe quedar Pendiente/Rechazado.
        pedido.Estado.Should().NotBe(EstadoPedido.Pagado);
    }

    // ====================================================================
    // TICK-205 (complementario) — Un resultado indeterminado nunca libera la reserva
    // ====================================================================
    [Theory]
    [InlineData("FormatException")]
    [InlineData("ArgumentException")]
    [InlineData("NotSupportedException")]
    [InlineData("TimeoutException")]
    [InlineData("InvalidOperationException")]
    public void TICK205_ExcepcionDeResultadoDesconocido_DejaPendienteYConservaReserva(string tipo)
    {
        Exception excepcion = tipo switch
        {
            "FormatException" => new FormatException("Respuesta ilegible (simulada)."),
            "ArgumentException" => new ArgumentException("Origen desconocido (simulado)."),
            "NotSupportedException" => new NotSupportedException("No soportado (simulado)."),
            "TimeoutException" => new TimeoutException("Proveedor sin respuesta (simulado)."),
            _ => new InvalidOperationException("Falla desconocida (simulada).")
        };

        // Una excepción no prueba por sí sola que el proveedor no haya cobrado: el
        // pedido debe quedar Pendiente y la reserva intacta, con una sola llamada.
        VerificarConciliacion(new PasarelaGuionada(() => throw excepcion),
            EstadoPedido.Pendiente, stockEsperado: 9);
    }

    [Fact]
    public void TICK205_RespuestaNula_QuedaPendienteYConservaReserva()
        => VerificarConciliacion(new PasarelaGuionada(() => null!),
            EstadoPedido.Pendiente, stockEsperado: 9);

    [Fact]
    public void TICK205_AprobacionSinReferencia_QuedaPendienteYConservaReserva()
        => VerificarConciliacion(
            new PasarelaGuionada(() => new ResultadoCobro { Aprobado = true, Referencia = "  " }),
            EstadoPedido.Pendiente, stockEsperado: 9);

    [Fact]
    public void TICK205_RechazoExplicito_QuedaRechazadoYLiberaReserva()
        => VerificarConciliacion(
            new PasarelaGuionada(() => new ResultadoCobro { Aprobado = false, MotivoRechazo = "Fondos" }),
            EstadoPedido.Rechazado, stockEsperado: 10);

    [Fact]
    public void TICK205_AprobacionConReferencia_QuedaPagadoYConsumeReserva()
        => VerificarConciliacion(
            new PasarelaGuionada(() => new ResultadoCobro { Aprobado = true, Referencia = "REF-OK" }),
            EstadoPedido.Pagado, stockEsperado: 9);

    /// <summary>
    /// Crea un pedido de una unidad (stock inicial 10) contra la pasarela indicada y
    /// verifica estado persistido, existencias finales y una única llamada al proveedor.
    /// </summary>
    private static void VerificarConciliacion(IPasarelaPagoService pasarela,
        EstadoPedido estadoEsperado, int stockEsperado)
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 50m, Stock = 10, Activo = true });
        db.SaveChanges();

        var pedido = NuevoServicio(db, pasarela).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        pedido.Estado.Should().Be(estadoEsperado);
        db.Pedidos.Single().Estado.Should().Be(estadoEsperado);
        db.Productos.Single().Stock.Should().Be(stockEsperado);
        ((PasarelaGuionada)pasarela).Llamadas.Should().Be(1);
    }

    // ====================================================================
    // TICK-206 — El buscador no debe ser vulnerable a inyección SQL
    // (usa SQLite real en memoria porque el repo usa FromSqlRaw)
    // ====================================================================
    [Fact]
    public void TICK206_Buscador_NoPermiteInyeccionNiRompeConComilla()
    {
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        var options = new DbContextOptionsBuilder<TiendaDbContext>().UseSqlite(conn).Options;
        using var db = new TiendaDbContext(options);
        db.Database.EnsureCreated();
        db.Productos.Add(new Producto { Nombre = "Mouse", Precio = 10m, Stock = 1, Activo = true });
        db.SaveChanges();

        var repo = new ProductoRepository(db);

        // (a) un término con comilla no debe romper la consulta (bug actual: SqliteException)
        var conComilla = () => repo.BuscarPorNombre("x'");
        conComilla.Should().NotThrow();

        // (b) un payload de inyección no debe devolver todo el catálogo (bug actual: lo devuelve)
        repo.BuscarPorNombre("' OR 1=1 --").Should().BeEmpty();
    }

    // ====================================================================
    // TICK-201 — Control de inventario y concurrencia
    // (SQLite real: el proveedor InMemory no aplica tokens de concurrencia)
    // ====================================================================
    [Fact]
    public void TICK201_DosPedidosConcurrentes_ConUnaUnidad_SoloUnoReserva()
    {
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();

        TiendaDbContext NuevoContexto() => new(
            new DbContextOptionsBuilder<TiendaDbContext>().UseSqlite(conn).Options);

        CrearPedidoDto DtoDe(int clienteId) => new()
        {
            ClienteId = clienteId,
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        };

        using (var setup = NuevoContexto())
        {
            setup.Database.EnsureCreated();
            setup.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
            setup.Clientes.Add(new Cliente { Id = 2, Nombre = "Beto", Email = "beto@example.com" });
            setup.Productos.Add(new Producto { Id = 1, Nombre = "Última unidad", Precio = 100m, Stock = 1, Activo = true });
            setup.SaveChanges();
        }

        // Dos clientes, dos contextos independientes: ambos leen la misma unidad libre.
        using var dbA = NuevoContexto();
        using var dbB = NuevoContexto();
        dbA.Productos.Single().Stock.Should().Be(1);
        dbB.Productos.Single().Stock.Should().Be(1);

        var pasarelaA = new PasarelaContable();
        var pasarelaB = new PasarelaContable();

        var pedidoA = NuevoServicio(dbA, pasarelaA).CrearPedido(DtoDe(1));
        pedidoA.Estado.Should().Be(EstadoPedido.Pagado);
        pasarelaA.Llamadas.Should().Be(1);

        // El segundo llegó tarde: la unidad ya no está. Conflicto, no una segunda venta.
        var act = () => NuevoServicio(dbB, pasarelaB).CrearPedido(DtoDe(2));
        act.Should().Throw<ConflictoInventarioException>();

        // Ni se cobró ni se guardó el pedido del segundo cliente.
        pasarelaB.Llamadas.Should().Be(0);

        using var dbFinal = NuevoContexto();
        dbFinal.Productos.Single().Stock.Should().Be(0);
        dbFinal.Pedidos.Count().Should().Be(1);
    }

    [Fact]
    public void TICK201_PagoRechazado_DevuelveElStockReservado()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 50m, Stock = 5, Activo = true });
        db.SaveChanges();

        var pedido = NuevoServicio(db, new PasarelaRechaza()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            Lineas =
            {
                new LineaPedidoDto { ProductoId = 1, Cantidad = 2 },
                new LineaPedidoDto { ProductoId = 1, Cantidad = 1 }
            }
        });

        // 5 unidades - 3 reservadas + 3 devueltas: la reserva se libera UNA sola vez.
        pedido.Estado.Should().Be(EstadoPedido.Rechazado);
        db.Productos.Single().Stock.Should().Be(5);
        db.Pedidos.Single().Estado.Should().Be(EstadoPedido.Rechazado);
    }

    [Fact]
    public void TICK201_PedidoConProductoAgotado_NoDescuentaNingunProducto()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Disponible", Precio = 10m, Stock = 5, Activo = true });
        db.Productos.Add(new Producto { Id = 2, Nombre = "Agotado", Precio = 10m, Stock = 0, Activo = true });
        db.SaveChanges();

        var pasarela = new PasarelaContable();
        var act = () => NuevoServicio(db, pasarela).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            Lineas =
            {
                new LineaPedidoDto { ProductoId = 1, Cantidad = 2 },
                new LineaPedidoDto { ProductoId = 2, Cantidad = 1 }
            }
        });

        // Ni descuento parcial ni cobro: el pedido se rechaza antes de reservar.
        act.Should().Throw<ConflictoInventarioException>();
        db.Productos.Single(p => p.Id == 1).Stock.Should().Be(5);
        db.Productos.Single(p => p.Id == 2).Stock.Should().Be(0);
        db.Pedidos.Should().BeEmpty();
        pasarela.Llamadas.Should().Be(0);
    }

    // TICK-309 — Validar el pedido completo antes de reservar o cobrar.
    [Theory]
    [InlineData("null", typeof(InvalidOperationException))]
    [InlineData("[]", typeof(InvalidOperationException))]
    [InlineData("[null]", typeof(InvalidOperationException))]
    [InlineData("""[{"ProductoId":0,"Cantidad":1}]""", typeof(InvalidOperationException))]
    [InlineData("""[{"ProductoId":1,"Cantidad":0}]""", typeof(ArgumentOutOfRangeException))]
    [InlineData("""[{"ProductoId":1,"Cantidad":-1}]""", typeof(ArgumentOutOfRangeException))]
    [InlineData("""[{"ProductoId":1,"Cantidad":3},{"ProductoId":1,"Cantidad":-1}]""", typeof(ArgumentOutOfRangeException))]
    [InlineData("""[{"ProductoId":1,"Cantidad":3},{"ProductoId":1,"Cantidad":3}]""", typeof(ConflictoInventarioException))]
    [InlineData("""[{"ProductoId":1,"Cantidad":2147483647},{"ProductoId":1,"Cantidad":1}]""", typeof(ArgumentOutOfRangeException))]
    public void TICK309_LineasRechazadas_NoDejanEfectos(string lineas, Type errorEsperado)
    {
        using var db = NuevaBdEnMemoria();
        SeedData.Inicializar(db);
        var pasarela = new PasarelaContable();
        var logger = new LoggerDePrueba();
        var servicio = new PedidoService(db, new InventarioService(db), pasarela, logger);
        var dto = new CrearPedidoDto
        {
            ClienteId = 2, // Sin email: generar un comprobante dejaría una advertencia.
            Lineas = JsonSerializer.Deserialize<List<LineaPedidoDto>>(lineas)!
        };

        var error = Record.Exception(() => servicio.CrearPedido(dto));

        error.Should().BeOfType(errorEsperado);
        pasarela.Llamadas.Should().Be(0);
        logger.Entradas.Should().NotContain(e => e.Mensaje.Contains("comprobante"));
        db.ChangeTracker.HasChanges().Should().BeFalse();
        db.ChangeTracker.Clear();
        db.Pedidos.Should().BeEmpty();
        db.LineasPedido.Should().BeEmpty();
        db.Productos.OrderBy(p => p.Id).Select(p => p.Stock).Should().Equal(5, 3, 10, 2);
    }

    [Theory]
    [InlineData(1, 2, 10, 75)]
    [InlineData(3, 3, 9, 65.50)]
    public void TICK309_PedidoValido_ConservaLineasYRealizaUnCobro(
        int segundoProducto, int stockPrimero, int stockTercero, decimal subtotal)
    {
        using var db = NuevaBdEnMemoria();
        SeedData.Inicializar(db);
        var pasarela = new PasarelaQueRegistra();
        var pedido = NuevoServicio(db, pasarela).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            Lineas =
            {
                new LineaPedidoDto { ProductoId = 1, Cantidad = 2 },
                new LineaPedidoDto { ProductoId = segundoProducto, Cantidad = 1 }
            }
        });

        db.ChangeTracker.Clear();
        var guardado = db.Pedidos.Include(p => p.Lineas).Single();
        guardado.Id.Should().Be(pedido.Id);
        guardado.Estado.Should().Be(EstadoPedido.Pagado);
        guardado.Lineas.Should().HaveCount(2);
        guardado.Subtotal.Should().Be(subtotal);
        pasarela.Montos.Should().Equal(guardado.Total);
        db.Productos.OrderBy(p => p.Id).Select(p => p.Stock).Should().Equal(stockPrimero, 3, stockTercero, 2);
    }

    // ====================================================================
    // TICK-202 — Consistencia monetaria: redondeo al centavo e importe cobrado
    // ====================================================================
    [Fact]
    public void TICK202_CasoAceptacion_49_90_ConBIENVENIDA10()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 49.90m, Stock = 10, Activo = true });
        db.Cupones.Add(new Cupon
        {
            Id = 1, Codigo = "BIENVENIDA10", PorcentajeDescuento = 10m,
            FechaExpiracionUtc = DateTime.UtcNow.AddDays(30), Activo = true
        });
        db.SaveChanges();

        var pedido = NuevoServicio(db, new PasarelaAprueba()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "BIENVENIDA10",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        // 49.90 · descuento 4.99 · base 44.91 · impuesto 44.91*0.13 = 5.8383 → 5.84 · total 50.75
        pedido.Subtotal.Should().Be(49.90m);
        pedido.Descuento.Should().Be(4.99m);
        pedido.Impuesto.Should().Be(5.84m);
        pedido.Total.Should().Be(50.75m);

        // Los tres importes cuadran entre sí al centavo, sin residuo oculto.
        (pedido.Subtotal - pedido.Descuento + pedido.Impuesto).Should().Be(pedido.Total);
    }

    [Fact]
    public void TICK202_PedidoSinCupon_ImpuestoSeCalculaSobreSubtotalCompleto()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 33.33m, Stock = 10, Activo = true });
        db.SaveChanges();

        var pedido = NuevoServicio(db, new PasarelaAprueba()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        // 33.33*0.13 = 4.3329 → 4.33
        pedido.Descuento.Should().Be(0m);
        pedido.Impuesto.Should().Be(4.33m);
        pedido.Total.Should().Be(37.66m);
    }

    [Fact]
    public void TICK202_CuponVencido_ImpuestoSeCalculaSobreSubtotalSinDescuento()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 20m, Stock = 10, Activo = true });
        db.Cupones.Add(new Cupon
        {
            Id = 1, Codigo = "VENCIDO", PorcentajeDescuento = 50m,
            FechaExpiracionUtc = DateTime.UtcNow.AddMinutes(-1), Activo = true
        });
        db.SaveChanges();

        var pedido = NuevoServicio(db, new PasarelaAprueba()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "VENCIDO",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        pedido.Descuento.Should().Be(0m);
        pedido.Impuesto.Should().Be(2.60m);
        pedido.Total.Should().Be(22.60m);
    }

    [Fact]
    public void TICK202_RedondeoMitadDeCentavo_SeAlejaDeCero()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 12.50m, Stock = 10, Activo = true });
        db.SaveChanges();

        var pedido = NuevoServicio(db, new PasarelaAprueba()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        // 12.50*0.13 = 1.625: con redondeo bancario daría 1.62; la convención del
        // proyecto aleja la mitad de cero → 1.63.
        pedido.Impuesto.Should().Be(1.63m);
        pedido.Total.Should().Be(14.13m);
    }

    [Fact]
    public void TICK202_DescuentoConFraccionDeCentavo_SeRedondeaAntesDeCalcularImpuesto()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 12.34m, Stock = 10, Activo = true });
        db.Cupones.Add(new Cupon
        {
            Id = 1, Codigo = "DIEZ", PorcentajeDescuento = 10m,
            FechaExpiracionUtc = DateTime.UtcNow.AddDays(30), Activo = true
        });
        db.SaveChanges();

        var pedido = NuevoServicio(db, new PasarelaAprueba()).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "DIEZ",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        // 12.34*0.10 = 1.234 → 1.23 · base 11.11 · 11.11*0.13 = 1.4443 → 1.44 · total 12.55
        pedido.Descuento.Should().Be(1.23m);
        pedido.Impuesto.Should().Be(1.44m);
        pedido.Total.Should().Be(12.55m);
    }

    [Fact]
    public void TICK202_ImporteEnviadoAPasarela_CoincideConTotalPersistido()
    {
        using var db = NuevaBdEnMemoria();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = 49.90m, Stock = 10, Activo = true });
        db.Cupones.Add(new Cupon
        {
            Id = 1, Codigo = "BIENVENIDA10", PorcentajeDescuento = 10m,
            FechaExpiracionUtc = DateTime.UtcNow.AddDays(30), Activo = true
        });
        db.SaveChanges();

        var pasarela = new PasarelaQueRegistra();
        var pedido = NuevoServicio(db, pasarela).CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "BIENVENIDA10",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        pasarela.Montos.Should().ContainSingle().Which.Should().Be(50.75m);
        db.Pedidos.Single().Total.Should().Be(pasarela.Montos.Single());
    }

    // ====================================================================
    // TICK-204 — Reporte de ventas sin consultas N+1
    // (SQLite real: interesa el SQL que genera EF Core, no el proveedor InMemory)
    // ====================================================================
    private static readonly DateTime Base204 = new(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);

    private static Pedido Pedido204(int id, int clienteId, EstadoPedido estado, decimal total,
        DateTime? fechaUtc = null, params (int ProductoId, int Cantidad)[] lineas)
    {
        var pedido = new Pedido
        {
            Id = id,
            ClienteId = clienteId,
            Estado = estado,
            FechaUtc = fechaUtc ?? Base204,
            Subtotal = total,
            Impuesto = 0m,
            Total = total
        };

        foreach (var (productoId, cantidad) in lineas)
        {
            pedido.Lineas.Add(new LineaPedido
            {
                PedidoId = id,
                ProductoId = productoId,
                Cantidad = cantidad,
                PrecioUnitario = 1m
            });
        }

        return pedido;
    }

    private static TiendaDbContext NuevaBdSqlite(SqliteConnection conn, ContadorConsultas? contador = null)
    {
        var builder = new DbContextOptionsBuilder<TiendaDbContext>().UseSqlite(conn);
        if (contador is not null) builder.AddInterceptors(contador);

        var db = new TiendaDbContext(builder.Options);
        db.Database.EnsureCreated();

        // Las líneas de pedido apuntan a productos: SQLite sí valida la clave foránea.
        for (var i = 1; i <= 4; i++)
            db.Productos.Add(new Producto { Id = i, Nombre = $"Producto {i}", Precio = 1m, Stock = 1000 });
        db.SaveChanges();

        return db;
    }

    [Fact]
    public void TICK204_ReporteSinPedidos_DevuelveListaVacia()
    {
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        using var db = NuevaBdSqlite(conn);

        var filas = new ReporteService(db).GenerarReporteVentas(Base204.AddDays(-1), Base204.AddDays(1));

        filas.Should().BeEmpty();
    }

    [Fact]
    public void TICK204_ReporteConUnPedido_DevuelveClienteCantidadYTotal()
    {
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        using var db = NuevaBdSqlite(conn);
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana López" });
        db.Pedidos.Add(Pedido204(10, 1, EstadoPedido.Pagado, 1234.56m, null, (1, 2), (2, 3)));
        db.SaveChanges();

        var fila = new ReporteService(db)
            .GenerarReporteVentas(Base204.AddDays(-1), Base204.AddDays(1))
            .Should().ContainSingle().Subject;

        fila.PedidoId.Should().Be(10);
        fila.Cliente.Should().Be("Ana López");
        fila.CantidadArticulos.Should().Be(5);
        fila.Total.Should().Be(1234.56m);
    }

    [Fact]
    public void TICK204_ReporteConMultiplesPedidos_UnaFilaPorPedidoYOrdenPorId()
    {
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        using var db = NuevaBdSqlite(conn);
        db.Clientes.AddRange(
            new Cliente { Id = 1, Nombre = "Ana López" },
            new Cliente { Id = 2, Nombre = "Bruno Díaz" });
        db.Pedidos.AddRange(
            Pedido204(3, 2, EstadoPedido.Pagado, 30m, null, (1, 1)),
            Pedido204(1, 1, EstadoPedido.Pagado, 10m, null, (1, 1)),
            Pedido204(2, 2, EstadoPedido.Pagado, 20m, null, (1, 1)));
        db.SaveChanges();

        var filas = new ReporteService(db).GenerarReporteVentas(Base204.AddDays(-1), Base204.AddDays(1));

        filas.Select(f => f.PedidoId).Should().Equal(1, 2, 3);
        filas.Select(f => f.Total).Should().Equal(10m, 20m, 30m);
        filas.Select(f => f.Cliente).Should().Equal("Ana López", "Bruno Díaz", "Bruno Díaz");
    }

    [Fact]
    public void TICK204_PedidoConVariasLineas_SumaCantidadesSinDuplicarTotal()
    {
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        using var db = NuevaBdSqlite(conn);
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana López" });
        db.Pedidos.Add(Pedido204(7, 1, EstadoPedido.Pagado, 99.90m, null, (1, 2), (2, 1), (3, 4)));
        db.SaveChanges();

        var filas = new ReporteService(db).GenerarReporteVentas(Base204.AddDays(-1), Base204.AddDays(1));

        // El join con las líneas no debe multiplicar la fila del pedido ni su importe.
        filas.Should().ContainSingle();
        filas[0].CantidadArticulos.Should().Be(7);
        filas[0].Total.Should().Be(99.90m);
    }

    [Fact]
    public void TICK204_PedidoPagadoSinLineas_DevuelveCantidadCero()
    {
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        using var db = NuevaBdSqlite(conn);
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana López" });
        db.Pedidos.Add(Pedido204(1, 1, EstadoPedido.Pagado, 5m));
        db.SaveChanges();

        var fila = new ReporteService(db)
            .GenerarReporteVentas(Base204.AddDays(-1), Base204.AddDays(1))
            .Should().ContainSingle().Subject;

        // SUM sobre cero líneas devuelve NULL en SQL; la fila debe mostrar 0, no romperse.
        fila.CantidadArticulos.Should().Be(0);
    }

    [Fact]
    public void TICK204_SoloPedidosPagados_ExcluyePendienteRechazadoYCancelado()
    {
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        using var db = NuevaBdSqlite(conn);
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana López" });
        db.Pedidos.AddRange(
            Pedido204(1, 1, EstadoPedido.Pagado, 10m, null, (1, 1)),
            Pedido204(2, 1, EstadoPedido.Pendiente, 20m, null, (1, 1)),
            Pedido204(3, 1, EstadoPedido.Rechazado, 30m, null, (1, 1)),
            Pedido204(4, 1, EstadoPedido.Cancelado, 40m, null, (1, 1)));
        db.SaveChanges();

        var filas = new ReporteService(db).GenerarReporteVentas(Base204.AddDays(-1), Base204.AddDays(1));

        // El reporte representa ventas efectivamente cobradas: solo Pagado.
        filas.Should().ContainSingle();
        filas[0].PedidoId.Should().Be(1);
        filas[0].Total.Should().Be(10m);
    }

    [Fact]
    public void TICK204_PedidosFueraDelRango_NoAparecenYLosBordesSiguenIncluidos()
    {
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        using var db = NuevaBdSqlite(conn);
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana López" });
        db.Pedidos.AddRange(
            Pedido204(1, 1, EstadoPedido.Pagado, 10m, Base204.AddSeconds(-1), (1, 1)),
            Pedido204(2, 1, EstadoPedido.Pagado, 20m, Base204, (1, 1)),
            Pedido204(3, 1, EstadoPedido.Pagado, 30m, Base204.AddDays(1), (1, 1)),
            Pedido204(4, 1, EstadoPedido.Pagado, 40m, Base204.AddDays(1).AddSeconds(1), (1, 1)));
        db.SaveChanges();

        var filas = new ReporteService(db).GenerarReporteVentas(Base204, Base204.AddDays(1));

        // Rango cerrado por ambos extremos, igual que el contrato anterior (TICK-306 aparte).
        filas.Select(f => f.PedidoId).Should().Equal(2, 3);
    }

    [Fact]
    public void TICK204_ContratoDeRespuesta_ConservaPropiedadesTiposYDecimales()
    {
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        using var db = NuevaBdSqlite(conn);
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana López" });
        db.Pedidos.Add(Pedido204(1, 1, EstadoPedido.Pagado, 49.90m, null, (1, 2)));
        db.SaveChanges();

        var fila = new ReporteService(db)
            .GenerarReporteVentas(Base204.AddDays(-1), Base204.AddDays(1))
            .Should().ContainSingle().Subject;

        // El endpoint serializa sin política de nombres (PascalCase), ver Program.cs.
        var json = JsonSerializer.Serialize(fila, new JsonSerializerOptions { PropertyNamingPolicy = null });
        using var doc = JsonDocument.Parse(json);
        var props = doc.RootElement.EnumerateObject().Select(p => p.Name).ToList();

        props.Should().Equal("PedidoId", "Cliente", "CantidadArticulos", "Total");
        doc.RootElement.GetProperty("PedidoId").ValueKind.Should().Be(JsonValueKind.Number);
        doc.RootElement.GetProperty("CantidadArticulos").ValueKind.Should().Be(JsonValueKind.Number);
        doc.RootElement.GetProperty("Cliente").GetString().Should().Be("Ana López");
        doc.RootElement.GetProperty("Total").GetDecimal().Should().Be(49.90m);
        fila.Total.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture).Should().Be("49.90");
    }

    [Fact]
    public void TICK204_ConsultasSql_NoCrecenConElNumeroDePedidos()
    {
        const int cantidadPedidos = 25;

        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        var contador = new ContadorConsultas();
        using var db = NuevaBdSqlite(conn, contador);
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana López" });
        for (var i = 1; i <= cantidadPedidos; i++)
            db.Pedidos.Add(Pedido204(i, 1, EstadoPedido.Pagado, i, null, (1, 1), (2, 2)));
        db.SaveChanges();

        var servicio = new ReporteService(db);
        var desde = Base204.AddDays(-1);
        var hasta = Base204.AddDays(1);

        contador.Reiniciar();
        var sinPedidos = servicio.GenerarReporteVentas(Base204.AddDays(5), Base204.AddDays(6)); // rango vacío
        var consultasSinPedidos = contador.Ejecutadas;

        contador.Reiniciar();
        var todas = servicio.GenerarReporteVentas(desde, hasta);        // 25 pedidos en el rango
        var consultasVeinticinco = contador.Ejecutadas;

        sinPedidos.Should().BeEmpty();
        todas.Should().HaveCount(cantidadPedidos);

        // El patrón anterior era 1 + 2N (51 consultas con 25 pedidos); ahora es constante.
        consultasSinPedidos.Should().Be(1);
        consultasVeinticinco.Should().Be(1);
        consultasVeinticinco.Should().Be(consultasSinPedidos);

        var sql = contador.Sentencias.Single();
        sql.Should().Contain("SUM(");
    }

    // ====================================================================
    // Parte 4 — Ningún cupón descuenta más de $15.00 por pedido
    // ====================================================================

    /// <summary>Siembra un catálogo mínimo y devuelve el servicio con su logger de prueba.</summary>
    private static PedidoService ServicioConLimite(TiendaDbContext db, LoggerDePrueba logger,
        decimal precio, decimal porcentaje, string codigo = "BIENVENIDA10", bool cuponVigente = true)
    {
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Producto", Precio = precio, Stock = 1000, Activo = true });
        db.Cupones.Add(new Cupon
        {
            Id = 1, Codigo = codigo, PorcentajeDescuento = porcentaje,
            FechaExpiracionUtc = cuponVigente ? DateTime.UtcNow.AddDays(30) : DateTime.UtcNow.AddMinutes(-1),
            Activo = true
        });
        db.SaveChanges();

        return new PedidoService(db, new InventarioService(db), new PasarelaAprueba(), logger);
    }

    [Fact]
    public void Parte4_Caso1_BajoElLimite_NoAplicaTopeNiRegistraEvento()
    {
        using var db = NuevaBdEnMemoria();
        var logger = new LoggerDePrueba();
        var servicio = ServicioConLimite(db, logger, precio: 49.90m, porcentaje: 10m);

        var pedido = servicio.CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "BIENVENIDA10",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        // 49.90 · descuento 4.99 · base 44.91 · IVA 5.84 · total 50.75
        pedido.Subtotal.Should().Be(49.90m);
        pedido.Descuento.Should().Be(4.99m);
        pedido.Impuesto.Should().Be(5.84m);
        pedido.Total.Should().Be(50.75m);
        logger.Entradas.Where(e => e.Mensaje.Contains("descuento limitado", StringComparison.OrdinalIgnoreCase))
            .Should().BeEmpty();
    }

    [Fact]
    public void Parte4_Caso2_MonitorDe180_AplicaLimiteYRegistraUnUnicoEvento()
    {
        using var db = NuevaBdEnMemoria();
        var logger = new LoggerDePrueba();
        var servicio = ServicioConLimite(db, logger, precio: 180m, porcentaje: 10m);

        var pedido = servicio.CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "BIENVENIDA10",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        // 180.00 · descuento calculado 18.00 → aplicado 15.00 · base 165.00
        // IVA 165*0.13 = 21.45 · total 186.45
        pedido.Subtotal.Should().Be(180m);
        pedido.Descuento.Should().Be(15m);
        pedido.Impuesto.Should().Be(21.45m);
        pedido.Total.Should().Be(186.45m);

        var evento = logger.Entradas
            .Where(e => e.Mensaje.Contains("descuento limitado", StringComparison.OrdinalIgnoreCase))
            .Should().ContainSingle().Subject;

        evento.Estado.Should().Contain(new KeyValuePair<string, object>("PedidoId", pedido.Id));
        evento.Estado.Should().Contain(new KeyValuePair<string, object>("DescuentoCalculado", 18m));
        evento.Estado.Should().Contain(new KeyValuePair<string, object>("DescuentoAplicado", 15m));
        evento.Estado.Should().Contain(new KeyValuePair<string, object>("LimiteDescuento", 15m));
    }

    [Fact]
    public void Parte4_Caso3_DescuentoDe14_99_NoAplicaTopeNiRegistraEvento()
    {
        using var db = NuevaBdEnMemoria();
        var logger = new LoggerDePrueba();
        var servicio = ServicioConLimite(db, logger, precio: 149.90m, porcentaje: 10m);

        var pedido = servicio.CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "BIENVENIDA10",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        pedido.Descuento.Should().Be(14.99m);
        pedido.Impuesto.Should().Be(17.54m);
        pedido.Total.Should().Be(152.45m);
        logger.Entradas.Should().NotContain(e => e.Mensaje.Contains("descuento limitado", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Parte4_Caso4_DescuentoExactoDe15_00_NoRegistraEvento()
    {
        using var db = NuevaBdEnMemoria();
        var logger = new LoggerDePrueba();
        var servicio = ServicioConLimite(db, logger, precio: 150m, porcentaje: 10m);

        var pedido = servicio.CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "BIENVENIDA10",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        // 150.00*0.10 = 15.00 exacto: el tope no se activa.
        pedido.Descuento.Should().Be(15m);
        pedido.Impuesto.Should().Be(17.55m);
        pedido.Total.Should().Be(152.55m);
        logger.Entradas.Should().NotContain(e => e.Mensaje.Contains("descuento limitado", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Parte4_Caso5_DescuentoDe15_01_SeLimitaYRegistraUnUnicoEvento()
    {
        using var db = NuevaBdEnMemoria();
        var logger = new LoggerDePrueba();
        var servicio = ServicioConLimite(db, logger, precio: 150.10m, porcentaje: 10m);

        var pedido = servicio.CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "BIENVENIDA10",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        // 150.10*0.10 = 15.01 → 15.00 · base 135.10 · IVA 17.563 → 17.56 · total 152.66
        pedido.Descuento.Should().Be(15m);
        pedido.Impuesto.Should().Be(17.56m);
        pedido.Total.Should().Be(152.66m);
        logger.Entradas
            .Where(e => e.Mensaje.Contains("descuento limitado", StringComparison.OrdinalIgnoreCase))
            .Should().ContainSingle();
    }

    [Fact]
    public void Parte4_CuponDel100PorCiento_SeLimitaA15SobreElPedidoCompleto()
    {
        using var db = NuevaBdEnMemoria();
        var logger = new LoggerDePrueba();
        var servicio = ServicioConLimite(db, logger, precio: 500m, porcentaje: 100m, codigo: "GRATIS");

        var pedido = servicio.CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "GRATIS",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        // 500.00 · calculado 500.00 → aplicado 15.00 · base 485.00 · IVA 63.05 · total 548.05
        pedido.Descuento.Should().Be(15m);
        pedido.Impuesto.Should().Be(63.05m);
        pedido.Total.Should().Be(548.05m);
    }

    [Fact]
    public void Parte4_VariosProductos_ElLimiteSeAplicaAlPedidoYNoPorLinea()
    {
        using var db = NuevaBdEnMemoria();
        var logger = new LoggerDePrueba();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Monitor", Precio = 180m, Stock = 10, Activo = true });
        db.Productos.Add(new Producto { Id = 2, Nombre = "Cable", Precio = 20m, Stock = 10, Activo = true });
        db.Cupones.Add(new Cupon
        {
            Id = 1, Codigo = "BIENVENIDA10", PorcentajeDescuento = 10m,
            FechaExpiracionUtc = DateTime.UtcNow.AddDays(30), Activo = true
        });
        db.SaveChanges();

        var servicio = new PedidoService(db, new InventarioService(db), new PasarelaAprueba(), logger);
        var pedido = servicio.CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "BIENVENIDA10",
            Lineas =
            {
                new LineaPedidoDto { ProductoId = 1, Cantidad = 1 },
                new LineaPedidoDto { ProductoId = 2, Cantidad = 1 }
            }
        });

        // Subtotal 200 · 10 % = 20 → tope 15 sobre el pedido (por línea habrían sido 15 + 2).
        pedido.Subtotal.Should().Be(200m);
        pedido.Descuento.Should().Be(15m);
        pedido.Impuesto.Should().Be(24.05m);
        pedido.Total.Should().Be(209.05m);
        logger.Entradas
            .Where(e => e.Mensaje.Contains("descuento limitado", StringComparison.OrdinalIgnoreCase))
            .Should().ContainSingle();
    }

    [Fact]
    public void Parte4_CuponVencido_NoDescuentaNiActivaElTope()
    {
        using var db = NuevaBdEnMemoria();
        var logger = new LoggerDePrueba();
        var servicio = ServicioConLimite(db, logger, precio: 500m, porcentaje: 100m,
            codigo: "VENCIDO", cuponVigente: false);

        var pedido = servicio.CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "VENCIDO",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        pedido.Descuento.Should().Be(0m);
        pedido.Impuesto.Should().Be(65m);
        pedido.Total.Should().Be(565m);
        logger.Entradas.Should().NotContain(e => e.Mensaje.Contains("descuento limitado", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Parte4_CuponInexistenteY_PedidoSinCupon_NoDescuentanNiRegistranEvento()
    {
        using var db = NuevaBdEnMemoria();
        var logger = new LoggerDePrueba();
        var servicio = ServicioConLimite(db, logger, precio: 180m, porcentaje: 10m);

        var conInexistente = servicio.CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "NO-EXISTE",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });
        var sinCupon = servicio.CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        conInexistente.Descuento.Should().Be(0m);
        sinCupon.Descuento.Should().Be(0m);
        sinCupon.Impuesto.Should().Be(23.40m);
        sinCupon.Total.Should().Be(203.40m);
        logger.Entradas.Should().NotContain(e => e.Mensaje.Contains("descuento limitado", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Parte4_ImporteCobradoYTotalPersistido_UsanElDescuentoLimitado()
    {
        using var db = NuevaBdEnMemoria();
        var logger = new LoggerDePrueba();
        db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
        db.Productos.Add(new Producto { Id = 1, Nombre = "Monitor", Precio = 180m, Stock = 10, Activo = true });
        db.Cupones.Add(new Cupon
        {
            Id = 1, Codigo = "BIENVENIDA10", PorcentajeDescuento = 10m,
            FechaExpiracionUtc = DateTime.UtcNow.AddDays(30), Activo = true
        });
        db.SaveChanges();

        var pasarela = new PasarelaQueRegistra();
        var pedido = new PedidoService(db, new InventarioService(db), pasarela, logger)
            .CrearPedido(new CrearPedidoDto
            {
                ClienteId = 1,
                CodigoCupon = "BIENVENIDA10",
                Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
            });

        // El cálculo envía 186.45, no los 189.45 que saldrían sin el tope.
        pasarela.Montos.Should().ContainSingle().Which.Should().Be(186.45m);
        pedido.Total.Should().Be(186.45m);
        (pedido.Subtotal - pedido.Descuento + pedido.Impuesto).Should().Be(pedido.Total);
    }

    [Fact]
    public void Parte4_DescuentoLimitado_SePersisteYSeLeeDesdeUnContextoIndependiente()
    {
        var archivo = Path.Combine(Path.GetTempPath(), $"mv-parte4-{Guid.NewGuid()}.db");
        var connectionString = $"Data Source={archivo}";

        try
        {
            using (var db = new TiendaDbContext(
                       new DbContextOptionsBuilder<TiendaDbContext>().UseSqlite(connectionString).Options))
            {
                db.Database.EnsureCreated();
                db.Clientes.Add(new Cliente { Id = 1, Nombre = "Ana", Email = "ana@example.com" });
                db.Productos.Add(new Producto { Id = 1, Nombre = "Monitor", Precio = 180m, Stock = 10, Activo = true });
                db.Cupones.Add(new Cupon
                {
                    Id = 1, Codigo = "BIENVENIDA10", PorcentajeDescuento = 10m,
                    FechaExpiracionUtc = DateTime.UtcNow.AddDays(30), Activo = true
                });
                db.SaveChanges();

                new PedidoService(db, new InventarioService(db), new PasarelaAprueba(), new LoggerDePrueba())
                    .CrearPedido(new CrearPedidoDto
                    {
                        ClienteId = 1,
                        CodigoCupon = "BIENVENIDA10",
                        Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
                    });
            }

            using (var lector = new TiendaDbContext(
                       new DbContextOptionsBuilder<TiendaDbContext>().UseSqlite(connectionString).Options))
            {
                var guardado = lector.Pedidos.AsNoTracking().Single();
                guardado.Subtotal.Should().Be(180m);
                guardado.Descuento.Should().Be(15m);
                guardado.Impuesto.Should().Be(21.45m);
                guardado.Total.Should().Be(186.45m);
                guardado.Estado.Should().Be(EstadoPedido.Pagado);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(archivo)) File.Delete(archivo);
        }
    }

    [Fact]
    public void Parte4_EventoDeLimite_EsUnicoYEstructuradoYNoLlevaDatosPersonales()
    {
        using var db = NuevaBdEnMemoria();
        var logger = new LoggerDePrueba();
        var servicio = ServicioConLimite(db, logger, precio: 180m, porcentaje: 10m);

        var pedido = servicio.CrearPedido(new CrearPedidoDto
        {
            ClienteId = 1,
            CodigoCupon = "BIENVENIDA10",
            Lineas = { new LineaPedidoDto { ProductoId = 1, Cantidad = 1 } }
        });

        var entradas = logger.Entradas
            .Where(e => e.Mensaje.Contains("descuento limitado", StringComparison.OrdinalIgnoreCase))
            .ToList();

        entradas.Should().ContainSingle();
        var claves = entradas[0].Estado.Select(kv => kv.Key).ToList();
        claves.Should().Contain(new[] { "PedidoId", "DescuentoCalculado", "DescuentoAplicado", "LimiteDescuento" });
        claves.Should().NotContain(new[] { "ClienteId", "Email", "Correo", "Nombre" });
        entradas[0].Mensaje.Should().NotContain("ana@example.com");
        entradas[0].Estado.Should().Contain(new KeyValuePair<string, object>("PedidoId", pedido.Id));
        entradas[0].Mensaje.Should().Be(
            $"Descuento limitado en el pedido {pedido.Id}: calculado 18.00, aplicado 15.00, limite 15.00.");
    }

    /// <summary>Logger que guarda cada entrada con su estado estructurado (placeholders → valores).</summary>
    private sealed class LoggerDePrueba : ILogger<PedidoService>
    {
        public sealed record Entrada(LogLevel Nivel, string Mensaje, IReadOnlyList<KeyValuePair<string, object>> Estado);

        public List<Entrada> Entradas { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var propiedades = state as IReadOnlyList<KeyValuePair<string, object>>
                               ?? (IReadOnlyList<KeyValuePair<string, object>>)Array.Empty<KeyValuePair<string, object>>();
            Entradas.Add(new Entrada(logLevel, formatter(state, exception), propiedades));
        }
    }

    private sealed class PasarelaAprueba : IPasarelaPagoService
    {
        public ResultadoCobro Cobrar(decimal monto, string descripcion)
            => new() { Aprobado = true, Referencia = "TEST-REF" };
    }

    private sealed class PasarelaCae : IPasarelaPagoService
    {
        public ResultadoCobro Cobrar(decimal monto, string descripcion)
            => throw new TimeoutException("Proveedor de pago caído (simulado).");
    }

    private sealed class PasarelaRechaza : IPasarelaPagoService
    {
        public ResultadoCobro Cobrar(decimal monto, string descripcion)
            => new() { Aprobado = false };
    }

    private sealed class PasarelaContable : IPasarelaPagoService
    {
        public int Llamadas { get; private set; }

        public ResultadoCobro Cobrar(decimal monto, string descripcion)
        {
            Llamadas++;
            return new() { Aprobado = true, Referencia = $"TEST-{Llamadas}" };
        }
    }

    private sealed class PasarelaQueRegistra : IPasarelaPagoService
    {
        public List<decimal> Montos { get; } = new();

        public ResultadoCobro Cobrar(decimal monto, string descripcion)
        {
            Montos.Add(monto);
            return new() { Aprobado = true, Referencia = "TEST-REG" };
        }
    }

    /// <summary>Pasarela con guion: devuelve o lanza lo que indique el caso, y cuenta llamadas.</summary>
    private sealed class PasarelaGuionada : IPasarelaPagoService
    {
        private readonly Func<ResultadoCobro> _respuesta;

        public PasarelaGuionada(Func<ResultadoCobro> respuesta) => _respuesta = respuesta;

        public int Llamadas { get; private set; }

        public ResultadoCobro Cobrar(decimal monto, string descripcion)
        {
            Llamadas++;
            return _respuesta();
        }
    }

    /// <summary>Cuenta las sentencias SQL que EF Core envía al proveedor.</summary>
    private sealed class ContadorConsultas : DbCommandInterceptor
    {
        public int Ejecutadas { get; private set; }

        public List<string> Sentencias { get; } = new();

        public void Reiniciar()
        {
            Ejecutadas = 0;
            Sentencias.Clear();
        }

        public override DbDataReader ReaderExecuted(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
        {
            Registrar(command);
            return result;
        }

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            Registrar(command);
            return ValueTask.FromResult(result);
        }

        private void Registrar(DbCommand command)
        {
            Ejecutadas++;
            Sentencias.Add(command.CommandText);
        }
    }
}
