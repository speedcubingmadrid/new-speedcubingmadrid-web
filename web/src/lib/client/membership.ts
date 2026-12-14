// Membership DTOs (`GET /api/me/membership`) and display helpers. Pure, unit tested.
// TODO: replace the hand-written types with the generated OpenAPI client.

export type MembershipState =
  | 'registered'
  | 'payment_started'
  | 'member'
  | 'scheduled_cancellation'
  | 'payment_pending'
  | 'expired';

export interface MembershipPayment {
  paidAt: string;
  amount: number;
  currency: string;
  status: 'paid' | 'partially_refunded' | 'refunded';
  refundedAmount: number;
  receiptUrl: string | null;
}

export interface MembershipInfo {
  state: MembershipState;
  isMember: boolean;
  historicalSince: string | null;
  currentPeriod: { startsAt: string; endsAt: string } | null;
  renewsAutomatically: boolean;
  canResumePayment: boolean;
  canManagePayment: boolean;
  /** A live Stripe subscription exists (false for manual members). */
  hasSubscription: boolean;
  /** The subscription is set to end at the period end (`cancel_at_period_end`). */
  cancelAtPeriodEnd: boolean;
  /** Adult member whose Stripe customer still carries the guardian e-mail. */
  paymentInGuardianName: boolean;
  payments: MembershipPayment[];
}

export const STATE_LABELS: Record<MembershipState, string> = {
  registered: 'Sin cuota',
  payment_started: 'Pago iniciado',
  member: 'Socio',
  scheduled_cancellation: 'Socio (baja programada)',
  payment_pending: 'Pago pendiente',
  expired: 'Cuota caducada',
};

export function stateLabel(state: string): string {
  return STATE_LABELS[state as MembershipState] ?? state;
}

export const PAYMENT_STATUS_LABELS: Record<MembershipPayment['status'], string> = {
  paid: 'Pagado',
  partially_refunded: 'Reembolso parcial',
  refunded: 'Reembolsado',
};

/** Label of the "start / finish paying" button, or `null` when it must not be shown. */
export function joinButtonLabel(info: MembershipInfo): string | null {
  if (info.isMember || info.state === 'payment_pending') return null;
  return info.state === 'payment_started' ? 'Terminar el pago' : 'Hacerte socio';
}

/** Date-only display in Madrid time, e.g. "20 nov 2026". */
export function formatDay(iso: string): string {
  const date = new Date(iso.length === 10 ? `${iso}T12:00:00Z` : iso);
  if (Number.isNaN(date.getTime())) return '';
  return new Intl.DateTimeFormat('es-ES', {
    timeZone: 'Europe/Madrid',
    day: 'numeric',
    month: 'short',
    year: 'numeric',
  }).format(date);
}

export function formatMoney(amount: number, currency: string): string {
  try {
    return new Intl.NumberFormat('es-ES', {
      style: 'currency',
      currency: currency.toUpperCase(),
    }).format(amount);
  } catch {
    return `${amount.toFixed(2)} ${currency}`;
  }
}

/** The "period" line: renewal date when it renews by itself, otherwise the end date. */
export function periodLine(info: MembershipInfo): string | null {
  if (!info.currentPeriod) return null;
  const end = formatDay(info.currentPeriod.endsAt);
  if (info.state === 'scheduled_cancellation' || !info.renewsAutomatically) {
    return `Tu cuota termina el ${end}`;
  }
  return `Se renueva el ${end}`;
}

/** Shown to an adult whose payments are still in the guardian's name (`paymentInGuardianName`). */
export const GUARDIAN_PAYER_NOTICE =
  'Los pagos siguen a nombre de tu tutor. Puedes cambiar los datos de pago en «Gestionar pago».';

export type CancelView = 'not_member' | 'cancellable' | 'scheduled' | 'manual';

/**
 * What `/area-socios/cancelar` shows: only members get anything; a scheduled cancellation offers to keep the
 * membership; a live subscription offers to cancel; a member without a subscription (manual payment) is sent to the board.
 */
export function cancelView(
  info: Pick<MembershipInfo, 'isMember' | 'hasSubscription' | 'cancelAtPeriodEnd'>,
): CancelView {
  if (!info.isMember) return 'not_member';
  if (info.cancelAtPeriodEnd) return 'scheduled';
  return info.hasSubscription ? 'cancellable' : 'manual';
}

/** Document categories as sent by `GET /api/members/documents`, in display order. */
export const DOCUMENT_CATEGORIES = [
  { id: 'actas', label: 'Actas de asamblea' },
  { id: 'cuentas', label: 'Cuentas' },
  { id: 'otros', label: 'Otros documentos' },
] as const;

export interface MemberDocument {
  id: string;
  title: string;
  category: string;
  /** `yyyy-MM-dd` */
  date: string;
  size: number;
  contentType: string;
}

/** Link to a Google Drive folder or file (D-068), as sent by `GET /api/members/documents` (`links`). */
export interface MemberLink {
  id: string;
  title: string;
  category: string;
  url: string;
}

/** Only absolute https links are rendered (the API accepts only Google Drive and Docs; this is defence in depth). */
export function isSafeLink(url: string): boolean {
  try {
    return new URL(url).protocol === 'https:';
  } catch {
    return false;
  }
}

export interface DocumentGroup {
  id: string;
  label: string;
  links: MemberLink[];
  items: MemberDocument[];
}

/**
 * Groups by category in display order (unknown categories go to "Otros"): the Drive links first, then the uploaded files
 * newest first. Groups with nothing are hidden.
 */
export function groupDocuments(items: MemberDocument[], links: MemberLink[] = []): DocumentGroup[] {
  const known = new Set<string>(DOCUMENT_CATEGORIES.map((c) => c.id));
  const inGroup = (category: string, id: string) =>
    known.has(category) ? category === id : id === 'otros';
  return DOCUMENT_CATEGORIES.map((c) => ({
    id: c.id,
    label: c.label,
    links: links.filter((l) => inGroup(l.category, c.id) && isSafeLink(l.url)),
    items: items
      .filter((d) => inGroup(d.category, c.id))
      .sort((a, b) => b.date.localeCompare(a.date)),
  })).filter((g) => g.items.length > 0 || g.links.length > 0);
}

/** "1,2 MB" / "340 KB" for the download list. */
export function formatFileSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1).replace('.', ',')} MB`;
}
