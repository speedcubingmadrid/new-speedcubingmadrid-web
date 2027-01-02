import { Alert } from '../ui';
import { formatDay } from '../../lib/client/membership';
import { photoCountText, photoUrl, smallSize, type GalleryItem } from '../../lib/client/galleries';
import { MembersOnly } from './MembersOnly';
import { useMembersResource } from './useMembersResource';

/** The published galleries, newest first, each with its cover. The shell holds nothing: the API checks the membership. */
export default function GalleryList() {
  const view = useMembersResource<GalleryItem[]>('/api/members/galleries');
  if (view.kind === 'loading') return <p role="status">Cargando las galerías…</p>;
  if (view.kind === 'error') return <Alert kind="error">{view.message}</Alert>;
  if (view.kind === 'not_member' || view.kind === 'not_found') return <MembersOnly />;
  if (view.data.length === 0) return <p>Todavía no hay galerías publicadas.</p>;
  return (
    <ul className="gallery-cards" aria-label="Galerías">
      {view.data.map((gallery) => (
        <li key={gallery.slug} className="gallery-card">
          <a href={`/galerias/${gallery.slug}`}>
            {gallery.cover ? (
              <img src={photoUrl(gallery.slug, gallery.cover, 's')} alt="" loading="lazy" decoding="async" {...smallSize(gallery.cover)} />
            ) : null}
            <span className="gallery-card__title">{gallery.title}</span>
          </a>
          <span className="gallery-card__meta">
            {formatDay(gallery.date)} · {photoCountText(gallery.photos)}
          </span>
        </li>
      ))}
    </ul>
  );
}
