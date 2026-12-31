// Tab ids of `/cuenta` and how the location selects one (pure, unit tested).
export const TAB_IDS = ['datos', 'acceso', 'socio', 'liga', 'consentimientos', 'hijos'] as const;
export type TabId = (typeof TAB_IDS)[number];

/** Old tab: "Mis datos" is now the second part of "Datos" (the section with this id). */
export const MY_DATA_ANCHOR = 'mis-datos';

function idFrom(hash: string, search: string): string {
  return hash.replace(/^#/, '') || (new URLSearchParams(search).get('tab') ?? '');
}

/** `#socio` (deep link) wins; `?tab=socio` is the form used by return URLs (Stripe portal, simulator). */
export function tabFromLocation(hash: string, search = ''): TabId {
  const id = idFrom(hash, search);
  if (id === MY_DATA_ANCHOR) return 'datos';
  return TAB_IDS.find((t) => t === id) ?? 'datos';
}

/** True for the old `#mis-datos` / `?tab=mis-datos` links: open "Datos" scrolled to that part. */
export function wantsMyData(hash: string, search = ''): boolean {
  return idFrom(hash, search) === MY_DATA_ANCHOR;
}

/**
 * "Hijos y tutores" is shown while acting on a child, to a person who ticked "Tengo hijos" (or tutors someone), and to a
 * person someone tutors (to see who, and to end the guardianships at 18).
 */
export function showsGuardiansTab(me: {
  actor?: unknown;
  hasChildren?: boolean;
  hasGuardians?: boolean;
}): boolean {
  return Boolean(me.actor) || me.hasChildren === true || me.hasGuardians === true;
}
