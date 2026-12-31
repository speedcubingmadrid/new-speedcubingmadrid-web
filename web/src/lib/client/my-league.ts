// "Mi cuenta → Liga": the shape of GET /api/me/league and its Spanish texts (pure, unit tested).

export interface MyLeague {
  status: 'participating' | 'no_season' | 'no_wca_id' | 'opted_out' | 'not_participating';
  season: { code: string; name: string; status: string; current: boolean } | null;
  track: 'standard' | 'family' | null;
  division: number | null;
  divisionSize: number | null;
  rank: number | null;
  points: number | null;
  tied: boolean;
  movement: 'up' | 'down' | 'stay' | null;
  results: {
    competitionId: string;
    name: string;
    startDate: string;
    category: string;
    sor: number;
    position: number;
    points: number;
    tied: boolean;
  }[];
}

/** Why the person is not in the season, in Spanish. */
export function notParticipatingText(status: MyLeague['status']): string {
  switch (status) {
    case 'no_season':
      return 'Todavía no hay ninguna temporada de la Liga AMS en marcha.';
    case 'no_wca_id':
      return 'Para participar en la Liga necesitas un WCA ID: vincula tu cuenta de la WCA en la pestaña «Acceso». Si todavía no has competido, entrarás en la Liga después de tu primera competición.';
    case 'opted_out':
      return 'Has pedido a la junta no participar en la Liga. Si quieres volver, escríbenos desde Contacto.';
    case 'not_participating':
      return 'No estás en la temporada actual. Participan los socios con WCA ID desde la primera competición después de hacerse socios.';
    default:
      return '';
  }
}

/** "División 2" or "Familiares". */
export function divisionLabel(league: Pick<MyLeague, 'track' | 'division'>): string {
  return league.track === 'family' ? 'Familiares' : `División ${league.division ?? ''}`.trim();
}

/** The zone line: only while the season runs (the close decides for real). */
export function zoneText(league: Pick<MyLeague, 'track' | 'movement' | 'season'>): string | null {
  if (league.track === 'family') return null;
  const running = league.season?.status === 'running';
  if (league.movement === 'up') return running ? 'Ahora mismo estás en zona de ascenso.' : 'Asciendes de división.';
  if (league.movement === 'down') return running ? 'Ahora mismo estás en zona de descenso.' : 'Desciendes de división.';
  return null;
}

const CATEGORY: Record<string, string> = { bronze: 'Bronce', silver: 'Plata', gold: 'Oro' };

export function categoryText(category: string): string {
  return CATEGORY[category] ?? category;
}
