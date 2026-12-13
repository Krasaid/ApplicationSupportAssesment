using System.Net;
using System.Text;
using FluentAssertions;
using MercadoVerde.Infrastructure.Data;
using Microsoft.Extensions.DependencyInjection;

namespace MercadoVerde.WebApi.IntegrationTests;

public class PedidosEndpointTests
{
    [Theory]
    [InlineData("""{"ClienteId":1}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"ClienteId":1,"Lineas":null}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"ClienteId":1,"Lineas":[]}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"ClienteId":1,"Lineas":[null]}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"ClienteId":1,"Lineas":[{"ProductoId":1,"Cantidad":1.5}]}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"ClienteId":1,"Lineas":[{"ProductoId":1,"Cantidad":2147483648}]}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"ClienteId":1,"Lineas":[{"ProductoId":1,"Cantidad":2147483647},{"ProductoId":1,"Cantidad":1}]}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"ClienteId":1,"Lineas":[{"ProductoId":1,"Cantidad":7},{"ProductoId":1,"Cantidad":-1}]}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"ClienteId":1,"Lineas":[{"ProductoId":1,"Cantidad":3},{"ProductoId":1,"Cantidad":3}]}""", HttpStatusCode.Conflict)]
    public async Task TICK309_RechazaLineasInvalidasODemandaSinStock(string json, HttpStatusCode esperado)
    {
        using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();
        using var contenido = new StringContent(json, Encoding.UTF8, "application/json");
        using var respuesta = await client.PostAsync("/api/pedidos", contenido);

        respuesta.StatusCode.Should().Be(esperado);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TiendaDbContext>();
        db.Pedidos.Should().BeEmpty();
        db.LineasPedido.Should().BeEmpty();
        db.Productos.Single(p => p.Id == 1).Stock.Should().Be(5);
    }
}
