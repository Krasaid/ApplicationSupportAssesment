using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using MercadoVerde.Application.Abstractions;
using MercadoVerde.Application.Dtos;
using MercadoVerde.Domain;
using MercadoVerde.Infrastructure.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MercadoVerde.WebApi.IntegrationTests;

public class CotizacionEndpointTests : IDisposable
{
    private const string Ruta = "/api/pedidos/cotizar";
    private readonly TestWebApplicationFactory _factory = new();
    private readonly PasarelaDePrueba _pasarela = new();
    private readonly HttpClient _client;
    private readonly IServiceScope _scope;
    private readonly TiendaDbContext _db;

    public CotizacionEndpointTests()
    {
        var app = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<IPasarelaPagoService>(_pasarela)));
        _client = app.CreateClient();
        _scope = app.Services.CreateScope();
        _db = _scope.ServiceProvider.GetRequiredService<TiendaDbContext>();
    }

    private long Escrituras()
    {
        // Cuenta también movimientos que se compensarían y dejarían el mismo stock.
        using var command = _db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT total_changes()";
        return (long)command.ExecuteScalar()!;
    }

    private void VerificarSinEfectos(long inicial)
    {
        Escrituras().Should().Be(inicial);
        _db.Pedidos.Should().BeEmpty();
        _db.LineasPedido.Should().BeEmpty();
        _db.Productos.AsNoTracking().OrderBy(p => p.Id).Select(p => p.Stock).ToArray()
            .Should().Equal(5, 3, 10, 2);
        _pasarela.Cobros.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, EstadoCupon.SinCupon)]
    [InlineData("   ", EstadoCupon.SinCupon)]
    [InlineData("NOEXISTE", EstadoCupon.Inexistente)]
    [InlineData("EXPIRADO", EstadoCupon.Vencido)]
    [InlineData("APAGADO", EstadoCupon.Inactivo)]
    [InlineData(" BIENVENIDA10 ", EstadoCupon.Aplicado)]
    public async Task TICK302_CotizarTeclado_RepetidamenteSinEfectos(string? codigo, EstadoCupon estado)
    {
        _db.Cupones.Add(new Cupon { Codigo = "APAGADO", Activo = false,
            FechaExpiracionUtc = DateTime.UtcNow.AddDays(1), PorcentajeDescuento = 10m });
        _db.SaveChanges();
        var inicial = Escrituras();
        var dto = new
        {
            ClienteId = 1, CodigoCupon = codigo, PorcentajeCupon = "012321321321",
            Lineas = new[] { new { ProductoId = 2, Cantidad = 1 } }
        };
        for (var i = 0; i < 2; i++)
        {
            using var respuesta = await _client.PostAsJsonAsync(Ruta, dto);
            respuesta.StatusCode.Should().Be(HttpStatusCode.OK);
            var cotizacion = (await respuesta.Content.ReadFromJsonAsync<CotizacionPedidoDto>())!;
            cotizacion.EstadoCupon.Should().Be(estado);
            cotizacion.ImportesLineas.Should().Equal(49.90m);
            cotizacion.Subtotal.Should().Be(49.90m);
            cotizacion.Descuento.Should().Be(estado == EstadoCupon.Aplicado ? 4.99m : 0m);
            cotizacion.Impuesto.Should().Be(estado == EstadoCupon.Aplicado ? 5.84m : 6.49m);
            cotizacion.Total.Should().Be(estado == EstadoCupon.Aplicado ? 50.75m : 56.39m);
            cotizacion.DescuentoLimitado.Should().BeFalse();
            VerificarSinEfectos(inicial);
        }
    }

    [Fact]
    public async Task TICK302_TopePorPedido_SoloLaConfirmacionReservaYCobra()
    {
        var dto = new CrearPedidoDto
        {
            ClienteId = 1, CodigoCupon = "BIENVENIDA10",
            Lineas = { new() { ProductoId = 4, Cantidad = 1 }, new() { ProductoId = 1, Cantidad = 1 } }
        };
        var inicial = Escrituras();
        using var respuesta = await _client.PostAsJsonAsync(Ruta, dto);
        respuesta.EnsureSuccessStatusCode();
        var cotizacion = (await respuesta.Content.ReadFromJsonAsync<CotizacionPedidoDto>())!;
        cotizacion.ImportesLineas.Should().Equal(180m, 25m);
        cotizacion.DescuentoLimitado.Should().BeTrue();
        cotizacion.Descuento.Should().Be(15m);
        cotizacion.Impuesto.Should().Be(24.70m);
        cotizacion.Total.Should().Be(214.70m);
        VerificarSinEfectos(inicial);

        dto.TotalCotizado = cotizacion.Total;
        using var confirmacion = await _client.PostAsJsonAsync("/api/pedidos", dto);
        confirmacion.EnsureSuccessStatusCode();
        var pedido = (await confirmacion.Content.ReadFromJsonAsync<Pedido>())!;
        pedido.Subtotal.Should().Be(cotizacion.Subtotal);
        pedido.Descuento.Should().Be(cotizacion.Descuento);
        pedido.Impuesto.Should().Be(cotizacion.Impuesto);
        pedido.Total.Should().Be(cotizacion.Total);
        _pasarela.Cobros.Should().Equal(cotizacion.Total);
        _db.Pedidos.Should().ContainSingle();
        _db.Productos.Single(p => p.Id == 4).Stock.Should().Be(1);
    }

    [Fact]
    public async Task TICK302_CambioDePrecio_RechazaTotalAnteriorAntesDeReservar()
    {
        var dto = new CrearPedidoDto
        {
            ClienteId = 1, Lineas = { new() { ProductoId = 2, Cantidad = 1 } }
        };
        using var respuesta = await _client.PostAsJsonAsync(Ruta, dto);
        dto.TotalCotizado = (await respuesta.Content.ReadFromJsonAsync<CotizacionPedidoDto>())!.Total;
        _db.Productos.Single(p => p.Id == 2).Precio = 52m;
        _db.SaveChanges();
        var inicial = Escrituras();
        using var confirmacion = await _client.PostAsJsonAsync("/api/pedidos", dto);
        confirmacion.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        VerificarSinEfectos(inicial);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(1, -1)]
    [InlineData(1, 101)]
    public async Task TICK302_CalculoInvalido_SinEfectos(int cantidad, int porcentaje)
    {
        _db.Cupones.Single(c => c.Codigo == "BIENVENIDA10").PorcentajeDescuento = porcentaje;
        _db.SaveChanges();
        var inicial = Escrituras();
        using var respuesta = await _client.PostAsJsonAsync(Ruta, new
        {
            ClienteId = 1, CodigoCupon = "BIENVENIDA10",
            Lineas = new[] { new { ProductoId = 2, Cantidad = cantidad } }
        });
        respuesta.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        VerificarSinEfectos(inicial);
    }

    private sealed class PasarelaDePrueba : IPasarelaPagoService
    {
        public List<decimal> Cobros { get; } = new();

        public ResultadoCobro Cobrar(decimal monto, string descripcion)
        {
            Cobros.Add(monto);
            return new ResultadoCobro { Aprobado = true, Referencia = "PRUEBA" };
        }
    }

    public void Dispose()
    {
        _scope.Dispose();
        _client.Dispose();
        _factory.Dispose();
    }
}
