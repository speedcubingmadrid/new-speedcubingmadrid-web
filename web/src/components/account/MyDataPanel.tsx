import { Alert } from '../ui';
import type { Profile } from '../../lib/client/types';
import { useResource } from './hooks';
import DataRights from './DataRights';
import { GuardianDecision, GuardianForm, ProfileForm } from './ProfileForms';

export default function MyDataPanel() {
  const profile = useResource<Profile>('/api/me/profile');
  const p = profile.data;

  return (
    <section className="account-section" aria-labelledby="misdatos-title">
      <h2 id="misdatos-title">Mis datos</h2>
      {profile.error && <Alert kind="error">{profile.error}</Alert>}
      {!p && !profile.error && <p role="status">Cargando…</p>}
      {p && (
        <>
          {!p.profileComplete && (
            <Alert kind="info">
              Tu perfil está incompleto. <a href="/cuenta/completar">Completar perfil</a>
            </Alert>
          )}
          <ProfileForm
            key={`${p.nif}|${p.phone}`}
            profile={p}
            onSaved={() => void profile.reload()}
          />
          {p.guardianDecisionPending && <GuardianDecision onDone={() => void profile.reload()} />}
          {p.isMinor && <GuardianForm profile={p} onSaved={() => void profile.reload()} />}
          {!p.isMinor && p.guardian && !p.guardianDecisionPending && (
            <p>Conservamos los datos de tu tutor o tutora que indicaste cuando eras menor.</p>
          )}
        </>
      )}
      <DataRights />
    </section>
  );
}
