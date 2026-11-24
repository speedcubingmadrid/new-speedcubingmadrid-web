import { useRef, useState } from 'react';
import '../../styles/forms.css';
import { Alert } from '../ui';
import { describeRequestError } from '../../lib/client/errors';
import { http } from '../../lib/client/http';
import {
  EXPORT_JSON_URL,
  EXPORT_PDF_URL,
  REASON_MAX,
  cleanReason,
  openRequestNotice,
  type DeletionRequestStatus,
} from '../../lib/client/privacy';
import { handleUnauthorized, useResource } from './hooks';

/** "Exportar y borrar mis datos": downloads (JSON and PDF) and the deletion request that the board answers. */
export default function DataRights() {
  const request = useResource<DeletionRequestStatus>('/api/me/deletion-request');
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const dialog = useRef<HTMLDialogElement>(null);

  const notice = openRequestNotice(request.data);

  const send = async () => {
    const clean = cleanReason(reason);
    if (clean === null) {
      setError(`El motivo no puede superar los ${REASON_MAX} caracteres.`);
      return;
    }
    setError(null);
    setBusy(true);
    try {
      request.setData(
        await http.post<DeletionRequestStatus>('/api/me/deletion-request', { reason: clean }),
      );
      setReason('');
      dialog.current?.close();
    } catch (e) {
      if (!handleUnauthorized(e)) {
        setError(describeRequestError(e));
        await request.reload();
      }
    } finally {
      setBusy(false);
    }
  };

  return (
    <div>
      <h3>Exportar y borrar mis datos</h3>
      <p>
        Puedes descargar una copia de todos los datos personales que la web guarda sobre ti (cuenta,
        perfil, consentimientos, pagos, sesiones y metadatos de los correos que te enviamos). No
        incluye contraseñas.
      </p>
      <p>
        <a className="btn-button btn-button--secondary" href={EXPORT_JSON_URL} download>
          Descargar mis datos (JSON)
        </a>{' '}
        <a className="btn-button btn-button--secondary" href={EXPORT_PDF_URL} download>
          Descargar mis datos (PDF)
        </a>
      </p>

      <h4>Borrar mi cuenta</h4>
      {request.error && <Alert kind="error">{request.error}</Alert>}
      {notice ? (
        <Alert kind="info">{notice}</Alert>
      ) : (
        <>
          <p>
            Puedes pedir que borremos tu cuenta y tus datos. La junta revisa la solicitud (si eres
            socio o socia, primero hay que dar de baja tu cuota) y te responde por correo. Algunos
            datos de pagos se conservan sin tus datos personales mientras la ley lo exija.
          </p>
          <p>
            <button
              type="button"
              className="btn-button btn-button--danger"
              disabled={busy || request.loading}
              onClick={() => dialog.current?.showModal()}
            >
              Solicitar el borrado de mis datos
            </button>
          </p>
        </>
      )}
      <dialog ref={dialog} aria-labelledby="delete-title" className="confirm-dialog">
        <h2 id="delete-title">¿Pedir el borrado de tus datos?</h2>
        <p>
          Enviaremos tu solicitud a la junta. Todavía no se borra nada: te escribiremos cuando se
          resuelva.
        </p>
        <p>
          <label htmlFor="delete-reason">Motivo (opcional)</label>
          <textarea
            id="delete-reason"
            rows={3}
            maxLength={REASON_MAX}
            value={reason}
            onChange={(e) => setReason(e.target.value)}
          />
        </p>
        {error && <Alert kind="error">{error}</Alert>}
        <p className="confirm-dialog__actions">
          <button
            type="button"
            className="btn-button btn-button--danger"
            disabled={busy}
            onClick={() => void send()}
          >
            {busy ? 'Enviando…' : 'Enviar solicitud'}
          </button>
          <button
            type="button"
            className="btn-button btn-button--secondary"
            disabled={busy}
            onClick={() => dialog.current?.close()}
          >
            Cancelar
          </button>
        </p>
      </dialog>
    </div>
  );
}
