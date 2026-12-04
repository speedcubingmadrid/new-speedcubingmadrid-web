import { useEffect, useState } from 'react';
import '../../styles/forms.css';
import { http } from '../../lib/client/http';
import {
  COMPLETE_PROFILE_PATH,
  needsAttention,
  pendingSteps,
  STEP_LABELS,
} from '../../lib/client/profile-steps';
import type { Consent, Me, Profile } from '../../lib/client/types';

/**
 * Non-modal reminder shown on every tab of `/cuenta` while the profile is incomplete (or the keep/delete decision at 18
 * is pending). It fails silently: the panels below report their own load errors.
 */
export default function ProfileAlert({ me, refreshKey = 0 }: { me: Me; refreshKey?: number }) {
  const [state, setState] = useState<{ profile: Profile; consents: Consent[] } | null>(null);

  useEffect(() => {
    let cancelled = false;
    void Promise.all([
      http.get<Profile>('/api/me/profile'),
      http.get<Consent[]>('/api/me/consents'),
    ]).then(
      ([profile, consents]) => {
        if (!cancelled) setState({ profile, consents });
      },
      () => undefined,
    );
    return () => {
      cancelled = true;
    };
  }, [refreshKey]);

  if (!state || !needsAttention(state.profile)) return null;
  const steps = pendingSteps(me, state.profile, state.consents);

  return (
    <div className="alert profile-alert" role="status">
      <p>
        <strong>Completa tu perfil.</strong> Te falta información para poder hacerte socio:
      </p>
      {steps.length > 0 && (
        <ul>
          {steps.map((s) => (
            <li key={s}>{STEP_LABELS[s]}</li>
          ))}
        </ul>
      )}
      <p>
        <a className="btn" href={COMPLETE_PROFILE_PATH}>
          Completar perfil
        </a>
      </p>
    </div>
  );
}
