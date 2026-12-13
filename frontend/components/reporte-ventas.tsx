"use client";

import { useState } from "react";
import { AlertCircle } from "lucide-react";

import { esErrorApi, obtenerReporteVentas } from "@/lib/api";
import { formatearMoneda } from "@/lib/money";
import type { FilaReporte } from "@/lib/types";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table";

export function ReporteVentas() {
  const [desde, setDesde] = useState("2026-01-01");
  const [hasta, setHasta] = useState("2026-06-02");
  const [filas, setFilas] = useState<FilaReporte[]>([]);
  const [cargando, setCargando] = useState(false);
  const [consultado, setConsultado] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function generar() {
    setCargando(true);
    // Un fallo no debe dejar en pantalla el reporte de la consulta anterior:
    // parecería el resultado del rango que se acaba de pedir.
    setFilas([]);
    setError(null);
    try {
      const data = await obtenerReporteVentas(desde, hasta);
      setFilas(data);
    } catch (fallo) {
      setError(
        esErrorApi(fallo)
          ? fallo.mensajeUsuario
          : "No se pudo generar el reporte. Vuelve a intentarlo."
      );
    } finally {
      setCargando(false);
      setConsultado(true);
    }
  }

  // Total general de todas las ventas del rango.
  const totalGeneral = filas.reduce((acc, f) => acc + f.Total, 0);

  return (
    <Card>
      <CardHeader>
        <CardTitle>Reporte de ventas</CardTitle>
        <CardDescription>
          Ventas por rango de fechas. En producción la tabla de pedidos tiene
          cientos de miles de filas.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-6">
        <div className="flex flex-wrap items-end gap-3">
          <div className="space-y-2">
            <Label htmlFor="desde">Desde</Label>
            <Input
              id="desde"
              type="date"
              value={desde}
              onChange={(e) => setDesde(e.target.value)}
            />
          </div>
          <div className="space-y-2">
            <Label htmlFor="hasta">Hasta</Label>
            <Input
              id="hasta"
              type="date"
              value={hasta}
              onChange={(e) => setHasta(e.target.value)}
            />
          </div>
          <Button
            onClick={generar}
            disabled={cargando}
            aria-busy={cargando}
            className="bg-emerald-700 text-white hover:bg-emerald-800 focus-visible:ring-emerald-700"
          >
            {cargando ? "Generando…" : "Generar reporte"}
          </Button>
        </div>

        {cargando ? (
          <p role="status" aria-live="polite" className="text-sm text-foreground">
            Generando el reporte…
          </p>
        ) : null}

        {error ? (
          <div
            role="alert"
            className="flex flex-wrap items-start justify-between gap-3 rounded-lg border border-destructive/40 bg-destructive/5 p-4"
          >
            <p className="flex items-start gap-2 text-sm text-foreground">
              <AlertCircle
                className="mt-0.5 h-4 w-4 shrink-0 text-destructive"
                aria-hidden="true"
              />
              {error}
            </p>
            <Button variant="outline" size="sm" onClick={generar}>
              Reintentar
            </Button>
          </div>
        ) : null}

        {!cargando && !error && consultado && filas.length === 0 ? (
          <p className="rounded-lg border bg-muted/40 p-4 text-sm text-foreground">
            No hay ventas registradas entre el {desde} y el {hasta}.
          </p>
        ) : null}

        {filas.length > 0 && (
          <>
            <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg border bg-muted/40 p-4">
              <span className="text-sm text-muted-foreground">
                {filas.length} pedidos en el rango
              </span>
              <span className="text-lg font-semibold">
                Total: {formatearMoneda(totalGeneral)}
              </span>
            </div>

            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>Pedido</TableHead>
                  <TableHead>Cliente</TableHead>
                  <TableHead className="text-right">Artículos</TableHead>
                  <TableHead className="text-right">Total</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {filas.map((fila, index) => (
                  <TableRow key={index}>
                    <TableCell className="font-medium">{fila.PedidoId}</TableCell>
                    <TableCell>{fila.Cliente}</TableCell>
                    <TableCell className="text-right tabular-nums">
                      {fila.CantidadArticulos}
                    </TableCell>
                    <TableCell className="text-right tabular-nums">
                      {formatearMoneda(fila.Total)}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </>
        )}
      </CardContent>
    </Card>
  );
}
