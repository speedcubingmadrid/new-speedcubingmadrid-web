import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react';
import { Alert } from '../ui';
import { formatDay } from '../../lib/client/membership';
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
  type GalleryLocation,
  type GalleryPhoto,
} from '../../lib/client/galleries';
import { MembersOnly } from './MembersOnly';
import { useMembersResource, type MembersView } from './useMembersResource';

/**
 * The members' galleries as folders (D-092): Galerías › year › gallery › photographer. One island for every level: it reads
 * the address, asks the API (the list for the first two levels, the gallery for the last two) and shows that level.
 */
export default function GalleryBrowser() {
  const [location] = useState<GalleryLocation | null>(() =>
    typeof window === 'undefined' ? null : parseGalleryPath(window.location.pathname),
  );
  const byList = location?.level === 'years' || location?.level === 'year';
  const list = useMembersResource<GalleryItem[]>(byList ? '/api/members/galleries' : null);
  const detail = useMembersResource<GalleryDetail>(
    location && !byList && 'slug' in location
      ? `/api/members/galleries/${location.year}/${location.slug}`
      : null,
  );

  if (location === null) return <NotFound />;
  if (location.level === 'years')
    return <Load view={list}>{(items) => <Years items={items} />}</Load>;
  if (location.level === 'year')
    return <Load view={list}>{(items) => <Year year={location.year} items={items} />}</Load>;
  if (location.level === 'gallery')
    return <Load view={detail}>{(gallery) => <Gallery gallery={gallery} />}</Load>;
  return (
    <Load view={detail}>
      {(gallery) => <PhotographerView gallery={gallery} slug={location.photographer} />}
    </Load>
  );
}

function Load<T>({ view, children }: { view: MembersView<T>; children: (data: T) => ReactNode }) {
  if (view.kind === 'loading') return <p role="status">Cargando…</p>;
  if (view.kind === 'error') return <Alert kind="error">{view.message}</Alert>;
  if (view.kind === 'not_member') return <MembersOnly />;
  if (view.kind === 'not_found') return <NotFound />;
  return <>{children(view.data)}</>;
}

function NotFound() {
  useTitle('Galería no encontrada');
  return (
    <>
      <Crumbs trail={[]} />
      <Alert kind="info">
        <p>No hemos encontrado esta galería.</p>
        <p>
          <a href="/galerias">Ver todas las galerías</a>
        </p>
      </Alert>
    </>
  );
}

function useTitle(title: string) {
  useEffect(() => {
    document.title = `${title} | AMS`;
  }, [title]);
}

/** Breadcrumbs: Galerías › … ; the last item is the current page. */
function Crumbs({ trail }: { trail: { label: string; href?: string }[] }) {
  const items = [{ label: 'Galerías', href: '/galerias' }, ...trail];
  return (
    <nav aria-label="Ruta" className="gallery-crumbs">
      <ol>
        {items.map((item, i) =>
          i === items.length - 1 ? (
            <li key={i} aria-current="page">
              {item.label}
            </li>
          ) : (
            <li key={i}>
              <a href={item.href}>{item.label}</a>
            </li>
          ),
        )}
      </ol>
    </nav>
  );
}

function Card({
  href,
  title,
  meta,
  cover,
}: {
  href: string;
  title: string;
  meta: string;
  cover?: { year: number; slug: string; photo: GalleryPhoto } | null;
}) {
  return (
    <li className="gallery-card">
      <a href={href}>
        {cover ? (
          <img
            src={photoUrl(cover.year, cover.slug, cover.photo, 's')}
            alt=""
            loading="lazy"
            decoding="async"
            {...smallSize(cover.photo)}
          />
        ) : (
          <span className="gallery-card__empty" aria-hidden="true" />
        )}
        <span className="gallery-card__title">{title}</span>
      </a>
      <span className="gallery-card__meta">{meta}</span>
    </li>
  );
}

function Years({ items }: { items: GalleryItem[] }) {
  useTitle('Galerías');
  const years = groupByYear(items);
  return (
    <>
      <h1>Galerías</h1>
      <p>Fotos de las competiciones y actividades de la AMS, solo para socios y socias.</p>
      {years.length === 0 ? (
        <p>Todavía no hay galerías publicadas.</p>
      ) : (
        <ul className="gallery-cards" aria-label="Años">
          {years.map((group) => (
            <Card
              key={group.year}
              href={yearHref(group.year)}
              title={String(group.year)}
              meta={galleryCountText(group.galleries.length)}
              cover={
                group.cover
                  ? { year: group.year, slug: group.cover.gallery.slug, photo: group.cover.photo }
                  : null
              }
            />
          ))}
        </ul>
      )}
    </>
  );
}

function Year({ year, items }: { year: number; items: GalleryItem[] }) {
  useTitle(`Galerías ${year}`);
  const galleries = items.filter((g) => g.year === year);
  if (galleries.length === 0) return <NotFound />;
  return (
    <>
      <Crumbs trail={[{ label: String(year) }]} />
      <h1>Galerías {year}</h1>
      <ul className="gallery-cards" aria-label={`Galerías de ${year}`}>
        {galleries.map((g) => (
          <Card
            key={g.slug}
            href={galleryHref(g.year, g.slug)}
            title={g.title}
            meta={[
              formatDay(g.date),
              photoCountText(g.photos),
              g.photographers > 0 ? photographerCountText(g.photographers) : null,
            ]
              .filter(Boolean)
              .join(' · ')}
            cover={g.cover ? { year: g.year, slug: g.slug, photo: g.cover } : null}
          />
        ))}
      </ul>
    </>
  );
}

function Gallery({ gallery }: { gallery: GalleryDetail }) {
  useTitle(gallery.title);
  const loose = photosOf(gallery, null);
  return (
    <>
      <Crumbs
        trail={[
          { label: String(gallery.year), href: yearHref(gallery.year) },
          { label: gallery.title },
        ]}
      />
      <h1>{gallery.title}</h1>
      <p className="muted">
        {formatDay(gallery.date)} · {photoCountText(gallery.photos.length)}
      </p>
      {gallery.photos.length === 0 ? (
        // Published but nothing visible yet (photos not uploaded or all hidden): the list leaves it out, a direct link says so.
        <Alert kind="info">
          <p>Todavía no hay fotos en esta galería.</p>
          <p>
            <a href="/galerias">Ver todas las galerías</a>
          </p>
        </Alert>
      ) : null}
      {gallery.description ? <p className="gallery-description">{gallery.description}</p> : null}
      {gallery.photographers.length > 0 ? (
        <>
          <h2>Fotógrafos</h2>
          <ul className="gallery-cards" aria-label="Fotógrafos">
            {gallery.photographers.map((p) => {
              const first = photosOf(gallery, p.slug)[0];
              return (
                <Card
                  key={p.slug}
                  href={photographerHref(gallery.year, gallery.slug, p.slug)}
                  title={p.name}
                  meta={photoCountText(p.photos)}
                  cover={first ? { year: gallery.year, slug: gallery.slug, photo: first } : null}
                />
              );
            })}
          </ul>
        </>
      ) : null}
      {loose.length > 0 ? (
        <>
          {gallery.photographers.length > 0 ? <h2>Más fotos</h2> : null}
          <PhotoGrid gallery={gallery} photos={loose} />
        </>
      ) : null}
    </>
  );
}

function PhotographerView({ gallery, slug }: { gallery: GalleryDetail; slug: string }) {
  const photographer = gallery.photographers.find((p) => p.slug === slug);
  useTitle(photographer ? `${photographer.name} · ${gallery.title}` : 'Galería no encontrada');
  if (!photographer) return <NotFound />;
  return (
    <>
      <Crumbs
        trail={[
          { label: String(gallery.year), href: yearHref(gallery.year) },
          { label: gallery.title, href: galleryHref(gallery.year, gallery.slug) },
          { label: photographer.name },
        ]}
      />
      <h1>{gallery.title}</h1>
      <p className="muted">
        Fotos de {photographer.name} · {formatDay(gallery.date)} ·{' '}
        {photoCountText(photographer.photos)}
      </p>
      <PhotoGrid gallery={gallery} photos={photosOf(gallery, slug)} />
    </>
  );
}

function PhotoGrid({ gallery, photos }: { gallery: GalleryDetail; photos: GalleryPhoto[] }) {
  const [open, setOpen] = useState<number | null>(null);
  return (
    <>
      <ul className="gallery-grid" aria-label="Fotos">
        {photos.map((photo, index) => (
          <li key={photo.id}>
            <button
              type="button"
              onClick={() => setOpen(index)}
              aria-label={`Ver la foto ${index + 1} de ${photos.length}`}
            >
              <img
                src={photoUrl(gallery.year, gallery.slug, photo, 's')}
                alt=""
                loading="lazy"
                decoding="async"
                {...smallSize(photo)}
              />
            </button>
          </li>
        ))}
      </ul>
      {open !== null ? (
        <Viewer
          gallery={gallery}
          photos={photos}
          index={open}
          onIndex={setOpen}
          onClose={() => setOpen(null)}
        />
      ) : null}
    </>
  );
}

function Viewer({
  gallery,
  photos,
  index,
  onIndex,
  onClose,
}: {
  gallery: GalleryDetail;
  photos: GalleryPhoto[];
  index: number;
  onIndex: (index: number) => void;
  onClose: () => void;
}) {
  const dialog = useRef<HTMLDialogElement>(null);
  const count = photos.length;
  const photo = photos[index]!;
  const go = useCallback(
    (delta: -1 | 1) => onIndex(stepIndex(index, delta, count)),
    [index, count, onIndex],
  );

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
      <img
        src={photoUrl(gallery.year, gallery.slug, photo, 'l')}
        alt={`Foto ${index + 1} de ${count} de ${gallery.title}`}
        width={photo.width}
        height={photo.height}
      />
      <div className="gallery-viewer__bar">
        <button
          type="button"
          className="btn-button btn-button--secondary"
          onClick={() => go(-1)}
          disabled={count < 2}
        >
          ← Anterior
        </button>
        <span aria-live="polite">
          {index + 1} / {count}
        </span>
        <button
          type="button"
          className="btn-button btn-button--secondary"
          onClick={() => go(1)}
          disabled={count < 2}
        >
          Siguiente →
        </button>
        <button type="button" className="btn-button" onClick={() => dialog.current?.close()}>
          Cerrar
        </button>
      </div>
    </dialog>
  );
}
