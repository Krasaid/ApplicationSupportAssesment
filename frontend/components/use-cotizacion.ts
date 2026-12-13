import { useEffect, useState } from "react";

import { cotizarPedido, esErrorApi } from "@/lib/api";
import type { CotizacionPedido, CrearPedidoDto } from "@/lib/types";

interface Resultado {
  solicitud: CrearPedidoDto;
  cotizacion?: CotizacionPedido;
  error?: string;
}

export function useCotizacion(solicitud: CrearPedidoDto | null) {
  const [resultado, setResultado] = useState<Resultado | null>(null);
  const [intento, setIntento] = useState(0);

  useEffect(() => {
    if (!solicitud) return;
    const control = new AbortController();
    let limite: number | undefined;
    const espera = window.setTimeout(async () => {
      limite = window.setTimeout(() => {
        control.abort();
        setResultado({ solicitud, error: "La cotización tardó demasiado." });
      }, 10000);
      try {
        const cotizacion = await cotizarPedido(solicitud, control.signal);
        if (!control.signal.aborted) setResultado({ solicitud, cotizacion });
      } catch (error) {
        if (!control.signal.aborted) {
          setResultado({
            solicitud,
            error: esErrorApi(error) ? error.mensajeUsuario : "No se pudo calcular el pedido.",
          });
        }
      } finally {
        window.clearTimeout(limite);
      }
    }, 300);
    return () => {
      window.clearTimeout(espera);
      window.clearTimeout(limite);
      control.abort();
    };
  }, [solicitud, intento]);

  function actualizar() {
    setResultado(null);
    setIntento((n) => n + 1);
  }

  // Invalidar en el mismo render de la edición, incluso antes de ejecutar el efecto.
  const vigente = resultado?.solicitud === solicitud ? resultado : null;
  return { cotizacion: vigente?.cotizacion, error: vigente?.error, actualizar };
}
