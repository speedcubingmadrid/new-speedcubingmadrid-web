// Upcoming competitions: typed API access plus pure helpers (unit tested in competitions.test.ts).
import { apiFetch } from './api';

/** Mirrors `UpcomingCompetitionsResponse` / `CompetitionDto` of the API (`GET /api/competitions/upcoming`). */
export interface CompetitionDto {
  id: string;
  name: string;
  city: string;
  startDate: string; // YYYY-MM-DD
  endDate: string; // YYYY-MM-DD
  url: string;
  isMadrid: boolean;
}

export interface UpcomingCompetitions {
  scope: 'madrid' | 'spain';
  lastSyncedAt: string | null; // ISO 8601 instant
  competitions: CompetitionDto[];
}

/** Shape expected by the `competitionList` block (see blocks/schemas.ts). */
export interface CompetitionListItem {
  name: string;
  date: string;
  city?: string;
  href?: string;
}

export function fetchUpcomingCompetitions(
  scope: 'madrid' | 'spain',
): Promise<UpcomingCompetitions> {
  return apiFetch<UpcomingCompetitions>(`/api/competitions/upcoming?scope=${scope}`);
}

/** Maps API competitions to block items. Only https links are passed on (the block schema allows nothing else). */
export function toCompetitionItems(competitions: readonly CompetitionDto[]): CompetitionListItem[] {
  return competitions.map((c) => {
    const item: CompetitionListItem = { name: c.name, date: c.startDate };
    if (c.city) item.city = c.city;
    if (c.url.startsWith('https://')) item.href = c.url;
    return item;
  });
}

/** "17 de noviembre de 2026, 01:15" in Madrid time, or null when the value is missing or invalid. */
export function formatLastUpdated(iso: string | null | undefined): string | null {
  if (!iso) return null;
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return null;
  const zone = { timeZone: 'Europe/Madrid' } as const;
  const day = new Intl.DateTimeFormat('es-ES', { dateStyle: 'long', ...zone }).format(date);
  const time = new Intl.DateTimeFormat('es-ES', {
    hour: '2-digit',
    minute: '2-digit',
    hourCycle: 'h23',
    ...zone,
  }).format(date);
  return `${day}, ${time}`;
}
