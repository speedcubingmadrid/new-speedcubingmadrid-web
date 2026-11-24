import { describe, expect, it } from 'vitest';
import { countersText, formatDate, normalizeSearch, wcaProfileUrl } from './members';

describe('normalizeSearch', () => {
  it('ignores case, accents and extra spaces', () => {
    expect(normalizeSearch('  José   NUÑEZ ')).toBe('jose nunez');
  });
});

describe('formatDate', () => {
  it('formats in Spanish without shifting the day', () => {
    expect(formatDate('2026-03-14')).toBe('14 de marzo de 2026');
    expect(formatDate('2027-01-01')).toBe('1 de enero de 2027');
  });
  it('returns an empty string for invalid input', () => {
    expect(formatDate('nope')).toBe('');
  });
});

describe('wcaProfileUrl', () => {
  it('builds the profile link for valid ids only', () => {
    expect(wcaProfileUrl('2015PEPE01')).toBe(
      'https://www.worldcubeassociation.org/persons/2015PEPE01',
    );
    expect(wcaProfileUrl('"><script>')).toBeNull();
    expect(wcaProfileUrl(null)).toBeNull();
  });
});

describe('countersText', () => {
  it('pluralises', () => {
    expect(countersText(120, 87)).toBe('120 socios activos, 87 visibles en esta lista');
    expect(countersText(1, 1)).toBe('1 socio activo, 1 visible en esta lista');
  });
});
