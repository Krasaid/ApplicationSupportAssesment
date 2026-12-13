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

## Parte 1 — Triage y priorización

Criterio de orden: primero lo que mueve dinero o expone datos (P0), después lo que rompe la venta del cliente (P1), después lo que degrada la operación interna (P2). La columna **Contención** es lo que haría hoy, sin causa confirmada.

| Ticket | Severidad e impacto | Urgencia y por qué | Contención (sin causa) | Escalar / informar |
|---|---|---|---|---|
| **TICK-205** pago caído se marca Pagado | **P0 · dinero.** Pedidos Pagado sin cobro real: descuadre contable y pérdida directa. | Máxima: cada minuto produce comprobantes de pagos que no existen. | Sacar la lista de pedidos Pagado sin referencia de pago del día y congelarla; no reintentar cobros a mano hasta tener el listado. | Líder técnico + Finanzas + proveedor de la pasarela; gerencia si hay pérdida. |
| **TICK-206** buscador con inyección SQL | **P0 · seguridad.** El término del usuario se concatena en SQL crudo (`ProductoRepository.cs:23`): lectura de toda la BD con el usuario de la app (clientes incluidos). | Máxima: explotable sin credenciales y sin dejar rastro claro en el panel de la API. | Bloquear `'`, `--`, `;` en `/api/productos/buscar` (regla en el proxy/WAF) y revisar los permisos del usuario de BD. | Seguridad/Infosec + DBA + jefe de desarrollo (evaluar notificación por datos personales). |
| **TICK-301** XSS en el buscador del panel | **P0/P1 · seguridad.** `dangerouslySetInnerHTML` con el término y el nombre del producto (`buscador-productos.tsx:75-79`) ejecuta JS en la sesión de un agente: robo de sesión y acciones en su nombre. | Alta: el panel lo usan empleados con acceso a datos de clientes. | Pedir a soporte que no use el buscador hasta el fix (o desplegar la versión sin esa línea). | Seguridad + dueño del panel. |
| **TICK-201** stock en −1 / sobreventa | **P1 · datos y negocio.** Se venden unidades inexistentes; inventario y contabilidad descuadran e incumplimos con clientes. | Alta: se repite con cada pedido concurrente en productos de stock bajo. | Congelar la venta de productos con stock ≤ 1 y cruzar los pedidos Pagado del día contra unidades disponibles. | Logística/almacén + Finanzas + líder técnico. |
| **TICK-203** 500 al confirmar ciertos pedidos | **P1 · clientes.** El pedido muere después de cobrar y descontar: cliente sin comprobante y posible cobro huérfano. | Alta: afecta a todo cliente sin email y a todo cupón inexistente. | Pedir a atención al cliente que no reintente y registrar esos pedidos a mano; buscar descuentos de stock sin pedido. | Atención al cliente + Finanzas (conciliación de cobros). |
| **TICK-202** impuesto y vigencia del cupón | **P1 · dinero.** Se cobra 13 % sobre el subtotal sin descuento (sobrecobro) y los cupones vencidos siguen aplicando ~6 h por mezclar UTC con hora local. | Alta: sobrecargo sistemático a clientes con cupón. | Pedir el listado de pedidos con cupón del mes y calcular el sobrecobro para decidir nota de crédito. | Finanzas + Marketing (dueños de la promo). |
| **TICK-302** montos del panel no cuadran | **P1 · clientes.** El agente confirma un monto y se cobra otro; riesgo de disputa y de cobro indebido. | Alta: pasa en cada pedido con cupón o precio desactualizado. | Instruir que no se use el "estimado del panel" para confirmar: vale el total que devuelve la API. | Atención al cliente + Finanzas. |
| **TICK-303** doble clic crea dos pedidos | **P1 · clientes y dinero.** Dos pedidos y dos cobros por el mismo carrito. | Media-alta: no necesita concurrencia, lo provoca cualquiera. | Avisar a los agentes (un clic, esperar) y revisar duplicados del día por cliente e importe para reversar. | Finanzas. |
| **TICK-306** el reporte de hoy sale vacío | **P2 · operación.** Decisiones con datos incompletos del día; el rango se interpreta en UTC contra fechas locales. | Media: se usa en el cierre diario. | Documentar que "hasta" debe ponerse con el día siguiente. | Finanzas. |
| **TICK-305** API caída se ve como "sin datos" | **P2 · operación.** El panel oculta el error (`api.ts:16-18` y `:40-42`); el agente decide sobre información falsa y nadie se entera. | Media, pero enmascara todos los demás incidentes. | Verificar la API antes de reportar "no hay datos"; revisar la consola del navegador al reportar. | Dueño del panel. |
| **TICK-304** el panel se congela con rangos grandes | **P2 · productividad.** El hilo se bloquea al renderizar miles de filas. | Baja-media: molesta, no corrompe datos. | Pedir rangos de un día y exportar por partes. | Dueño del panel. |
| **TICK-204** reporte de ventas tarda ~55 s | **P2 · operación.** Finanzas no puede cerrar y la petición expira antes de responder. | Media: empeora a medida que crece el volumen. | Ejecutar rangos de un día, fuera de horario; subir el timeout mientras tanto. | Finanzas + DBA. |

## Parte 2 — Diagnóstico con evidencia (sin corregir)

Formato: **síntoma** (lo que ve el usuario) → **causa** (lo que hace el código) → **evidencia** → **reproducción controlada**.

### D1 · TICK-203 — 500 al confirmar el pedido (dos caminos distintos)

- **Síntoma:** pantalla de error al confirmar; "no es siempre", con un cliente concreto y con algunos cupones.
- **Causa:** dos desreferencias nulas en `PedidoService.CrearPedido`.
  1. `PedidoService.cs:110` → `cliente.Email.ToUpper()`: el cliente no tiene email.
  2. `PedidoService.cs:62` → `cupon.FechaExpiracionUtc` sin comprobar si `FirstOrDefault` devolvió `null`: el código de cupón no existe.
- **Evidencia:** log 09:31 `cliente=2 lineas=2` y `NullReferenceException` a las 09:31:07.244; `SeedData.cs:22` siembra a Bruno Díaz con `Email = null`; log 10:02 `cupon=PROMO50` con `NullReferenceException` en la línea 64 del stack; `SeedData.cs:25-30` solo siembra `BIENVENIDA10` y `EXPIRADO`, **PROMO50 no existe**. Además el compilador marca ambas líneas: `CS8602` en `PedidoService.cs:62` y `:110`.
- **Reproducción:** con la API y la BD locales, `POST /api/pedidos` con `clienteId: 2` y una línea → 500; otro con `codigoCupon: "PROMO50"` → 500. Después de cada uno, comprobar el stock: bajó y no existe pedido, porque el descuento de inventario se confirma (`InventarioService.cs:29`) antes de guardar el pedido (`PedidoService.cs:100-101`).
- **No lo doy por cerrado:** el log muestra el **pedido 1103 creado para el cliente 2 a las 11:48**, cuando ese mismo cliente falla a las 09:31 con el mismo código. O el extracto mezcla versiones o falta una condición; lo aclaro con la reproducción antes de tocar el código.

### D2 · TICK-201 — stock en −1 con dos pedidos

- **Síntoma:** dos pedidos Pagado de un monitor con una sola unidad y el stock queda en −1.
- **Causa:** el descuento es *leer → comprobar → escribir* sin atomicidad (`InventarioService.cs:19-29`, con `SaveChanges` por línea), `RowVersion` está declarado en el modelo pero no se configura como token de concurrencia, y el stock se confirma **antes** de que el pedido exista (`:29` frente a `PedidoService.cs:100-101`), así que un fallo posterior deja unidades descontadas sin pedido.
- **Evidencia:** log 11:48:13.119 y 11:48:13.140, dos pedidos del producto 4 (Monitor) con 23 ms de diferencia, stock final −1; `SeedData.cs:17` siembra el Monitor con 2 unidades; el crash de las 09:31 (D1) es exactamente un descuento que se confirma y un pedido que nunca se guarda.
- **Reproducción:** dejar el Monitor con 1 unidad, lanzar dos `POST /api/pedidos` simultáneos (dos procesos `curl` en paralelo) y verificar que ambos responden 200 y que el stock no cuadra con lo vendido. Repetir con una línea extra para forzar el fallo entre el descuento y el guardado.
- **Límite honesto:** el −1 no se reconstruye solo con las líneas del extracto (es parcial y no muestra todas las ventas del Monitor); lo que sí prueban las 11:48 es que dos pedidos se confirmaron con 23 ms de diferencia y el stock quedó por debajo de cero. Cuál de los dos mecanismos domina lo dice la prueba controlada.

### D3 · TICK-205 — timeout de la pasarela marcado como pagado

- **Síntoma:** pedidos "Pagado" que la pasarela nunca cobró; el cliente recibe comprobante.
- **Causa:** `catch` vacío en `PedidoService.cs:86-90`: cualquier excepción del cobro (incluido `TimeoutException` de `PasarelaPagoService.cs:16`) se traduce en `EstadoPedido.Pagado`, y no se guarda referencia ni intento de pago.
- **Evidencia:** log 13:05 con duración de 5.571 s (por encima del timeout de 5 s) y `estado=Pagado` sin referencia; el propio código no tiene rama de "pago en revisión".
- **Reproducción:** forzar el camino de timeout del proveedor (o apuntar a un proveedor lento) y enviar un pedido; esperado hoy: 200 con `Estado = Pagado` y sin identificador de transacción.

### D4 · TICK-204 — reporte de ventas en 54.8 s

- **Síntoma:** casi un minuto de espera y a veces expira antes de cargar, con más volumen.
- **Causa:** N+1 en `ReporteService.cs:27-33`: trae todos los pedidos del rango con `ToList()` y por cada uno ejecuta dos consultas más (líneas y cliente) → `1 + 2N` viajes a la BD, sin `AsNoTracking` ni proyección.
- **Evidencia:** log 12:20:44 → 12:21:39, `Duración: 54.812 s (timeout cliente=30s)`: la API respondió 24 s después de que el panel ya había abandonado la petición. El ticket dice que empeoró "cuando creció el volumen de pedidos", que es la firma del N+1 (1 + 2N viajes por rango).
- **Reproducción:** sembrar 5 000 pedidos de prueba y cronometrar `GET /api/reportes/ventas?desde=…&hasta=…` con `curl -w '%{time_total}'`; comparar contra la misma consulta con `Include` y proyección a `FilaReporte`.

### D5 · TICK-206 — inyección SQL en el buscador

- **Síntoma:** "resultados extraños o errores" al escribir ciertos caracteres.
- **Causa:** concatenación del término del usuario en SQL crudo: `"… LIKE '%" + termino.ToLower() + "%'"` ejecutado con `FromSqlRaw` (`ProductoRepository.cs:23-24`). No hay parámetro, así que una comilla rompe la consulta y un `OR 1=1` cambia el resultado.
- **Evidencia:** el código citado; es el único punto del sistema que arma SQL a mano; el controlador pasa el término sin validar (`ApiControllers.cs:16-21`); el frontend además lo interpola sin `encodeURIComponent` (`api.ts:13`), lo que rompe términos con `&` o `#` antes de llegar.
- **Reproducción:** `curl "…/api/productos/buscar?termino='"` → error de Postgres; `termino=' OR 1=1 --` → devuelve todo el catálogo, también inactivos si se ajusta el `WHERE`. Contra la BD de desarrollo, nunca producción.

### D6 · TICK-302 / 306 / 202 — montos y fechas calculados dos veces

- **Síntoma:** subtotales con muchos decimales, total del panel distinto al cobrado y el reporte del día de hoy vacío.
- **Causa:**
  1. **Decimales:** el formulario pinta `precioUnitario * cantidad` en crudo (`crear-pedido-form.tsx:161`), con float de JS: 3 teclados → `149.70000000000002`.
  2. **Total distinto:** el panel recalcula con el % de cupón que teclea el agente (`money.ts`), no con el cupón real; si el backend lo considera vencido aplica 0. Con `BIENVENIDA10` y subtotal 49.90: panel 51.397, API 56.387.
  3. **Impuesto:** ambos aplican 13 % sobre el subtotal **antes** del descuento (`PedidoService.cs:69` y `money.ts:30-32`), así que el impuesto se cobra sobre dinero que no se paga.
  4. **Fechas:** `desde`/`hasta` llegan sin zona y se comparan con `<=` contra `FechaUtc` (`ApiControllers.cs:49-51`, `ReporteService.cs:28`); `hasta=hoy` significa hoy 00:00, así que el día en curso nunca entra y las ventas de 18:00–23:59 locales caen en el día anterior.
- **Evidencia:** el cobro de las 09:14 es `monto=56.39`, exactamente `49.90 × 1.13`: impuesto calculado sobre el subtotal sin descuento. El reporte de las 12:20 pide `hasta=2026-06-02`, que se evalúa como `<= 02/06 00:00`, así que no puede incluir los pedidos de las 09:14 y 11:48 del mismo día. Y la nota de marketing ("el cupón no aplica nada de descuento aunque no marca error") encaja con el cupón `EXPIRADO` cayendo en el `if` sin avisar, mientras el inexistente sí revienta.
- **Reproducción:** crear un pedido con fecha de hoy y consultar el reporte con `hasta=hoy` (no aparece); cargar un pedido con `BIENVENIDA10` y comparar el estimado del panel con el total de la respuesta.

### Lo que no asumo

- La única evidencia de los tickets son los reportes de usuarios y el extracto de 37 líneas; no hay métricas ni trazas, así que la causa de cada síntoma se confirma reproduciendo, no leyendo el ticket.
- El −1 del stock y el pedido 1103 del cliente 2 no cierran con el código actual: son las dos primeras cosas que verificaría en la reproducción.

## Parte 3 — Corrección de defectos

Cada corrección va en su propio commit, con el cambio mínimo que ataca la causa y su prueba de regresión. El orden es por riesgo: primero dinero y seguridad, luego contrato de la API y observabilidad, al final rendimiento.

### TICK-206 — inyección SQL en el buscador de productos

- **Antes** (`ProductoRepository.cs:19-24`): la consulta se armaba pegando el término del usuario dentro del texto SQL y se ejecutaba con `FromSqlRaw` → `SELECT * FROM "Productos" WHERE "Activo" = true AND LOWER("Nombre") LIKE '%<lo que escriba el usuario>%'`.
- **Después** (`ProductoRepository.cs:19-27`): la misma búsqueda se expresa en LINQ —`Where(p => p.Activo && p.Nombre.ToLower().Contains(patron))`— y el término viaja como **parámetro** de la consulta que genera EF Core.
- **Por qué es correcto:** deja de existir una cadena SQL construida con datos del usuario. EF Core parametriza el valor (nunca se reinterpreta como sintaxis) y además escapa los comodines `%` y `_`, así que el término solo puede coincidir como texto. Se conserva el comportamiento del catálogo: solo productos activos y búsqueda sin distinguir mayúsculas (la comparación se hace en minúsculas, ahora en la base, no en memoria).
- **Prueba de regresión:** `FixesEsperadosTests.TICK206_Buscador_NoPermiteInyeccionNiRompeConComilla` (antes `Skip`), que busca `' OR 1=1 --` y espera no recibir el catálogo, y `o'brien`, que antes reventaba con 500.
- **Efectos colaterales:** ninguno en el contrato (`GET /api/productos/buscar?termino=…` sigue devolviendo el mismo JSON). El término vacío sigue devolviendo todo el catálogo activo, igual que antes. Sin parámetro, el 400 automático de `[ApiController]` no cambia.
- **Verificación real** contra PostgreSQL (no solo SQLite de las pruebas), con la API levantada:

```
termino=mouse            -> 200 [{"Id":3,"Nombre":"Mouse Inalámbrico",...}]
termino=o'brien          -> 200 []
termino=' OR 1=1--       -> 200 []
termino=%%               -> 200 []
termino=MOUSE            -> 200 [{"Id":3,...}]     (sigue sin distinguir mayúsculas)
```

### TICK-205 — un cobro fallido dejaba el pedido como Pagado

- **Antes** (`PedidoService.cs:93-113`): el `try` marcaba `Pagado` cuando la pasarela aprobaba, `Rechazado` cuando respondía `Aprobado = false` y, en el `catch`, **también `Pagado`** — cualquier excepción (timeout, proveedor caído, respuesta ilegible) se interpretaba como "cobro exitoso". Además el inventario se descontaba **siempre**, sin importar el resultado del cobro, y la aprobación se aceptaba sin revisar la referencia de la transacción.
- **Después** (`PedidoService.cs`): la decisión vive en un único método privado, `CobrarYConciliar`, que llama a la pasarela **una sola vez** (sin reintentos) y devuelve una de tres conciliaciones; `CrearPedido` solo la traduce a estado y a movimiento de inventario:

| Respuesta de la pasarela | Conciliación | Estado del pedido | Inventario |
|---|---|---|---|
| Aprobado con referencia | `Cobrado` | `Pagado` | Se descuenta |
| `Aprobado = false` (con motivo) | `Rechazado` | `Rechazado` | No se toca (reserva liberada) |
| `TimeoutException`, caída, error no clasificable | `Indeterminado` | `Pendiente` | No se toca (reserva retenida) |
| Aprobado **sin** referencia | `Indeterminado` | `Pendiente` | No se toca |
| Respuesta nula | `Indeterminado` | `Pendiente` | No se toca |
| `ArgumentException`/`FormatException`/`NotSupportedException` | `Rechazado` | `Rechazado` | No se toca |

- **Por qué es correcto:** el estado por omisión ante la duda es `Pendiente`, no `Pagado`, que es lo único seguro cuando no hay prueba de que el dinero entró; `Rechazado` solo se asigna cuando la pasarela lo afirma (rechazo explícito) o cuando el error ocurre antes de enviar la petición (validación local). No hay reintento automático: un reintento a ciegas sobre un resultado indeterminado puede cobrar dos veces. La aprobación sin referencia se trata como no confirmada porque no hay con qué conciliar contra el estado de cuenta.
- **Observabilidad:** `PedidoService` recibe un `ILogger<PedidoService>` (opcional, `NullLogger` por defecto para no romper la construcción en pruebas). Cada resultado deja una línea con el id del pedido, el monto y la referencia: `Warning` para rechazo, `Error` para resultado indeterminado o aprobación sin referencia. Una falla ya no puede quedar invisible.
- **Auditoría:** el pedido se guarda como `Pendiente` **antes** de cobrar (`_db.Pedidos.Add` + `SaveChanges`) y se actualiza después. Así un timeout deja un registro con id, monto y hora que se puede conciliar con la pasarela; antes, si el proceso moría o el comprobante fallaba, no quedaba nada.
- **Prueba de regresión:** `FixesEsperadosTests.TICK205_CobroQueFalla_NoDejaPedidoPagado` (antes `Skip`), con una pasarela que lanza `TimeoutException`.
- **Efectos colaterales declarados:**
  - Si el cobro se aprueba y luego falla el descuento de inventario, el pedido queda persistido como `Pagado` y la excepción sube igual que antes; la diferencia es que ahora es visible y conciliable en vez de inexistente.
  - El comprobante se sigue generando para todos los estados, igual que antes (cambiarlo es de otro ticket); con `Rechazado`/`Pendiente` el correo no debería enviarse como confirmación de pago.
  - `Pedido.ReferenciaPago` **no existe** en el modelo ni en la base: la referencia de la transacción aprobada solo queda en el log. Guardarla requiere una columna nueva y su migración; queda como siguiente paso.
- **Verificación real** contra PostgreSQL, API levantada en un puerto temporal (16 pedidos, pasarela simulada):

```
producto 1 (stock 5), 6 pedidos -> 4 Pagado, 2 Pendiente; stock final 1   (solo descontó los 4 cobrados)
producto 3 (stock 10), 10 pedidos -> 8 Pagado, 1 Pendiente, 1 Rechazado; stock final 2
Pedido 15: "cobro rechazado por la pasarela (Fondos insuficientes). Se libera la reserva."  -> Rechazado
Pedido 10: "resultado de cobro indeterminado de 17.5150. Queda Pendiente..."                -> Pendiente
Pedido 2:  "cobro aprobado por 28.2500, referencia c4c743d2..."                             -> Pagado
```

`dotnet test`: 4 correctas, 0 con error, 2 omitidas (TICK-202 y TICK-203, aún sin corregir).

> Nota de TICK-201: el "se descuenta / no se toca" de esta tabla se lee ahora como **reserva**: el stock se reserva antes de cobrar y el rechazo lo devuelve. Las reglas de estado no cambian.

### TICK-201 — dos clientes comprando la última unidad

- **Síntoma:** con una sola unidad en stock, dos pedidos simultáneos terminaban los dos en `Pagado` y el producto quedaba en 0 habiendo vendido 2 (o, con el código anterior, con dos `SaveChanges` separados y un fallo en medio, con inventario descontado a medias).
- **Causa:** el código validaba y descontaba **sin protección**: `Producto.Stock` no era token de concurrencia, así que el `UPDATE` no verificaba el valor leído, y cada `InventarioService.DescontarStock` hacía su propio `SaveChanges`. Dos lecturas del mismo `Stock = 1` producían dos descuentos válidos para la base.
- **Antes → después:**
  1. `TiendaDbContext.cs:26` — `Property(p => p.Stock).IsConcurrencyToken()`. El `UPDATE` pasa a ser `SET Stock = @nuevo WHERE Id = @id AND Stock = @stockOriginal`; si otro ya lo cambió, 0 filas afectadas → `DbUpdateConcurrencyException`.
  2. `InventarioService.cs` — se eliminó el `SaveChanges()` de cada movimiento. `DescontarStock(Producto, int)` valida cantidad (`ArgumentOutOfRangeException` si ≤ 0) y disponibilidad, y descuenta; `DevolverStock(Producto, int)` devuelve con `checked` para que un desborde sea error y no un stock negativo; `ValidarDisponibilidad` centraliza la regla. Las sobrecargas por `productoId` se conservan como compatibilidad.
  3. `PedidoService.cs` — `Reservar()` valida el pedido **completo** (cantidades agrupadas por producto) antes de tocar una sola unidad, descuenta todas las líneas, marca el pedido `Pendiente` y hace **un único `SaveChanges`**: pedido + inventario en la misma transacción, o nada.
  4. `PedidoService.LiberarReserva()` — solo actúa si la reserva sigue vigente (`Pendiente`), devuelve las unidades y marca `Rechazado`; `PersistirResultado()` guarda estado y devolución juntos y convierte un conflicto de concurrencia en `Error` de log con el id del pedido + `ConflictoInventarioException`.
  5. `ApiControllers.cs` — `POST /api/pedidos` traduce `ConflictoInventarioException` a **409 Conflict** (`{"mensaje": …}`), `ArgumentOutOfRangeException` e `InvalidOperationException` a **400**. Antes todo caía como 500.
- **Por qué es correcto:** la decisión de vender deja de depender de lo que leyó cada petición y pasa a depender de lo que hay en la base en el momento del `UPDATE` (concurrencia optimista, sin bloquear filas mientras se cobra). La reserva se confirma **antes** de hablar con la pasarela, así que el stock se aparta de verdad y no se mantiene ninguna transacción abierta esperando a un tercero; el conflicto se detecta **antes** de cobrar, de modo que el cliente rechazado nunca queda con cargo. La devolución es simétrica a la reserva (mismas líneas, mismas cantidades) y guarded por estado, así que un mismo pedido no puede devolver inventario dos veces.
- **Pruebas de regresión** (`FixesEsperadosTests`, SQLite real porque el proveedor InMemory no aplica tokens de concurrencia):
  - `TICK201_DosPedidosConcurrentes_ConUnaUnidad_SoloUnoReserva` — dos contextos leen `Stock = 1`, el primero paga, el segundo recibe `ConflictoInventarioException`, la pasarela del segundo registra **0 llamadas** y la base queda con `Stock = 0` y **un** pedido. Comprobado que falla si se quita el `IsConcurrencyToken` (con el token: 1 correcta; sin él: 1 con error).
  - `TICK201_PagoRechazado_DevuelveElStockReservado` — rechazo con tres unidades reservadas en dos líneas: el stock vuelve a 5 y el pedido queda `Rechazado`.
  - `TICK201_PedidoConProductoAgotado_NoDescuentaNingunProducto` — pedido de dos productos con uno agotado: ni descuento parcial, ni pedido, ni cobro.
- **Verificación real** contra PostgreSQL (API en puerto temporal, producto 1 "Audífonos Bluetooth" con stock 1, dos `POST /api/pedidos` simultáneos):

```
A -> 200  {"Id":18,...,"Estado":0 (Pendiente por timeout de la pasarela simulada),...}
B -> 409  {"mensaje":"Las existencias cambiaron. Actualice el pedido."}
stock final -> [{"Id":1,...,"Stock":0}]        (0, nunca -1, y un solo pedido)
```
- **Efectos colaterales declarados:**
  - El stock ahora se **reserva antes** de cobrar: un resultado indeterminado (`Pendiente`) deja unidades apartadas hasta la conciliación, que es justo lo que pide TICK-205. Un pedido abandonado en `Pendiente` bloquea su stock hasta que alguien lo libere; liberar por antigüedad es un trabajo aparte.
  - No hay reintento automático ni clave de idempotencia: ante un 409 el cliente debe releer existencias y rehacer el pedido (`"Actualice el pedido"`).
  - "Stock insuficiente" deja de ser 500 y pasa a 409, igual que el conflicto de concurrencia: los dos son "no se puede surtir ahora". El panel (`frontend/lib/api.ts`) todavía no distingue el 409, así que muestra un pedido incompleto; corregirlo es del bloque del panel (TICK-3xx).
  - El comprobante se genera **después** de persistir estado e inventario: si el envío/armado del comprobante falla, el pedido y el stock ya quedaron conciliados en vez de perderse. El caso `cliente.Email` nulo ("defecto de TICK-204" en una versión anterior de esta nota) es en realidad TICK-203 y quedó corregido ahí.
  - `Pedido.ReferenciaPago` sigue sin existir (TICK-205); aquí no cambia.


### TICK-203 — 500 al confirmar el pedido: cupón inexistente, vigencia en hora local y cliente sin email

El ticket tiene **dos causas independientes** en el mismo camino, y el log de producción muestra las dos:

```
2026-06-02 09:31:07.220 INFO  [PedidosController] POST /api/pedidos cliente=2 lineas=2
2026-06-02 09:31:07.244 ERROR [PedidosController] Unhandled exception
System.NullReferenceException: Object reference not set to an instance of an object.
2026-06-02 10:02:55.530 INFO  [PedidosController] POST /api/pedidos cliente=1 cupon=PROMO50 lineas=1
2026-06-02 10:02:55.531 ERROR [PedidosController] Unhandled exception
System.NullReferenceException: Object reference not set to an instance of an object.
```

**Causa A — cupón inexistente.** `PedidoService.cs` hacía `FirstOrDefault` y usaba el resultado sin comprobar nulo:

```csharp
var cupon = _db.Cupones.FirstOrDefault(c => c.Codigo == dto.CodigoCupon);
if (cupon.FechaExpiracionUtc >= DateTime.Now && cupon.Activo)   // ← NRE si cupon == null
```

`PROMO50` se anunció hoy y todavía no está cargado en `Cupones`: cualquier pedido con ese código lanzaba `NullReferenceException` y `ApiControllers` la traducía a **500**.

**Causa B — vigencia comparada en hora local.** `FechaExpiracionUtc` está en UTC, pero se comparaba contra `DateTime.Now` (hora local del servidor). Con el servidor en El Salvador (UTC−6) un cupón vencido hace menos de 6 horas **seguía aplicando descuento**. Además la comparación era `>=`, así que el cupón seguía siendo válido exactamente en su instante de expiración.

**Causa C (el "cliente en particular").** `GenerarLineaComprobante` hacía `cliente.Email.ToUpper()` sin comprobar el email; `SeedData.cs:22` siembra a Bruno Díaz (`cliente=2`) con `Email = null`. Se rompía después de cobrar y de descontar stock.

**Antes → después:**

1. `PedidoService.cs` — la regla queda en un método privado, `CalcularDescuento(Cupon? cupon, decimal subtotal, DateTime fechaUtc)`:
   ```csharp
   if (cupon is null || !cupon.Activo || cupon.FechaExpiracionUtc <= fechaUtc)
       return 0m;
   return subtotal * (cupon.PorcentajeDescuento / 100m);
   ```
   Se le pasa `DateTime.UtcNow` y el código del DTO se `Trim()`ea antes de buscar.
2. `PedidoService.GenerarLineaComprobante` — si el cliente no existe o no tiene email, deja un `LogWarning` con `PedidoId`/`ClienteId` y devuelve una línea de comprobante sin correo, en vez de lanzar.
3. Un cupón inválido (inexistente, inactivo, vencido, en blanco) **no rompe el pedido**: se procesa sin descuento. Es el comportamiento que ya tenía el sistema para un cupón inactivo o vencido, así que se conserva; qué hacer con el aviso ("cupón inválido") es decisión de negocio y no se inventa aquí.

**Por qué es correcto:** las tres salidas dependen ahora de datos verificados (referencia no nula, estado activo, fecha comparable) en vez de confiar en que la base entregue el cupón y en que la hora del servidor sea UTC. `DateTime.UtcNow` usa la misma referencia que la columna `FechaExpiracionUtc`, así que el resultado no cambia con la zona horaria del servidor. La cadena de correo ya no es un punto único de fallo de un pedido ya cobrado.

**Pruebas de regresión** (`FixesEsperadosTests`):
- `TICK203_CuponInexistente_NoLanzaNullReference` — reactivada (estaba `Skip`).
- `TICK203_CuponVencidoEnUtc_NoAplicaDescuento` — cupón que venció hace 1 hora UTC; con `DateTime.Now` en un servidor por detrás de UTC se aplicaba el descuento.
- `TICK203_CuponInactivo_NoAplicaDescuento` y `TICK203_CuponVigente_AplicaElDescuento` (con espacios alrededor del código: 10 % sobre 100 = 10).
- `TICK203_ClienteSinEmail_NoRompeLaCreacionDelPedido` — cliente con `Email = null`: el pedido se crea y queda persistido.

Las cuatro primeras pruebas nuevas se ejecutaron **antes** del cambio: 4 con error (incluidas la de cupón vencido y la de cliente sin email), y después: 11 correctas, 0 con error, 1 omitida (TICK-202).

**Verificación real** contra PostgreSQL (base recién sembrada `mercadoverde_tick203`, API en puerto temporal):

```
1) cliente 2 SIN email            -> 200 | Descuento 0     | Total 17.515
2) cupón inexistente PROMO50      -> 200 | Descuento 0     | Total 17.515
3) cupón EXPIRADO                 -> 200 | Descuento 0     | Total 17.515
4) cupón BIENVENIDA10 (con espacios) -> 200 | Descuento 1.55 | Total 15.965   (10 % de 15.50)
```

**Posible regresión declarada:** los cupones que vencen **exactamente** ahora pasan a considerarse vencidos (antes `>=` los aceptaba en ese instante). Si negocio quiere incluir el segundo de cierre, basta cambiar `<=` por `<` en `CalcularDescuento`. Un cupón inexistente sigue sin avisar al cliente (sin descuento y pedido normal).

**Pendiente en este ticket:** no se toca el límite de descuento de $15 (Parte 4, commit aparte). La sección D6 de la Parte 2 ya documenta que `TICK-202` comparte archivo con este defecto.
