// Pure helpers of the "Seguridad de la cuenta" section.
import type { AccountSecurityState } from "../api/security";

type State = Pick<
  AccountSecurityState,
  | "twoFactorEnabled"
  | "twoFactorPending"
  | "recoveryCodesRemaining"
  | "lockedOut"
  | "sessionsActive"
>;

/** Reset is offered when 2FA is on or a half-done setup (secret without confirmation) exists. */
export function canResetTwoFactor(state: State): boolean {
  return state.twoFactorEnabled || state.twoFactorPending;
}

/** Unlock is only enabled while the account is locked. */
export function canUnlock(state: State): boolean {
  return state.lockedOut;
}

export function canCloseSessions(state: State): boolean {
  return state.sessionsActive > 0;
}

export function twoFactorLabel(state: State): string {
  if (state.twoFactorEnabled) {
    const n = state.recoveryCodesRemaining;
    return `Activada (${n} ${n === 1 ? "código de recuperación" : "códigos de recuperación"})`;
  }
  return state.twoFactorPending ? "Sin terminar de activar" : "Desactivada";
}

/** "Bloqueada hasta las 14:35" or "No". */
export function lockLabel(
  state: Pick<AccountSecurityState, "lockedOut" | "lockedUntil">,
): string {
  if (!state.lockedOut) return "No";
  if (!state.lockedUntil) return "Sí";
  const date = new Date(state.lockedUntil);
  if (Number.isNaN(date.getTime())) return "Sí";
  const time = new Intl.DateTimeFormat("es-ES", {
    hour: "2-digit",
    minute: "2-digit",
    timeZone: "Europe/Madrid",
  }).format(date);
  return `Sí, hasta las ${time}`;
}

/** Typed confirmation: the user name of the account, exactly as the API compares it (after trimming). */
export function usernameMatches(typed: string, username: string): boolean {
  return username.length > 0 && typed.trim() === username;
}

/** Unlinking is offered only while the account signs in with the WCA. */
export function canUnlinkWca(
  state: Pick<AccountSecurityState, "wcaLinked">,
): boolean {
  return state.wcaLinked;
}
