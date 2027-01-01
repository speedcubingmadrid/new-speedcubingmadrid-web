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
  nightly: "Proceso nocturno",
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

// Familiares requests (PR 4b).

export function familyKindLabel(kind: string): string {
  return kind === "join" ? "Entrar" : kind === "leave" ? "Salir" : kind;
}

const FAMILY_STATUS: Record<string, { label: string; color: string }> = {
  pending: { label: "Pendiente", color: "blue" },
  approved: { label: "Aprobada", color: "green" },
  rejected: { label: "Rechazada", color: "red" },
  cancelled: { label: "Retirada", color: "gray" },
};

export function familyStatusLabel(status: string): string {
  return FAMILY_STATUS[status]?.label ?? status;
}

export function familyStatusColor(status: string): string {
  return FAMILY_STATUS[status]?.color ?? "gray";
}

const EVENT_NAMES: Record<string, string> = {
  "333": "3x3",
  "222": "2x2",
  "444": "4x4",
  "555": "5x5",
  "666": "6x6",
  "777": "7x7",
  "333bf": "3x3 a ciegas",
  "333fm": "Menos movimientos",
  "333oh": "3x3 a una mano",
  clock: "Clock",
  minx: "Megaminx",
  pyram: "Pyraminx",
  skewb: "Skewb",
  sq1: "Square-1",
  "444bf": "4x4 a ciegas",
  "555bf": "5x5 a ciegas",
  "333mbf": "3x3 multi a ciegas",
  fto: "FTO",
};

export function eventName(eventId: string): string {
  return EVENT_NAMES[eventId] ?? eventId;
}

function pad(n: number): string {
  return String(n).padStart(2, "0");
}

/** Centiseconds as the WCA shows them: 7.05, 1:02.30, 1:00:00.00. */
function centiseconds(value: number): string {
  const cs = value % 100;
  const totalSeconds = Math.floor(value / 100);
  const hours = Math.floor(totalSeconds / 3600);
  const minutes = Math.floor((totalSeconds % 3600) / 60);
  const seconds = totalSeconds % 60;
  if (hours > 0) return `${hours}:${pad(minutes)}:${pad(seconds)}.${pad(cs)}`;
  if (minutes > 0) return `${minutes}:${pad(seconds)}.${pad(cs)}`;
  return `${seconds}.${pad(cs)}`;
}

/**
 * A WCA personal record as the WCA shows it: times in centiseconds, Fewest Moves in moves (the average ×100) and
 * Multi-Blind encoded as 0DDTTTTTMM (99 − points, seconds, missed). Empty results are a dash.
 */
export function formatWcaResult(eventId: string, kind: "single" | "average", value: number | null | undefined): string {
  if (value === null || value === undefined || value <= 0) return "—";
  if (eventId === "333fm") return kind === "single" ? String(value) : (value / 100).toFixed(2).replace(".", ",");
  if (eventId === "333mbf") {
    const missed = value % 100;
    const seconds = Math.floor(value / 100) % 100000;
    const points = 99 - Math.floor(value / 10_000_000);
    const solved = points + missed;
    const time = seconds === 99999 ? "" : ` ${centiseconds(seconds * 100).replace(/\.00$/, "")}`;
    return `${solved}/${solved + missed}${time}`;
  }
  return centiseconds(value);
}

/** Toast after "Enviar recordatorio" (members without a WCA ID). */
export function remindersSentText(sent: number, skipped: number): string {
  const main = sent === 0 ? "No se ha enviado ningún recordatorio" : sent === 1 ? "Recordatorio enviado a 1 socio" : `Recordatorio enviado a ${sent} socios`;
  return skipped > 0 ? `${main} (${skipped} ya lo había${skipped === 1 ? "" : "n"} recibido hoy).` : `${main}.`;
}
