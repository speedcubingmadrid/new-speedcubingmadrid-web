import { Alert } from '../ui';
import { MY_DATA_ANCHOR } from '../../lib/client/account-tabs';
import type { Profile } from '../../lib/client/types';
import { useResource } from './hooks';
import DataRights from './DataRights';
import { GuardianDecision, GuardianForm, ProfileForm } from './ProfileForms';

/**
 * Second part of Mi cuenta > Datos (formerly the "Mis datos" tab): personal data (NIF, phone), guardian data and, on the
 * own account only, the export and erasure of one's data. While a guardian acts on a child, the profile is the child's
 * and the data rights stay with the guardian's own account.
 */
export default function MyDataPanel({ acting = false }: { acting?: boolean }) {
  const profile = useResource<Profile>('/api/me/profile');
  const p = profile.data;

  return (
    <section id={MY_DATA_ANCHOR} className="account-section" aria-label="Datos personales">
      {profile.error && <Alert kind="error">{profile.error}</Alert>}
      {!p && !profile.error && <p role="status">Cargando…</p>}
      {p && (
        <>
          {!p.profileComplete && (
            <Alert kind="info">
              {acting ? 'Su perfil está incompleto.' : 'Tu perfil está incompleto.'}{' '}
              <a href="/cuenta/completar">Completar perfil</a>
            </Alert>
          )}
          <ProfileForm
            key={`${p.nif}|${p.phone}`}
            profile={p}
            onSaved={() => void profile.reload()}
          />
          {!acting && p.guardianDecisionPending && (
            <GuardianDecision onDone={() => void profile.reload()} />
          )}
          {p.isMinor && <GuardianForm profile={p} onSaved={() => void profile.reload()} />}
          {!p.isMinor && p.guardian && !p.guardianDecisionPending && (
            <p>Conservamos los datos de tu tutor o tutora que indicaste cuando eras menor.</p>
          )}
        </>
      )}
      {!acting && <DataRights />}
    </section>
  );
}
