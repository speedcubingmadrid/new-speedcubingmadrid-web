import { describe, expect, it } from 'vitest';
import { dropdownKey, MAIN_MENU, MEMBERS_MENU, visibleMainMenu } from './menu';

describe('main menu', () => {
  it('keeps the agreed order for members', () => {
    expect(visibleMainMenu(true).map((i) => i.label)).toEqual([
      'Inicio',
      'Speedcubing',
      'Liga AMS',
      'Eventos',
      'Contacto',
      'Galería',
      'Blog',
      'Documentos',
    ]);
  });
  it('contains no user items (those live in the separate user area)', () => {
    const labels = MAIN_MENU.flatMap((i) => [i.label, ...(i.children ?? []).map((c) => c.label)]);
    for (const user of [
      'Acceder',
      'Registro',
      'Hazte socio',
      'Mi cuenta',
      'Área socios',
      'Admin',
    ]) {
      expect(labels).not.toContain(user);
    }
  });
  it('hides Galería from everyone else', () => {
    expect(visibleMainMenu(false).map((i) => i.label)).not.toContain('Galería');
  });
  it('Liga AMS goes to /liga (Familiares in its submenu), Contacto goes to /contacto, each with one submenu entry', () => {
    const liga = MAIN_MENU.find((i) => i.label === 'Liga AMS')!;
    expect(liga.href).toBe('/liga');
    expect(liga.unavailable).toBeUndefined();
    expect(liga.children?.[0]?.href).toBe('/liga/familiares');
    expect(liga.external).toBeUndefined();
    expect(liga.children?.map((c) => c.label)).toEqual(['Liga Familiares']);
    const contacto = MAIN_MENU.find((i) => i.label === 'Contacto')!;
    expect(contacto.href).toBe('/contacto');
    expect(contacto.children?.map((c) => c.label)).toEqual(['Colaboración']);
  });
  it('no menu entry points to the old WordPress site', () => {
    const hrefs = [...MAIN_MENU, ...MAIN_MENU.flatMap((i) => i.children ?? [])].map((i) => i.href);
    for (const href of hrefs) expect(href).not.toContain('speedcubingmadrid.org');
  });
  it('pages not built yet use the toast', () => {
    const unavailable = [...MAIN_MENU, ...MAIN_MENU.flatMap((i) => i.children ?? [])]
      .filter((i) => i.unavailable)
      .map((i) => i.label);
    expect(unavailable.sort()).toEqual(['Colaboración']);
    expect(MAIN_MENU.find((i) => i.label === 'Galería')?.href).toBe('/galerias');
  });
  it('Área socios has the three entries, /socios stays the public list', () => {
    expect(MEMBERS_MENU.children.map((c) => [c.label, c.href])).toEqual([
      ['Documentos de socios', '/area-socios/documentos'],
      ['Listado de socios', '/socios'],
      ['Cancelar suscripción', '/area-socios/cancelar'],
    ]);
  });
});

describe('dropdownKey', () => {
  it('opens from the toggle with the arrows', () => {
    expect(dropdownKey('ArrowDown', -1, 3, false)).toEqual({ action: 'open', focus: 0 });
    expect(dropdownKey('ArrowUp', -1, 3, false)).toEqual({ action: 'open', focus: 'last' });
    expect(dropdownKey('a', -1, 3, false)).toEqual({ action: 'none' });
  });
  it('moves between items, wrapping, with Home/End', () => {
    expect(dropdownKey('ArrowDown', 2, 3, true)).toEqual({ action: 'focus', index: 0 });
    expect(dropdownKey('ArrowUp', 0, 3, true)).toEqual({ action: 'focus', index: 2 });
    expect(dropdownKey('Home', 2, 3, true)).toEqual({ action: 'focus', index: 0 });
    expect(dropdownKey('End', 0, 3, true)).toEqual({ action: 'focus', index: 2 });
  });
  it('Escape closes only when open and returns focus to the toggle', () => {
    expect(dropdownKey('Escape', 1, 3, true)).toEqual({ action: 'close', focusToggle: true });
    expect(dropdownKey('Escape', -1, 3, true)).toEqual({ action: 'close', focusToggle: true });
    expect(dropdownKey('Escape', -1, 3, false)).toEqual({ action: 'none' });
  });
  it('ignores empty menus and Tab', () => {
    expect(dropdownKey('ArrowDown', -1, 0, false)).toEqual({ action: 'none' });
    expect(dropdownKey('Tab', 1, 3, true)).toEqual({ action: 'none' });
  });
});
