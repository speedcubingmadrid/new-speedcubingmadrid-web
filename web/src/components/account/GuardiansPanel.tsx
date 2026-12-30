// Mi cuenta > Hijos y tutores (phase 1b). On the own account: who tutors me, my children (enter their account) and
// "Añadir hijo". While acting on a child: its guardians, invitations to another guardian and its own access.
import { zodResolver } from '@hookform/resolvers/zod';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import type { z } from 'zod';
import { applyApiError } from '../form-utils';
import { Alert, Field, SubmitButton } from '../ui';
import { describeRequestError } from '../../lib/client/errors';
import {
  ageLabel,
  fullName,
  guardianError,
  switchAccount,
  type GuardiansResponse,
  type WardsResponse,
} from '../../lib/client/guardians';
import { ApiRequestError, http } from '../../lib/client/http';
import { addChildSchema, emailOnlySchema } from '../../lib/client/schemas';
import type { Me } from '../../lib/client/types';
import { handleUnauthorized, useResource } from './hooks';
import { WcaWardSection } from './WcaPanel';

/** Error text of a guardianship call: the known codes in Spanish, otherwise the generic description. */
function errorText(error: unknown): string {
  return error instanceof ApiRequestError
    ? guardianError(error.code, describeRequestError(error))
    : describeRequestError(error);
}

type ChildValues = z.infer<typeof addChildSchema>;
type EmailValues = z.infer<typeof emailOnlySchema>;

interface AddChildProps {
  /** Called with the new child's account id. */
  onAdded: (accountId: string) => void | Promise<void>;
  title?: string;
  intro?: string;
  submitLabel?: string;
}

/** "Añadir hijo": creates the child account (POST /api/me/wards). Also used by Hazte socio > Para un hijo. */
export function AddChildForm({
  onAdded,
  title = 'Añadir hijo',
  intro = 'Crea la cuenta de tu hijo o hija menor de 18 años. No tendrá forma de entrar por sí misma: la gestionarás desde tu cuenta, y más adelante podrás darle acceso propio.',
  submitLabel = 'Añadir hijo',
}: AddChildProps) {
  const {
    register,
    handleSubmit,
    setError,
    reset,
    formState: { errors, isSubmitting },
  } = useForm<ChildValues>({
    resolver: zodResolver(addChildSchema),
    defaultValues: { firstName: '', lastName: '', birthDate: '' },
  });
  const [banner, setBanner] = useState<string | null>(null);

  const onSubmit = handleSubmit(async (values) => {
    setBanner(null);
    try {
      const created = await http.post<{ accountId: string }>('/api/me/wards', values);
      reset();
      await onAdded(created.accountId);
    } catch (error) {
      if (handleUnauthorized(error)) return;
      if (error instanceof ApiRequestError && error.code) {
        setBanner(errorText(error));
        return;
      }
      setBanner(applyApiError(error, setError, ['firstName', 'lastName', 'birthDate']));
    }
  });

  return (
    <form
      method="post"
      className="form"
      onSubmit={onSubmit}
      noValidate
      aria-labelledby="add-child-title"
    >
      <h3 id="add-child-title">{title}</h3>
      <p>{intro}</p>
      {banner && <Alert kind="error">{banner}</Alert>}
      <Field
        id="child-first"
        label="Nombre"
        registration={register('firstName')}
        error={errors.firstName?.message}
      />
      <Field
        id="child-last"
        label="Apellidos"
        registration={register('lastName')}
        error={errors.lastName?.message}
      />
      <Field
        id="child-birth"
        label="Fecha de nacimiento"
        type="date"
        registration={register('birthDate')}
        error={errors.birthDate?.message}
      />
      <SubmitButton busy={isSubmitting} busyLabel="Creando…">
        {submitLabel}
      </SubmitButton>
    </form>
  );
}

/** From 18 on: "Terminar las tutelas" (POST /api/me/guardians/end), with a confirmation step. */
function EndGuardianships({ onDone }: { onDone: () => void }) {
  const [confirming, setConfirming] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const end = async () => {
    setBusy(true);
    setError(null);
    try {
      await http.post('/api/me/guardians/end');
      onDone();
    } catch (e) {
      if (!handleUnauthorized(e)) setError(errorText(e));
    }
    setBusy(false);
  };

  return (
    <div className="alert" data-testid="end-guardianships">
      <p>
        Ya eres mayor de edad. Si quieres que tu cuenta sea solo tuya, termina las tutelas: tus
        tutores dejarán de poder entrar en ella y recibirán un aviso.
      </p>
      {error && <Alert kind="error">{error}</Alert>}
      {confirming ? (
        <p>
          ¿Seguro? No se puede deshacer desde la web.{' '}
          <button type="button" className="btn-button" disabled={busy} onClick={() => void end()}>
            {busy ? 'Terminando…' : 'Sí, terminar las tutelas'}
          </button>{' '}
          <button
            type="button"
            className="btn-button btn-button--secondary"
            disabled={busy}
            onClick={() => setConfirming(false)}
          >
            Cancelar
          </button>
        </p>
      ) : (
        <button type="button" className="btn-button" onClick={() => setConfirming(true)}>
          Terminar las tutelas
        </button>
      )}
    </div>
  );
}

/**
 * Own account: who tutors me and, with "Tengo hijos" ticked in Datos, my children (enter their account, make them members)
 * and the add form.
 */
function OwnView({ showChildren }: { showChildren: boolean }) {
  const wards = useResource<WardsResponse>('/api/me/wards');
  const [error, setError] = useState<string | null>(null);
  const [added, setAdded] = useState(false);

  const enter = async (accountId: string, then?: string) => {
    setError(null);
    try {
      await switchAccount(accountId, then);
    } catch (e) {
      if (!handleUnauthorized(e)) setError(errorText(e));
    }
  };

  if (wards.error) return <Alert kind="error">{wards.error}</Alert>;
  if (!wards.data) return <p role="status">Cargando…</p>;
  const { wards: children, guardians } = wards.data;

  return (
    <>
      {guardians.length > 0 && (
        <>
          <h3>Quién te tutela</h3>
          <p>
            Estas personas pueden entrar en tu cuenta para gestionarla:{' '}
            {guardians.map(fullName).join(', ')}.
          </p>
          {wards.data.canEndGuardianships && (
            <EndGuardianships onDone={() => void wards.reload()} />
          )}
        </>
      )}
      {showChildren && (
        <>
          <h3>Tus hijos</h3>
          {error && <Alert kind="error">{error}</Alert>}
          {added && (
            <Alert kind="success">Cuenta creada. Entra en ella para completar sus datos.</Alert>
          )}
          {children.length === 0 ? (
            <p>Todavía no gestionas la cuenta de ningún hijo.</p>
          ) : (
            <ul className="session-list">
              {children.map((child) => (
                <li key={child.accountId}>
                  <strong>{fullName(child)}</strong>
                  {ageLabel(child.age) ? ` (${ageLabel(child.age)})` : ''}
                  {' · '}
                  {child.hasOwnAccess ? 'Tiene acceso propio' : 'Sin acceso propio'}{' '}
                  <button
                    type="button"
                    className="btn-button"
                    onClick={() => void enter(child.accountId)}
                  >
                    Entrar en su cuenta
                  </button>{' '}
                  <button
                    type="button"
                    className="btn-button btn-button--secondary"
                    onClick={() => void enter(child.accountId, '/hazte-socio')}
                  >
                    Hacerle socio
                  </button>
                </li>
              ))}
            </ul>
          )}
          <AddChildForm
            onAdded={() => {
              setAdded(true);
              void wards.reload();
            }}
          />
        </>
      )}
    </>
  );
}

function EmailForm({
  id,
  title,
  text,
  label,
  submit,
  path,
  onSent,
}: {
  id: string;
  title: string;
  text: string;
  label: string;
  submit: string;
  path: string;
  onSent: (email: string) => void;
}) {
  const {
    register,
    handleSubmit,
    setError,
    reset,
    formState: { errors, isSubmitting },
  } = useForm<EmailValues>({
    resolver: zodResolver(emailOnlySchema),
    defaultValues: { email: '' },
  });
  const [banner, setBanner] = useState<string | null>(null);

  const onSubmit = handleSubmit(async (values) => {
    setBanner(null);
    try {
      await http.post(path, values);
      reset();
      onSent(values.email);
    } catch (error) {
      if (handleUnauthorized(error)) return;
      if (error instanceof ApiRequestError && error.code) {
        setBanner(errorText(error));
        return;
      }
      setBanner(applyApiError(error, setError, ['email']));
    }
  });

  return (
    <form
      method="post"
      className="form"
      onSubmit={onSubmit}
      noValidate
      aria-labelledby={`${id}-title`}
    >
      <h3 id={`${id}-title`}>{title}</h3>
      <p>{text}</p>
      {banner && <Alert kind="error">{banner}</Alert>}
      <Field
        id={`${id}-email`}
        label={label}
        type="email"
        autoComplete="off"
        registration={register('email')}
        error={errors.email?.message}
      />
      <SubmitButton busy={isSubmitting}>{submit}</SubmitButton>
    </form>
  );
}

/** Acting on a child: its guardians, invitations and own access. */
function ChildView({ me }: { me: Me }) {
  const path = `/api/me/wards/${me.id}/guardians`;
  const data = useResource<GuardiansResponse>(path);
  const [notice, setNotice] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const actorId = me.actor?.accountId;

  const act = async (run: () => Promise<unknown>, done: string, after?: () => void) => {
    setError(null);
    setNotice(null);
    try {
      await run();
      setNotice(done);
      if (after) after();
      else await data.reload();
    } catch (e) {
      if (!handleUnauthorized(e)) setError(errorText(e));
    }
  };

  if (data.error) return <Alert kind="error">{data.error}</Alert>;
  if (!data.data) return <p role="status">Cargando…</p>;
  const { guardians, invitations, hasOwnAccess, ownAccessEmail } = data.data;

  return (
    <>
      {error && <Alert kind="error">{error}</Alert>}
      {notice && <Alert kind="success">{notice}</Alert>}
      <h3>Tutores de {me.firstName}</h3>
      <ul className="session-list">
        {guardians.map((g) => {
          const self = g.accountId === actorId;
          return (
            <li key={g.accountId}>
              {fullName(g)}
              {self ? ' (tú)' : ''}{' '}
              <button
                type="button"
                className="btn-button"
                onClick={() =>
                  void act(
                    () => http.del(`/api/me/wards/${me.id}/guardians/${g.accountId}`),
                    self ? 'Has dejado la tutela.' : 'Tutela quitada.',
                    self ? () => void switchAccount(null, '/cuenta?tab=hijos') : undefined,
                  )
                }
              >
                {self ? 'Dejar la tutela' : 'Quitar'}
              </button>
            </li>
          );
        })}
      </ul>
      {invitations.length > 0 && (
        <>
          <h4>Invitaciones pendientes</h4>
          <ul className="session-list">
            {invitations.map((inv) => (
              <li key={inv.id}>
                {inv.email}{' '}
                <button
                  type="button"
                  className="btn-button"
                  onClick={() =>
                    void act(
                      () => http.del(`/api/me/wards/${me.id}/invitations/${inv.id}`),
                      'Invitación cancelada.',
                    )
                  }
                >
                  Cancelar
                </button>
              </li>
            ))}
          </ul>
        </>
      )}
      <EmailForm
        id="invite-guardian"
        title="Invitar a otro tutor"
        text="Le enviaremos un correo con un enlace (caduca en 7 días). La tutela empieza cuando acepte desde su propia cuenta; si no tiene, podrá crearla."
        label="Correo del otro tutor"
        submit="Enviar invitación"
        path={`/api/me/wards/${me.id}/guardians`}
        onSent={(email) => {
          setNotice(`Invitación enviada a ${email}.`);
          void data.reload();
        }}
      />
      <h3>Acceso propio</h3>
      {hasOwnAccess ? (
        <p>
          {me.firstName} ya entra por sí mismo con su correo {ownAccessEmail}. Seguirás pudiendo
          gestionar su cuenta mientras dure la tutela.
        </p>
      ) : (
        <>
          {ownAccessEmail && (
            <p>
              Hay una invitación pendiente enviada a {ownAccessEmail}. Puedes enviar otra si no le
              ha llegado.
            </p>
          )}
          <EmailForm
            id="own-access"
            title={`Dar acceso propio a ${me.firstName}`}
            text="Enviaremos a su correo un enlace para que elija su contraseña (caduca en 7 días). Desde entonces entrará con ese correo y solo verá su cuenta."
            label={`Correo de ${me.firstName}`}
            submit="Enviar invitación"
            path={`/api/me/wards/${me.id}/access`}
            onSent={(email) => {
              setNotice(`Le hemos enviado el enlace a ${email}.`);
              void data.reload();
            }}
          />
        </>
      )}
      <WcaWardSection wardName={me.firstName} />
    </>
  );
}

export default function GuardiansPanel({ me }: { me: Me }) {
  return (
    <section className="account-section" aria-labelledby="hijos-title">
      <h2 id="hijos-title">Hijos y tutores</h2>
      {me.actor ? <ChildView me={me} /> : <OwnView showChildren={me.hasChildren === true} />}
    </section>
  );
}
