// Public members list: typed API access plus pure helpers (unit tested in members.test.ts).
import { apiFetch } from './api';

/** Mirrors `GET /api/members/public` of the API (hand-written until the OpenAPI client exists). */
export interface PublicMemberDto {
  firstName: string;
  lastName: string;
  wcaId: string | null;
  memberSince: string; // YYYY-MM-DD
  memberUntil: string; // YYYY-MM-DD
}

export interface PublicMembers {
  totalActive: number;
  shown: number;
  members: PublicMemberDto[];
}

export function fetchPublicMembers(): Promise<PublicMembers> {
  return apiFetch<PublicMembers>('/api/members/public');
}

/** Lower-case, accent-free form used to match the search box ("José" matches "jose"). */
export function normalizeSearch(value: string): string {
  return value
    .normalize('NFD')
    .replace(/\p{M}/gu, '')
    .toLocaleLowerCase('es')
    .replace(/\s+/g, ' ')
    .trim();
}

/** "14 de marzo de 2026" from a YYYY-MM-DD date (no time zone shifting), or '' when invalid. */
export function formatDate(isoDate: string): string {
  const match = /^(\d{4})-(\d{2})-(\d{2})/.exec(isoDate);
  if (!match) return '';
  const date = new Date(Date.UTC(Number(match[1]), Number(match[2]) - 1, Number(match[3])));
  if (Number.isNaN(date.getTime())) return '';
  return new Intl.DateTimeFormat('es-ES', { dateStyle: 'long', timeZone: 'UTC' }).format(date);
}

/** WCA profile URL, or null unless the id looks like a WCA ID (e.g. 2015PEPE01). */
export function wcaProfileUrl(wcaId: string | null | undefined): string | null {
  if (!wcaId || !/^\d{4}[A-Z]{4}\d{2}$/.test(wcaId)) return null;
  return `https://www.worldcubeassociation.org/persons/${wcaId}`;
}

/** Text of the counters line, e.g. "120 socios activos, 87 visibles en esta lista". */
export function countersText(totalActive: number, shown: number): string {
  const socios = totalActive === 1 ? 'socio activo' : 'socios activos';
  const visibles = shown === 1 ? 'visible' : 'visibles';
  return `${totalActive} ${socios}, ${shown} ${visibles} en esta lista`;
}
