import { describe, expect, it } from 'vitest';
import {
  galleryCountText,
  galleryHref,
  groupByYear,
  parseGalleryPath,
  photoCountText,
  photographerCountText,
  photographerHref,
  photosOf,
  photoUrl,
  smallSize,
  stepIndex,
  viewerKey,
  yearHref,
  type GalleryDetail,
  type GalleryItem,
} from './galleries';

const photo = (id: string, photographer: string | null = null) => ({
  id,
  width: 1600,
  height: 1200,
  version: 'abc',
  photographer,
});

const item = (year: number, slug: string, cover = true): GalleryItem => ({
  year,
  slug,
  title: slug,
  date: `${year}-05-01`,
  description: null,
  photos: 3,
  photographers: 0,
  cover: cover ? photo(`${slug}-cover`) : null,
});

describe('gallery paths', () => {
  it.each([
    ['/galerias', { level: 'years' }],
    ['/galerias/', { level: 'years' }],
    ['/galerias/2027', { level: 'year', year: 2027 }],
    ['/galerias/2027/getafe-open', { level: 'gallery', year: 2027, slug: 'getafe-open' }],
    [
      '/galerias/2027/getafe-open/bryant/',
      { level: 'photographer', year: 2027, slug: 'getafe-open', photographer: 'bryant' },
    ],
  ])('%s', (path, location) => {
    expect(parseGalleryPath(path)).toEqual(location);
  });

  it.each([
    '/galeria',
    '/galerias/27',
    '/galerias/2027/Getafe',
    '/galerias/2027/a/b/c',
    '/galerias/2027/a%20b',
    '/galerias/../cuenta',
  ])('rejects %s', (path) => {
    expect(parseGalleryPath(path)).toBeNull();
  });

  it('builds the links the parser reads back', () => {
    expect(parseGalleryPath(yearHref(2026))).toEqual({ level: 'year', year: 2026 });
    expect(parseGalleryPath(galleryHref(2026, 'open'))).toEqual({
      level: 'gallery',
      year: 2026,
      slug: 'open',
    });
    expect(parseGalleryPath(photographerHref(2026, 'open', 'ana-lopez'))).toEqual({
      level: 'photographer',
      year: 2026,
      slug: 'open',
      photographer: 'ana-lopez',
    });
  });
});

describe('groupByYear', () => {
  it('groups newest year first, keeping the order and the first cover', () => {
    const groups = groupByYear([
      item(2027, 'b', false),
      item(2027, 'a'),
      item(2025, 'c'),
      item(2026, 'd'),
    ]);
    expect(groups.map((g) => g.year)).toEqual([2027, 2026, 2025]);
    expect(groups[0]!.galleries.map((g) => g.slug)).toEqual(['b', 'a']);
    expect(groups[0]!.cover?.gallery.slug).toBe('a');
  });

  it('a year without covers has none', () => {
    expect(groupByYear([item(2027, 'a', false)])[0]!.cover).toBeNull();
    expect(groupByYear([])).toEqual([]);
  });
});

describe('photosOf', () => {
  const gallery: GalleryDetail = {
    year: 2027,
    slug: 'open',
    title: 'Open',
    date: '2027-03-01',
    description: null,
    photographers: [{ slug: 'bryant', name: 'Bryant', photos: 1 }],
    photos: [photo('1'), photo('2', 'bryant'), { id: '3', width: 1, height: 1, version: 'x' }],
  };

  it('splits loose photos from each photographer', () => {
    expect(photosOf(gallery, null).map((p) => p.id)).toEqual(['1', '3']);
    expect(photosOf(gallery, 'bryant').map((p) => p.id)).toEqual(['2']);
    expect(photosOf(gallery, 'nadie')).toEqual([]);
  });
});

describe('gallery photos', () => {
  it('builds members-only URLs with the version', () => {
    expect(photoUrl(2027, 'open-de-madrid', photo('p1'), 's')).toBe(
      '/api/members/galleries/2027/open-de-madrid/photos/p1/s?v=abc',
    );
  });

  it('computes the small size without enlarging', () => {
    expect(smallSize(photo('p'))).toEqual({ width: 400, height: 300 });
    expect(smallSize({ id: 'p', width: 200, height: 100, version: 'v' })).toEqual({
      width: 200,
      height: 100,
    });
    expect(smallSize({ id: 'p', width: 1200, height: 1600, version: 'v' })).toEqual({
      width: 300,
      height: 400,
    });
  });

  it('wraps around in the viewer', () => {
    expect(stepIndex(0, -1, 3)).toBe(2);
    expect(stepIndex(2, 1, 3)).toBe(0);
    expect(stepIndex(1, 1, 3)).toBe(2);
    expect(stepIndex(0, 1, 0)).toBe(0);
  });

  it('maps the viewer keys', () => {
    expect(viewerKey('ArrowLeft')).toBe('prev');
    expect(viewerKey('ArrowRight')).toBe('next');
    expect(viewerKey('Escape')).toBe('close');
    expect(viewerKey('a')).toBeNull();
  });

  it('counts in Spanish', () => {
    expect(photoCountText(1)).toBe('1 foto');
    expect(photoCountText(12)).toBe('12 fotos');
    expect(galleryCountText(1)).toBe('1 galería');
    expect(galleryCountText(3)).toBe('3 galerías');
    expect(photographerCountText(1)).toBe('1 fotógrafo');
    expect(photographerCountText(2)).toBe('2 fotógrafos');
  });
});
