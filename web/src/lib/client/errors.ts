// Single place that maps API error codes to Spanish user-facing messages. Client-side zod schemas use the same
// codes as their messages, so forms render both client and server validation through `messageForCode`.
import { ApiRequestError, type FieldErrors } from './http';

export const ERROR_MESSAGES: Record<string, string> = {
  // generic
  already_confirmed: 'Tu correo ya está confirmado. Recarga la página.',
  resend_too_soon:
    'Ya te hemos enviado un correo hace un momento. Espera un par de minutos antes de pedir otro.',
  body_required: 'Faltan datos en el formulario.',
  required: 'Este campo es obligatorio.',
  invalid: 'Revisa este campo.',
  // names
  name_required: 'Escribe tu nombre.',
  name_too_long: 'Es demasiado largo (máximo 60 caracteres).',
  name_invalid: 'Solo se admiten letras, espacios, guiones y apóstrofos.',
  // birth date
  birth_date_too_old: 'La fecha de nacimiento no es válida.',
  birth_date_future: 'La fecha de nacimiento no puede ser futura.',
  // email
  email_required: 'Escribe tu correo electrónico.',
  email_too_long: 'El correo es demasiado largo (máximo 254 caracteres).',
  email_invalid: 'El correo electrónico no es válido.',
  email_unchanged: 'El nuevo correo es igual al actual.',
  credentials_required: 'Escribe tu correo y tu contraseña.',
  // password
  password_required: 'Escribe la contraseña.',
  password_too_short: 'La contraseña debe tener al menos 12 caracteres.',
  password_too_long: 'La contraseña no puede superar los 128 caracteres.',
  password_mismatch: 'Las contraseñas no coinciden.',
  PasswordTooShort: 'La contraseña debe tener al menos 12 caracteres.',
  PasswordTooLong: 'La contraseña no puede superar los 128 caracteres.',
  PasswordBreached:
    'Esta contraseña aparece en filtraciones de datos conocidas. Elige otra distinta.',
  invalid_password: 'La contraseña no es correcta.',
  // data rights (docs/functional/accounts.md)
  already_requested: 'Ya tienes una solicitud de borrado en curso.',
  // tokens and anti-spam
  token_required: 'Falta el enlace de confirmación. Abre de nuevo el enlace del correo.',
  invalid_token: 'El enlace no es válido o ha caducado. Pide uno nuevo.',
  altcha_invalid: 'La comprobación anti-spam no es válida o ha caducado. Inténtalo de nuevo.',
  altcha_required: 'Completa la comprobación anti-spam para continuar.',
  altcha_pending: 'Espera a que termine la comprobación anti-spam.',
  invalid_credentials: 'Correo o contraseña incorrectos.',
  wca_account: 'Tu cuenta entra con la WCA: no tiene contraseña en esta web.',
  account_inactive:
    'Tu cuenta está desactivada por inactividad. Revisa tu correo: te enviamos un enlace para reactivarla.',
  not_inactive: 'Tu cuenta ya está activa: puedes iniciar sesión.',
  // two-step verification (docs/functional/accounts.md)
  invalid_two_factor_code:
    'El código no es correcto. Revisa que el reloj de tu móvil esté en hora o usa un código de recuperación.',
  invalid_ticket: 'La verificación ha caducado. Vuelve a introducir tu correo y contraseña.',
  code_required: 'Escribe el código.',
  ticket_required: 'La verificación ha caducado. Vuelve a introducir tu correo y contraseña.',
  two_factor_already_enabled: 'La verificación en dos pasos ya está activada.',
  two_factor_not_enabled: 'La verificación en dos pasos no está activada.',
  two_factor_not_started: 'Empieza de nuevo la configuración.',
  // profile and guardian (Membership module, docs/technical/membership.md)
  birth_date_required: 'Indica tu fecha de nacimiento.',
  birth_date_invalid: 'La fecha de nacimiento no es válida.',
  birth_date_locked:
    'La fecha de nacimiento ya está guardada y no se puede cambiar. Si es un error, escríbenos desde /contacto.',
  nif_invalid: 'El NIF/NIE no es válido.',
  nif_required: 'El NIF/NIE es obligatorio.',
  phone_invalid: 'El teléfono no es válido.',
  guardian_name_required: 'Escribe el nombre completo del tutor o tutora.',
  guardian_name_invalid: 'Solo se admiten letras, espacios, guiones y apóstrofos.',
  guardian_name_incomplete: 'Escribe nombre y apellidos.',
  guardian_nif_required: 'El NIF/NIE del tutor o tutora es obligatorio.',
  guardian_nif_invalid: 'El NIF/NIE del tutor o tutora no es válido.',
  guardian_email_required: 'Escribe el correo del tutor o tutora.',
  guardian_email_invalid: 'El correo del tutor o tutora no es válido.',
  guardian_phone_invalid: 'El teléfono del tutor o tutora no es válido.',
  guardian_data_required:
    'Antes hay que rellenar los datos del tutor o tutora (en la pestaña Datos).',
  not_a_minor: 'Los datos del tutor o tutora solo se piden a menores de edad.',
  still_minor: 'Esta opción estará disponible cuando cumplas 18 años.',
  no_guardian_data: 'No hay datos del tutor o tutora guardados.',
  // consents
  text_version_stale: 'Los textos han cambiado. Los hemos recargado: revísalos y vuelve a guardar.',
  consents_required: 'Responde a los consentimientos.',
  data_processing_required:
    'Para hacerte socio o socia tienes que marcar que has leído la información sobre el tratamiento de datos.',
  consent_type_unknown: 'Consentimiento desconocido. Recarga la página.',
  consent_duplicate: 'Consentimiento repetido. Recarga la página.',
  // membership join / payment (docs/functional/membership.md)
  account_exists: 'Ya tienes cuenta con ese correo: inicia sesión para hacerte socio.',
  already_member: 'Ya eres socio o socia. Puedes ver los detalles en Mi cuenta.',
  profile_incomplete: 'Antes de pagar hay que completar tu perfil.',
  payment_provider_unavailable:
    'No hemos podido abrir la página de pago. Inténtalo de nuevo en unos minutos.',
  no_customer: 'Todavía no tienes ningún pago registrado que gestionar.',
  not_found: 'No hemos encontrado lo que buscas.',
  // members' area
  members_only: 'Esta sección es solo para socios y socias.',
  no_subscription:
    'Tu cuota no tiene una suscripción automática que cancelar. Escribe a la junta desde Contacto.',
  already_cancelling: 'Tu baja ya estaba programada.',
  not_cancelling: 'Tu baja no estaba programada, así que no hay nada que mantener.',
  // contact
  subject_invalid: 'Elige un asunto de la lista.',
  message_required: 'Escribe un mensaje.',
  message_too_short: 'El mensaje debe tener al menos 10 caracteres.',
  message_too_long: 'El mensaje no puede superar los 5000 caracteres.',
  accept_policy_required: 'Debes aceptar la política de privacidad.',
  rate_limited: 'Demasiadas peticiones. Inténtalo de nuevo en unos minutos.',
};

export const NETWORK_MESSAGE =
  'No hemos podido conectar con el servidor. Comprueba tu conexión e inténtalo de nuevo.';
export const RATE_LIMIT_MESSAGE = 'Demasiadas peticiones. Inténtalo de nuevo en unos minutos.';
export const SESSION_EXPIRED_MESSAGE = 'Tu sesión ha caducado. Vuelve a iniciar sesión.';
export const GENERIC_MESSAGE = 'Ha ocurrido un error inesperado. Inténtalo de nuevo.';

export function messageForCode(code: string | undefined): string {
  if (!code) return ERROR_MESSAGES.invalid!;
  return ERROR_MESSAGES[code] ?? ERROR_MESSAGES.invalid!;
}

/** First message per field from a server `{ field: code[] }` map. */
export function fieldMessages(errors: FieldErrors): Record<string, string> {
  const out: Record<string, string> = {};
  for (const [field, codes] of Object.entries(errors)) {
    out[field] = messageForCode(codes[0]);
  }
  return out;
}

/** Banner text for a failed request (the part not tied to one field). */
export function describeRequestError(error: unknown, fallback = GENERIC_MESSAGE): string {
  if (!(error instanceof ApiRequestError)) return fallback;
  if (error.isNetwork) return NETWORK_MESSAGE;
  if (error.code && error.code in ERROR_MESSAGES) return ERROR_MESSAGES[error.code]!;
  if (error.isRateLimited) return RATE_LIMIT_MESSAGE;
  if (error.status === 401) return SESSION_EXPIRED_MESSAGE;
  // Errors not tied to a visible field (e.g. `guardian: still_minor`): show the first known message.
  const known = Object.values(error.errors)
    .flat()
    .find((c) => c in ERROR_MESSAGES);
  if (known) return ERROR_MESSAGES[known]!;
  if (Object.keys(error.errors).length > 0) return ERROR_MESSAGES.invalid!;
  return fallback;
}
