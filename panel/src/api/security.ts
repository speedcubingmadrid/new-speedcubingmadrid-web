// Board-side account security actions on a person's file (M5): state, reset of two-step verification, unlock, close sessions,
// unlink the WCA.
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { http } from "./client";
import type { components } from "./schema.gen";

/** State shown in "Seguridad de la cuenta". Counters and dates only: the API never returns secrets. */
export type AccountSecurityState =
  components["schemas"]["AccountSecurityState"];

const key = (id: string) => ["person-security", id] as const;

export function useAccountSecurity(id: string) {
  return useQuery({
    queryKey: key(id),
    queryFn: () =>
      http.get<AccountSecurityState>(`/api/admin/people/${id}/security`),
    staleTime: 0,
  });
}

/**
 * The three actions need a recent sign-in (the global re-authentication modal handles `reauth_required` and retries) and a
 * reason. Each answers the new state, which replaces the cached one.
 */
function useSecurityAction<TVars extends { reason: string }>(
  id: string,
  path: string,
) {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (vars: TVars) =>
      http.post<AccountSecurityState>(
        `/api/admin/people/${id}/security/${path}`,
        vars,
      ),
    onSuccess: async (state) => {
      qc.setQueryData(key(id), state);
      // The person file shows "Bloqueada" and the session count too.
      await qc.invalidateQueries({ queryKey: ["person", id] });
    },
  });
}

/** `confirm` is the account's user name, typed by the board member. */
export function useResetTwoFactor(id: string) {
  return useSecurityAction<{ reason: string; confirm: string }>(
    id,
    "2fa-reset",
  );
}

export function useUnlockAccount(id: string) {
  return useSecurityAction<{ reason: string }>(id, "unlock");
}

export function useCloseSessions(id: string) {
  return useSecurityAction<{ reason: string }>(id, "sessions/close");
}

/** Unlinks the WCA account: the person is signed out everywhere and mailed a link to choose a password. */
export function useUnlinkWca(id: string) {
  return useSecurityAction<{ reason: string }>(id, "wca-unlink");
}
