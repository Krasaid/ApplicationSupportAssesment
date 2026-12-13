"use client";

import { useEffect, useRef, useState } from "react";
import { AlertCircle, Search } from "lucide-react";

import { buscarProductos, esErrorApi } from "@/lib/api";
import { formatearMoneda } from "@/lib/money";
import type { Producto } from "@/lib/types";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Badge } from "@/components/ui/badge";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";

export function BuscadorProductos() {
  const [termino, setTermino] = useState("");
  const [resultados, setResultados] = useState<Producto[]>([]);
  const [buscado, setBuscado] = useState(false);
  const [terminoBuscado, setTerminoBuscado] = useState("");
  const [cargando, setCargando] = useState(false);
  const [error, setError] = useState<string | null>(null);
  // Descarta respuestas de búsquedas anteriores: si llegan tarde, no deben
  // sustituir los resultados del término actual.
  const busquedaActual = useRef<AbortController | null>(null);

  async function ejecutarBusqueda(valor: string) {
    const texto = valor.trim();
    busquedaActual.current?.abort();
    setError(null);

    if (!texto) {
      setResultados([]);
      setBuscado(false);
      setCargando(false);
      return;
    }

    const controlador = new AbortController();
    busquedaActual.current = controlador;
    setCargando(true);
    setResultados([]);
    setBuscado(false);

    try {
      const productos = await buscarProductos(texto);
      if (controlador.signal.aborted) return;
      setResultados(productos);
      setTerminoBuscado(texto);
      setBuscado(true);
    } catch (fallo) {
      if (controlador.signal.aborted) return;
      // Un fallo de la búsqueda no es "sin resultados".
      setError(
        esErrorApi(fallo)
          ? fallo.mensajeUsuario
          : "No se pudo buscar en el catálogo. Vuelve a intentarlo."
      );
    } finally {
      if (!controlador.signal.aborted) setCargando(false);
    }
  }

  // Búsqueda "mientras escribes": se dispara con cada cambio del término para
  // que los resultados se sientan instantáneos.
  useEffect(() => {
    void ejecutarBusqueda(termino);
    return () => busquedaActual.current?.abort();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [termino]);

  return (
    <Card>
      <CardHeader>
        <CardTitle>Buscador de catálogo</CardTitle>
        <CardDescription>
          Busca productos por nombre, igual que el catálogo público de la tienda.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-6">
        <div className="flex gap-2">
          <Input
            placeholder="Ej. mouse, teclado, monitor…"
            aria-label="Buscar productos en el catálogo"
            value={termino}
            onChange={(e) => setTermino(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === "Enter") {
                e.preventDefault();
                void ejecutarBusqueda(termino);
              }
            }}
          />
          <Button
            aria-label="Buscar"
            onClick={() => void ejecutarBusqueda(termino)}
            disabled={cargando}
            aria-busy={cargando}
            className="bg-emerald-700 text-white hover:bg-emerald-800 focus-visible:ring-emerald-700"
          >
            <Search className="h-4 w-4" aria-hidden="true" />
          </Button>
        </div>

        {cargando ? (
          <p role="status" aria-live="polite" className="text-sm text-foreground">
            Buscando en el catálogo…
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
            <Button
              variant="outline"
              size="sm"
              onClick={() => void ejecutarBusqueda(termino)}
            >
              Reintentar
            </Button>
          </div>
        ) : null}

        {buscado ? (
          <div className="space-y-4">
            <p className="text-sm text-muted-foreground">
              Resultados para <strong>{terminoBuscado}</strong> —{" "}
              {resultados.length} producto(s).
            </p>

            <div className="grid gap-3 sm:grid-cols-2">
              {resultados.map((p) => (
                <div
                  key={p.Id}
                  className="flex items-center justify-between gap-3 rounded-lg border p-4"
                >
                  <div className="min-w-0 space-y-1">
                    <p className="font-medium break-words">{p.Nombre}</p>
                    <p className="text-sm text-muted-foreground tabular-nums">
                      {formatearMoneda(p.Precio)}
                    </p>
                  </div>
                  <Badge
                    variant="outline"
                    className={
                      p.Stock > 0
                        ? "shrink-0 border-transparent bg-emerald-700 text-white"
                        : "shrink-0 border-transparent bg-red-700 text-white"
                    }
                  >
                    {p.Stock} en stock
                  </Badge>
                </div>
              ))}
            </div>

            {resultados.length === 0 ? (
              <p className="rounded-lg border bg-muted/40 p-4 text-sm text-foreground">
                No se encontraron productos para «{terminoBuscado}». Prueba con
                otro término.
              </p>
            ) : null}
          </div>
        ) : null}
      </CardContent>
    </Card>
  );
}
