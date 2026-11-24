import { useEffect, useState, type ReactNode } from 'react';
import { Alert } from '../ui';
import { describeRequestError, ERROR_MESSAGES } from '../../lib/client/errors';
import { formatDateTime } from '../../lib/client/format';
import { ApiRequestError, http } from '../../lib/client/http';
import { parseMarkdown, type Block, type Inline } from '../../lib/client/mini-markdown';
import type { Consent, ConsentType } from '../../lib/client/types';
import { handleUnauthorized, useResource } from './hooks';

export const TITLES: Record<ConsentType, string> = {
  data_processing: 'Tratamiento de datos',
  telegram: 'Grupo de Telegram de socios',
  photos: 'Fotos y vídeos',
  publish_data: 'Publicación de datos',
  newsletter: 'Comunicaciones',
};

function renderInlines(inlines: Inline[]): ReactNode[] {
  return inlines.map((inline, i) => {
    switch (inline.kind) {
      case 'strong':
        return <strong key={i}>{inline.text}</strong>;
      case 'em':
        return <em key={i}>{inline.text}</em>;
      case 'link':
        return (
          <a key={i} href={inline.href} rel="noopener noreferrer">
            {inline.text}
          </a>
        );
      default:
        return inline.text;
    }
  });
}

/** Renders the parsed Markdown as React elements (no HTML injection). */
export function ConsentText({ text }: { text: string }) {
  const blocks: Block[] = parseMarkdown(text);
  return (
    <div className="prose">
      {blocks.map((block, i) => {
        if (block.kind === 'heading') {
          const Tag = block.level === 3 ? 'h4' : 'h5';
          return <Tag key={i}>{renderInlines(block.inlines)}</Tag>;
        }
        if (block.kind === 'list') {
          return (
            <ul key={i}>
              {block.items.map((item, j) => (
                <li key={j}>{renderInlines(item)}</li>
              ))}
            </ul>
          );
        }
        return <p key={i}>{renderInlines(block.inlines)}</p>;
      })}
    </div>
  );
}

export default function ConsentsForm({ onSaved }: { onSaved?: () => void }) {
  const resource = useResource<Consent[]>('/api/me/consents');
  const [values, setValues] = useState<Partial<Record<ConsentType, boolean>>>({});
  const [busy, setBusy] = useState(false);
  const [banner, setBanner] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);

  useEffect(() => {
    if (!resource.data) return;
    const next: Partial<Record<ConsentType, boolean>> = {};
    for (const c of resource.data) next[c.type] = c.granted === true;
    setValues(next);
  }, [resource.data]);

  const save = async () => {
    if (!resource.data) return;
    setBanner(null);
    setSaved(false);
    setBusy(true);
    try {
      await http.put('/api/me/consents', {
        consents: resource.data
          .filter((c) => c.editableByUser)
          .map((c) => ({
            type: c.type,
            granted: values[c.type] === true,
            textVersion: c.textVersion,
          })),
      });
      setSaved(true);
      await resource.reload();
      onSaved?.();
    } catch (error) {
      if (handleUnauthorized(error)) return;
      if (error instanceof ApiRequestError && error.code === 'text_version_stale') {
        await resource.reload(); // new texts: the user must read them again
        setBanner(ERROR_MESSAGES.text_version_stale!);
      } else {
        setBanner(describeRequestError(error));
      }
    } finally {
      setBusy(false);
    }
  };

  if (resource.error) return <Alert kind="error">{resource.error}</Alert>;
  if (!resource.data) return <p role="status">Cargando consentimientos…</p>;

  return (
    <div className="account-section">
      {banner && <Alert kind="error">{banner}</Alert>}
      {saved && <Alert kind="success">Consentimientos guardados.</Alert>}
      {resource.data.map((c) => {
        const id = `consent-${c.type}`;
        return (
          <fieldset key={c.type} className="consent">
            <legend>
              {TITLES[c.type]} {c.required && <small>(obligatorio)</small>}
            </legend>
            <details>
              <summary>Leer el texto (versión {c.textVersion})</summary>
              <ConsentText text={c.text} />
            </details>
            {c.editableByUser ? (
              <p>
                <input
                  id={id}
                  type="checkbox"
                  checked={values[c.type] === true}
                  onChange={(e) => setValues((v) => ({ ...v, [c.type]: e.target.checked }))}
                />{' '}
                <label htmlFor={id}>Acepto</label>
              </p>
            ) : (
              <p>
                <strong>Tu tutor/a debe dar este consentimiento.</strong>{' '}
                {c.granted === true && 'Estado: concedido.'}
                {c.granted === false && 'Estado: no concedido.'}
              </p>
            )}
            {c.givenAt && (
              <small>
                Última respuesta: {formatDateTime(c.givenAt)}
                {c.givenByGuardian && ' (dada por tu tutor/a)'}
              </small>
            )}
          </fieldset>
        );
      })}
      {resource.data.some((c) => c.editableByUser) && (
        <p>
          <button type="button" className="btn-button" disabled={busy} onClick={save}>
            {busy ? 'Guardando…' : 'Guardar consentimientos'}
          </button>
        </p>
      )}
    </div>
  );
}
