// Panel home pendings (board): WCA ID conflicts to review, possible duplicate people, tutored adults without own access.
// The open deletion requests come with the dashboard (`pendingDeletionRequests`).
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { http } from "./client";
import type { components } from "./schema.gen";

export type Pendings = components["schemas"]["AdminPendingsResponse"];
export type PendingPerson = components["schemas"]["PendingPerson"];
export type WcaConflictItem = components["schemas"]["WcaConflictItem"];
export type DuplicateGroup = components["schemas"]["DuplicateGroup"];
export type AdultWardItem = components["schemas"]["AdultWardItem"];

const key = ["pendings"] as const;

export function usePendings() {
  return useQuery({ queryKey: key, queryFn: () => http.get<Pendings>("/api/admin/pendings"), staleTime: 0 });
}

function usePendingAction<TVars>(request: (vars: TVars) => Promise<void>) {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: request,
    onSuccess: async () => {
      await qc.invalidateQueries({ queryKey: key });
    },
  });
}

/** "Revisado": the conflict leaves the list (it stays in the audit log). */
export function useReviewWcaConflict() {
  return usePendingAction<string>((id) => http.post<void>(`/api/admin/pendings/wca-conflicts/${id}/review`, {}));
}

/** "No es la misma persona": the group stops being listed. */
export function useDismissDuplicate() {
  return usePendingAction<string[]>((accountIds) =>
    http.post<void>("/api/admin/pendings/duplicates/dismiss", { accountIds }),
  );
}
