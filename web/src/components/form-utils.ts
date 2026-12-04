import type { FieldValues, Path, UseFormSetError } from 'react-hook-form';
import { describeRequestError } from '../lib/client/errors';
import { ApiRequestError } from '../lib/client/http';

/**
 * Puts server validation errors on their fields (the message is the error code) and returns the banner text for
 * everything that is not tied to a visible field. Returns `null` when every error landed on a field.
 */
export function applyApiError<T extends FieldValues>(
  error: unknown,
  setError: UseFormSetError<T>,
  fields: readonly string[],
  fieldAliases: Record<string, string> = {},
): string | null {
  if (!(error instanceof ApiRequestError)) return describeRequestError(error);
  let leftover = false;
  let placed = false;
  for (const [serverField, codes] of Object.entries(error.errors)) {
    const field = fieldAliases[serverField] ?? serverField;
    if (fields.includes(field)) {
      setError(field as Path<T>, { type: 'server', message: codes[0] ?? 'invalid' });
      placed = true;
    } else {
      leftover = true;
    }
  }
  if (leftover || !placed) return describeRequestError(error);
  return null;
}
