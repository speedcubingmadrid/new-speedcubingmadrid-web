import { describe, expect, it } from 'vitest';
import { isActive, menuFor, type MenuLink } from './Layout';

describe('panel menu', () => {
  const menu = menuFor(['board']);
  const liga = menu.find((item) => item.label === 'Liga');
  const links = liga && 'children' in liga ? liga.children : [];
  const [manage, family] = links as [MenuLink, MenuLink];

  it('groups the league under "Liga" with Gestionar, Familiares and Socios sin WCA', () => {
    expect(links.map((l) => l.label)).toEqual(['Gestionar', 'Familiares', 'Socios sin WCA']);
  });

  it('marks only the most specific link', () => {
    expect(isActive(manage, '/liga', menu)).toBe(true);
    expect(isActive(manage, '/liga/0190d3e0-0000-7000-8000-000000000000', menu)).toBe(true);
    expect(isActive(family, '/liga/0190d3e0-0000-7000-8000-000000000000', menu)).toBe(false);
    expect(isActive(family, '/liga/familiares/abc', menu)).toBe(true);
    expect(isActive(manage, '/liga/familiares', menu)).toBe(false);
  });

  it('marks Inicio only on the root', () => {
    const home = menu[0] as MenuLink;
    expect(isActive(home, '/', menu)).toBe(true);
    expect(isActive(home, '/socios', menu)).toBe(false);
  });

  it('gives a content editor only Inicio', () => {
    expect(menuFor(['content_editor']).map((item) => item.label)).toEqual(['Inicio', 'Galerías']);
  });
});
