// Board side of the data-protection API (M5): deletion requests and account erasure.
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { http } from "./client";
import type { components } from "./schema.gen";

export type RequestStatusFilter = "open" | "handled" | "all";

export type DeletionRequestItem = components["schemas"]["DeletionRequestItem"];
export type DeletionRequestDetail = components["schemas"]["DeletionRequestDetail"];
export type EraseResult = components["schemas"]["EraseAccountResponse"];

const KEY = ["admin", "deletion-requests"] as const;

export function useDeletionRequests(status: RequestStatusFilter) {
  return useQuery({
    queryKey: [...KEY, status],
    queryFn: () => http.get<DeletionRequestItem[]>(`/api/admin/deletion-requests?status=${status}`),
    staleTime: 0,
  });
}

/** Reads one request with its reason (the API writes a sensitive-access log row). Fetched on demand. */
export function useRequestDetail(id: string | null) {
  return useQuery({
    queryKey: [...KEY, "detail", id],
    queryFn: () => http.get<DeletionRequestDetail>(`/api/admin/deletion-requests/${id}`),
    enabled: id !== null,
    staleTime: 0,
  });
}

export function useResolveRequest() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (v: { id: string; outcome: "rejected" | "handled"; note: string }) =>
      http.post(`/api/admin/deletion-requests/${v.id}/resolve`, { outcome: v.outcome, note: v.note }),
    onSuccess: () => qc.invalidateQueries({ queryKey: KEY }),
  });
}

/** Erases an account: needs a recent sign-in (the global re-authentication modal handles `reauth_required`). */
export function useEraseAccount() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (v: { accountId: string; confirm: string; reason: string }) =>
      http.post<EraseResult>(`/api/admin/privacy/accounts/${v.accountId}/erase`, {
        confirm: v.confirm,
        reason: v.reason,
      }),
    // The erased person leaves the lists; their cached file is dropped (it would show stale personal data).
    onSuccess: async (_result, v) => {
      qc.removeQueries({ queryKey: ["person", v.accountId] });
      qc.removeQueries({ queryKey: ["member", v.accountId] });
      await qc.invalidateQueries({ queryKey: KEY });
      await qc.invalidateQueries({ queryKey: ["people"] });
      await qc.invalidateQueries({ queryKey: ["members"] });
    },
  });
}
