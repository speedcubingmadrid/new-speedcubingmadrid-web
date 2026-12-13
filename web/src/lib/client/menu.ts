// Main menu definition (pure data) and the keyboard rules of the dropdowns. Unit tested.

export interface MenuLeaf {
  label: string;
  href: string;
  /** Opens another site (rel noopener). */
  external?: boolean;
  /** Page not built yet: shows the "no disponible" toast instead of navigating. */
  unavailable?: boolean;
  /** An action instead of a page (e.g. "Cerrar sesión"): the link's default navigation is cancelled and this runs. */
  onSelect?: () => void;
}

export interface MenuItem extends MenuLeaf {
  children?: MenuLeaf[];
  /** Only shown to members (revealed by the header island). */
  membersOnly?: boolean;
}

export const MAIN_MENU: MenuItem[] = [
  { label: 'Inicio', href: '/' },
  { label: 'Speedcubing', href: '/speedcubing' },
  {
    label: 'Liga AMS',
    // The WordPress league page is retired with the old site: toast until the league is rebuilt (Phase 2).
    href: '#',
    unavailable: true,
    children: [{ label: 'Liga Familiares', href: '#', unavailable: true }],
  },
  { label: 'Eventos', href: '/eventos' },
  {
    label: 'Contacto',
    href: '/contacto',
    children: [{ label: 'Colaboración', href: '#', unavailable: true }],
  },
  { label: 'Galería', href: '#', unavailable: true, membersOnly: true },
  { label: 'Blog', href: '/blog' },
  { label: 'Documentos', href: '/documentos' },
];

export const MEMBERS_MENU: { label: string; children: MenuLeaf[] } = {
  label: 'Área socios',
  children: [
    { label: 'Documentos de socios', href: '/area-socios/documentos' },
    { label: 'Listado de socios', href: '/socios' },
    { label: 'Cancelar suscripción', href: '/area-socios/cancelar' },
  ],
};

/** Items shown for a given visibility of member-only entries. */
export function visibleMainMenu(showMembersOnly: boolean): MenuItem[] {
  return MAIN_MENU.filter((item) => !item.membersOnly || showMembersOnly);
}

export type MenuKeyResult =
  | { action: 'none' }
  | { action: 'open'; focus: number | 'last' }
  | { action: 'close'; focusToggle: boolean }
  | { action: 'focus'; index: number };

/**
 * Keyboard behaviour of one dropdown. `index` is -1 on the toggle button, otherwise the focused item.
 * - Toggle: ArrowDown opens on the first item, ArrowUp on the last (Enter/Space are native clicks on the button).
 * - Items: ArrowDown/ArrowUp move (wrapping), Home/End jump; Escape closes and returns focus to the toggle.
 */
export function dropdownKey(
  key: string,
  index: number,
  count: number,
  open: boolean,
): MenuKeyResult {
  if (count <= 0) return { action: 'none' };
  if (key === 'Escape') return open ? { action: 'close', focusToggle: true } : { action: 'none' };
  if (index < 0) {
    if (key === 'ArrowDown') return { action: 'open', focus: 0 };
    if (key === 'ArrowUp') return { action: 'open', focus: 'last' };
    return { action: 'none' };
  }
  if (!open) return { action: 'none' };
  switch (key) {
    case 'ArrowDown':
      return { action: 'focus', index: (index + 1) % count };
    case 'ArrowUp':
      return { action: 'focus', index: (index - 1 + count) % count };
    case 'Home':
      return { action: 'focus', index: 0 };
    case 'End':
      return { action: 'focus', index: count - 1 };
    default:
      return { action: 'none' };
  }
}
