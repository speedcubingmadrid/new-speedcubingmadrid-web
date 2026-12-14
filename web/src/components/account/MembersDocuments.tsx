import { useEffect, useState } from 'react';
import { Alert } from '../ui';
import { ApiRequestError } from '../../lib/client/http';
import { describeRequestError } from '../../lib/client/errors';
import {
  formatDay,
  formatFileSize,
  groupDocuments,
  type MemberDocument,
  type MemberLink,
} from '../../lib/client/membership';
import { http } from '../../lib/client/http';
import { handleUnauthorized } from './hooks';

type View =
  | { kind: 'loading' }
  | { kind: 'ready'; items: MemberDocument[]; links: MemberLink[] }
  | { kind: 'not_member' }
  | { kind: 'error'; message: string };

/**
 * Members-only documents. The shell holds nothing personal: the API answers 401 (-> login) or 403 `members_only`
 * (-> invitation to join); the file links are plain downloads that the API protects with the same check. The Google Drive links
 * (D-068) come in the same answer, so they are never in the page for non-members.
 */
export default function MembersDocuments() {
  const [view, setView] = useState<View>({ kind: 'loading' });

  useEffect(() => {
    const controller = new AbortController();
    http
      .get<{ items: MemberDocument[]; links?: MemberLink[] }>('/api/members/documents', {
        signal: controller.signal,
      })
      .then((data) => setView({ kind: 'ready', items: data.items, links: data.links ?? [] }))
      .catch((error: unknown) => {
        if (controller.signal.aborted || handleUnauthorized(error)) return;
        if (error instanceof ApiRequestError && error.status === 403) {
          setView({ kind: 'not_member' });
        } else {
          setView({ kind: 'error', message: describeRequestError(error) });
        }
      });
    return () => controller.abort();
  }, []);

  if (view.kind === 'loading') return <p role="status">Cargando los documentos…</p>;
  if (view.kind === 'error') return <Alert kind="error">{view.message}</Alert>;
  if (view.kind === 'not_member') {
    return (
      <Alert kind="info">
        <p>Esta sección es solo para socios y socias.</p>
        <p>
          <a className="btn" href="/hazte-socio">
            Hazte socio
          </a>
        </p>
      </Alert>
    );
  }

  const groups = groupDocuments(view.items, view.links);
  if (groups.length === 0) return <p>Todavía no hay documentos publicados.</p>;
  return (
    <div>
      {groups.map((group) => (
        <section key={group.id} aria-labelledby={`docs-${group.id}`}>
          <h2 id={`docs-${group.id}`}>{group.label}</h2>
          <ul>
            {group.links.map((link) => (
              <li key={link.id}>
                <a href={link.url} target="_blank" rel="noopener noreferrer">
                  {link.title}
                </a>{' '}
                <span className="muted">(carpeta de Google Drive, se abre en otra pestaña)</span>
              </li>
            ))}
            {group.items.map((doc) => (
              <li key={doc.id}>
                <a href={`/api/members/documents/${encodeURIComponent(doc.id)}/file`}>
                  {doc.title}
                </a>{' '}
                <span className="muted">
                  ({formatDay(doc.date)} · {formatFileSize(doc.size)})
                </span>
              </li>
            ))}
          </ul>
        </section>
      ))}
    </div>
  );
}
