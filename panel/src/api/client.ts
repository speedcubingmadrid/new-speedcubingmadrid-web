// Shared HTTP client, query client and typed query/mutation hooks for the admin API.
import {
  QueryClient,
  useMutation,
  useQuery,
  useQueryClient,
} from "@tanstack/react-query";
import { buildQuery } from "../lib/format";
import type { DocumentForm, LinkForm } from "../lib/documents";
import { ApiRequestError, createHttpClient } from "./http";
import { createReauthController, type ReauthResponse } from "./reauth";
import type { components } from "./schema.gen";
import type {
  AdminRole,
  AuditEntry,
  Dashboard,
  MemberFile,
  MemberDocument,
  MemberDocumentList,
  MemberLink,
  MemberFilters,
  MemberReveal,
  Me,
  PersonFile,
  PersonListItem,
  SystemStatus,
} from "./types";

type Schemas = components["schemas"];

export const PAGE_SIZE = 50;

export const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      staleTime: 15_000,
      refetchOnWindowFocus: false,
      retry: (count, error) =>
        count < 2 &&
        !(
          error instanceof ApiRequestError &&
          [401, 403, 404, 409].includes(error.status)
        ),
    },
  },
});

export const ME_KEY = ["me"] as const;

/** True once an admin session was seen in this page; lets the gate say "your session expired". */
export const sessionState = { seen: false };

/**
 * Sensitive calls answer 403 `reauth_required` when the sign-in is older than the API window: the controller opens the
 * "Por seguridad..." modal, and after "Continuar" the original request is sent again (see `http.ts`).
 * With Google sign-in (M2.9) `POST /api/admin/reauth` answers `{ redirectUrl }` and the browser navigates there instead.
 */
export const reauth = createReauthController(
  () => http.post<ReauthResponse>("/api/admin/reauth"),
  (url) => {
    window.location.assign(url);
  },
);

/** A 401 on any call means the admin session ended: drop it so the gate shows the login screen. */
export const http = createHttpClient(
  undefined,
  () => {
    queryClient.setQueryData(ME_KEY, null);
  },
  () => reauth.request(),
);

/** Current admin, or null when there is no (valid) admin session. */
export function useMe() {
  return useQuery({
    queryKey: ME_KEY,
    queryFn: async (): Promise<Me | null> => {
      try {
        const me = await http.get<Me>("/api/admin/me");
        sessionState.seen = true;
        return me;
      } catch (error) {
        if (error instanceof ApiRequestError && error.status === 401)
          return null;
        throw error;
      }
    },
    staleTime: 60_000,
    refetchOnWindowFocus: true,
    retry: false,
  });
}

/** Sign-in options offered by the API (Google when configured; the dev form only in local development). */
export function useLoginMethods() {
  return useQuery({
    queryKey: ["login-methods"],
    queryFn: () =>
      http.get<Schemas["AdminLoginMethodsResponse"]>("/api/auth/admin-methods"),
    staleTime: Infinity,
  });
}

/**
 * Ends the admin session and sends the app to the login gate. Succeeds when the API answers 204 or 401 (already signed out);
 * any other failure is rethrown and the session is kept. The `me` query is set to null (not removed) so that the mounted
 * `useMe` observer re-renders the gate; every other cached query is dropped.
 */
export async function performLogout(
  post: () => Promise<unknown>,
  qc: QueryClient,
  resetCsrf: () => void,
): Promise<void> {
  try {
    await post();
  } catch (error) {
    if (!(error instanceof ApiRequestError && error.status === 401))
      throw error;
  }
  sessionState.seen = false;
  resetCsrf();
  await qc.cancelQueries();
  qc.removeQueries({ predicate: (query) => query.queryKey[0] !== ME_KEY[0] });
  qc.setQueryData(ME_KEY, null);
}

export function logout(): Promise<void> {
  return performLogout(
    () => http.post("/api/admin/logout"),
    queryClient,
    () => http.resetCsrf(),
  );
}

export function useSystem() {
  return useQuery({
    queryKey: ["system"],
    queryFn: () => http.get<SystemStatus>("/api/admin/system"),
    staleTime: 0,
  });
}

export function useHistory(id: string, page: number) {
  return useQuery({
    queryKey: ["history", id, page],
    queryFn: () =>
      http.get<
        Omit<Schemas["PagedResultOfAuditEntryDto"], "items"> & {
          items: AuditEntry[];
        }
      >(
        `/api/admin/people/${id}/history${buildQuery({ page, pageSize: PAGE_SIZE })}`,
      ),
    placeholderData: (previous) => previous,
    staleTime: 0,
  });
}

export function useDashboard() {
  return useQuery({
    queryKey: ["dashboard"],
    queryFn: () => http.get<Dashboard>("/api/admin/dashboard"),
  });
}

export function usePeople(q: string, page: number) {
  return useQuery({
    queryKey: ["people", q, page],
    queryFn: () =>
      http.get<
        Omit<Schemas["PagedResultOfPersonListItem"], "items"> & {
          items: PersonListItem[];
        }
      >(`/api/admin/people${buildQuery({ q, page, pageSize: PAGE_SIZE })}`),
    placeholderData: (previous) => previous,
  });
}

export function useMembers(filters: MemberFilters, page: number) {
  return useQuery({
    queryKey: ["members", filters, page],
    queryFn: () =>
      http.get<Schemas["PagedResultOfMemberListItem"]>(
        `/api/admin/members${buildQuery({ ...filters, page, pageSize: PAGE_SIZE })}`,
      ),
    placeholderData: (previous) => previous,
  });
}

export function usePerson(id: string) {
  return useQuery({
    queryKey: ["person", id],
    queryFn: () => http.get<PersonFile>(`/api/admin/people/${id}`),
  });
}

/** Member part of the file; a 404 means the person never had a membership (data is null). */
export function useMemberFile(id: string) {
  return useQuery({
    queryKey: ["member", id],
    queryFn: async (): Promise<MemberFile | null> => {
      try {
        return await http.get<MemberFile>(`/api/admin/members/${id}`);
      } catch (error) {
        if (error instanceof ApiRequestError && error.status === 404)
          return null;
        throw error;
      }
    },
  });
}

export function useUpdatePersonRoles(id: string) {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (roles: AdminRole[]) =>
      http.put<
        Omit<Schemas["UpdateRolesResponse"], "roles"> & { roles: AdminRole[] }
      >(`/api/admin/people/${id}/roles`, {
        roles,
      }),
    onSuccess: () =>
      qc
        .invalidateQueries({ queryKey: ["person", id] })
        .then(() => qc.invalidateQueries({ queryKey: ["people"] })),
  });
}

export type PersonUpdate = Schemas["UpdatePersonBody"];

export function useUpdatePerson(id: string) {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (body: PersonUpdate) =>
      http.put(`/api/admin/people/${id}`, body),
    onSuccess: () =>
      qc
        .invalidateQueries({ queryKey: ["person", id] })
        .then(() => qc.invalidateQueries({ queryKey: ["people"] })),
  });
}

export function useRevealBirthDate(id: string) {
  return useMutation({
    mutationFn: (reason: string) =>
      http.post<Schemas["RevealPersonResponse"]>(
        `/api/admin/people/${id}/reveal`,
        {
          fields: ["birthDate"],
          reason,
        },
      ),
  });
}

export function useRevealMember(id: string) {
  return useMutation({
    mutationFn: (vars: { fields: string[]; reason: string }) =>
      http.post<MemberReveal>(`/api/admin/members/${id}/reveal`, vars),
  });
}

function useMemberMutation<TVars, TResult = unknown>(
  id: string,
  run: (vars: TVars) => Promise<TResult>,
) {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: run,
    onSuccess: async () => {
      await qc.invalidateQueries({ queryKey: ["member", id] });
      await qc.invalidateQueries({ queryKey: ["members"] });
      await qc.invalidateQueries({ queryKey: ["dashboard"] });
    },
  });
}

export function useHistoricalSince(id: string) {
  return useMemberMutation(
    id,
    (vars: { date: string; reason: string; version: string }) =>
      http.put(`/api/admin/members/${id}/historical-since`, vars),
  );
}

export type ManualMembershipBody = Schemas["ManualMembershipBody"];

export function useManualMembership(id: string) {
  return useMemberMutation(id, (body: ManualMembershipBody) =>
    http.post(`/api/admin/members/${id}/manual-membership`, body),
  );
}

export type TerminateBody = Schemas["TerminateBody"];

export function useTerminate(id: string) {
  return useMemberMutation(id, (body: TerminateBody) =>
    http.post(`/api/admin/members/${id}/terminate`, body),
  );
}

export function useResendWelcome(id: string) {
  return useMemberMutation(id, () =>
    http.post(`/api/admin/members/${id}/resend-welcome`),
  );
}

export type ExportBody = Schemas["ExportBody"];

export function useExport() {
  return useMutation({
    mutationFn: (body: ExportBody) =>
      http.download("/api/admin/members/export", body),
  });
}

const DOCUMENTS_KEY = ["member-documents"] as const;

/** Members-only documents (board): list plus the upload limit. */
export function useMemberDocuments() {
  return useQuery({
    queryKey: DOCUMENTS_KEY,
    queryFn: () => http.get<MemberDocumentList>("/api/admin/member-documents"),
    staleTime: 0,
  });
}

export function useUploadDocument() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (form: FormData) =>
      http.postForm<MemberDocument>("/api/admin/member-documents", form),
    onSuccess: () => qc.invalidateQueries({ queryKey: DOCUMENTS_KEY }),
  });
}

export function useUpdateDocument() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (vars: { id: string; values: DocumentForm }) =>
      http.put<MemberDocument>(
        `/api/admin/member-documents/${vars.id}`,
        vars.values,
      ),
    onSuccess: () => qc.invalidateQueries({ queryKey: DOCUMENTS_KEY }),
  });
}

export function useDeleteDocument() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (id: string) =>
      http.delete(`/api/admin/member-documents/${id}`),
    onSuccess: () => qc.invalidateQueries({ queryKey: DOCUMENTS_KEY }),
  });
}

const LINKS_KEY = ["member-links"] as const;

/** Links of the members' area to Google Drive folders or files (board). */
export function useMemberLinks() {
  return useQuery({
    queryKey: LINKS_KEY,
    queryFn: () => http.get<{ items: MemberLink[] }>("/api/admin/member-links"),
    staleTime: 0,
  });
}

export function useCreateLink() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (values: LinkForm) =>
      http.post<MemberLink>("/api/admin/member-links", values),
    onSuccess: () => qc.invalidateQueries({ queryKey: LINKS_KEY }),
  });
}

export function useUpdateLink() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (vars: { id: string; values: LinkForm }) =>
      http.put<MemberLink>(`/api/admin/member-links/${vars.id}`, vars.values),
    onSuccess: () => qc.invalidateQueries({ queryKey: LINKS_KEY }),
  });
}

export function useDeleteLink() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => http.delete(`/api/admin/member-links/${id}`),
    onSuccess: () => qc.invalidateQueries({ queryKey: LINKS_KEY }),
  });
}
