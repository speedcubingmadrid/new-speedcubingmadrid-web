// Mi cuenta > Datos ("Exportar y borrar mis datos"): export downloads and the data-deletion request (docs/functional/accounts.md).
import { formatDay } from './membership';

/** `GET /api/me/deletion-request`, and the 202 answer of `POST /api/me/deletion-request`. */
export interface DeletionRequestStatus {
  status: 'none' | 'open' | 'handled';
  id: string | null;
  requestedAt: string | null;
}

export const EXPORT_JSON_URL = '/api/me/export';
export const EXPORT_PDF_URL = '/api/me/export?format=pdf';

/** The reason typed by the member is limited by the API to this many characters. */
export const REASON_MAX = 300;

/** Message under the "Solicitar el borrado" section: null when the member has no open request. */
export function openRequestNotice(status: DeletionRequestStatus | null): string | null {
  if (status?.status !== 'open') return null;
  const day = status.requestedAt ? formatDay(status.requestedAt) : '';
  return day
    ? `Tu solicitud de borrado del ${day} está pendiente: la junta la revisará y te escribirá.`
    : 'Tu solicitud de borrado está pendiente: la junta la revisará y te escribirá.';
}

/** Trims the optional reason and refuses text over the limit (returns null = too long). */
export function cleanReason(raw: string): string | null | undefined {
  const text = raw.trim();
  if (text.length > REASON_MAX) return null;
  return text.length === 0 ? undefined : text;
}
