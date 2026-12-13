# HALLAZGOS — Rene Fernando Martinez

## Parte 0 — Conozco el sistema

### 1. Flujo de `POST /api/pedidos`

`PedidosController.Crear` (`src/MercadoVerde.WebApi/Controllers/ApiControllers.cs:32`) recibe el `CrearPedidoDto` (`ClienteId`, `CodigoCupon?` y `Lineas[]` con `ProductoId` + `Cantidad`) y delega en `PedidoService.CrearPedido` (`src/MercadoVerde.Application/Services/PedidoService.cs:23`). El controller no valida nada y devuelve `200`.

1. **Busca el cliente** por `ClienteId`; si no existe lanza `InvalidOperationException` → 500.
2. **Crea el pedido** en estado `Pendiente`.
3. **Arma las líneas y el subtotal** con el precio leído de la BD: el precio que manda el panel se ignora.
4. **Cupón (opcional):** si el código existe, está activo y vigente, aplica su porcentaje sobre el subtotal.
5. **Calcula impuesto (13 % del subtotal) y total** = subtotal − descuento + impuesto.
6. **Cobra** a través de `IPasarelaPagoService` y deja el pedido `Pagado` o `Rechazado`.
7. **Descuenta stock** de cada línea, sin condición: también cuando el pago fue rechazado.
8. **Genera el texto del comprobante** con el email del cliente.
9. **Persiste** pedido + líneas en un único `SaveChanges` y lo devuelve.

El orden importa: cobro y descuento de stock ocurren **antes** de guardar el pedido y **sin transacción**, así que un fallo en los pasos 6–8 deja dinero o inventario movidos sin pedido registrado.

### 2. Servicios y responsabilidades

| Servicio | Capa | Responsabilidad real |
|---|---|---|
| `PedidosController` / `ProductosController` / `ReportesController` | WebApi | Adaptadores HTTP finos: reciben, delegan y devuelven `Ok(...)`. Sin validación ni manejo de errores. |
| `PedidoService` | Application | Orquesta todo el alta del pedido: precios, cupón, impuesto, cobro, stock, comprobante y persistencia. Es donde viven las reglas de negocio. |
| `InventarioService` | Application | Verifica existencias y descuenta stock unidad por unidad, con `SaveChanges` propio por línea. |
| `ReporteService` | Application | Agrega ventas por rango de fechas consultando líneas y cliente pedido por pedido. |
| `PasarelaPagoService` | Infrastructure | Implementa el puerto `IPasarelaPagoService`: simula el proveedor externo de cobros (aprueba, rechaza o lanza timeout). |
| `ITiendaDbContext` / `ProductoRepository` | Infrastructure | Acceso a datos con EF Core; el repositorio de productos además usa SQL crudo para el buscador. |

`Domain` solo aporta el modelo (`Pedido`, `LineaPedido`, `EstadoPedido`): son POCOs sin invariantes, así que no hay reglas de negocio en esa capa.

### 3. Dónde vive la lógica de cobro, inventario e impuestos

- **Cobro:** decisión en Application (`PedidoService.cs:78-90`: cuándo cobrar, cuánto y qué hacer con la respuesta) e implementación en Infrastructure (`PasarelaPagoService.cs:12-23`), detrás del puerto `IPasarelaPagoService`.
- **Inventario:** `InventarioService.DescontarStock` (`InventarioService.cs:17-30`), invocado desde `PedidoService.cs:92-94` **después** de cobrar.
- **Impuestos:** no hay servicio dedicado; es una constante privada en `PedidoService` (`TasaImpuesto = 0.13m`, `:10`) aplicada sobre el subtotal **antes** de descontar el cupón (`:69`).
