"use client";

import { useEffect, useRef, useState, type FormEvent } from "react";
import { AlertCircle, Loader2, Plus, Trash2 } from "lucide-react";

import { crearPedido, esErrorApi } from "@/lib/api";
import { calcularTotalEstimado, formatearMoneda } from "@/lib/money";
import { codigoEstado, NOMBRE_ESTADO, type Pedido } from "@/lib/types";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Badge } from "@/components/ui/badge";
import { Separator } from "@/components/ui/separator";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";

interface LineaForm {
  productoId: number;
  cantidadTexto: string;
  precioUnitario: number;
}

const CANTIDAD_MAXIMA = 2147483647; // int del DTO, también al sumar un producto repetido.

function validarLineas(lineas: LineaForm[]) {
  const cantidades = new Map<number, number>();
  return lineas.map((linea) => {
    const cantidad = Number(linea.cantidadTexto);
    let error = "";
    if (!linea.cantidadTexto) {
      error = "Ingresa una cantidad.";
    } else if (
      !/^\d+$/.test(linea.cantidadTexto) ||
      !Number.isInteger(cantidad) ||
      cantidad < 1
    ) {
      error = "La cantidad debe ser un entero mayor que cero.";
    } else {
      const total = (cantidades.get(linea.productoId) ?? 0) + cantidad;
      if (total > CANTIDAD_MAXIMA) {
        error = `El máximo por producto es ${CANTIDAD_MAXIMA} unidades.`;
      } else {
        cantidades.set(linea.productoId, total);
      }
    }
    return { ...linea, cantidad, error };
  });
}

// Precios de referencia del catálogo sembrado (ver SeedData).
const CATALOGO: Record<number, { nombre: string; precio: number }> = {
  1: { nombre: "Audífonos Bluetooth", precio: 25.0 },
  2: { nombre: "Teclado Mecánico", precio: 49.9 },
  3: { nombre: "Mouse Inalámbrico", precio: 15.5 },
  4: { nombre: 'Monitor 24"', precio: 180.0 },
};

export function CrearPedidoForm() {
  const [clienteId, setClienteId] = useState("1");
  const [codigoCupon, setCodigoCupon] = useState("");
  const [porcentajeCupon, setPorcentajeCupon] = useState("0");
  const [lineas, setLineas] = useState<LineaForm[]>([
    { productoId: 2, cantidadTexto: "1", precioUnitario: 49.9 },
  ]);
  const [pedido, setPedido] = useState<Pedido | null>(null);
  const [hidratado, setHidratado] = useState(false);
  const [enviando, setEnviando] = useState(false);
  const [errorEnvio, setErrorEnvio] = useState<string | null>(null);
  // Bloqueo síncrono: dos clics en el mismo tick comparten este ref aunque
  // React todavía no haya aplicado el estado `enviando`.
  const envioEnCurso = useRef(false);

  // El HTML inicial debe impedir el envío nativo por clic o Enter.
  useEffect(() => {
    setHidratado(true);
  }, []);

  function agregarLinea() {
    setLineas([...lineas, { productoId: 1, cantidadTexto: "1", precioUnitario: 25.0 }]);
  }

  function eliminarLinea(index: number) {
    setLineas((actuales) =>
      actuales.length > 1 ? actuales.filter((_, i) => i !== index) : actuales
    );
  }

  function actualizarLinea(
    index: number,
    productoId: number,
    cantidadTexto: string
  ) {
    const copia = [...lineas];
    copia[index] = {
      productoId,
      cantidadTexto,
      precioUnitario: CATALOGO[productoId]?.precio ?? 0,
    };
    setLineas(copia);
  }

  const lineasValidadas = validarLineas(lineas);
  const pedidoValido =
    lineasValidadas.length > 0 && lineasValidadas.every((l) => !l.error);
  const totalEstimado = pedidoValido
    ? calcularTotalEstimado(lineasValidadas, Number(porcentajeCupon))
    : null;

  async function manejarEnvio(evento: FormEvent<HTMLFormElement>) {
    evento.preventDefault();
    if (!hidratado || envioEnCurso.current || !pedidoValido) {
      return;
    }

    envioEnCurso.current = true;
    setEnviando(true);
    setErrorEnvio(null);
    // El comprobante anterior deja de ser válido en cuanto se envía otro pedido.
    setPedido(null);

    try {
      const creado = await crearPedido({
        ClienteId: Number(clienteId),
        CodigoCupon: codigoCupon || null,
        Lineas: lineasValidadas.map((l) => ({
          ProductoId: l.productoId,
          Cantidad: l.cantidad,
        })),
      });
      setPedido(creado);
    } catch (error) {
      // Nunca se reintenta el cobro por cuenta propia: si la respuesta se
      // perdió, el pedido pudo haberse registrado igual en la tienda.
      setErrorEnvio(
        esErrorApi(error)
          ? error.mensajeUsuario
          : "No se pudo confirmar el pedido. Verifica en Soporte si el cobro quedó registrado antes de volver a intentarlo."
      );
    } finally {
      envioEnCurso.current = false;
      setEnviando(false);
    }
  }

  return (
    <div className="grid gap-6 lg:grid-cols-[1fr_360px]">
      <Card>
        <CardHeader>
          <CardTitle>Crear pedido</CardTitle>
          <CardDescription>
            Registra un pedido a nombre de un cliente. Cobra y descuenta stock
            igual que el flujo real de la tienda.
          </CardDescription>
        </CardHeader>
        <CardContent className="space-y-6">
          <form
            onSubmit={manejarEnvio}
            aria-busy={enviando}
            className="space-y-6"
          >
            <div className="grid gap-4 sm:grid-cols-2">
              <div className="space-y-2">
                <Label htmlFor="clienteId">Cliente (ID)</Label>
                <Input
                  id="clienteId"
                  value={clienteId}
                  onChange={(e) => setClienteId(e.target.value)}
                />
              </div>
              <div className="space-y-2">
                <Label htmlFor="cupon">Código de cupón (opcional)</Label>
                <Input
                  id="cupon"
                  placeholder="Ej. BIENVENIDA10"
                  value={codigoCupon}
                  onChange={(e) => setCodigoCupon(e.target.value)}
                />
              </div>
            </div>

            <Separator />

            <div className="space-y-3">
              <div className="flex items-center justify-between">
                <Label>Líneas del pedido</Label>
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  onClick={agregarLinea}
                >
                  <Plus className="mr-1 h-4 w-4" /> Agregar línea
                </Button>
              </div>

              {lineasValidadas.map((linea, index) => (
                <div key={index} className="flex flex-wrap items-end gap-3">
                  <div className="min-w-0 flex-1 basis-full space-y-1 sm:basis-0">
                    <Label
                      htmlFor={`producto-${index}`}
                      className="text-xs font-normal text-muted-foreground"
                    >
                      Producto
                    </Label>
                    <select
                      id={`producto-${index}`}
                      className="flex h-10 w-full rounded-md border border-input bg-background px-3 py-2 text-sm"
                      value={linea.productoId}
                      onChange={(e) =>
                        actualizarLinea(
                          index,
                          Number(e.target.value),
                          linea.cantidadTexto
                        )
                      }
                    >
                      {Object.entries(CATALOGO).map(([id, info]) => (
                        <option key={id} value={id}>
                          {info.nombre}
                        </option>
                      ))}
                    </select>
                  </div>
                  <div className="w-20 space-y-1 sm:w-24">
                    <Label
                      htmlFor={`cantidad-${index}`}
                      className="text-xs font-normal text-muted-foreground"
                    >
                      Cantidad
                    </Label>
                    <Input
                      id={`cantidad-${index}`}
                      type="number"
                      min={1}
                      max={CANTIDAD_MAXIMA}
                      step={1}
                      required
                      aria-invalid={!!linea.error}
                      aria-describedby={
                        linea.error ? `error-cantidad-${index}` : undefined
                      }
                      value={linea.cantidadTexto}
                      onChange={(e) =>
                        actualizarLinea(
                          index,
                          linea.productoId,
                          e.target.value
                        )
                      }
                    />
                  </div>
                  <div className="min-w-0 flex-1 pb-2 text-right text-sm tabular-nums sm:w-28 sm:flex-none">
                    {formatearMoneda(
                      linea.error ? null : linea.precioUnitario * linea.cantidad
                    )}
                  </div>
                  <Button
                    type="button"
                    variant="ghost"
                    size="icon"
                    aria-label="Eliminar línea"
                    disabled={lineas.length === 1}
                    title={
                      lineas.length === 1
                        ? "El pedido requiere al menos una línea"
                        : undefined
                    }
                    onClick={() => eliminarLinea(index)}
                  >
                    <Trash2 className="h-4 w-4 text-destructive" />
                  </Button>
                  {linea.error ? (
                    <p
                      id={`error-cantidad-${index}`}
                      role="alert"
                      className="basis-full text-sm text-destructive"
                    >
                      {linea.error}
                    </p>
                  ) : null}
                </div>
              ))}
            </div>

            <Separator />

            <div className="grid gap-4 sm:grid-cols-2">
              <div className="space-y-2">
                <Label htmlFor="porcentaje">
                  % de descuento del cupón (para estimar)
                </Label>
                <Input
                  id="porcentaje"
                  type="number"
                  value={porcentajeCupon}
                  onChange={(e) => setPorcentajeCupon(e.target.value)}
                />
              </div>
            </div>

            <div className="space-y-3">
              <Button
                type="submit"
                disabled={!hidratado || enviando || !pedidoValido}
                aria-busy={enviando}
                className="bg-emerald-700 text-white hover:bg-emerald-800 focus-visible:ring-emerald-700"
              >
                {enviando ? (
                  <Loader2
                    className="mr-2 h-4 w-4 animate-spin"
                    aria-hidden="true"
                  />
                ) : null}
                Confirmar y cobrar pedido
              </Button>
              {enviando ? (
                <p
                  role="status"
                  aria-live="polite"
                  className="text-sm text-foreground"
                >
                  Procesando pedido...
                </p>
              ) : null}
              {errorEnvio ? (
                <p
                  role="alert"
                  className="flex items-start gap-2 text-sm text-foreground"
                >
                  <AlertCircle
                    className="mt-0.5 h-4 w-4 shrink-0 text-destructive"
                    aria-hidden="true"
                  />
                  {errorEnvio}
                </p>
              ) : null}
            </div>
          </form>
        </CardContent>
      </Card>

      <div className="space-y-6">
        <Card>
          <CardHeader>
            <CardTitle className="text-lg">Estimado del panel</CardTitle>
            <CardDescription>
              Cálculo local para confirmar el monto con el cliente.
            </CardDescription>
          </CardHeader>
          <CardContent>
            <div className="flex items-center justify-between text-lg font-semibold">
              <span>Total estimado</span>
              <span>{formatearMoneda(totalEstimado)}</span>
            </div>
          </CardContent>
        </Card>

        {pedido ? <ResultadoPedido pedido={pedido} /> : null}
      </div>
    </div>
  );
}

function ResultadoPedido({ pedido }: { pedido: Pedido }) {
  const codigo = codigoEstado(pedido.Estado);
  const nombre = codigo !== null ? NOMBRE_ESTADO[codigo] : "Estado desconocido";
  // Pares de color con contraste medido (>= 4.5:1); las variantes globales del
  // badge no lo cumplen con texto blanco.
  const claseBadge =
    codigo === 1
      ? "border-transparent bg-emerald-700 text-white"
      : codigo === 0
      ? "border-transparent bg-amber-300 text-amber-950"
      : codigo === 2
      ? "border-transparent bg-red-700 text-white"
      : "border-transparent bg-slate-200 text-slate-900";

  // Un 200 puede traer un pedido rechazado o pendiente: el texto no debe
  // afirmar que el cliente fue cobrado salvo que el estado sea Pagado.
  const descripcion =
    codigo === 1
      ? "Pago confirmado por la pasarela."
      : codigo === 0
      ? "Pago pendiente de verificación: la pasarela todavía no confirmó el cobro."
      : codigo === 2
      ? "El pago fue rechazado. El cliente no fue cobrado."
      : codigo === 3
      ? "El pedido quedó cancelado y no se cobró."
      : "La API devolvió un estado que el panel no reconoce. Verifica el pedido en la tienda antes de actuar.";

  return (
    <Card>
      <CardHeader>
        <div className="flex flex-wrap items-center justify-between gap-2">
          <CardTitle className="text-lg">Pedido #{pedido.Id}</CardTitle>
          <Badge variant="outline" className={claseBadge}>
            {nombre}
          </Badge>
        </div>
        <CardDescription>{descripcion}</CardDescription>
      </CardHeader>
      <CardContent className="space-y-2 text-sm">
        <Row label="Subtotal" value={formatearMoneda(pedido.Subtotal)} />
        <Row label="Descuento" value={formatearMoneda(pedido.Descuento)} />
        <Row label="Impuesto" value={formatearMoneda(pedido.Impuesto)} />
        <Separator />
        <Row
          label={codigo === 1 ? "Total cobrado" : "Total del pedido"}
          value={formatearMoneda(pedido.Total)}
          bold
        />
        {codigo === 0 ? (
          <p role="status" className="pt-2 text-sm text-foreground">
            No repitas el pedido: el cobro puede estar en curso. Confirma su
            estado en la tienda antes de volver a enviarlo.
          </p>
        ) : null}
      </CardContent>
    </Card>
  );
}

function Row({
  label,
  value,
  bold,
}: {
  label: string;
  value: string;
  bold?: boolean;
}) {
  return (
    <div
      className={`flex items-center justify-between ${
        bold ? "font-semibold" : ""
      }`}
    >
      <span className="text-muted-foreground">{label}</span>
      <span>{value}</span>
    </div>
  );
}
