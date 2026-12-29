// Step bodies shared by the registration wizard (`/registro`) and the "Hazte socio" wizard (`/hazte-socio`).
import type { FieldErrors, UseFormRegister } from 'react-hook-form';
import { ConsentText, TITLES } from '../account/ConsentsForm';
import { Alert, Field } from '../ui';
import type { AgeBand, ConsentTextInfo, RegisterValues } from '../../lib/client/registration';
import type { ConsentType } from '../../lib/client/types';

export const FIELDS = [
  'firstName',
  'lastName',
  'email',
  'password',
  'birthDate',
  'nif',
  'guardianFullName',
  'guardianNif',
  'guardianEmail',
  'guardianPhone',
] as const;

export const DEFAULT_VALUES: RegisterValues = {
  firstName: '',
  lastName: '',
  email: '',
  password: '',
  birthDate: '',
  nif: '',
  guardianFullName: '',
  guardianNif: '',
  guardianEmail: '',
  guardianPhone: '',
};

const SHORT: Record<ConsentType, string> = {
  data_processing:
    'He leído la información sobre el tratamiento de mis datos como socio o socia. Obligatorio.',
  telegram:
    'Quiero recibir la invitación al grupo de Telegram de socios (a partir de 14 años; si no, la recibe mi tutor o tutora).',
  photos: 'Autorizo el uso de fotos y vídeos en los que aparezca.',
  publish_data: 'Quiero aparecer en la lista pública de socios.',
  newsletter: 'Quiero recibir comunicaciones de la asociación.',
};

interface StepProps {
  register: UseFormRegister<RegisterValues>;
  errors: FieldErrors<RegisterValues>;
}

interface AccountFieldsProps extends StepProps {
  /** Sign-up after "Entrar con la WCA": no password (the account signs in with the WCA). */
  withoutPassword?: boolean;
}

export function AccountFields({ register, errors, withoutPassword = false }: AccountFieldsProps) {
  return (
    <>
      <Field
        id="reg-first"
        label="Nombre"
        autoComplete="given-name"
        registration={register('firstName')}
        error={errors.firstName?.message}
      />
      <Field
        id="reg-last"
        label="Apellidos"
        autoComplete="family-name"
        registration={register('lastName')}
        error={errors.lastName?.message}
      />
      <Field
        id="reg-email"
        label="Correo electrónico"
        type="email"
        autoComplete="email"
        registration={register('email')}
        error={errors.email?.message}
      />
      {!withoutPassword && (
        <Field
          id="reg-password"
          label="Contraseña"
          type="password"
          autoComplete="new-password"
          hint="Entre 12 y 128 caracteres. Sin reglas de mayúsculas o símbolos: mejor una frase larga."
          registration={register('password')}
          error={errors.password?.message}
        />
      )}
    </>
  );
}

interface DataFieldsProps extends StepProps {
  band: AgeBand | null;
  today: string;
  intro: string;
  /** Birth date already stored: shown read-only (the server ignores changes anyway). */
  birthDateLocked?: boolean;
  /** Hide the guardian block (guardian data already on file). */
  hideGuardian?: boolean;
  /** Hide the NIF field (already on file). */
  hideNif?: boolean;
}

export function DataFields({
  register,
  errors,
  band,
  today,
  intro,
  birthDateLocked = false,
  hideGuardian = false,
  hideNif = false,
}: DataFieldsProps) {
  return (
    <>
      <p>{intro}</p>
      <Field
        id="reg-birth"
        label="Fecha de nacimiento"
        type="date"
        autoComplete="bday"
        min="1900-01-01"
        max={today}
        readOnly={birthDateLocked}
        hint={
          birthDateLocked
            ? 'Ya la tenemos guardada y no se puede cambiar.'
            : 'Revísala bien: una vez guardada no se puede cambiar.'
        }
        registration={register('birthDate')}
        error={errors.birthDate?.message}
      />
      {!hideNif && (
        <Field
          id="reg-nif"
          label={band?.isMinor ? 'Tu NIF / NIE (opcional)' : 'NIF / NIE'}
          autoComplete="off"
          hint={
            band?.isMinor
              ? 'Si aún no tienes DNI o NIE, déjalo en blanco.'
              : 'Obligatorio para mayores de edad. Solo lo usamos para la gestión de la asociación.'
          }
          registration={register('nif')}
          error={errors.nif?.message}
        />
      )}
      {band?.isMinor && !hideGuardian && (
        <fieldset className="consent" aria-labelledby="reg-guardian-title">
          <legend id="reg-guardian-title">Datos del tutor o tutora</legend>
          <p>
            {band.isUnder14
              ? 'Al ser menor de 14 años, tu tutor o tutora debe rellenar este registro contigo y dar los consentimientos.'
              : 'Al ser menor de 18 años necesitamos los datos de tu tutor o tutora.'}
          </p>
          <Field
            id="reg-g-name"
            label="Nombre completo del tutor o tutora"
            autoComplete="off"
            registration={register('guardianFullName')}
            error={errors.guardianFullName?.message}
          />
          <Field
            id="reg-g-nif"
            label="NIF / NIE del tutor o tutora"
            autoComplete="off"
            registration={register('guardianNif')}
            error={errors.guardianNif?.message}
          />
          <Field
            id="reg-g-email"
            label="Correo del tutor o tutora"
            type="email"
            autoComplete="off"
            registration={register('guardianEmail')}
            error={errors.guardianEmail?.message}
          />
          <Field
            id="reg-g-phone"
            label="Teléfono del tutor o tutora (opcional)"
            type="tel"
            autoComplete="off"
            inputMode="tel"
            registration={register('guardianPhone')}
            error={errors.guardianPhone?.message}
          />
        </fieldset>
      )}
    </>
  );
}

interface ConsentFieldsProps {
  band: AgeBand | null;
  texts: ConsentTextInfo[] | null;
  textsError: string | null;
  granted: Partial<Record<ConsentType, boolean>>;
  onChange: (type: ConsentType, value: boolean) => void;
}

export function ConsentFields({ band, texts, textsError, granted, onChange }: ConsentFieldsProps) {
  return (
    <>
      {band?.isUnder14 && (
        <Alert kind="info">Tu tutor o tutora debe dar los consentimientos en tu nombre.</Alert>
      )}
      {textsError && <Alert kind="error">{textsError}</Alert>}
      {!texts && !textsError && <p role="status">Cargando textos…</p>}
      {texts?.map((c) => {
        const id = `reg-consent-${c.type}`;
        return (
          <fieldset key={c.type} className="consent">
            <legend>
              {TITLES[c.type]}{' '}
              {c.required ? <small>(obligatorio)</small> : <small>(opcional)</small>}
            </legend>
            <p>
              <input
                id={id}
                type="checkbox"
                checked={granted[c.type] === true}
                onChange={(e) => onChange(c.type, e.target.checked)}
              />{' '}
              <label htmlFor={id}>{SHORT[c.type]}</label>
            </p>
            <details>
              <summary>Leer el texto completo (versión {c.textVersion})</summary>
              <ConsentText text={c.text} />
            </details>
          </fieldset>
        );
      })}
    </>
  );
}
