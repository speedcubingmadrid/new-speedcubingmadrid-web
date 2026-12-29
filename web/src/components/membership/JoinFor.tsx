// Hazte socio > "¿Para quién?" (guardianships, phase 1b): a signed-in adult chooses "Para mí" or "Para un hijo". For a
// child the session moves to the child's account (acting as it) and the wizard reloads for that account: the fee and the
// Liga are the child's, the guardian fills the data and consents and pays.
import { useState } from 'react';
import { Alert } from '../ui';
import { AddChildForm } from '../account/GuardiansPanel';
import { handleUnauthorized, useResource } from '../account/hooks';
import { describeRequestError } from '../../lib/client/errors';
import {
  ageLabel,
  fullName,
  guardianError,
  switchAccount,
  type WardsResponse,
} from '../../lib/client/guardians';
import { ApiRequestError } from '../../lib/client/http';
import type { Me } from '../../lib/client/types';

export const JOIN_PATH = '/hazte-socio';

export type JoinTarget = 'me' | 'child';

function errorText(error: unknown): string {
  return error instanceof ApiRequestError
    ? guardianError(error.code, describeRequestError(error))
    : describeRequestError(error);
}

/** The two radio buttons. Shown to a signed-in person on its own account. */
export function JoinForChooser({
  value,
  onChange,
}: {
  value: JoinTarget;
  onChange: (value: JoinTarget) => void;
}) {
  return (
    <fieldset className="form" data-testid="join-for">
      <legend>¿Para quién es la cuota?</legend>
      <label>
        <input
          type="radio"
          name="join-for"
          value="me"
          checked={value === 'me'}
          onChange={() => onChange('me')}
        />{' '}
        Para mí
      </label>
      <label>
        <input
          type="radio"
          name="join-for"
          value="child"
          checked={value === 'child'}
          onChange={() => onChange('child')}
        />{' '}
        Para un hijo o hija
      </label>
    </fieldset>
  );
}

/** "Para un hijo": pick one of the children or create its account, then continue in its account. */
export function ChildPicker() {
  const wards = useResource<WardsResponse>('/api/me/wards');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const choose = async (accountId: string) => {
    setError(null);
    setBusy(true);
    try {
      await switchAccount(accountId, JOIN_PATH);
    } catch (e) {
      setBusy(false);
      if (!handleUnauthorized(e)) setError(errorText(e));
    }
  };

  if (wards.error) return <Alert kind="error">{wards.error}</Alert>;
  if (!wards.data) return <p role="status">Cargando…</p>;
  const children = wards.data.wards;

  return (
    <section aria-labelledby="join-child-title">
      <h2 id="join-child-title">Hacer socio a tu hijo o hija</h2>
      <p>
        La cuota y la Liga serán de la cuenta de tu hijo; tú rellenas sus datos, das los
        consentimientos y pagas.
      </p>
      {error && <Alert kind="error">{error}</Alert>}
      {children.length > 0 && (
        <>
          <h3>Tus hijos</h3>
          <ul className="session-list">
            {children.map((child) => (
              <li key={child.accountId}>
                <strong>{fullName(child)}</strong>
                {ageLabel(child.age) ? ` (${ageLabel(child.age)})` : ''}{' '}
                <button
                  type="button"
                  className="btn-button"
                  disabled={busy}
                  onClick={() => void choose(child.accountId)}
                >
                  Continuar con {child.firstName}
                </button>
              </li>
            ))}
          </ul>
        </>
      )}
      <AddChildForm
        title={children.length > 0 ? 'O añade otro hijo' : 'Añade a tu hijo o hija'}
        intro="Creamos su cuenta, que gestionarás desde la tuya (más adelante podrás darle acceso propio). Después sigues con sus datos y el pago."
        submitLabel="Crear su cuenta y continuar"
        onAdded={choose}
      />
    </section>
  );
}

/** Shown on top of the wizard while acting on a child: whose membership this is, and the way back. */
export function JoinActingNotice({ me }: { me: Me }) {
  const [error, setError] = useState<string | null>(null);
  const back = async () => {
    setError(null);
    try {
      await switchAccount(null, JOIN_PATH);
    } catch (e) {
      if (!handleUnauthorized(e)) setError(errorText(e));
    }
  };

  return (
    <div className="acting-banner" data-testid="join-acting">
      <p>
        Estás haciendo socio a <strong>{fullName(me)}</strong>. La cuota y la Liga son de su cuenta;
        pagas tú.{' '}
        <button
          type="button"
          className="btn-button btn-button--secondary"
          onClick={() => void back()}
        >
          Hacerme socio yo
        </button>
      </p>
      {error && <Alert kind="error">{error}</Alert>}
    </div>
  );
}
