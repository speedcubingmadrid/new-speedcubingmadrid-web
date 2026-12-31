// "Mi cuenta → Liga → División Familiares": ask to join or leave, see the pending request or the board's answer.
// docs/functional/league.md "Familiares requests".
import { useRef, useState } from 'react';
import '../../styles/forms.css';
import { Alert } from '../ui';
import { describeRequestError } from '../../lib/client/errors';
import { http } from '../../lib/client/http';
import { formatDate } from '../../lib/members';
import {
  FAMILY_COMMENT_MAX,
  familyBlockedText,
  familyIntro,
  familyRequestText,
  type MyFamily,
} from '../../lib/client/my-league';
import { handleUnauthorized } from './hooks';

const PATH = '/api/me/league/family-request';

export default function FamilyRequest({ family, onChange }: { family: MyFamily; onChange: () => Promise<void> }) {
  const [comment, setComment] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const dialog = useRef<HTMLDialogElement>(null);
  const kind = family.inFamily ? 'leave' : 'join';
  const blocked = familyBlockedText(family.blocked);

  const run = async (action: () => Promise<unknown>, done?: () => void) => {
    setError(null);
    setBusy(true);
    try {
      await action();
      done?.();
      await onChange();
    } catch (e) {
      if (!handleUnauthorized(e)) setError(describeRequestError(e));
    } finally {
      setBusy(false);
    }
  };

  const send = () =>
    run(
      () => http.post(PATH, { kind, comment: comment.trim() || null }),
      () => {
        setComment('');
        dialog.current?.close();
      },
    );

  return (
    <section aria-labelledby="familiares-title">
      <h3 id="familiares-title">División Familiares</h3>
      <p>{familyIntro(family)}</p>
      {family.pending ? (
        <>
          <Alert kind="info">{familyRequestText(family.pending, formatDate)}</Alert>
          <p>
            <button
              type="button"
              className="btn-button btn-button--secondary"
              disabled={busy}
              onClick={() => void run(() => http.del(PATH))}
            >
              {busy ? 'Retirando…' : 'Retirar la solicitud'}
            </button>
          </p>
        </>
      ) : (
        <>
          {family.last && <p>{familyRequestText(family.last, formatDate)}</p>}
          {blocked ? (
            <p>{blocked}</p>
          ) : (
            <p>
              <button
                type="button"
                className="btn-button btn-button--secondary"
                disabled={busy}
                onClick={() => dialog.current?.showModal()}
              >
                {family.inFamily ? 'Pedir salir de Familiares' : 'Pedir entrar en Familiares'}
              </button>
            </p>
          )}
        </>
      )}
      {error && !dialog.current?.open && <Alert kind="error">{error}</Alert>}
      <dialog ref={dialog} aria-labelledby="familiares-dialog-title" className="confirm-dialog">
        <h2 id="familiares-dialog-title">
          {family.inFamily ? '¿Pedir salir de la División Familiares?' : '¿Pedir entrar en la División Familiares?'}
        </h2>
        <p>
          {family.inFamily
            ? 'Si la junta lo aprueba, volverás a la Liga normal en la división que te corresponda, desde la temporada que decida.'
            : 'Si la junta lo aprueba, entrarás en Familiares desde la temporada que decida. Si ya tienes puntos en la Liga normal de esa temporada, los perderás.'}
        </p>
        <p>
          <label htmlFor="familiares-comment">
            {family.inFamily ? 'Comentario (opcional)' : 'Comentario (opcional): ¿de quién eres familiar?'}
          </label>
          <textarea
            id="familiares-comment"
            rows={3}
            maxLength={FAMILY_COMMENT_MAX}
            value={comment}
            onChange={(e) => setComment(e.target.value)}
          />
        </p>
        {error && <Alert kind="error">{error}</Alert>}
        <p className="confirm-dialog__actions">
          <button type="button" className="btn-button" disabled={busy} onClick={() => void send()}>
            {busy ? 'Enviando…' : 'Enviar solicitud'}
          </button>
          <button
            type="button"
            className="btn-button btn-button--secondary"
            disabled={busy}
            onClick={() => {
              setError(null);
              dialog.current?.close();
            }}
          >
            Cancelar
          </button>
        </p>
      </dialog>
    </section>
  );
}
