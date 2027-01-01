// Liga AMS public pages: typed API access plus pure helpers (unit tested in league.test.ts).
import { apiFetch, ApiError } from './api';

/** Mirrors the API records of `/api/league/*` (hand-written until the OpenAPI client exists). */
export interface LeagueSeason {
  code: string;
  name: string;
  startsOn: string;
  endsOn: string;
  status: 'running' | 'closing' | 'closed';
  familyHeld: boolean;
  current: boolean;
}

export interface LeagueCompetition {
  id: string;
  name: string;
  startDate: string;
  category: 'bronze' | 'silver' | 'gold';
  processed: boolean;
}

export interface StandingRow {
  rank: number;
  name: string;
  wcaId: string;
  points: number;
  tied: boolean;
  sorAms: number | null;
  movement: 'up' | 'down' | 'stay';
}

export interface ResultRow {
  position: number;
  name: string;
  wcaId: string;
  sor: number;
  points: number;
  tied: boolean;
  tieBreakSorAms: number | null;
  fullTie: boolean;
}

export interface Division<T> {
  division: number;
  title: string;
  rows: T[];
}

export interface Standings {
  season: LeagueSeason;
  track: Track;
  updatedAt: string | null;
  competitions: LeagueCompetition[];
  divisions: Division<StandingRow>[];
}

export interface CompetitionResults {
  season: LeagueSeason;
  track: Track;
  competition: LeagueCompetition;
  divisions: Division<ResultRow>[];
}

export type Track = 'standard' | 'family';

export function fetchSeasons(): Promise<LeagueSeason[]> {
  return apiFetch<LeagueSeason[]>('/api/league/seasons');
}

/** Standings of a season (null = the current one); null when there is no such season. */
export async function fetchStandings(season: string | null, track: Track): Promise<Standings | null> {
  const query = new URLSearchParams({ track });
  if (season) query.set('season', season);
  return orNull(apiFetch<Standings>(`/api/league/standings?${query.toString()}`));
}

export function fetchCompetition(season: string, competitionId: string, track: Track): Promise<CompetitionResults | null> {
  return orNull(
    apiFetch<CompetitionResults>(
      `/api/league/seasons/${encodeURIComponent(season)}/competitions/${encodeURIComponent(competitionId)}?track=${track}`,
    ),
  );
}

async function orNull<T>(request: Promise<T>): Promise<T | null> {
  try {
    return await request;
  } catch (error) {
    if (error instanceof ApiError && error.status === 404) return null;
    throw error;
  }
}

const CATEGORIES: Record<string, string> = { bronze: 'Bronce', silver: 'Plata', gold: 'Oro' };

export function categoryLabel(category: string): string {
  return CATEGORIES[category] ?? category;
}

export function seasonStatusLabel(status: string): string {
  return status === 'closed' ? 'Terminada' : status === 'closing' ? 'Cerrándose' : 'En curso';
}

/** Text and class of the movement marker: ascenso in green, descenso in red. */
export function movementMarker(movement: string): { label: string; className: string } | null {
  if (movement === 'up') return { label: 'Asciende', className: 'liga-up' };
  if (movement === 'down') return { label: 'Desciende', className: 'liga-down' };
  return null;
}

/** Tooltip of a tie: which SOR AMS broke it (lower is better). */
export function tieTitle(sorAms: number | null | undefined, fullTie = false): string {
  if (fullTie) return 'Empate total (mismo SOR y mismo SOR AMS): reciben los puntos del puesto más alto.';
  return sorAms == null ? 'Empate' : `Empate deshecho por el SOR AMS: ${sorAms.toLocaleString('es-ES')} (menor es mejor).`;
}

/** "Actualizada el 14 de marzo de 2027 a las 2:10" (Madrid time) or '' when unknown. */
export function updatedText(iso: string | null | undefined): string {
  if (!iso) return '';
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return '';
  const day = new Intl.DateTimeFormat('es-ES', { dateStyle: 'long', timeZone: 'Europe/Madrid' }).format(date);
  const time = new Intl.DateTimeFormat('es-ES', { timeStyle: 'short', timeZone: 'Europe/Madrid' }).format(date);
  return `Actualizada el ${day} a las ${time}`;
}

/** Link of a filter combination; the current season needs no parameter. */
export function leagueHref(track: Track, season: LeagueSeason | null, competitionId?: string | null): string {
  const base = track === 'family' ? '/liga/familiares' : '/liga';
  const query = new URLSearchParams();
  if (season && !season.current) query.set('temporada', season.code);
  if (competitionId) query.set('competicion', competitionId);
  const qs = query.toString();
  return qs ? `${base}?${qs}` : base;
}

/** Everything a league page shows, loaded in the page itself (only pages can set the response status). */
export interface LeaguePageData {
  failed: boolean;
  notFound: boolean;
  seasons: LeagueSeason[];
  standings: Standings | null;
  results: CompetitionResults | null;
  competitionId: string | null;
}

export async function loadLeaguePage(params: URLSearchParams, track: Track): Promise<LeaguePageData> {
  const seasonCode = params.get('temporada');
  const competitionId = params.get('competicion');
  const data: LeaguePageData = { failed: false, notFound: false, seasons: [], standings: null, results: null, competitionId };
  try {
    data.seasons = await fetchSeasons();
    data.standings = data.seasons.length === 0 ? null : await fetchStandings(seasonCode, track);
    if (data.standings && competitionId) {
      data.results = await fetchCompetition(data.standings.season.code, competitionId, track);
    }
  } catch {
    data.failed = true;
    return data;
  }

  data.notFound =
    (data.standings === null && (data.seasons.length > 0 || seasonCode !== null)) || (competitionId !== null && data.results === null);
  return data;
}

/** Status of a league page: 503 when the API failed (never micro-cached), 404 for an unknown season or competition. */
export function leaguePageStatus(data: Pick<LeaguePageData, 'failed' | 'notFound'>): number {
  return data.failed ? 503 : data.notFound ? 404 : 200;
}
