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
  family?: MyFamily | null;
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

// Familiares requests (PR 4b): the member asks to join or leave; the board decides from which season.

export interface MyFamilyRequest {
  kind: 'join' | 'leave';
  status: 'pending' | 'approved' | 'rejected' | 'cancelled';
  comment: string | null;
  createdAt: string;
  resolvedAt: string | null;
  seasonName: string | null;
  reason: string | null;
}

export interface MyFamily {
  inFamily: boolean;
  blocked: 'no_wca_id' | 'not_a_member' | 'opted_out' | 'pending' | null;
  pending: MyFamilyRequest | null;
  last: MyFamilyRequest | null;
}

export const FAMILY_COMMENT_MAX = 500;

/** What Familiares is, and where the member stands. */
export function familyIntro(family: Pick<MyFamily, 'inFamily'>): string {
  return family.inFamily
    ? 'Estás en la División Familiares: solo cuentan 3x3, 2x2 y Pyraminx, en una sola división sin ascensos ni descensos. Sigues en ella cada temporada hasta que pidas salir.'
    : 'La División Familiares es para familiares de competidores habituales (padres, madres, tutores, parejas, hermanos y allegados): solo cuentan 3x3, 2x2 y Pyraminx, en una sola división sin ascensos ni descensos. Es a petición tuya y la junta decide desde qué temporada entras.';
}

/** Why a request cannot be sent now (null when it can, or when a request is pending: that one is shown instead). */
export function familyBlockedText(blocked: MyFamily['blocked']): string | null {
  switch (blocked) {
    case 'no_wca_id':
      return 'Para pedirlo necesitas tener vinculado tu WCA ID (pestaña «Acceso»).';
    case 'not_a_member':
      return 'Para pedirlo tienes que ser socio o socia con la cuota al día.';
    case 'opted_out':
      return 'Has pedido no participar en la Liga. Si quieres volver, escríbenos desde Contacto.';
    default:
      return null;
  }
}

const KIND: Record<MyFamilyRequest['kind'], string> = { join: 'entrar en', leave: 'salir de' };

/** One line about a request: pending, approved (from which season) or rejected (with the reason). */
export function familyRequestText(request: MyFamilyRequest, formatDate: (iso: string) => string): string {
  const what = `${KIND[request.kind]} la División Familiares`;
  switch (request.status) {
    case 'pending':
      return `Pediste ${what} el ${formatDate(request.createdAt)}. La junta la revisará y te avisaremos por correo.`;
    case 'approved':
      return `La junta aprobó tu solicitud para ${what}${request.seasonName ? ` desde la temporada ${request.seasonName}` : ''}.`;
    case 'rejected':
      return `La junta no aprobó tu solicitud para ${what}.${request.reason ? ` Motivo: ${request.reason}` : ''}`;
    default:
      return `Retiraste tu solicitud para ${what}.`;
  }
}
