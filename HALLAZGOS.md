# HALLAZGOS — Rene Fernando Martinez

**MercadoVerde · Resumen.** Se intervinieron **6 tickets de backend** (TICK-201 a TICK-206) y **4 de frontend** (TICK-302, TICK-303, TICK-305 y TICK-309). **Parte 4 completada** con un tope de $15 por pedido y registro de su aplicación.

- **80 pruebas satisfactorias** (59 unitarias y 21 de integración), sin fallos ni omisiones.
- **5 tickets pendientes identificados** en el panel. TICK-301 (seguridad del buscador), TICK-304 (rendimiento del reporte), TICK-306 (último día del rango), TICK-307 (orden de resultados) y TICK-308 (aviso de pocas existencias).

## Parte 0 — Cómo funcionaba el sistema

### Flujo original de `POST /api/pedidos`

1. `PedidosController.Crear` recibía el cliente, el cupón opcional y las líneas con producto y cantidad. Pasaba el `CrearPedidoDto` a `PedidoService.CrearPedido` sin validaciones propias.
2. El servicio buscaba al cliente y creaba un pedido `Pendiente`. Un cliente o producto inexistente provocaba un error 500.
3. Armaba las líneas y el subtotal con los precios de la base de datos, independientemente del precio del panel.
4. Aplicaba el porcentaje del cupón activo y vigente, si lo había.
5. Calculaba el IVA del 13 % sobre el subtotal completo y sumaba ese impuesto al subtotal descontado.
6. Solicitaba el cobro y marcaba el pedido como `Pagado` o `Rechazado`. Una excepción también lo dejaba `Pagado`.
7. Descontaba inventario por línea, incluso si la pasarela rechazaba el pago.
8. Generaba el comprobante con el correo del cliente.
9. Guardaba el pedido y sus líneas en un `SaveChanges` y respondía HTTP 200.

**Riesgo principal.** El cobro y los cambios de inventario ocurrían antes de guardar el pedido. Si fallaba el comprobante, podían quedar cargos y unidades descontadas sin un pedido registrado.

### Servicios y reglas de negocio

| Capa | Componente | Responsabilidad original |
|---|---|---|
| WebApi | [ApiControllers.cs](src/MercadoVerde.WebApi/Controllers/ApiControllers.cs) | Los controladores de pedidos, productos y reportes delegaban las solicitudes HTTP y devolvían el resultado. |
| Application | [PedidoService](src/MercadoVerde.Application/Services/PedidoService.cs) | Coordinaba el alta, precios, cupón, IVA (`TasaImpuesto = 0.13m`), decisión de cobro, inventario, comprobante y guardado. |
| Application | [InventarioService](src/MercadoVerde.Application/Services/InventarioService.cs) | `DescontarStock` validaba existencias y guardaba cada línea después del cobro. |
| Application | [ReporteService](src/MercadoVerde.Application/Services/ReporteService.cs) | Consultaba ventas por fecha y recuperaba líneas y cliente por pedido. |
| Infrastructure | [PasarelaPagoService](src/MercadoVerde.Infrastructure/Payments/PasarelaPagoService.cs) | Implementaba `IPasarelaPagoService` y simulaba aprobación, rechazo o demora del proveedor. |
| Application e Infrastructure | `ITiendaDbContext`, `TiendaDbContext` y `ProductoRepository` | Acceso a datos con EF Core y búsqueda de productos con SQL manual. |
| Domain | `Pedido`, `LineaPedido`, `EstadoPedido` | Representaban los datos. Las reglas de negocio estaban en Application. |

## Parte 1 — Prioridad y contención

El orden considera primero el riesgo para el dinero y los datos (P0), luego los problemas que afectan la venta (P1) y finalmente la operación interna (P2). Las medidas corresponden al momento del reporte, antes de confirmar las causas.

| Orden | Ticket | Severidad e impacto | Urgencia y motivo | Contención inmediata | Escalar a |
|---|---|---|---|---|---|
| 1 | TICK-205 | P0 · Pagos sin confirmar figuran como cobrados | Máxima, cada comprobante puede generar pérdidas | Separar los pagados del día sin referencia y suspender reintentos manuales. | Líder técnico, Finanzas, proveedor y gerencia si hay pérdidas |
| 2 | TICK-206 | P0 · Inyección SQL en el buscador público | Máxima, posible exposición de datos de clientes sin autenticación | Restringir temporalmente las búsquedas en el proxy y revisar los permisos de la base. | Seguridad, DBA y Desarrollo para evaluar la exposición y notificación |
| 3 | TICK-301 | P0/P1 · XSS en el panel | Alta, podría permitir acciones en nombre del agente | Suspender el buscador o mostrar el término y el producto como texto en [buscador-productos.tsx](frontend/components/buscador-productos.tsx#L75-L79). | Seguridad y responsable del panel |
| 4 | TICK-201 | P1 · Sobreventa e inventario negativo | Alta, puede repetirse con pocas unidades | Pausar ventas con stock ≤ 1 y contrastar pedidos pagados del día con existencias. | Logística, Finanzas y líder técnico |
| 5 | TICK-203 | P1 · Error 500 al confirmar | Alta, posible cobro sin pedido ni comprobante | Evitar reintentos, registrar los casos y conciliar cargos y salidas de inventario. | Atención al cliente y Finanzas |
| 6 | TICK-202 | P1 · IVA excesivo y cupones fuera de vigencia | Alta, afecta sistemáticamente las promociones | Revisar pedidos con cupón del mes y cuantificar sobrecargos para evaluar notas de crédito. | Finanzas y Marketing |
| 7 | TICK-302 | P1 · El estimado difiere del cobro | Alta, riesgo de disputa por cupones o precios desactualizados | Usar el total de la API para confirmar el importe. | Atención al cliente y Finanzas |
| 8 | TICK-303 | P1 · Pedido y cobro duplicados | Media-alta, basta un doble clic | Pedir un clic y esperar. Revisar duplicados del día por cliente e importe para reversión. | Finanzas |
| 9 | TICK-306 | P2 · Faltan ventas de hoy | Media, afecta el cierre diario | Usar provisionalmente el día siguiente como fecha final y verificar el corte. | Finanzas |
| 10 | TICK-305 | P2 · Una caída de la API parece una lista vacía | Media, oculta otros incidentes | Comprobar la API y la consola antes de informar que faltan datos. Revisar [api.ts](frontend/lib/api.ts#L16-L42). | Responsable del panel |
| 11 | TICK-304 | P2 · El panel se congela al mostrar miles de filas | Media-baja, demora el trabajo sin alterar datos | Consultar un día a la vez y exportar por partes. | Responsable del panel |
| 12 | TICK-204 | P2 · Reporte de ventas lento | Media, el volumen dificulta el cierre | Consultar por día fuera de horas pico y ampliar temporalmente el tiempo de espera. | Finanzas y DBA |

## Parte 2 — Diagnóstico y evidencia

Las hipótesis se basan en los tickets, el [extracto del 02/06/2026](logs-produccion.txt), los [datos iniciales](src/MercadoVerde.Infrastructure/Data/SeedData.cs) y el código original (`ebc5841`). Las líneas citadas corresponden a esa versión. Las reproducciones propuestas son locales.

### D1 · TICK-203 — Error 500 al confirmar

- **Cliente sin correo.** A las 09:31 falló `GenerarLineaComprobante`. El cliente 2 tiene `Email = null` y `PedidoService.cs:110` llamaba a `ToUpper()` después del cobro y del descuento de stock.
- **Cupón inexistente.** A las 10:02 falló `CrearPedido` con `PROMO50`. Solo se cargaron `BIENVENIDA10` y `EXPIRADO`. La línea 62 consultaba la fecha de un cupón nulo antes de cobrar. El compilador advertía `CS8602` en ambos puntos.
- **Reproducción.** Crear por separado un pedido del cliente 2 y otro del cliente 1 con `PROMO50`. Comparar respuesta, cargos, stock y pedidos guardados. Solo el primer fallo podía dejar movimientos sin pedido.

### D2 · TICK-201 — Dos ventas de la última unidad

A las 11:48 se iniciaron dos solicitudes para el monitor con 23 ms de diferencia. Los pedidos 1102 y 1103 quedaron pagados y el stock terminó en −1. `InventarioService.cs:19–29` leía, comprobaba y guardaba por línea. Aunque existía `RowVersion`, la base no comprobaba si otra venta había cambiado el stock.

**Reproducción.** Dejar una unidad y enviar dos pedidos simultáneos. Comparar pedidos aceptados, cobros y stock. En otra prueba, provocar un fallo en la segunda línea para distinguir una venta concurrente de un descuento parcial.

### D3 · TICK-205 — Pago sin referencia

A las 13:05 el pedido 1190 quedó `Pagado` sin referencia tras 5.571 s. El tiempo supera los 5 s de espera de la pasarela, pero el registro no identifica la excepción. En `PedidoService.cs:86–90` cualquier excepción se interpretaba como éxito y no quedaba registro del intento de pago.

**Reproducción.** Simular un tiempo de espera agotado y verificar que la versión original respondía 200 con el pedido pagado sin referencia.

### D4 · TICK-204 — El reporte excede el tiempo de espera

A las 12:20, el reporte del 01/01 al 02/06 tardó **54.812 s**. El panel abandonaba la petición a los 30 s. `ReporteService.cs:27–33` cargaba todos los pedidos y hacía dos consultas adicionales por cada uno, una para líneas y otra para cliente.

**Reproducción.** Cargar 5 000 pedidos y comparar el tiempo y las consultas de `GET /api/reportes/ventas` con los de una consulta que devuelva solo los campos del reporte.

### D5 · TICK-206 — Errores y resultados inesperados al buscar

`ProductoRepository.cs:23–24` concatenaba el término recibido por `ApiControllers.cs:16–21` en una consulta con `FromSqlRaw`. Una comilla podía alterar el SQL. Además, `frontend/lib/api.ts:13` omitía la codificación de la URL, lo que afectaba términos con `&` o `#`.

**Reproducción.** Comparar búsquedas locales de un nombre habitual y otro con apóstrofo. Verificar que se traten como texto y que solo aparezcan productos activos.

### D6 · TICK-302, TICK-202 y TICK-306 — Montos y fechas inconsistentes

| Síntoma | Causa y evidencia | Cómo comprobarlo |
|---|---|---|
| Decimales de más | `crear-pedido-form.tsx:161` mostraba el resultado de multiplicar en JavaScript sin formato monetario. | Cargar tres teclados de $49.90 y observar `149.70000000000002`. |
| Estimado distinto al cobro | [money.ts](frontend/lib/money.ts) usaba el porcentaje introducido por el agente. La API validaba el cupón y podía omitir el descuento sin avisar, como reportó Marketing. | Con $49.90 y 10 % ingresado, comparar el estimado original de 51.397 con 56.387 si la API descartaba el cupón. |
| IVA excesivo | `PedidoService.cs:69` y `money.ts:30–32` gravaban el subtotal completo. El cobro de $56.39 a las 09:14 coincide con $49.90 × 1.13, aunque el registro omite subtotal y cupón. | Comparar el pedido con y sin `BIENVENIDA10` vigente. El total correcto con cupón es $50.75. |
| Reporte diario incompleto | `ApiControllers.cs:49–51` y `ReporteService.cs:28` comparaban fechas sin zona con `FechaUtc`. El límite del 02/06 a medianoche excluía las ventas de las 09:14 y 11:48. | Crear una venta y consultar con `hasta=hoy` y luego con el día siguiente. Revisar también las ventas locales de 18:00 a 23:59 (UTC−6). |

**Límites de la evidencia.** Sin trazas completas quedan dos dudas. El cliente 2 pudo crear el pedido 1103 después del fallo de las 09:31. Además, el monitor empezó con dos unidades y el extracto no explica por sí solo el −1. Hace falta contrastar versiones, pedidos y movimientos de inventario.

## Parte 3 — Correcciones, pruebas y riesgos

Los cambios se agruparon por incidente. Las pruebas de regresión están en [FixesEsperadosTests.cs](tests/MercadoVerde.Application.UnitTests/FixesEsperadosTests.cs). Las cifras de esta sección corresponden a la etapa en que se verificó cada cambio.

### TICK-206 — Búsqueda de productos · `d186124`

[ProductoRepository.BuscarPorNombre](src/MercadoVerde.Infrastructure/Data/ProductoRepository.cs) sustituyó el SQL concatenado por una consulta LINQ parametrizada. EF Core trata el término como texto, incluidos apóstrofos y comodines. Se mantienen el filtro de productos activos, la búsqueda sin distinguir mayúsculas y el JSON de `GET /api/productos/buscar`.

- **Verificación.** Se reactivó la prueba de inyección y apóstrofos. En PostgreSQL, `mouse` y `MOUSE` devolvieron el producto 3. Las búsquedas con apóstrofos, texto de prueba de inyección y `%%` devolvieron 200 y una lista vacía.
- **Compatibilidad.** El repositorio devuelve el catálogo activo para una cadena vacía. La API mantiene el 400 si falta el parámetro. El panel codifica el término en la URL desde TICK-305.

### TICK-205 — Confirmación del pago · `91300be` y `00a1ffa`

Antes, una excepción podía marcar un cobro como exitoso. Una primera corrección interpretaba ciertos errores del proveedor como rechazos. Al revisar `aeee5d5` el 12/12/2026 se detectó que incluso un error al leer la respuesta podría ocurrir después de capturar el dinero. Liberar el inventario en ese caso permitiría venderlo dos veces. Es un riesgo detectado en el código, sin confirmación en producción.

Ahora `PedidoService.CobrarYConciliar` llama **una sola vez** a la pasarela. El pedido ya tiene identificador, fecha, importe y reserva. La siguiente tabla resume el flujo vigente junto con TICK-201.

| Resultado | Conciliación | Pedido | Inventario |
|---|---|---|---|
| Faltan unidades o cambió el stock al reservar | Sin llamada a la pasarela | Sin pedido, HTTP 409 | Sin cambios |
| Aprobación con referencia válida | `Cobrado` | `Pagado` | Se consume la reserva |
| Rechazo explícito (`Aprobado = false`) | `Rechazado` | `Rechazado` | Se devuelve una sola vez |
| Excepción, respuesta nula o aprobación sin referencia | `Indeterminado` | `Pendiente` | Se conserva hasta conciliar |

**Registro.** `ILogger<PedidoService>` identifica el pedido y registra la aprobación con importe y referencia, los rechazos y respuestas nulas como advertencias, y las excepciones o aprobaciones sin referencia como errores. Las excepciones incluyen tipo, importe y traza. El registro es opcional en pruebas mediante `NullLogger`.

**Verificación.** Las pruebas comprueban estado guardado, stock y una sola llamada. Cubren las respuestas de la tabla y las excepciones `FormatException`, `ArgumentException`, `NotSupportedException`, `TimeoutException` e `InvalidOperationException`. Las tres primeras fallaban antes de la corrección complementaria.

La primera prueba en PostgreSQL, previa a las reservas, registró 12 pagos, 3 pendientes y 1 rechazo en 16 pedidos. El stock del producto 1 bajó de 5 a 1 en 6 pedidos y el del producto 3 de 10 a 2 en 10 pedidos. La corrección complementaria se verificó con pasarelas de prueba, sin repetir esa ejecución en PostgreSQL.

**Pendientes y riesgos.**

- Un pedido pendiente retiene unidades indefinidamente, incluso ante errores de validación del proveedor. Hace falta consultar los casos antiguos con la pasarela y documentar las excepciones de `IPasarelaPagoService`. Reintentar a ciegas podría duplicar el cargo.
- La referencia solo queda en los registros. Guardarla en `Pedido.ReferenciaPago` requiere una migración. Hasta entonces, la conciliación es manual y puede requerir los registros del proveedor.
- El sistema genera comprobantes para todos los estados. Solo un pedido `Pagado` debe comunicarse como pago confirmado.

### TICK-201 — Reserva de la última unidad · `707ce70`

Dos compradores podían leer la misma existencia y venderla dos veces. La corrección separa la reserva del cobro y evita mantener una transacción abierta mientras responde la pasarela.

1. [TiendaDbContext](src/MercadoVerde.Infrastructure/Data/TiendaDbContext.cs) configura `Stock` como token de concurrencia. Si el valor original cambió, EF Core detecta el conflicto al actualizar.
2. `InventarioService` valida cantidades positivas y disponibilidad. Descuenta y devuelve sin guardar por línea, controla desbordes con `checked` y conserva los métodos por identificador.
3. `PedidoService.Reservar` agrupa cantidades por producto y valida todo el pedido. Guarda la reserva y el pedido `Pendiente` en una sola transacción antes de cobrar.
4. `LiberarReserva` solo devuelve unidades de pedidos pendientes ante rechazo explícito. `PersistirResultado` guarda juntos estado y devolución. Si hay un conflicto en esta etapa, registra el identificador y deja el pedido para conciliación.
5. `ApiControllers.cs` devuelve **400** por cantidades inválidas o cliente/producto inexistente y **409** por falta de stock o conflicto de inventario. Antes respondía 500.

**Verificación.** Con dos contextos SQLite y una unidad, solo un pedido se guardó. El segundo hizo cero llamadas a la pasarela. La prueba falla al retirar el token. También se comprobó la devolución de tres unidades en dos líneas y que un producto agotado impide todo descuento parcial. En PostgreSQL, dos pedidos simultáneos produjeron un 200 (pedido 18 pendiente por demora), un 409 y stock final 0.

**Riesgo.** Desde TICK-305 el panel identifica el 409, pero la API no indica en qué etapa ocurrió ni ofrece una clave de idempotencia. Si falla la reserva inicial, se deben actualizar las existencias. Si el conflicto ocurre después del intento de cobro, se debe conciliar antes de repetir la operación.

### TICK-203 — Cupones y clientes sin correo · `94e91ff`

`PedidoService` corrige las dos causas del error 500 y la vigencia de los cupones.

- **Cupón.** `PedidoService` quita los espacios de los extremos y deja el descuento en cero si el código está vacío, no existe, está inactivo o venció. El pedido puede continuar sin descuento. Desde TICK-302, el panel avisa antes de confirmar.
- **Vigencia.** Se compara con `DateTime.UtcNow`. La hora local podía extender la promoción hasta seis horas en El Salvador. El cupón vence en el instante exacto de expiración, antes incluido.
- **Comprobante.** Después de guardar el resultado, `GenerarLineaComprobante` verifica cliente y correo. Si faltan, registra una advertencia con ambos identificadores y genera el texto sin dirección de envío.

**Verificación.** Cinco pruebas cubren código inexistente, vencimiento una hora antes en UTC, cupón inactivo, código vigente con espacios y cliente sin correo. En PostgreSQL los cuatro pedidos de prueba respondieron 200. Con subtotal de $15.50, el cliente 2, `PROMO50` y `EXPIRADO` dieron descuento cero y total 17.515. Con `BIENVENIDA10` hubo $1.55 de descuento y total 15.965. Son importes **anteriores a TICK-202**.

### TICK-202 — IVA sobre el importe descontado · `aeee5d5`

Antes, el IVA gravaba el precio de lista y cada consumidor podía redondear de forma distinta. Ahora `PedidoService.CrearPedido` resta el descuento aplicado, calcula el 13 % sobre esa base y suma el IVA al importe descontado. `RedondearMoneda` usa `decimal` y dos decimales con `AwayFromZero` para cada importe. El comprobante y la pasarela usan el mismo `Pedido.Total` guardado, sin cambios de contrato ni de esquema.

| Pedido de $49.90 con `BIENVENIDA10` | Descuento | Base del IVA | IVA | Total |
|---|---:|---:|---:|---:|
| Antes, redondeado para comparar | 4.99 | 49.90 | 6.49 | 51.40 |
| Corregido | 4.99 | 44.91 | 5.84 | **50.75** |

**Diferencia de $0.65 por pedido.** Con la corrección, el IVA de 5.8383 se redondea a 5.84. La prueba reactivada para un subtotal de $100 y descuento del 10 % pasó de $13.00 a los $11.70 esperados.

- **Pruebas.** Sin cupón, $33.33 da $37.66. Con cupón vencido, $20.00 da $22.60. El IVA de $12.50 pasa de 1.625 a 1.63. Con $12.34 al 10 %, el descuento queda en $1.23, el IVA en $1.44 y el total en $12.55. Se verificó también la igualdad entre total guardado e importe enviado.
- **PostgreSQL.** La pasarela recibió $50.75 en el caso de aceptación y simuló una demora. Aprobó $28.25 sobre $25 sin cupón y $35.03 sobre $31 con `EXPIRADO`.
- **Impacto.** Cambian las comparaciones históricas basadas en el subtotal completo y la precisión de los importes. El descuento puede variar un centavo por redondeo. TICK-302 eliminó el cálculo duplicado en el panel.

### TICK-204 — Reporte de ventas · `13d2317`

`ReporteService.GenerarReporteVentas` pasó de `1 + 2N` consultas a **una sola consulta**. Filtra por fecha y estado `Pagado`, ordena por identificador y proyecta los cuatro campos de `FilaReporte` con `AsNoTracking`. Esto evita cargar entidades completas y hacer consultas dentro del ciclo.

El SQL de EF Core 8, revisado con `ToQueryString()`, une el cliente y suma cantidades en una subconsulta sobre `LineasPedido.PedidoId`, campo indexado. Un pedido sin líneas muestra cero. El total guardado se lee una vez, aunque haya varias líneas.

**Medición local en PostgreSQL.** Se usaron los mismos datos por tamaño, se descartó el calentamiento y se contaron las consultas con un interceptor de `DbCommand`. Cada columna muestra el valor anterior y el corregido.

| Pedidos | Consultas | Mediana (ms) | Media (ms) | Filas |
|---:|---:|---:|---:|---:|
| 100 | 201 → 1 | 81.8 → 1.4 | 90.1 → 1.6 | 100 → 70 |
| 1 000 | 2 001 → 1 | 358.7 → 3.6 | 504.1 → 4.2 | 1 000 → 700 |
| 5 000 | 10 001 → 1 | 1 456.5 → 11.1 | 1 564.6 → 12.0 | 5 000 → 3 500 |

El 30 % de los pedidos de prueba estaba pendiente, rechazado o cancelado. Excluirlos reduce el trabajo y los importes del reporte. Las filas pagadas coincidieron campo por campo en ambas versiones. La demora histórica de 54.812 s corresponde a otro entorno.

**Verificación.** Nueve pruebas SQLite cubren reporte vacío, uno y varios pedidos, orden, varias líneas (7 unidades y un solo total de $99.90), cero líneas, estados, fechas inclusivas y contrato JSON. Se mantienen `PedidoId`, `Cliente`, `CantidadArticulos` y `Total`, con sus tipos y decimales. Tanto con 0 como con 25 pedidos se ejecutó una consulta.

**Efectos y pendientes.**

- El rango conserva ambos límites inclusivos. Del 01/06 al 01/07 de 2026, la API devolvió 200 y 3 248 filas en 0.056 s. Al iniciar el 31/05 aparecieron las 3 500 ventas. Queda pendiente el corte horario (TICK-306).
- El orden por identificador ahora es explícito. El `INNER JOIN` omitiría pedidos sin cliente si se deshabilitara la clave foránea. Las entidades dejan de estar disponibles para edición mediante `ChangeTracker`.
- Falta evaluar un índice compuesto en `Pedidos(FechaUtc, Estado)` mediante migración y paginar los resultados. Los rangos grandes aún cargan y serializan todas las filas.

### Frontend

#### TICK-302 — Cotización del pedido

**Antes.** Tras reconstruir el frontend Docker de `e0eb529`, un Teclado Mecánico de $49.90, cantidad 1, sin código y con porcentaje manual `012321321321` mostró **-$6,148,339,282.79** como estimado. El [formulario](frontend/components/crear-pedido-form.tsx) usaba precios fijos, aceptaba el porcentaje sin validar el cupón y calculaba el IVA antes del descuento. La evidencia corresponde al estimado en pantalla.

**Después.** Se eliminó el porcentaje manual. Chromium mostró estos importes con las imágenes de API y panel reconstruidas y PostgreSQL 16 aislado.

| Producto × 1 | Código | Estado | Subtotal | Descuento | IVA | Total a pagar |
|---|---|---|---:|---:|---:|---:|
| Teclado Mecánico | Vacío | Sin cupón | $49.90 | $0.00 | $6.49 | **$56.39** |
| Teclado Mecánico | `012321321321` | Inexistente | $49.90 | $0.00 | $6.49 | $56.39 |
| Teclado Mecánico | `EXPIRADO` | Vencido | $49.90 | $0.00 | $6.49 | $56.39 |
| Teclado Mecánico | `BIENVENIDA10` | Aplicado | $49.90 | $4.99 | $5.84 | $50.75 |
| Monitor 24" | `BIENVENIDA10` | Aplicado con tope de $15 | $180.00 | $15.00 | $21.45 | $186.45 |

- **Cotización sin efectos secundarios.** `POST /api/pedidos/cotizar` comparte el cálculo de [PedidoService](src/MercadoVerde.Application/Services/PedidoService.cs) con la confirmación. Las [pruebas HTTP](tests/MercadoVerde.WebApi.IntegrationTests/CotizacionEndpointTests.cs) verificaron cero escrituras, pedidos, movimientos de inventario y llamadas a la pasarela, incluso al repetir consultas o fallar el cálculo.
- **Recotización.** Al confirmar, la API compara el total recalculado con `TotalCotizado`. Si cambia, devuelve HTTP 400 antes de reservar o cobrar. El panel solicita otra cotización y exige una nueva confirmación. La disponibilidad se comprueba al reservar.
- **Panel.** [useCotizacion](frontend/components/use-cotizacion.ts) descarta respuestas obsoletas. Se bloquean el botón y Enter mientras se actualiza el importe o hay errores. Un cupón inexistente, vencido o inactivo permite continuar sin descuento tras mostrar el aviso.
- **Verificación.** La línea de tres teclados mostró $149.70. En Chromium se simularon un cupón inactivo, respuestas tardías, HTTP 500 e importes inválidos. Dos Enter y un clic generaron una sola confirmación simulada. PostgreSQL terminó con cero pedidos, líneas y actualizaciones de productos. El stock se mantuvo en 5, 3, 10 y 2.

#### TICK-303 — Envíos duplicados al confirmar

- **Causa.** Dos clics podían iniciar dos cobros antes de que React actualizara el estado. Además, antes de la hidratación, el navegador podía enviar el formulario por su cuenta y recargar la página.
- **Cambios.** `4692558` unificó clic y Enter en `onSubmit`. Un `useRef` bloquea el envío antes del primer `await` y `finally` lo libera. `7160748` mejoró la accesibilidad y la adaptación móvil. `8c47719` mantiene el botón deshabilitado hasta que React está listo. El [formulario](frontend/components/crear-pedido-form.tsx) conserva `enviando`, `aria-busy`, el aviso de progreso y los botones secundarios `type="button"`.
- **Pruebas.** En Chromium se comprueba que clic y Enter no envíen ni recarguen la página antes de la hidratación y que dos Enter y un clic durante una solicitud lenta produzcan un único `POST`. Las pruebas previas con demoras de 3 y 9 s y un error 500 verificaron el desbloqueo sin reenvío automático.
- **Límite.** El bloqueo dura mientras la solicitud está activa en esa pestaña. La prueba anterior registró dos envíos separados por 2.56 s porque el clic automatizado esperó a que terminara la demora de 2.5 s. Para cubrir reenvíos posteriores, otras pestañas o respuestas perdidas hace falta idempotencia en la API.

#### TICK-305 — Errores HTTP y estados de pago

- **Causa.** El buscador y el reporte confundían fallos con listas vacías. El formulario mostraba errores genéricos y rotulaba cualquier respuesta 200 como «Total cobrado», incluso si el estado numérico indicaba un pago pendiente o rechazado.
- **Solución.** [api.ts](frontend/lib/api.ts) distingue validación, inventario, servidor, conexión y respuesta inesperada. Valida las listas y exige `Id`, `Total` y `Estado` en pedidos. Las consultas limpian datos anteriores, muestran alertas y permiten reintentar. El buscador descarta respuestas obsoletas. El panel [interpreta los estados](frontend/lib/types.ts) y solo muestra «Total cobrado» para `Pagado`. Los importes ausentes se muestran como «—».
- **Pruebas en navegador con API simulada.** Se comprobaron los cuatro estados, errores 400, 409 y 500, desconexión, HTML y pedidos incompletos. En buscador y reporte se distinguieron listas vacías de fallos y se verificó la recuperación. El primer intento del 400 perdió el cupón al recargar la página antes de la hidratación. Con el formulario listo, la alerta muestra el detalle del servidor y permite corregir el pedido.
- **Riesgo.** Un 409 puede ocurrir al reservar o al guardar el resultado del cobro. Ante un conflicto o una respuesta perdida, Soporte debe verificar el pedido antes de reenviarlo. El panel no reintenta cobros automáticamente.

#### TICK-309 · B02 y B03 — Cantidades inválidas y pedidos vacíos

- **Síntoma.** La auditoría encontró un pedido sin productos marcado como pagado por $0.00. El panel permitía borrar todas las líneas y truncaba fracciones con `parseInt`.
- **Causa.** La API aceptaba la lista vacía y agrupaba cantidades antes de validarlas. Una negativa podía compensar otra positiva y la suma de productos repetidos podía desbordar `int`.
- **Panel.** El [formulario](frontend/components/crear-pedido-form.tsx) conserva la última línea, permite borrar la cantidad al editar y muestra el error junto al campo. Solo habilita el envío con cantidades enteras positivas dentro del límite por producto.
- **API.** [PedidoService](src/MercadoVerde.Application/Services/PedidoService.cs) valida cada línea antes de sumar en `long` y calcular importes. Las entradas inválidas y sumas superiores a 2 147 483 647 devuelven 400. La falta de stock mantiene el 409.
- **Regresión.** Antes del cambio fallaron 10 de 20 casos nuevos. Después pasaron los 20 y las 49 pruebas anteriores. Se verificaron pedidos válidos con líneas distintas y repetidas, un solo cobro y el inventario final.
- **Sin efectos secundarios.** Las pruebas unitarias con pasarela simulada verificaron cero llamadas, pedidos, cambios de inventario y avisos de comprobante para un cliente sin correo. Las pruebas HTTP con SQLite incluyeron cantidades fraccionarias.
- **Chromium con API simulada.** Cero, negativos, fracciones, valores vacíos y excesivos produjeron cero envíos. Tras corregir la cantidad, dos Enter y un clic durante el cobro generaron un solo `POST`. Se conservaron los avisos de error y estados de pago.
- **PostgreSQL 16 aislado.** La API devolvió 11 respuestas 400 y una 409. La base terminó sin pedidos ni líneas y con las mismas existencias iniciales (5, 3, 10 y 2).
- **Posibles regresiones.** Los clientes que enviaban pedidos vacíos o cantidades negativas deben corregirlos. La validación local no garantiza disponibilidad al reservar.

## Parte 4 — Tope de $15 por pedido · `968eaaf`

**Regla.** Cada pedido nuevo admite hasta $15.00 de descuento por cupón, cualquiera que sea el porcentaje o el número de líneas. En un monitor de $180 al 10 %, antes se descontaban $18.00, el IVA era $21.06 y el total $183.06. Ahora se descuentan **$15.00**, el IVA es $21.45 y el total **$186.45**.

### Cálculo y constancia para soporte

1. En `PedidoService`, `CalcularDescuento` calcula el porcentaje sobre todo el pedido y redondea al centavo. Desde TICK-302, `CotizacionPedidoDto` conserva el valor calculado y el aplicado, que es el menor entre ese valor y `LimiteDescuentoPorPedido`.
2. El cálculo compartido usa el descuento aplicado para calcular el IVA y el total. Un importe de 15.004 se redondea a 15.00 sin activar el límite. Uno de 15.005 se redondea a 15.01, se limita a 15.00 y genera un aviso.
3. Tras reservar, el pedido ya tiene identificador. Antes del cobro se emite un único `LogWarning` si el descuento se redujo. Incluye `PedidoId`, `DescuentoCalculado`, `DescuentoAplicado` y `LimiteDescuento`, sin datos personales.

> [Warning] Descuento limitado en el pedido 23: calculado 18.00, aplicado 15.00, limite 15.00.

### Casos límite verificados

Importes en dólares. Cada «Sí» corresponde a un único aviso.

| Caso | Subtotal | Cupón | Calculado | Aplicado | IVA | Total | Aviso |
|---|---:|---:|---:|---:|---:|---:|:---:|
| Bajo el tope | 49.90 | 10 % | 4.99 | 4.99 | 5.84 | 50.75 | No |
| Monitor | 180.00 | 10 % | 18.00 | 15.00 | 21.45 | 186.45 | Sí |
| Un centavo por debajo | 149.90 | 10 % | 14.99 | 14.99 | 17.54 | 152.45 | No |
| Exactamente el tope | 150.00 | 10 % | 15.00 | 15.00 | 17.55 | 152.55 | No |
| Un centavo por encima | 150.10 | 10 % | 15.01 | 15.00 | 17.56 | 152.66 | Sí |
| Cupón del 100 % | 500.00 | 100 % | 500.00 | 15.00 | 63.05 | 548.05 | Sí |
| Dos líneas (180 + 20) | 200.00 | 10 % | 20.00 | 15.00 | 24.05 | 209.05 | Sí |
| Cupón vencido | 500.00 | 100 % | 0.00 | 0.00 | 65.00 | 565.00 | No |
| Inexistente o sin cupón | 180.00 | — | 0.00 | 0.00 | 23.40 | 203.40 | No |

Con dos líneas, aplicar el límite por separado habría descontado $17.00. En el caso de $150.10, el total anterior era $152.65. Un cupón inactivo también deja el descuento en cero y no genera aviso.

### Verificación del límite

Las 12 pruebas nuevas cubren los casos de la tabla, la igualdad entre lo guardado y lo enviado a la pasarela, la lectura desde otro contexto SQLite y el contenido y la unicidad del aviso.

En PostgreSQL, el pedido 23 quedó `Pagado` con $15.00 de descuento y $186.45 de total. La pasarela de prueba aprobó ese importe con referencia. Se registraron el aviso del límite y la aprobación. La transacción se revirtió al terminar.

### Impacto y pendientes del panel

- Los pedidos históricos conservan sus importes. Las promociones que antes superaban $15 generan un total mayor en pedidos nuevos. Marketing y Soporte deben tenerlo en cuenta ante reclamos.
- Desde TICK-302 el panel muestra el límite aplicado antes de confirmar. La constancia con el identificador del pedido se conserva en los registros.
- La prueba del aviso verifica el texto exacto. Si se modifica el mensaje para Soporte, también debe actualizarse esa prueba.

## Resumen de pruebas por etapa

| Etapa | Antes del cambio | Después del cambio |
|---|---|---|
| TICK-205 inicial | Prueba de demora omitida | 4 unitarias superadas y 2 omitidas (TICK-202 y TICK-203) |
| TICK-203 | 4 fallos | 11 unitarias superadas y 1 omitida (TICK-202) |
| TICK-202 | 1 fallo y 11 superadas | 18 unitarias y 1 de integración superadas |
| TICK-205 complementario | 3 fallos y 24 superadas | 27 unitarias y 1 de integración superadas |
| TICK-204 | 27 unitarias y 1 de integración | 36 unitarias y 1 de integración superadas |
| Tope de $15 | Fallaron los casos que exigían limitar el descuento y avisar | **48 unitarias y 1 de integración superadas** |
| TICK-309 | 5 fallos unitarios y 5 de integración en las pruebas nuevas | **59 unitarias y 10 de integración superadas** |
| TICK-302 | El panel aceptaba porcentajes manuales sin cupón | **59 unitarias y 21 de integración superadas** |

La última ejecución de `dotnet build MercadoVerde.sln` terminó sin advertencias ni errores. `dotnet test MercadoVerde.sln` terminó sin fallos ni omisiones.
