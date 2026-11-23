import { useState } from 'react';
import { Alert } from '../ui';
import { describeRequestError } from '../../lib/client/errors';
import { http } from '../../lib/client/http';
import {
  formatDay,
  formatMoney,
  GUARDIAN_PAYER_NOTICE,
  joinButtonLabel,
  PAYMENT_STATUS_LABELS,
  periodLine,
  stateLabel,
  type MembershipInfo,
} from '../../lib/client/membership';
import { handleUnauthorized, useResource } from './hooks';

export default function MembershipPanel() {
  const resource = useResource<MembershipInfo>('/api/me/membership');
  const [busy, setBusy] = useState(false);
  const [banner, setBanner] = useState<string | null>(null);

  const manage = async () => {
    setBanner(null);
    setBusy(true);
    try {
      const { url } = await http.post<{ url: string }>('/api/membership/portal');
      window.location.assign(url);
      return;
    } catch (error) {
      if (!handleUnauthorized(error)) setBanner(describeRequestError(error));
    }
    setBusy(false);
  };

  if (resource.error) {
    return (
      <section className="account-section" aria-labelledby="socio-title">
        <h2 id="socio-title">Socio</h2>
        <Alert kind="error">{resource.error}</Alert>
      </section>
    );
  }
  const info = resource.data;
  if (!info) return <p role="status">Cargando tu cuota…</p>;

  const joinLabel = joinButtonLabel(info);
  const period = periodLine(info);

  return (
    <section className="account-section" aria-labelledby="socio-title">
      <h2 id="socio-title">Socio</h2>
      {banner && <Alert kind="error">{banner}</Alert>}
      <p>
        Estado: <strong>{stateLabel(info.state)}</strong>
      </p>
      {info.historicalSince && <p>Socio desde {formatDay(info.historicalSince)}.</p>}
      {period && <p>{period}.</p>}
      {info.paymentInGuardianName && info.canManagePayment && (
        <Alert kind="info">{GUARDIAN_PAYER_NOTICE}</Alert>
      )}
      {info.state === 'payment_pending' && (
        <Alert kind="error">
          No hemos podido cobrar tu renovación. Actualiza tu método de pago con &quot;Gestionar
          pago&quot; para no perder tu cuota.
        </Alert>
      )}
      {info.state === 'registered' && (
        <p>Aún no eres socio. La cuota es de 10 € al año y se paga con tarjeta.</p>
      )}
      {info.state === 'payment_started' && <p>Empezaste el pago pero no llegó a completarse.</p>}
      {info.state === 'expired' && <p>Tu cuota ha caducado. Puedes volver a hacerte socio.</p>}

      <p className="form-actions">
        {joinLabel && (
          <a className="btn" href="/hazte-socio">
            {joinLabel}
          </a>
        )}
        {info.canManagePayment && (
          <button type="button" className="btn-button" disabled={busy} onClick={manage}>
            {busy ? 'Abriendo…' : 'Gestionar pago'}
          </button>
        )}
      </p>

      <h3>Recibos</h3>
      {info.payments.length === 0 ? (
        <p>Todavía no hay pagos.</p>
      ) : (
        <table>
          <thead>
            <tr>
              <th scope="col">Fecha</th>
              <th scope="col">Importe</th>
              <th scope="col">Estado</th>
              <th scope="col">Recibo</th>
            </tr>
          </thead>
          <tbody>
            {info.payments.map((p) => (
              <tr key={`${p.paidAt}-${p.amount}`}>
                <td>{formatDay(p.paidAt)}</td>
                <td>
                  {formatMoney(p.amount, p.currency)}
                  {p.refundedAmount > 0 && (
                    <small> (reembolsado {formatMoney(p.refundedAmount, p.currency)})</small>
                  )}
                </td>
                <td>{PAYMENT_STATUS_LABELS[p.status] ?? p.status}</td>
                <td>
                  {p.receiptUrl ? (
                    <a href={p.receiptUrl} rel="noopener noreferrer" target="_blank">
                      Ver recibo
                    </a>
                  ) : (
                    '—'
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}
