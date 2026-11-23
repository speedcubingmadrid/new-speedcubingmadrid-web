import { useEffect, useState } from 'react';
import { Alert } from '../ui';
import '../../styles/forms.css';
import { pendingSteps, STEP_LABELS, type StepId } from '../../lib/client/profile-steps';
import { clearStep, saveStep, takeStep } from '../../lib/client/step-restore';
import type { Consent, Me, Profile } from '../../lib/client/types';
import ConsentsForm from './ConsentsForm';
import { useResource } from './hooks';
import { GuardianDecision, GuardianForm, ProfileForm } from './ProfileForms';

const PATH = '/cuenta/completar';

/** Guides the user through what is still missing. The active step survives a login round trip (sessionStorage). */
export default function CompleteProfile() {
  const me = useResource<Me>('/api/me');
  const profile = useResource<Profile>('/api/me/profile');
  const consents = useResource<Consent[]>('/api/me/consents');
  const [active, setActive] = useState<StepId | null>(null);
  const [restored, setRestored] = useState<string | null>(null);

  useEffect(() => {
    setRestored(takeStep(PATH));
  }, []);

  const error = me.error ?? profile.error ?? consents.error;
  const { data: meData } = me;
  const { data: profileData } = profile;
  const { data: consentData } = consents;
  const ready = Boolean(meData && profileData && consentData);

  const steps =
    meData && profileData && consentData ? pendingSteps(meData, profileData, consentData) : [];
  const current: StepId | null =
    active && steps.includes(active)
      ? active
      : restored && (steps as string[]).includes(restored)
        ? (restored as StepId)
        : (steps[0] ?? null);

  useEffect(() => {
    if (current) saveStep(PATH, current);
    else if (ready) clearStep(PATH);
  }, [current, ready]);

  if (error) return <Alert kind="error">{error}</Alert>;
  if (!meData || !profileData || !consentData) return <p role="status">Cargando…</p>;

  const reloadAll = () => {
    setActive(null);
    setRestored(null);
    void profile.reload();
    void consents.reload();
  };

  const reloadWithMe = () => {
    void me.reload();
    reloadAll();
  };

  if (steps.length === 0) {
    return (
      <div>
        <Alert kind="success">Tu perfil está completo.</Alert>
        <p>
          <a className="btn" href="/cuenta">
            Ir a mi cuenta
          </a>
        </p>
      </div>
    );
  }

  return (
    <div className="account-section">
      <nav aria-label="Pasos pendientes">
        <ol>
          {steps.map((s) => (
            <li key={s} aria-current={s === current ? 'step' : undefined}>
              {s === current ? (
                <strong>{STEP_LABELS[s]}</strong>
              ) : (
                <button
                  type="button"
                  className="btn-button btn-button--secondary"
                  onClick={() => setActive(s)}
                >
                  {STEP_LABELS[s]}
                </button>
              )}
            </li>
          ))}
        </ol>
      </nav>

      {current === 'profile' && <ProfileForm profile={profileData} onSaved={reloadWithMe} />}
      {current === 'guardian' && <GuardianForm profile={profileData} onSaved={reloadAll} />}
      {current === 'decision' && <GuardianDecision onDone={reloadAll} />}
      {current === 'consents' && <ConsentsForm onSaved={reloadAll} />}
    </div>
  );
}
