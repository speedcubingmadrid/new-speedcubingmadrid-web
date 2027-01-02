import { useCallback, useEffect, useRef, useState } from 'react';
import { Alert } from '../ui';
import { formatDay } from '../../lib/client/membership';
import { photoCountText, photoUrl, slugFromPath, smallSize, stepIndex, viewerKey, type GalleryDetail } from '../../lib/client/galleries';
import { MembersOnly } from './MembersOnly';
import { useMembersResource } from './useMembersResource';

/**
 * One gallery: a grid of the small versions; a photo opens the viewer (a modal `<dialog>`: arrows, Escape, previous/next
 * buttons, the large version). The slug comes from the address; the API answers 404 for unknown or unpublished galleries.
 */
export default function GalleryView() {
  const [slug] = useState(() => (typeof window === 'undefined' ? null : slugFromPath(window.location.pathname)));
  const view = useMembersResource<GalleryDetail>(slug ? `/api/members/galleries/${slug}` : null);
  const [open, setOpen] = useState<number | null>(null);

  useEffect(() => {
    if (view.kind === 'ready') document.title = `${view.data.title} | Galerías | AMS`;
  }, [view]);

  if (view.kind === 'loading') return <p role="status">Cargando la galería…</p>;
  if (view.kind === 'error') return <Alert kind="error">{view.message}</Alert>;
  if (view.kind === 'not_member') return <MembersOnly />;
  if (view.kind === 'not_found') {
    return (
      <Alert kind="info">
        <p>No hemos encontrado esta galería.</p>
        <p>
          <a href="/galerias">Ver todas las galerías</a>
        </p>
      </Alert>
    );
  }

  const gallery = view.data;
  return (
    <div>
      <h1>{gallery.title}</h1>
      <p className="muted">
        {formatDay(gallery.date)} · {photoCountText(gallery.photos.length)}
      </p>
      {gallery.description ? <p className="gallery-description">{gallery.description}</p> : null}
      <ul className="gallery-grid" aria-label="Fotos">
        {gallery.photos.map((photo, index) => (
          <li key={photo.id}>
            <button type="button" onClick={() => setOpen(index)} aria-label={`Ver la foto ${index + 1} de ${gallery.photos.length}`}>
              <img src={photoUrl(gallery.slug, photo, 's')} alt="" loading="lazy" decoding="async" {...smallSize(photo)} />
            </button>
          </li>
        ))}
      </ul>
      <p>
        <a href="/galerias">← Todas las galerías</a>
      </p>
      {open !== null ? <Viewer gallery={gallery} index={open} onIndex={setOpen} onClose={() => setOpen(null)} /> : null}
    </div>
  );
}

function Viewer({
  gallery,
  index,
  onIndex,
  onClose,
}: {
  gallery: GalleryDetail;
  index: number;
  onIndex: (index: number) => void;
  onClose: () => void;
}) {
  const dialog = useRef<HTMLDialogElement>(null);
  const count = gallery.photos.length;
  const photo = gallery.photos[index]!;
  const go = useCallback((delta: -1 | 1) => onIndex(stepIndex(index, delta, count)), [index, count, onIndex]);

  useEffect(() => {
    const element = dialog.current;
    if (element && !element.open) element.showModal();
  }, []);

  return (
    <dialog
      ref={dialog}
      className="gallery-viewer"
      aria-label={`Foto ${index + 1} de ${count}`}
      onClose={onClose}
      onKeyDown={(event) => {
        const key = viewerKey(event.key);
        if (key === 'prev' || key === 'next') {
          event.preventDefault();
          go(key === 'prev' ? -1 : 1);
        }
      }}
      onClick={(event) => {
        if (event.target === dialog.current) dialog.current.close();
      }}
    >
      <img src={photoUrl(gallery.slug, photo, 'l')} alt={`Foto ${index + 1} de ${count} de ${gallery.title}`} width={photo.width} height={photo.height} />
      <div className="gallery-viewer__bar">
        <button type="button" className="btn-button btn-button--secondary" onClick={() => go(-1)} disabled={count < 2}>
          ← Anterior
        </button>
        <span aria-live="polite">
          {index + 1} / {count}
        </span>
        <button type="button" className="btn-button btn-button--secondary" onClick={() => go(1)} disabled={count < 2}>
          Siguiente →
        </button>
        <button type="button" className="btn-button" onClick={() => dialog.current?.close()}>
          Cerrar
        </button>
      </div>
    </dialog>
  );
}
