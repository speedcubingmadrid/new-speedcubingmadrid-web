// Members' galleries (phase 3, D-090): URLs and small rules for the list and the viewer. Unit tested.

export interface GalleryPhoto {
  id: string;
  width: number;
  height: number;
  version: string;
}

export interface GalleryItem {
  slug: string;
  title: string;
  date: string;
  description: string | null;
  photos: number;
  cover: GalleryPhoto | null;
}

export interface GalleryDetail {
  slug: string;
  title: string;
  date: string;
  description: string | null;
  photos: GalleryPhoto[];
}

/** `s`: 400 px on the long side (grid, covers); `l`: 1600 px (viewer). */
export type PhotoSize = 's' | 'l';

/** Members-only photo URL; `v` changes when the photo does, so the browser cache (one week, private) stays right. */
export function photoUrl(slug: string, photo: GalleryPhoto, size: PhotoSize): string {
  return `/api/members/galleries/${encodeURIComponent(slug)}/photos/${encodeURIComponent(photo.id)}/${size}?v=${encodeURIComponent(photo.version)}`;
}

/** The size of the small version (what the grid shows), for width/height attributes without layout shift. */
export function smallSize(photo: GalleryPhoto): { width: number; height: number } {
  const scale = Math.min(1, 400 / Math.max(photo.width, photo.height));
  return { width: Math.max(1, Math.round(photo.width * scale)), height: Math.max(1, Math.round(photo.height * scale)) };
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

/** Slug of `/galerias/<slug>` from a path (the page shell passes it to the island). */
export function slugFromPath(path: string): string | null {
  const match = /^\/galerias\/([a-z0-9-]{1,120})\/?$/.exec(path);
  return match ? match[1]! : null;
}
