# HALLAZGOS — Bitácora de soporte

**MercadoVerde · Rene Fernando Martinez.** Rama `solucion-Rene-fernando-Martinez`, base `ebc5841`, código hasta `6a1051b`.

**15 incidentes evaluados.** Se trabajó en **10 tickets** según su anexo de origen, seis del backend (A) y cuatro del panel (B). TICK-302 y TICK-309 requirieron cambios tanto en el panel como en la API. Cada ticket se cuenta una sola vez. Se aplicó el tope de USD 15 por pedido. Pasaron las **80 pruebas .NET** (59 unitarias y 21 de integración), sin fallos ni omisiones.

**Pendientes del panel.** TICK-301 (seguridad del buscador), TICK-304 (rendimiento del reporte), TICK-306 (último día del rango), TICK-307 (resultados al escribir rápido) y TICK-308 (indicador de existencias bajas).

**Para Soporte.** Ante un pago pendiente, un conflicto al confirmar o una respuesta perdida, verificar el pedido y el cargo antes de despachar o volver a cobrar.

## Parte 0 — Cómo funcionaba la versión original

### 4. Flujo de `POST /api/pedidos`

1. `PedidosController.Crear` recibe el cliente, el cupón opcional y las líneas con producto y cantidad.
2. `PedidoService.CrearPedido` busca al cliente y crea un pedido pendiente en memoria.
3. Consulta los precios del catálogo, arma las líneas y suma el subtotal.
4. Aplica el cupón si corresponde. Calcula el 13 % sobre el subtotal completo y suma el impuesto al importe descontado.
5. Solicita el cobro. Si la pasarela lanza una excepción, el sistema marca el pedido como pagado.
6. Descuenta y guarda el inventario por línea, incluso si el pago fue rechazado.
7. Arma el texto del comprobante. Guarda el pedido con sus líneas y devuelve HTTP 200 si termina el proceso.

Un fallo en el comprobante podía dejar inventario descontado y un posible cargo sin pedido registrado.

### 5. Capas y responsabilidades

| Capa | Responsabilidad |
|---|---|
| Domain | Define productos, clientes, cupones, pedidos, líneas y estados. |
| Application | `PedidoService` coordina el pedido, `InventarioService` controla las existencias y `ReporteService` genera el reporte. Define las interfaces `ITiendaDbContext`, `IProductoRepository` e `IPasarelaPagoService`. |
| Infrastructure | `TiendaDbContext` implementa el acceso a PostgreSQL con EF Core. `ProductoRepository` consulta el catálogo y `PasarelaPagoService` simula el cobro. |
| WebApi | Los controladores reciben las solicitudes y devuelven los resultados. `Program.cs` conecta los servicios. |

### 6. Dónde se toman las decisiones

- **Cobro e impuesto.** [PedidoService](src/MercadoVerde.Application/Services/PedidoService.cs) calcula el IVA con `TasaImpuesto = 0.13m` y decide el estado del pedido. [PasarelaPagoService](src/MercadoVerde.Infrastructure/Payments/PasarelaPagoService.cs) simula el cobro.
- **Inventario.** `InventarioService.DescontarStock` comprueba las existencias y resta las unidades.
- **Pedido en el panel.** [crear-pedido-form.tsx](frontend/components/crear-pedido-form.tsx) arma la solicitud. [money.ts](frontend/lib/money.ts) estima el importe y [api.ts](frontend/lib/api.ts) envía el pedido.
- **Reporte.** [reporte-ventas.tsx](frontend/components/reporte-ventas.tsx) solicita el rango mediante `api.ts` y suma los totales recibidos de `ReporteService.GenerarReporteVentas`.

## Parte 1 — Priorización inicial de ambos anexos

P0 indica riesgo inmediato para el dinero o los datos. P1 afecta la venta y P2 dificulta la operación. Las medidas de contención se proponen al recibir el incidente, antes de confirmar la causa.

| Ticket | Severidad e impacto | Urgencia y motivo | Contención inicial | Informar a |
|---|---|---|---|---|
| TICK-205 | P0 · Pago sin confirmar | Inmediata, posible despacho sin cobro | Retener los despachos dudosos y cotejar con la pasarela sin repetir el cobro. | Finanzas y proveedor |
| TICK-206 | P0 · Riesgo de inyección SQL | Inmediata, posible acceso indebido | Restringir temporalmente la búsqueda afectada y preservar registros. | Seguridad y DBA |
| TICK-301 | P1 · Contenido inesperado en el buscador | Alta, afecta al personal del panel | Suspender el uso del buscador afectado y usar el catálogo verificado. | Seguridad y equipo web |
| TICK-201 | P1 · Sobreventa | Alta, quedan pocas unidades | Pausar artículos en riesgo y comparar pedidos con existencias físicas. | Almacén y Ventas |
| TICK-203 | P1 · Error al confirmar | Alta, el cobro pudo iniciarse | Verificar la operación antes de repetir el pedido. | Soporte y Finanzas |
| TICK-202 | P1 · Total incorrecto | Alta, afecta ventas con cupón | Revisar la promoción y recalcular una muestra de pedidos. | Finanzas y Marketing |
| TICK-302 | P1 · Estimado distinto al cobro | Alta, el cliente acepta otro importe | Verificar el total antes de solicitar el pago. | Ventas y Finanzas |
| TICK-303 | P1 · Pedido duplicado | Alta, posible segundo cargo | Evitar reenvíos y conciliar los duplicados antes de despachar. | Ventas y Finanzas |
| TICK-309 | P1 · Cantidad inválida | Alta, altera importes y unidades | Verificar que haya artículos y cantidades enteras positivas. | Ventas y desarrollo |
| TICK-306 | P2 · Cierre incompleto | Media, faltan ventas del último día | Contrastar el cierre con los pedidos del día. | Finanzas y desarrollo |
| TICK-305 | P2 · Éxito aparente | Media, induce reintentos o despachos | Comprobar el estado real del pedido antes de actuar. | Soporte y equipo web |
| TICK-304 | P2 · Panel bloqueado | Media, frena la revisión | Dividir el rango de consulta. | Equipo web |
| TICK-204 | P2 · Reporte lento | Media, puede vencer la solicitud | Consultar períodos más cortos y medir tiempos. | Finanzas y DBA |
| TICK-307 | P2 · Resultados desactualizados | Media, posible selección equivocada | Esperar la respuesta y verificar el producto elegido. | Ventas y equipo web |
| TICK-308 | P2 · Indicador engañoso | Media, oculta existencias bajas | Confirmar la cantidad disponible antes de ofrecer el artículo. | Almacén y equipo web |

## Parte 2 — Diagnóstico previo a los cambios

Las hipótesis se basan en la versión original y en [logs-produccion.txt](logs-produccion.txt). Las comprobaciones propuestas usan datos locales y una pasarela simulada.

### TICK-203 · Error 500 al confirmar

A las 09:31 falló `GenerarLineaComprobante` al convertir a mayúsculas el correo nulo del cliente 2, después de solicitar el cobro y descontar existencias. A las 10:02, `PedidoService.CrearPedido` consultó la fecha de `PROMO50`, ausente en [SeedData.cs](src/MercadoVerde.Infrastructure/Data/SeedData.cs). Ese fallo ocurría antes del cobro.

**Comprobación.** Crear un pedido por caso y comparar llamadas, existencias y pedido guardado. El pedido 1103 del cliente 2 figura más tarde como creado. El extracto no explica esa diferencia.

### TICK-201 · Dos ventas para la última unidad

A las 11:48 las solicitudes de los pedidos 1102 y 1103 entraron con 23 ms de diferencia y se confirmaron con 11 ms de diferencia. `InventarioService.DescontarStock` leía y guardaba cada línea por separado. Dos solicitudes podían disponer de la misma unidad. El registro parcial no permite reconstruir el saldo exacto de −1.

**Comprobación.** Con una unidad, hacer que dos contextos lean el mismo saldo y comparar pedidos aceptados, llamadas de cobro y saldo final.

### TICK-205 · Pedido pagado sin referencia

A las 13:05 el pedido 1190 figuró como pagado tras 5.571 s, sin referencia. El `catch` de `PedidoService.CrearPedido` asignaba Pagado ante cualquier excepción. La duración por sí sola no demuestra que venciera el tiempo de espera.

**Comprobación.** Simular una pasarela que deja de responder y revisar el estado guardado y las existencias.

### TICK-204 · Reporte lento

El registro de producción indica que el reporte del 1 de enero al 2 de junio tardó 54.812 s. `ReporteService.GenerarReporteVentas` consultaba los pedidos y luego el cliente y las líneas de cada uno. Para 5 000 pedidos eran 10 001 consultas.

**Comprobación.** Contar consultas y medir tiempos sobre el mismo rango y conjunto de estados con distintos volúmenes.

### TICK-206 · Búsqueda con errores

`ProductoRepository.BuscarPorNombre` incorporaba el término al texto SQL. Esto podía romper búsquedas legítimas y poner en riesgo los datos. Además, [api.ts](frontend/lib/api.ts) omitía la codificación del término en la URL. El registro no demuestra acceso indebido.

**Comprobación.** Buscar nombres con apóstrofos y distintas mayúsculas en el catálogo local. Comparar las coincidencias y verificar que se excluyan los inactivos.

### TICK-202, TICK-302 y TICK-306 · Importes y fechas

- **Importes.** `PedidoService.cs` y `money.ts` calculaban el impuesto antes del descuento. El formulario mostraba el importe de línea sin formato monetario y usaba precios fijos y un porcentaje manual. Comparar en ambas capas un teclado de USD 49.90 con y sin `BIENVENIDA10` y revisar el formato de tres unidades. El registro de USD 56.39 carece de subtotal y cupón para atribuirle una causa.
- **Fechas.** `ApiControllers.cs` recibe fechas sin zona y `ReporteService.cs` incluye hasta la medianoche inicial del último día. Comparar ventas del 2 de junio a medianoche y por la tarde con `hasta=2026-06-02`. Acordar la zona comercial antes de ajustar el rango.

## Parte 3 — Cambios, pruebas y riesgos

### TICK-206 · Búsqueda de productos — `d186124`

[ProductoRepository.BuscarPorNombre](src/MercadoVerde.Infrastructure/Data/ProductoRepository.cs) sustituyó la concatenación por LINQ parametrizado. El término se trata como texto. Se mantienen el filtro de productos activos y la búsqueda sin distinguir mayúsculas.

En PostgreSQL, `mouse` y `MOUSE` devolvieron el producto 3. Los apóstrofos dejaron de provocar errores. Los comodines se interpretan literalmente. Si falta el término, la API mantiene el 400. La presentación de resultados en el panel sigue bajo TICK-301.

### TICK-205 · Confirmación del pago — `91300be` y `00a1ffa`

El código original daba por pagado el pedido ante una excepción. La primera corrección trataba algunos errores como rechazos, aunque podían surgir al leer una respuesta después del cargo. Ahora `PedidoService.CobrarYConciliar` hace un intento por ejecución y clasifica el resultado según la confirmación del proveedor.

| Resultado con la reserva de TICK-201 | Estado | Inventario |
|---|---|---|
| Aprobación con referencia válida | Pagado | Se confirma la reserva sin otro descuento |
| Rechazo explícito | Rechazado | Se devuelven las unidades |
| Excepción, respuesta nula o aprobación sin referencia | Pendiente | Se conserva la reserva hasta conciliar |

Las pruebas con pasarela simulada comprobaron el estado guardado, las existencias y el número de llamadas. **Riesgo residual.** La referencia solo queda en los registros. Los pedidos pendientes pueden retener unidades indefinidamente y requieren conciliación manual.

### TICK-201 · Reserva de inventario — `707ce70`

[TiendaDbContext](src/MercadoVerde.Infrastructure/Data/TiendaDbContext.cs) configura `Stock` como token de concurrencia. [InventarioService](src/MercadoVerde.Application/Services/InventarioService.cs) deja de guardar por línea. `PedidoService.Reservar` agrupa las cantidades y guarda el pedido pendiente y la reserva en una transacción antes del cobro. Ante un rechazo explícito se guardan juntos el nuevo estado y la devolución.

Con una unidad y dos contextos SQLite, el segundo intento hizo cero llamadas a la pasarela. En PostgreSQL se obtuvo un 200, un 409 y saldo final cero. Si el conflicto ocurre al guardar el resultado del cobro, hay que conciliar. El 409 por sí solo no distingue esa etapa de un fallo al reservar.

### TICK-203 · Cupones y clientes sin correo — `94e91ff`

`PedidoService` recorta espacios, comprueba la existencia y vigencia del cupón en UTC y lo excluye desde el instante exacto de expiración. Un código inexistente, vencido o inactivo deja el descuento en cero. El panel avisa antes de confirmar. Si falta el correo, `GenerarLineaComprobante` registra una advertencia y genera el texto sin dirección.

Cinco pruebas cubrieron esos casos y el código válido con espacios. En PostgreSQL los cuatro pedidos de control respondieron 200. La comparación en UTC puede cambiar qué promociones se aceptan cerca de la hora de vencimiento.

### TICK-202 · IVA sobre el importe descontado — `aeee5d5`

`PedidoService` calcula el 13 % sobre el subtotal menos el descuento aplicado. Redondea el descuento y el IVA por separado a dos decimales con `MidpointRounding.AwayFromZero`. Esto puede cambiar un centavo respecto de redondear solo el total.

En el caso de USD 100 con 10 % de descuento, el IVA pasó de 13.00 a 11.70. Para USD 49.90 con `BIENVENIDA10`, el total pasó de 51.40 a 50.75. En PostgreSQL se guardaron 4.99 de descuento y 5.84 de IVA. La pasarela de prueba recibió 50.75.

### TICK-204 · Reporte de ventas — `13d2317`

[ReporteService.GenerarReporteVentas](src/MercadoVerde.Application/Services/ReporteService.cs) obtiene en una consulta los cuatro campos del reporte, ordena por pedido y suma las unidades sin repetir el total. Se consideraron ventas únicamente los pedidos Pagado. Este criterio reduce el total respecto al reporte original cuando hay otros estados.

**PostgreSQL local.** Se descartó el calentamiento y se contaron las consultas con un interceptor. Cada celda compara la versión anterior con la corregida.

| Pedidos | Consultas | Mediana (ms) | Media (ms) | Filas |
|---|---|---|---|---|
| 100 | 201 → 1 | 81.8 → 1.4 | 90.1 → 1.6 | 100 → 70 |
| 1 000 | 2 001 → 1 | 358.7 → 3.6 | 504.1 → 4.2 | 1 000 → 700 |
| 5 000 | 10 001 → 1 | 1 456.5 → 11.1 | 1 564.6 → 12.0 | 5 000 → 3 500 |

El filtro excluyó el 30 % de las filas de prueba. Las ventas pagadas coincidieron campo por campo. La medición refleja ambos cambios y corresponde a un entorno distinto del registro de 54.812 s. Quedan pendientes el volumen que recibe el navegador (TICK-304) y el corte del último día (TICK-306).

### TICK-302 · Cotización del pedido — `6a1051b`

En `e0eb529` un teclado de USD 49.90 sin código y con porcentaje manual `012321321321` mostró −USD 6,148,339,282.79. La captura solo acredita el estimado en pantalla.

Se retiraron del formulario el porcentaje manual y los precios fijos. `POST /api/pedidos/cotizar` comparte el cálculo con la confirmación. [useCotizacion](frontend/components/use-cotizacion.ts) descarta respuestas atrasadas. El panel bloquea el botón y Enter mientras actualiza el importe o hay errores. Un cupón inválido permite seguir sin descuento tras mostrar una advertencia.

**Chromium con Docker y PostgreSQL 16 aislado.** Importes cotizados en USD.

| Producto × 1 | Código | Estado | Subtotal | Descuento | IVA | Total a pagar |
|---|---|---|---|---|---|---|
| Teclado Mecánico | Vacío | Sin cupón | 49.90 | 0.00 | 6.49 | 56.39 |
| Teclado Mecánico | `012321321321` | Inexistente | 49.90 | 0.00 | 6.49 | 56.39 |
| Teclado Mecánico | `EXPIRADO` | Vencido | 49.90 | 0.00 | 6.49 | 56.39 |
| Teclado Mecánico | `BIENVENIDA10` | Aplicado | 49.90 | 4.99 | 5.84 | 50.75 |
| «Monitor 24"» | `BIENVENIDA10` | Aplicado con tope de USD 15 | 180.00 | 15.00 | 21.45 | 186.45 |

Las [pruebas de cotización](tests/MercadoVerde.WebApi.IntegrationTests/CotizacionEndpointTests.cs) registraron cero escrituras y cero llamadas a la pasarela al cotizar, incluso al repetir consultas. Tres teclados mostraron 149.70 en la línea.

**Al confirmar.** Si se envía `TotalCotizado` y el importe cambió, la API responde 400 antes de reservar o cobrar. El panel pide otra cotización y exige volver a confirmar. El campo sigue siendo opcional para clientes anteriores. La cotización no garantiza existencias.

### TICK-303 · Envíos duplicados — `4692558`, `7160748` y `8c47719`

Dos acciones seguidas podían enviar dos pedidos. El formulario reúne clic y Enter en `onSubmit`, bloquea el envío con `useRef` y lo libera en `finally`. Espera a que React esté listo y evita que los botones secundarios envíen el formulario. También se ajustaron el aviso de progreso y el diseño móvil.

En Chromium con API simulada hubo cero envíos antes de la hidratación y un solo POST al combinar dos Enter y un clic durante la espera. La protección se limita a esa pestaña y a la solicitud en curso. Para cubrir reenvíos posteriores o desde otros dispositivos falta idempotencia en la API.

### TICK-305 · Errores y estados de pago — `6bd2b89`

[api.ts](frontend/lib/api.ts) valida el estado HTTP y la estructura de la respuesta. El buscador y el reporte separan una lista vacía de un error y permiten reintentar la consulta. El formulario solo muestra «Total cobrado» si el pedido está Pagado. No reintenta el cobro automáticamente.

En Chromium con API simulada se comprobaron los cuatro estados, 400, 409, 500, desconexión y respuestas incompletas. Un cambio en la estructura de la API puede activar el aviso de formato. El buscador ya descarta respuestas obsoletas, pero queda por validar su comportamiento y rapidez al escribir (TICK-307).

### TICK-309 · Cantidades y pedidos vacíos (B02 y B03) — `e0eb529`

La auditoría registró un pedido vacío marcado como pagado por USD 0.00. El formulario permitía quitar la última línea y truncaba fracciones. Ahora impide eliminar la última línea y señala cada valor inválido. `PedidoService` exige líneas con cantidades enteras positivas antes de calcular o agrupar. Suma en `long` y rechaza con 400 los totales por producto mayores a 2 147 483 647. La falta de stock mantiene el 409.

Antes fallaban 10 de los 20 casos nuevos. Después pasaron los 20. En PostgreSQL, 11 respuestas 400 y una 409 dejaron cero pedidos, cero líneas y las existencias intactas. Los clientes que antes enviaban pedidos vacíos deben corregirlos.

## Parte 4 — Tope de USD 15 por pedido · `968eaaf`

`PedidoService.CalcularDescuento` calcula el porcentaje sobre el pedido completo y redondea al centavo. Aplica el menor entre ese resultado y `LimiteDescuentoPorPedido`. El descuento aplicado alimenta el IVA, el total, el pedido y el importe enviado a la pasarela. Para un monitor de USD 180 al 10 %, el total pasó de 183.06 a 186.45. Los pedidos históricos conservan sus importes.

**Constancia para Soporte.** Solo si el descuento redondeado supera USD 15, se emite un aviso tras obtener el identificador del pedido y antes de cobrar. Incluye `PedidoId`, `DescuentoCalculado`, `DescuentoAplicado` y `LimiteDescuento`. La cotización muestra el tope sin generar este aviso.

```text
[Warning] Descuento limitado en el pedido 23: calculado 18.00, aplicado 15.00, limite 15.00.
```

Importes en dólares. Cada «Sí» corresponde a un único aviso.

| Caso | Subtotal | Cupón | Calculado | Aplicado | IVA | Total | Aviso |
|---|---|---|---|---|---|---|---|
| Bajo el tope | 49.90 | 10 % | 4.99 | 4.99 | 5.84 | 50.75 | No |
| Monitor | 180.00 | 10 % | 18.00 | 15.00 | 21.45 | 186.45 | Sí |
| Un centavo por debajo | 149.90 | 10 % | 14.99 | 14.99 | 17.54 | 152.45 | No |
| Exactamente el tope | 150.00 | 10 % | 15.00 | 15.00 | 17.55 | 152.55 | No |
| Un centavo por encima | 150.10 | 10 % | 15.01 | 15.00 | 17.56 | 152.66 | Sí |
| Cupón del 100 % | 500.00 | 100 % | 500.00 | 15.00 | 63.05 | 548.05 | Sí |
| Dos líneas (180 + 20) | 200.00 | 10 % | 20.00 | 15.00 | 24.05 | 209.05 | Sí |
| Cupón vencido | 500.00 | 100 % | 0.00 | 0.00 | 65.00 | 565.00 | No |
| Inexistente o sin cupón | 180.00 | — | 0.00 | 0.00 | 23.40 | 203.40 | No |

Las 12 pruebas del cambio cubrieron los límites, la aplicación por pedido, la lectura desde otro contexto, el importe enviado a la pasarela y la emisión de un solo aviso cuando corresponde. En PostgreSQL se comprobó el total de USD 186.45 y el aviso de reducción de 18.00 a 15.00.

## Parte 5 — Comunicación y cierre de TICK-205

### 7. Análisis de causa raíz para el equipo técnico

- **Causa.** Ante una excepción de la pasarela, el servicio marcaba el pedido como pagado sin confirmar la transacción.
- **Impacto.** Se podía autorizar un despacho sin ingreso confirmado. Los registros disponibles no permiten cuantificar pérdidas.
- **Corrección.** Se exige aprobación con referencia. Si el resultado es incierto, el pedido queda pendiente y conserva la reserva.
- **Prevención.** Mantener en cada compilación las pruebas de pérdida de respuesta, referencia ausente y rechazo. Verificar estado, stock y una sola llamada por intento de confirmación.

### 8. Mensaje al área de negocio

Detectamos un pedido que figuraba como pagado sin confirmación del cobro.

Ahora, si falta la confirmación, el pedido queda pendiente y los artículos siguen reservados.

Antes de despachar o volver a cobrar, revisen el pago con Finanzas.

Si encuentran un caso anterior, envíen el número de pedido a Soporte para comprobarlo.

## Verificación y fuentes

- **Verificación final.** En `6a1051b`, `dotnet build MercadoVerde.sln` terminó sin errores ni advertencias. `dotnet test MercadoVerde.sln` pasó 59 pruebas unitarias y 21 de integración. En el panel, `next build` compiló correctamente, `next lint` terminó sin errores ni advertencias y `tsc --noEmit` no detectó errores de tipos.
- **Evidencia histórica.** Los 54.812 s proceden de [logs-produccion.txt](logs-produccion.txt). Las mediciones de PostgreSQL, el caso concurrente con un 409 y saldo final cero, y las comprobaciones en Chromium corresponden a ejecuciones anteriores. No se repitieron durante la verificación final.
- **Pruebas del repositorio.** [Reglas y regresiones](tests/MercadoVerde.Application.UnitTests/FixesEsperadosTests.cs), [creación de pedidos](tests/MercadoVerde.WebApi.IntegrationTests/PedidosEndpointTests.cs) y [cotizaciones](tests/MercadoVerde.WebApi.IntegrationTests/CotizacionEndpointTests.cs).
- **Material de la prueba.** PDF y anexos A y B, [PRUEBA.md](PRUEBA.md), [logs-produccion.txt](logs-produccion.txt), datos iniciales e historial de Git. Para la numeración y el alcance se siguió el PDF.
- **Referencias técnicas.** Concurrencia en EF Core y resultados de pago inciertos. La pasarela del proyecto es simulada.
- **Herramientas de apoyo.** ML AI Code y Codex para implementación, revisión y pruebas. ChatGPT para contrastar la consigna y organizar la bitácora.
