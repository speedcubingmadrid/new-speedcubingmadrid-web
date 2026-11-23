// Helpers for the optional TOTP second factor (docs/technical/identity.md). Pure functions, no DOM.
import type { LoginResponse, LoginResult, TwoFactorRequired } from './types';

/** `POST /api/auth/login` answers `{ status: '2fa_required', ticket }` instead of the session when the account has 2FA. */
export function isTwoFactorRequired(result: LoginResult): result is TwoFactorRequired {
  return (result as TwoFactorRequired).status === '2fa_required';
}

export function isLoginResponse(result: LoginResult): result is LoginResponse {
  return !isTwoFactorRequired(result);
}

/** Base32 secret in groups of four so it can be typed into an authenticator app by hand. */
export function formatSecret(secret: string): string {
  return (
    secret
      .replace(/\s+/g, '')
      .toUpperCase()
      .match(/.{1,4}/g)
      ?.join(' ') ?? ''
  );
}

/** What the user typed, without the separators people add (spaces, dashes). Authenticator codes are digits; recovery codes are upper case. */
export function normalizeSecondFactorCode(input: string): string {
  return input.replace(/[\s-]+/g, '').toUpperCase();
}

/** True for the 12-character recovery code format (as opposed to the 6 digits of the app). */
export function looksLikeRecoveryCode(input: string): boolean {
  return normalizeSecondFactorCode(input).length === 12;
}

/** Recovery codes as shown to the user and re-typed later: `XXXX-XXXX-XXXX`. */
export function formatRecoveryCode(code: string): string {
  const clean = normalizeSecondFactorCode(code);
  return clean.length === 12 ? `${clean.slice(0, 4)}-${clean.slice(4, 8)}-${clean.slice(8)}` : code;
}

/** A plain-text file for "Descargar", one code per line. */
export function recoveryCodesText(codes: readonly string[]): string {
  return [
    'Códigos de recuperación de AMS (cada uno vale una sola vez)',
    '',
    ...codes.map(formatRecoveryCode),
    '',
  ].join('\n');
}
