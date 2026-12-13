import { esImporte } from "./money";
import {
  ESTADOS_CUPON,
  type CotizacionPedido,
  type CrearPedidoDto,
  type FilaReporte,
  type Pedido,
  type Producto,
} from "./types";

// URL base de la API MercadoVerde.
// Configurable por entorno (NEXT_PUBLIC_API_BASE en .env.local); por defecto
// la API de .NET levanta en http://localhost:5080/swagger (ver README de la raíz).
const API_BASE = process.env.NEXT_PUBLIC_API_BASE ?? "http://localhost:5080";

// Tipos de fallo que el panel distingue para no confundir un error con un
// resultado vacío ni con una operación exitosa.
export type TipoErrorApi =
  | "validacion"
  | "inventario"
  | "servidor"
  | "conexion"
  | "inesperado";

export class ErrorApi extends Error {
  readonly tipo: TipoErrorApi;
  readonly estadoHttp?: number;
  readonly mensajeUsuario: string;

  constructor(tipo: TipoErrorApi, mensajeUsuario: string, estadoHttp?: number) {
    super(mensajeUsuario);
    this.name = "ErrorApi";
    this.tipo = tipo;
    this.estadoHttp = estadoHttp;
    this.mensajeUsuario = mensajeUsuario;
  }
}

export function esErrorApi(error: unknown): error is ErrorApi {
  return error instanceof ErrorApi;
}

// Mensaje previo al reenvío: tras un fallo no se sabe si el pedido llegó a
// registrarse, así que el operador debe verificarlo antes de repetirlo.
const ADVERTENCIA_REENVIO =
  "Verifica el pedido en la tienda antes de volver a enviarlo.";

function mensajeDeValidacion(cuerpo: unknown): string {
  const mensaje = extraerMensaje(cuerpo);
  return mensaje
    ? `La API rechazó el pedido: ${mensaje}`
    : "La API rechazó el pedido. Revisa el cliente, los productos y el cupón.";
}

function extraerMensaje(cuerpo: unknown): string | null {
  if (!cuerpo || typeof cuerpo !== "object") return null;
  const registro = cuerpo as Record<string, unknown>;
  for (const clave of ["mensaje", "Mensaje", "detail", "title"]) {
    const valor = registro[clave];
    if (typeof valor === "string" && valor.trim()) return valor.trim();
  }
  return null;
}

// Traduce un estado HTTP a la categoría que ve el operador.
// `esPedido` distingue una operación de cobro (donde hay que verificar antes de
// reenviar) de una consulta (donde basta con reintentar).
function errorPorEstado(
  status: number,
  cuerpo: unknown,
  esPedido: boolean
): ErrorApi {
  if (status === 400 || status === 422) {
    return new ErrorApi(
      "validacion",
      esPedido
        ? mensajeDeValidacion(cuerpo)
        : `La API rechazó la consulta: ${extraerMensaje(cuerpo) ?? "revisa los datos introducidos."}`,
      status
    );
  }
  if (status === 409) {
    const detalle = extraerMensaje(cuerpo);
    const contexto = detalle
      ? `La API informó: ${detalle} `
      : "La operación no se pudo confirmar porque el inventario cambió. ";
    return new ErrorApi(
      "inventario",
      esPedido
        ? `${contexto}No se completó el cobro. ${ADVERTENCIA_REENVIO}`
        : `${contexto}Vuelve a consultar el catálogo.`,
      status
    );
  }
  if (status >= 500) {
    return new ErrorApi(
      "servidor",
      esPedido
        ? `La API falló al procesar la solicitud (HTTP ${status}). No se pudo confirmar el resultado. ${ADVERTENCIA_REENVIO}`
        : `La API falló al procesar la solicitud (HTTP ${status}). Vuelve a intentarlo en unos minutos.`,
      status
    );
  }
  return new ErrorApi(
    "inesperado",
    esPedido
      ? `La API respondió con un estado no esperado (HTTP ${status}). ${ADVERTENCIA_REENVIO}`
      : `La API respondió con un estado no esperado (HTTP ${status}). Vuelve a intentarlo.`,
    status
  );
}

async function leerCuerpo(res: Response): Promise<unknown> {
  try {
    const texto = await res.text();
    if (!texto) return null;
    return JSON.parse(texto);
  } catch {
    return null;
  }
}

async function solicitar<T>(
  url: string,
  init: RequestInit,
  validar: (cuerpo: unknown) => T,
  esPedido = false
): Promise<T> {
  let res: Response;
  try {
    res = await fetch(url, init);
  } catch {
    throw new ErrorApi(
      "conexion",
      "No se pudo contactar con la API. Comprueba la conexión y vuelve a intentarlo."
    );
  }
  const cuerpo = await leerCuerpo(res);
  if (!res.ok) throw errorPorEstado(res.status, cuerpo, esPedido);
  return validar(cuerpo);
}

function esNumero(valor: unknown): valor is number {
  return typeof valor === "number" && Number.isFinite(valor);
}

// Valida que la respuesta tenga la forma del contrato antes de tratarla como
// un pedido: un 200 con otra cosa no es una operación exitosa.
function validarPedido(cuerpo: unknown): Pedido {
  const pedido = cuerpo as Partial<Pedido> | null;
  if (
    !pedido ||
    typeof pedido !== "object" ||
    !esNumero(pedido.Id) ||
    !esImporte(pedido.Total) ||
    !(esNumero(pedido.Estado) || typeof pedido.Estado === "string")
  ) {
    throw new ErrorApi(
      "inesperado",
      `La API respondió sin los datos del pedido. No se pudo confirmar la operación. ${ADVERTENCIA_REENVIO}`
    );
  }
  return pedido as Pedido;
}

function validarLista<T>(campo: string) {
  return (cuerpo: unknown): T[] => {
    if (!Array.isArray(cuerpo)) {
      throw new ErrorApi(
        "inesperado",
        `La API devolvió ${campo} en un formato que el panel no entiende. Inténtalo de nuevo.`
      );
    }
    return cuerpo as T[];
  };
}

export async function buscarProductos(termino: string): Promise<Producto[]> {
  return solicitar(
    `${API_BASE}/api/productos/buscar?termino=${encodeURIComponent(termino)}`,
    { cache: "no-store" },
    validarLista<Producto>("el catálogo")
  );
}

function validarCotizacion(cuerpo: unknown, dto: CrearPedidoDto): CotizacionPedido {
  const c = cuerpo as Partial<CotizacionPedido> | null;
  const error = new ErrorApi(
    "inesperado",
    "La API devolvió una cotización incompleta o inconsistente."
  );
  if (
    !c ||
    !c.EstadoCupon ||
    !ESTADOS_CUPON.includes(c.EstadoCupon) ||
    (c.EstadoCupon === "SinCupon") !== !dto.CodigoCupon ||
    typeof c.DescuentoLimitado !== "boolean" ||
    !Array.isArray(c.ImportesLineas) ||
    c.ImportesLineas.length !== dto.Lineas.length ||
    !c.ImportesLineas.every(esImporte) ||
    !esImporte(c.Subtotal) ||
    !esImporte(c.Descuento) ||
    !esImporte(c.Impuesto) ||
    !esImporte(c.Total)
  ) {
    throw error;
  }

  // Verificar las sumas sin duplicar porcentajes, topes ni reglas de IVA.
  const centavos = (monto: number) => Math.round(monto * 100);
  if (
    c.Descuento > c.Subtotal ||
    (c.EstadoCupon !== "Aplicado" && (c.Descuento !== 0 || c.DescuentoLimitado)) ||
    c.ImportesLineas.reduce((s, m) => s + centavos(m), 0) !== centavos(c.Subtotal) ||
    centavos(c.Subtotal) - centavos(c.Descuento) + centavos(c.Impuesto) !== centavos(c.Total)
  ) {
    throw error;
  }

  return c as CotizacionPedido;
}

export function cotizarPedido(dto: CrearPedidoDto, signal: AbortSignal) {
  return solicitar(
    `${API_BASE}/api/pedidos/cotizar`,
    {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(dto),
      cache: "no-store",
      signal,
    },
    (cuerpo) => validarCotizacion(cuerpo, dto)
  );
}

export async function crearPedido(dto: CrearPedidoDto, totalCotizado: number): Promise<Pedido> {
  // Un fallo del cobro se propaga como error: el formulario no debe mostrar un
  // pedido inexistente ni volver a enviar la solicitud por su cuenta.
  return solicitar(
    `${API_BASE}/api/pedidos`,
    {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ ...dto, TotalCotizado: totalCotizado }),
      cache: "no-store",
    },
    validarPedido,
    true
  );
}

export async function obtenerReporteVentas(
  desde: string,
  hasta: string
): Promise<FilaReporte[]> {
  return solicitar(
    `${API_BASE}/api/reportes/ventas?desde=${encodeURIComponent(
      desde
    )}&hasta=${encodeURIComponent(hasta)}`,
    { cache: "no-store" },
    validarLista<FilaReporte>("el reporte")
  );
}
