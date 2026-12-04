import { useRef, useState } from 'react';
import '../../styles/forms.css';
import { Alert } from '../ui';
import { describeRequestError } from '../../lib/client/errors';
import { clearCachedState } from '../../lib/client/header-state';
import { http } from '../../lib/client/http';
import { cancelView, formatDay, type MembershipInfo } from '../../lib/client/membership';
import { handleUnauthorized, useResource } from './hooks';

/** `/area-socios/cancelar`: cancel (at period end) or keep the automatic renewal. */
export default function CancelMembership() {
  const resource = useResource<MembershipInfo>('/api/me/membership');
  const [busy, setBusy] = useState(false);
  const [banner, setBanner] = useState<string | null>(null);
  const [done, setDone] = useState<string | null>(null);
  const dialog = useRef<HTMLDialogElement>(null);

  if (resource.error) return <Alert kind="error">{resource.error}</Alert>;
  const info = resource.data;
  if (!info) return <p role="status">Cargando tu cuota…</p>;

  const end = info.currentPeriod ? formatDay(info.currentPeriod.endsAt) : null;
  const endText = end ?? 'el final del periodo';

  const run = async (path: string, message: (end: string) => string) => {
    setBanner(null);
    setBusy(true);
    try {
      await http.post(path);
      clearCachedState();
      setDone(message(endText));
      await resource.reload();
    } catch (error) {
      if (!handleUnauthorized(error)) {
        setBanner(describeRequestError(error));
        // A stale page (state changed elsewhere): reload to show the real state next to the message.
        await resource.reload();
      }
    } finally {
      setBusy(false);
      dialog.current?.close();
    }
  };

  const view = cancelView(info);

  if (view === 'not_member') {
    return (
      <Alert kind="info">
        <p>No tienes ninguna cuota de socio activa, así que no hay nada que cancelar.</p>
        <p>
          <a className="btn" href="/hazte-socio">
            Hazte socio
          </a>
        </p>
      </Alert>
    );
  }

  return (
    <div>
      {banner && <Alert kind="error">{banner}</Alert>}
      {done && <Alert kind="success">{done}</Alert>}
      {view === 'manual' && (
        <p>
          Tu cuota se pagó por otro medio, así que no hay una suscripción automática que cancelar
          desde aquí. Para darte de baja, escribe a la junta desde <a href="/contacto">Contacto</a>.
        </p>
      )}
      {view === 'scheduled' && (
        <>
          <p>
            Tu baja está programada para el <strong>{endText}</strong>. Hasta entonces sigues siendo
            socio o socia y no se te volverá a cobrar.
          </p>
          <p>¿Has cambiado de idea? Puedes mantener tu cuota y se renovará con normalidad.</p>
          <p>
            <button
              type="button"
              className="btn-button"
              disabled={busy}
              onClick={() =>
                run(
                  '/api/membership/reactivate',
                  () => 'Listo: tu cuota se mantiene y se renovará automáticamente.',
                )
              }
            >
              {busy ? 'Guardando…' : 'Mantener mi cuota'}
            </button>
          </p>
        </>
      )}
      {view === 'cancellable' && (
        <>
          <p>
            Si cancelas, <strong>seguirás siendo socio o socia hasta el {endText}</strong> y no se
            te volverá a cobrar. Podrás cambiar de idea antes de esa fecha desde esta misma página.
          </p>
          <p>
            <button
              type="button"
              className="btn-button btn-button--danger"
              disabled={busy}
              onClick={() => dialog.current?.showModal()}
            >
              Cancelar mi suscripción
            </button>
          </p>
          <dialog ref={dialog} aria-labelledby="cancel-title" className="confirm-dialog">
            <h2 id="cancel-title">¿Cancelar tu suscripción?</h2>
            <p>
              Seguirás siendo socio o socia hasta el {endText}. Después no se renovará ni se te
              cobrará de nuevo.
            </p>
            <p className="confirm-dialog__actions">
              <button
                type="button"
                className="btn-button btn-button--danger"
                disabled={busy}
                onClick={() =>
                  run(
                    '/api/membership/cancel',
                    (e) =>
                      `Tu baja queda programada: seguirás siendo socio o socia hasta el ${e}. Te hemos enviado un correo de confirmación.`,
                  )
                }
              >
                {busy ? 'Cancelando…' : 'Sí, cancelar'}
              </button>
              <button
                type="button"
                className="btn-button btn-button--secondary"
                disabled={busy}
                onClick={() => dialog.current?.close()}
              >
                No, volver
              </button>
            </p>
          </dialog>
        </>
      )}
    </div>
  );
}
