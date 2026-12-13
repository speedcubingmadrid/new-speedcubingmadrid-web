// Pure helpers of the privacy screen.
import type { DeletionRequestItem } from "../api/privacy";

export const OUTCOME_LABEL: Record<string, string> = {
  erased: "Cuenta borrada",
  rejected: "Rechazada",
  handled: "Atendida sin borrar",
};

/** Name shown for a request; an erased account has no name any more. */
export function requesterName(item: Pick<DeletionRequestItem, "firstName" | "lastName" | "accountErased">): string {
  if (item.accountErased) return "Cuenta ya borrada";
  const name = [item.firstName, item.lastName].filter(Boolean).join(" ").trim();
  return name.length > 0 ? name : "Sin nombre";
}

/** The board can erase only while the request is open and the account still exists. */
export function canErase(item: Pick<DeletionRequestItem, "status" | "accountErased" | "username">): boolean {
  return item.status === "open" && !item.accountErased && item.username !== null;
}

/** Typed confirmation: the user name of the account, exactly as the API compares it. */
export function confirmationMatches(typed: string, username: string | null): boolean {
  return username !== null && typed.trim() === username;
}

/** The board cannot erase the member account linked to their own admin session (the API answers 409 `cannot_erase_self`). */
export function isOwnAccount(accountId: string, myAccountId: string | null | undefined): boolean {
  return !!myAccountId && accountId === myAccountId;
}
