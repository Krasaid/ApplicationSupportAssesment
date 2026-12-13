// Tipos que reflejan los contratos del backend MercadoVerde.Api.
// (Ver src/MercadoVerde.Api/Models/Modelos.cs)

export interface Producto {
  Id: number;
  Nombre: string;
  Precio: number;
  Stock: number;
  Activo: boolean;
}

export interface LineaPedidoDto {
  ProductoId: number;
  Cantidad: number;
}

export interface CrearPedidoDto {
  ClienteId: number;
  CodigoCupon?: string | null;
  Lineas: LineaPedidoDto[];
}

export const ESTADOS_CUPON = [
  "SinCupon", "Aplicado", "Inexistente", "Vencido", "Inactivo",
] as const;

export interface CotizacionPedido {
  ImportesLineas: number[];
  Subtotal: number;
  Descuento: number;
  Impuesto: number;
  Total: number;
  EstadoCupon: (typeof ESTADOS_CUPON)[number];
  DescuentoLimitado: boolean;
}

export interface LineaPedido {
  Id: number;
  ProductoId: number;
  Cantidad: number;
  PrecioUnitario: number;
}

export type EstadoPedidoCodigo = 0 | 1 | 2 | 3;

// El backend serializa EstadoPedido como entero (src/MercadoVerde.Domain/Enums.cs):
// Pendiente = 0, Pagado = 1, Rechazado = 2, Cancelado = 3.
export const NOMBRE_ESTADO: Record<EstadoPedidoCodigo, EstadoPedido> = {
  0: "Pendiente",
  1: "Pagado",
  2: "Rechazado",
  3: "Cancelado",
};

// Normaliza el estado venga como número del enum o como texto:
// devuelve null si el valor no corresponde a ningún estado conocido.
export function codigoEstado(
  estado: EstadoPedido | number | string | null | undefined
): EstadoPedidoCodigo | null {
  if (typeof estado === "number") {
    return estado in NOMBRE_ESTADO ? (estado as EstadoPedidoCodigo) : null;
  }
  if (typeof estado === "string") {
    const normalizado = estado.trim().toLowerCase();
    for (const [codigo, nombre] of Object.entries(NOMBRE_ESTADO)) {
      if (nombre.toLowerCase() === normalizado) {
        return Number(codigo) as EstadoPedidoCodigo;
      }
    }
  }
  return null;
}

export type EstadoPedido = "Pendiente" | "Pagado" | "Rechazado" | "Cancelado";

export interface Pedido {
  Id: number;
  ClienteId: number;
  FechaUtc: string;
  CodigoCupon?: string | null;
  Subtotal: number;
  Descuento: number;
  Impuesto: number;
  Total: number;
  Estado: EstadoPedido | number;
  Lineas: LineaPedido[];
}

export interface FilaReporte {
  PedidoId: number;
  Cliente: string;
  CantidadArticulos: number;
  Total: number;
}
