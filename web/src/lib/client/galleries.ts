// Members' galleries (phase 3, D-090, D-092): the folder navigation Galerías › year › gallery › photographer, photo URLs
// and the small rules of the viewer. Unit tested.

export interface GalleryPhoto {
  id: string;
  width: number;
  height: number;
  version: string;
  /** Slug of the photographer folder, or null for photos directly in the gallery. */
  photographer?: string | null;
}

export interface GalleryItem {
  year: number;
  slug: string;
  title: string;
  date: string;
  description: string | null;
  photos: number;
  photographers: number;
  cover: GalleryPhoto | null;
}

export interface Photographer {
  slug: string;
  name: string;
  photos: number;
}

export interface GalleryDetail {
  year: number;
  slug: string;
  title: string;
  date: string;
  description: string | null;
  photographers: Photographer[];
  photos: GalleryPhoto[];
}

export interface YearGroup {
  year: number;
  galleries: GalleryItem[];
  /** The cover of its newest gallery. */
  cover: { gallery: GalleryItem; photo: GalleryPhoto } | null;
}

/** Where the address points: `/galerias`, `/galerias/2027`, `/galerias/2027/getafe-open`, `/galerias/2027/getafe-open/bryant`. */
export type GalleryLocation =
  | { level: 'years' }
  | { level: 'year'; year: number }
  | { level: 'gallery'; year: number; slug: string }
  | { level: 'photographer'; year: number; slug: string; photographer: string };

const SLUG = '[a-z0-9-]{1,120}';
const PATH = new RegExp(`^/galerias(?:/(\\d{4})(?:/(${SLUG})(?:/(${SLUG}))?)?)?/?$`);

/** The location of a path, or null when it is not a gallery address. */
export function parseGalleryPath(path: string): GalleryLocation | null {
  const match = PATH.exec(path);
  if (!match) return null;
  const [, year, slug, photographer] = match;
  if (year === undefined) return { level: 'years' };
  const y = Number(year);
  if (slug === undefined) return { level: 'year', year: y };
  if (photographer === undefined) return { level: 'gallery', year: y, slug };
  return { level: 'photographer', year: y, slug, photographer };
}

export function yearHref(year: number): string {
  return `/galerias/${year}`;
}

export function galleryHref(year: number, slug: string): string {
  return `/galerias/${year}/${slug}`;
}

export function photographerHref(year: number, slug: string, photographer: string): string {
  return `/galerias/${year}/${slug}/${photographer}`;
}

/** The galleries grouped by year, newest year first (the API already sorts them newest first). */
export function groupByYear(items: GalleryItem[]): YearGroup[] {
  const groups = new Map<number, GalleryItem[]>();
  for (const item of items) {
    const list = groups.get(item.year) ?? [];
    list.push(item);
    groups.set(item.year, list);
  }
  return [...groups.entries()]
    .sort(([a], [b]) => b - a)
    .map(([year, galleries]) => {
      const withCover = galleries.find((g) => g.cover !== null);
      return {
        year,
        galleries,
        cover: withCover?.cover ? { gallery: withCover, photo: withCover.cover } : null,
      };
    });
}

/** The photos of one photographer folder; `null` stands for the photos directly in the gallery. */
export function photosOf(gallery: GalleryDetail, photographer: string | null): GalleryPhoto[] {
  return gallery.photos.filter((p) => (p.photographer ?? null) === photographer);
}

/** `s`: 400 px on the long side (grid, covers); `l`: 1600 px (viewer). */
export type PhotoSize = 's' | 'l';

/** Members-only photo URL; `v` changes when the photo does, so the browser cache (one week, private) stays right. */
export function photoUrl(year: number, slug: string, photo: GalleryPhoto, size: PhotoSize): string {
  return `/api/members/galleries/${year}/${encodeURIComponent(slug)}/photos/${encodeURIComponent(photo.id)}/${size}?v=${encodeURIComponent(photo.version)}`;
}

/** The size of the small version (what the grid shows), for width/height attributes without layout shift. */
export function smallSize(photo: GalleryPhoto): { width: number; height: number } {
  const scale = Math.min(1, 400 / Math.max(photo.width, photo.height));
  return {
    width: Math.max(1, Math.round(photo.width * scale)),
    height: Math.max(1, Math.round(photo.height * scale)),
  };
}

/** Next index in the viewer, wrapping around. */
export function stepIndex(index: number, delta: -1 | 1, count: number): number {
  if (count <= 0) return 0;
  return (((index + delta) % count) + count) % count;
}

/** The viewer key a keyboard event stands for. */
export function viewerKey(key: string): 'prev' | 'next' | 'close' | null {
  if (key === 'ArrowLeft') return 'prev';
  if (key === 'ArrowRight') return 'next';
  if (key === 'Escape') return 'close';
  return null;
}

export function photoCountText(count: number): string {
  return count === 1 ? '1 foto' : `${count} fotos`;
}

export function galleryCountText(count: number): string {
  return count === 1 ? '1 galería' : `${count} galerías`;
}

export function photographerCountText(count: number): string {
  return count === 1 ? '1 fotógrafo' : `${count} fotógrafos`;
}
