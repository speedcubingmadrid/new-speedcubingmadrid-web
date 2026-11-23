import { useEffect, useState } from 'react';
import '../../styles/forms.css';
import { Alert } from '../ui';
import { clearCachedState } from '../../lib/client/header-state';
import { http } from '../../lib/client/http';
import { loginUrl } from '../../lib/client/return-url';
import {
  pollSessionStatus,
  type PollOutcome,
  type SessionStatus,
} from '../../lib/client/session-poll';

/** `/hazte-socio/gracias?session_id=...`: waits for the Stripe webhook to open the membership period. */
export default function ThankYou() {
  const [outcome, setOutcome] = useState<PollOutcome | 'missing' | null>(null);

  useEffect(() => {
    const sessionId = new URLSearchParams(window.location.search).get('session_id');
    if (!sessionId) {
      setOutcome('missing');
      return;
    }
    const controller = new AbortController();
    void pollSessionStatus({
      signal: controller.signal,
      fetchStatus: async () =>
        (
          await http.get<{ status: SessionStatus }>(
            `/api/membership/session-status?session_id=${encodeURIComponent(sessionId)}`,
          )
        ).status,
    }).then((result) => {
      if (!controller.signal.aborted) {
        if (result === 'member') clearCachedState(); // the menu must show the members' items now
        setOutcome(result);
      }
    });
    return () => controller.abort();
  }, []);

  useEffect(() => {
    if (outcome === 'unauthorized') {
      window.location.assign(loginUrl(window.location.pathname + window.location.search));
    }
  }, [outcome]);

  if (outcome === null || outcome === 'unauthorized') {
    return <p role="status">Estamos confirmando tu pago…</p>;
  }
  if (outcome === 'member') {
    return (
      <Alert kind="success">
        <p>
          <strong>¡Ya eres socio!</strong> Gracias por apoyar a la asociación.
        </p>
        <p>
          <a className="btn" href="/cuenta?tab=socio">
            Ver mi cuota y mis recibos
          </a>
        </p>
      </Alert>
    );
  }
  if (outcome === 'open' || outcome === 'expired') {
    return (
      <Alert kind="info">
        <p>El pago no se ha completado. No te hemos cobrado nada.</p>
        <p>
          <a className="btn" href="/hazte-socio?step=pago">
            Volver a intentarlo
          </a>
        </p>
      </Alert>
    );
  }
  if (outcome === 'missing' || outcome === 'not_found') {
    return (
      <Alert kind="info">
        <p>No encontramos ese pago. Mira el estado de tu cuota en Mi cuenta.</p>
        <p>
          <a href="/cuenta?tab=socio">Ir a Mi cuenta</a>
        </p>
      </Alert>
    );
  }
  return (
    <Alert kind="info">
      <p>
        <strong>Estamos confirmando el pago.</strong> Te avisaremos por correo en cuanto esté listo.
      </p>
      <p>
        <a href="/cuenta?tab=socio">Ir a Mi cuenta</a>
      </p>
    </Alert>
  );
}
