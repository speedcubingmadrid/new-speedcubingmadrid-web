import { describe, expect, it } from 'vitest';
import { formatLastUpdated, toCompetitionItems, type CompetitionDto } from './competitions';

const base: CompetitionDto = {
  id: 'MadridOpen2027',
  name: 'Madrid Open 2027',
  city: 'Madrid',
  startDate: '2027-03-14',
  endDate: '2027-03-15',
  url: 'https://www.worldcubeassociation.org/competitions/MadridOpen2027',
  isMadrid: true,
};

describe('toCompetitionItems', () => {
  it('maps name, start date, city and link', () => {
    expect(toCompetitionItems([base])).toEqual([
      { name: 'Madrid Open 2027', date: '2027-03-14', city: 'Madrid', href: base.url },
    ]);
  });

  it('keeps the order and drops empty cities and non-https links', () => {
    const items = toCompetitionItems([
      { ...base, id: 'a', city: '', url: 'javascript:alert(1)' },
      { ...base, id: 'b', name: 'B', url: 'http://example.org' },
    ]);
    expect(items.map((i) => i.name)).toEqual(['Madrid Open 2027', 'B']);
    expect(items[0]).toEqual({ name: 'Madrid Open 2027', date: '2027-03-14' });
    expect(items[1]?.href).toBeUndefined();
  });

  it('returns an empty list for no competitions', () => {
    expect(toCompetitionItems([])).toEqual([]);
  });
});

describe('formatLastUpdated', () => {
  it('formats in Spanish using Madrid time', () => {
    const text = formatLastUpdated('2026-11-17T00:15:00Z'); // 01:15 in Madrid (CET)
    expect(text).toContain('noviembre');
    expect(text).toContain('01:15');
  });

  it('returns null for missing or invalid values', () => {
    expect(formatLastUpdated(null)).toBeNull();
    expect(formatLastUpdated('')).toBeNull();
    expect(formatLastUpdated('not a date')).toBeNull();
  });
});
