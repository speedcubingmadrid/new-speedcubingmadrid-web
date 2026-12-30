// VAT report display helpers. Pure, unit tested.

/** The selectable years: the current one and the five before it, newest first. */
export function reportYears(today: Date): number[] {
  const year = today.getFullYear();
  return Array.from({ length: 6 }, (_, i) => year - i);
}

/** The quarter that has just ended (the one usually declared): Q4 of last year in January–March. */
export function defaultPeriod(today: Date): { year: number; quarter: number } {
  const current = Math.floor(today.getMonth() / 3) + 1;
  return current === 1
    ? { year: today.getFullYear() - 1, quarter: 4 }
    : { year: today.getFullYear(), quarter: current - 1 };
}

export function periodLabel(period: string): string {
  return period === "total" ? "Total" : `${period.slice(0, 1)}.º trimestre`;
}

export function rowTypeLabel(type: string): string {
  return type === "refund" ? "Reembolso" : "Cobro";
}

export function kindLabel(kind: string): string {
  return kind === "donation" ? "Donación" : "Cuota";
}

export function sourceLabel(source: string, method: string | null): string {
  if (source === "stripe") return "Stripe";
  return method ? `Manual (${method})` : "Manual";
}

export function percent(rate: number): string {
  return `${new Intl.NumberFormat("es-ES", { maximumFractionDigits: 2 }).format(rate)} %`;
}
