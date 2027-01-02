import { describe, expect, it } from 'vitest';
import { photoCountText, photoUrl, slugFromPath, smallSize, stepIndex, viewerKey } from './galleries';

const photo = { id: 'p1', width: 1600, height: 1200, version: 'ab12cd34' };

describe('galleries', () => {
  it('builds members-only photo URLs with the version', () => {
    expect(photoUrl('open-2027', photo, 's')).toBe('/api/members/galleries/open-2027/photos/p1/s?v=ab12cd34');
    expect(photoUrl('open-2027', photo, 'l')).toBe('/api/members/galleries/open-2027/photos/p1/l?v=ab12cd34');
  });

  it('knows the size of the small version', () => {
    expect(smallSize(photo)).toEqual({ width: 400, height: 300 });
    expect(smallSize({ ...photo, width: 300, height: 200 })).toEqual({ width: 300, height: 200 });
    expect(smallSize({ ...photo, width: 900, height: 1600 })).toEqual({ width: 225, height: 400 });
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

  it('counts photos and reads the slug', () => {
    expect(photoCountText(1)).toBe('1 foto');
    expect(photoCountText(12)).toBe('12 fotos');
    expect(slugFromPath('/galerias/open-de-madrid-2027')).toBe('open-de-madrid-2027');
    expect(slugFromPath('/galerias/open-de-madrid-2027/')).toBe('open-de-madrid-2027');
    expect(slugFromPath('/galerias/../cuenta')).toBeNull();
  });
});
