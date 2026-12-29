// Board view of a person's guardianships (phase 1b): who tutors the account and whom it tutors, add a guardian by user
// name and end a guardianship. Both changes need a reason (audited) and a recent sign-in.
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { http } from "./client";
import type { components } from "./schema.gen";

export type BoardGuardianships = components["schemas"]["BoardGuardianshipsResponse"];
export type BoardGuardianshipItem = components["schemas"]["BoardGuardianshipItem"];

const key = (id: string) => ["person-guardianships", id] as const;

export function useGuardianships(id: string) {
  return useQuery({
    queryKey: key(id),
    queryFn: () => http.get<BoardGuardianships>(`/api/admin/people/${id}/guardianships`),
    staleTime: 0,
  });
}

function useGuardianshipAction<TVars>(id: string, path: (vars: TVars) => string, body: (vars: TVars) => unknown) {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (vars: TVars) => http.post<void>(`/api/admin/people/${id}/guardianships${path(vars)}`, body(vars)),
    onSuccess: async () => {
      await qc.invalidateQueries({ queryKey: key(id) });
      await qc.invalidateQueries({ queryKey: ["history", id] });
    },
  });
}

/** Adds the account with that user name as guardian of this (minor) account. */
export function useAddGuardian(id: string) {
  return useGuardianshipAction<{ guardianUsername: string; reason: string }>(
    id,
    () => "",
    (vars) => vars,
  );
}

/** Ends a guardianship where this account is the guardian or the ward. */
export function useEndGuardianship(id: string) {
  return useGuardianshipAction<{ guardianshipId: string; reason: string }>(
    id,
    (vars) => `/${vars.guardianshipId}/end`,
    (vars) => ({ reason: vars.reason }),
  );
}
