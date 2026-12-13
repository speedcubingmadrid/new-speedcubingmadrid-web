// Board side of the legal records (B12): what the law requires to keep after an account erasure, encrypted.
import { useMutation, useQuery } from "@tanstack/react-query";
import { http } from "./client";
import type { components } from "./schema.gen";

export type LegalRecordItem = components["schemas"]["LegalRecordItem"];

/** The decrypted snapshot; its `record` is free-form JSON written by the erasure. */
export type LegalRecordDetail = Omit<
  components["schemas"]["LegalRecordDetail"],
  "record"
> & {
  record: unknown;
};

export function useLegalRecords() {
  return useQuery({
    queryKey: ["admin", "legal-records"],
    queryFn: () => http.get<LegalRecordItem[]>("/api/admin/legal-records"),
    staleTime: 0,
  });
}

/** Decrypts one record (needs a reason and a recent sign-in; audited as a sensitive view). */
export function useRevealLegalRecord() {
  return useMutation({
    mutationFn: (v: { id: string; reason: string }) =>
      http.post<LegalRecordDetail>(`/api/admin/legal-records/${v.id}/reveal`, {
        reason: v.reason,
      }),
  });
}

/** Downloads every kept record, decrypted, for an auditor (reason + recent sign-in; audited). */
export function useExportLegalRecords() {
  return useMutation({
    mutationFn: (reason: string) =>
      http.download("/api/admin/legal-records/export", { reason }),
  });
}
