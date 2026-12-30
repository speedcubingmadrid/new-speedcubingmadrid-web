// Hazte socio for a child (guardianships): the guardian presses "Hacerle socio" in Mi cuenta > Hijos y tutores, the
// session moves to the child's account (acting as it) and the wizard loads for that account: the fee and the Liga are the
// child's, the guardian fills the data and consents and pays. On the own account the wizard is always for oneself.
import { useState } from 'react';
import { Alert } from '../ui';
import { handleUnauthorized } from '../account/hooks';
import { describeRequestError } from '../../lib/client/errors';
import { fullName, guardianError, switchAccount } from '../../lib/client/guardians';
import { ApiRequestError } from '../../lib/client/http';
import type { Me } from '../../lib/client/types';

/** Where "Volver a mi cuenta" leads: the list of children. */
const CHILDREN_TAB = '/cuenta?tab=hijos';

/** Shown on top of the wizard while acting on a child: whose membership this is, and the way back. */
export function JoinActingNotice({ me }: { me: Me }) {
  const [error, setError] = useState<string | null>(null);
  const back = async () => {
    setError(null);
    try {
      await switchAccount(null, CHILDREN_TAB);
    } catch (e) {
      if (!handleUnauthorized(e)) {
        setError(
          e instanceof ApiRequestError
            ? guardianError(e.code, describeRequestError(e))
            : describeRequestError(e),
        );
      }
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
          Volver a mi cuenta
        </button>
      </p>
      {error && <Alert kind="error">{error}</Alert>}
    </div>
  );
}
