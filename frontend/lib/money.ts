// El panel solo presenta importes de la API. Para cotejar el desglose usamos
// centavos enteros y rechazamos valores fuera del rango de precisión.
function esMontoRepresentable(valor: unknown): valor is number {
  return (
    typeof valor === "number" &&
    Number.isFinite(valor) &&
    valor >= 0 &&
    valor <= Number.MAX_SAFE_INTEGER / 100
  );
}

export function esImporte(valor: unknown): valor is number {
  return esMontoRepresentable(valor) && Number(valor.toFixed(2)) === valor;
}

export function formatearMoneda(monto: number | null | undefined): string {
  return esMontoRepresentable(monto) ? "$" + monto.toFixed(2) : "—";
}
