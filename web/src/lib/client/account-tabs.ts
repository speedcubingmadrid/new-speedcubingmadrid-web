// Tab ids of `/cuenta` and how the location selects one (pure, unit tested).
export const TAB_IDS = [
  'datos',
  'acceso',
  'socio',
  'consentimientos',
  'hijos',
  'mis-datos',
] as const;
export type TabId = (typeof TAB_IDS)[number];

/** `#socio` (deep link) wins; `?tab=socio` is the form used by return URLs (Stripe portal, simulator). */
export function tabFromLocation(hash: string, search = ''): TabId {
  const id = hash.replace(/^#/, '') || (new URLSearchParams(search).get('tab') ?? '');
  return TAB_IDS.find((t) => t === id) ?? 'datos';
}
