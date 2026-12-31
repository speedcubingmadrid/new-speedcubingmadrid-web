// Liga AMS panel helpers (Spanish labels, pure, unit tested).

export const CATEGORY_OPTIONS = [
  { value: "bronze", label: "Bronce (×1)" },
  { value: "silver", label: "Plata (×2)" },
  { value: "gold", label: "Oro (×3)" },
];

export function categoryLabel(category: string): string {
  return CATEGORY_OPTIONS.find((c) => c.value === category)?.label ?? category;
}

const STATUS: Record<string, string> = {
  draft: "En preparación",
  running: "En curso",
  closing: "Cerrándose",
  closed: "Cerrada",
};

export function seasonStatusLabel(status: string): string {
  return STATUS[status] ?? status;
}

export function seasonStatusColor(status: string): string {
  return status === "running" ? "green" : status === "closing" ? "orange" : status === "closed" ? "gray" : "blue";
}

export function trackLabel(track: string): string {
  return track === "family" ? "Familiares" : "Liga";
}

export function movementLabel(movement: string | null | undefined): string {
  return movement === "up" ? "Sube" : movement === "down" ? "Baja" : "";
}

const JOB_KIND: Record<string, string> = {
  start_proposal: "Propuesta de inicio",
  process_competition: "Procesar competición",
  close_proposal: "Propuesta de cierre",
  rescore: "Recalcular la temporada",
};

export function jobKindLabel(kind: string): string {
  return JOB_KIND[kind] ?? kind;
}

export function jobActive(status: string | null | undefined): boolean {
  return status === "queued" || status === "running";
}

const JOB_ERRORS: Record<string, string> = {
  results_not_published: "La WCA todavía no ha publicado los resultados.",
  wca_unavailable: "La WCA no responde. Inténtalo más tarde.",
  season_not_running: "La temporada no está en curso.",
  season_not_draft: "La temporada ya ha empezado.",
  competition_not_in_season: "La competición ya no está en la temporada.",
  job_failed: "Ha fallado. Revisa los registros del servidor o inténtalo de nuevo.",
};

/** One line for the result of a finished job. */
export function jobOutcome(job: { kind: string; status: string; errorCode?: string | null; summary?: string | null }): string {
  if (job.status === "queued") return "En cola…";
  if (job.status === "running") return "En marcha…";
  if (job.status === "failed") return JOB_ERRORS[job.errorCode ?? ""] ?? `Ha fallado (${job.errorCode ?? "error"}).`;
  const summary = parseSummary(job.summary);
  if (job.kind === "start_proposal" && summary) {
    const sizes = Array.isArray(summary.divisionSizes) ? (summary.divisionSizes as number[]) : [];
    const family = summary.familyHeld ? `; Familiares: ${String(summary.family)}` : "";
    return `${String(summary.standard)} participantes en ${sizes.length} ${sizes.length === 1 ? "división" : "divisiones"} (${sizes.join(", ")})${family}.`;
  }
  if ((job.kind === "process_competition" || job.kind === "rescore") && summary) {
    const fullTies = Number(summary.fullTies ?? 0);
    return `${String(summary.scored)} personas puntúan${fullTies > 0 ? `; ${fullTies} con empate total` : ""}.`;
  }
  return "Hecho.";
}

function parseSummary(summary: string | null | undefined): Record<string, unknown> | null {
  if (!summary) return null;
  try {
    const value: unknown = JSON.parse(summary);
    return value && typeof value === "object" ? (value as Record<string, unknown>) : null;
  } catch {
    return null;
  }
}

/** Rows grouped by track and division, in order: Liga 1, 2, …, then Familiares. */
export function groupByDivision<T extends { track: string; division: number }>(rows: readonly T[]): { key: string; title: string; rows: T[] }[] {
  const groups = new Map<string, { key: string; title: string; rows: T[]; order: number }>();
  for (const row of rows) {
    const family = row.track === "family";
    const key = family ? "family" : `d${row.division}`;
    if (!groups.has(key)) {
      groups.set(key, { key, title: family ? "Familiares" : `División ${row.division}`, rows: [], order: family ? 10_000 : row.division });
    }
    groups.get(key)?.rows.push(row);
  }
  return [...groups.values()].sort((a, b) => a.order - b.order).map(({ key, title, rows: r }) => ({ key, title, rows: r }));
}

/** X between half of N (rounded up) and N − 1 (reglamento 2), as the API checks. */
export function maxPointsRange(maxPerDivision: number): { min: number; max: number } {
  return { min: Math.ceil(maxPerDivision / 2), max: Math.max(maxPerDivision - 1, 0) };
}
