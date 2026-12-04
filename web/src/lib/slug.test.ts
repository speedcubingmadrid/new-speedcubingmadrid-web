import { describe, expect, it } from 'vitest';
import { slugify, uniqueSlug } from './slug';

describe('slugify', () => {
  it('strips accents, punctuation and case', () => {
    expect(slugify('¿Qué es el speedcubing?')).toBe('que-es-el-speedcubing');
    expect(slugify('  Niños & niñas: ¡Ñandú!  ')).toBe('ninos-y-ninas-nandu');
  });
  it('falls back when nothing usable remains', () => {
    expect(slugify('¿¡?!', 'pregunta')).toBe('pregunta');
  });
  it('caps the length without a trailing dash', () => {
    const slug = slugify('palabra '.repeat(30));
    expect(slug.length).toBeLessThanOrEqual(80);
    expect(slug.endsWith('-')).toBe(false);
  });
});

describe('uniqueSlug', () => {
  it('suffixes collisions and records them', () => {
    const used = new Set<string>();
    expect(uniqueSlug('a', used)).toBe('a');
    expect(uniqueSlug('a', used)).toBe('a-2');
    expect(uniqueSlug('a', used)).toBe('a-3');
    expect(uniqueSlug('a-2', used)).toBe('a-2-2');
  });
});
