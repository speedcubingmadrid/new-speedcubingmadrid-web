// Display helpers (Spanish). Pure, unit tested.

const ES = "es-ES";

/** "14 mar 2026" from a YYYY-MM-DD date or an ISO instant (dates are not shifted by the time zone). */
export function formatDate(value: string | null | undefined): string {
  if (!value) return "—";
  const dateOnly = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value);
  if (dateOnly) {
    const date = new Date(
      Date.UTC(
        Number(dateOnly[1]),
        Number(dateOnly[2]) - 1,
        Number(dateOnly[3]),
      ),
    );
    return new Intl.DateTimeFormat(ES, {
      dateStyle: "medium",
      timeZone: "UTC",
    }).format(date);
  }
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return "—";
  return new Intl.DateTimeFormat(ES, {
    dateStyle: "medium",
    timeZone: "Europe/Madrid",
  }).format(date);
}

export function formatDateTime(value: string | null | undefined): string {
  if (!value) return "—";
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return "—";
  return new Intl.DateTimeFormat(ES, {
    dateStyle: "medium",
    timeStyle: "short",
    timeZone: "Europe/Madrid",
  }).format(date);
}

export function formatMoney(amount: number | null | undefined): string {
  if (amount === null || amount === undefined) return "—";
  return new Intl.NumberFormat(ES, {
    style: "currency",
    currency: "EUR",
  }).format(amount);
}

const STATE_LABELS: Record<string, string> = {
  registered: "Registrado",
  payment_started: "Pago iniciado",
  member: "Socio",
  scheduled_cancellation: "Baja programada",
  payment_pending: "Pago pendiente",
  expired: "Caducado",
};

export const STATE_FILTER_OPTIONS = [
  "member",
  "scheduled_cancellation",
  "payment_pending",
  "expired",
].map((value) => ({ value, label: STATE_LABELS[value] ?? value }));

export function stateLabel(state: string): string {
  return STATE_LABELS[state] ?? state;
}

const ORIGIN_LABELS: Record<string, string> = {
  stripe: "Stripe",
  manual: "Manual",
  migrated: "Migrado",
};

export const ORIGIN_FILTER_OPTIONS = ["stripe", "manual", "migrated"].map(
  (value) => ({
    value,
    label: ORIGIN_LABELS[value] ?? value,
  }),
);

export function originLabel(origin: string): string {
  return ORIGIN_LABELS[origin] ?? origin;
}

const PAYMENT_METHOD_LABELS: Record<string, string> = {
  cash: "Efectivo",
  transfer: "Transferencia",
  bizum: "Bizum",
  card: "Tarjeta",
};

export function methodLabel(method: string | null | undefined): string {
  if (!method) return "—";
  return PAYMENT_METHOD_LABELS[method] ?? method;
}

const CONSENT_LABELS: Record<string, string> = {
  publish_data: "Publicar mis datos en la lista de socios",
  newsletter: "Comunicaciones de la asociación",
  photos: "Uso de imagen en fotos y vídeos",
  terms: "Estatutos y condiciones",
  privacy: "Política de privacidad",
};

export function consentLabel(type: string): string {
  return CONSENT_LABELS[type] ?? type;
}

const AUDIT_ACTIONS: Record<string, string> = {
  "sensitive.view": "Consulta de datos sensibles",
  "identity.person.updated": "Datos de la persona editados",
  "members.exported": "Exportación de socios",
  "membership.welcome_resent": "Correo de bienvenida reenviado",
  "membership.checkout_started": "Pago iniciado",
  "member.profile_updated": "Perfil de socio actualizado",
  "member.guardian_saved": "Datos del tutor guardados",
  "member.guardian_kept": "Datos del tutor conservados",
  "member.guardian_deleted": "Datos del tutor eliminados",
  "member.historical_since_changed": "Fecha de socio histórico cambiada",
  "membership.manual_granted": "Alta manual de socio",
  "membership.terminated": "Baja de socio",
  "membership.self_cancel_scheduled": "Baja programada por el socio",
  "membership.self_reactivated": "Renovación reactivada por el socio",
  "identity.person.roles_changed": "Roles cambiados",
  "identity.security.two_factor_reset": "Verificación en dos pasos restablecida",
  "identity.security.account_unlocked": "Cuenta desbloqueada",
  "identity.security.sessions_closed": "Sesiones cerradas",
};

/** Spanish label of an audit action; unknown actions are shown as they are. */
export function auditActionLabel(action: string): string {
  return AUDIT_ACTIONS[action] ?? action;
}

/** Short, non-sensitive summary of an audit row's data (reason, field names); '' when there is nothing to show. */
export function auditDetail(
  data: Record<string, unknown> | null | undefined,
): string {
  if (!data) return "";
  const parts: string[] = [];
  if (typeof data.reason === "string" && data.reason)
    parts.push(`Motivo: ${data.reason}`);
  if (Array.isArray(data.fields) && data.fields.length > 0) {
    parts.push(
      `Campos: ${data.fields.filter((f) => typeof f === "string").join(", ")}`,
    );
  }
  return parts.join(" · ");
}

export function fullName(person: {
  firstName: string;
  lastName: string;
}): string {
  return `${person.firstName} ${person.lastName}`.trim();
}

/** Query string without empty values (`?a=1&b=2`), or ''. */
export function buildQuery(
  params: Record<string, string | number | boolean | null | undefined>,
): string {
  const search = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value === undefined || value === null || value === "") continue;
    search.set(key, String(value));
  }
  const text = search.toString();
  return text ? `?${text}` : "";
}

export function pageCount(total: number, pageSize: number): number {
  return Math.max(1, Math.ceil(total / Math.max(1, pageSize)));
}
