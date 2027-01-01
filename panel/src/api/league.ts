// Liga AMS (board): seasons, competitions, background jobs (start/close proposal, processing), adjustments, opt-outs.
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { http } from "./client";
import type { components } from "./schema.gen";
import { jobActive } from "../lib/league";

export type SeasonListItem = components["schemas"]["SeasonListItem"];
export type SeasonDetail = components["schemas"]["SeasonDetail"];
export type SeasonBody = components["schemas"]["SeasonBody"];
export type SeasonCompetitionItem = components["schemas"]["SeasonCompetitionItem"];
export type ParticipantItem = components["schemas"]["ParticipantItem"];
export type CompetitionResultItem = components["schemas"]["CompetitionResultItem"];
export type AdjustmentItem = components["schemas"]["AdjustmentItem"];
export type CandidateCompetition = components["schemas"]["CandidateCompetition"];
export type OptOutItem = components["schemas"]["OptOutItem"];
export type LeagueJob = components["schemas"]["LeagueJobView"];
export type FamilyRequestsView = components["schemas"]["FamilyRequestsView"];
export type FamilyRequestItem = components["schemas"]["FamilyRequestItem"];
export type FamilyRequestDetail = components["schemas"]["FamilyRequestDetail"];
export type FamilyApproval = components["schemas"]["FamilyApproval"];

const base = "/api/admin/league";
const seasonUrl = (id: string) => `${base}/seasons/${id}`;

export function useSeasons() {
  return useQuery({ queryKey: ["league", "seasons"], queryFn: () => http.get<SeasonListItem[]>(`${base}/seasons`), staleTime: 0 });
}

/** The season screen; while its last job runs it refreshes every second. */
export function useSeason(id: string) {
  return useQuery({
    queryKey: ["league", "season", id],
    queryFn: () => http.get<SeasonDetail>(seasonUrl(id)),
    staleTime: 0,
    refetchInterval: (query) => (jobActive(query.state.data?.lastJob?.status) ? 1000 : false),
  });
}

export function useParticipants(id: string, version: string | undefined) {
  return useQuery({
    queryKey: ["league", "participants", id, version],
    queryFn: () => http.get<ParticipantItem[]>(`${seasonUrl(id)}/participants`),
    staleTime: 0,
  });
}

export function useCompetitionResults(id: string, competitionId: string | null, version: string | undefined) {
  return useQuery({
    queryKey: ["league", "results", id, competitionId, version],
    queryFn: () => http.get<CompetitionResultItem[]>(`${seasonUrl(id)}/competitions/${encodeURIComponent(competitionId ?? "")}/results`),
    enabled: competitionId !== null,
    staleTime: 0,
  });
}

export function useAdjustments(id: string, version: string | undefined) {
  return useQuery({
    queryKey: ["league", "adjustments", id, version],
    queryFn: () => http.get<AdjustmentItem[]>(`${seasonUrl(id)}/adjustments`),
    staleTime: 0,
  });
}

export function useCandidates(id: string, enabled: boolean) {
  return useQuery({
    queryKey: ["league", "candidates", id],
    queryFn: () => http.get<CandidateCompetition[]>(`${seasonUrl(id)}/candidates`),
    enabled,
    staleTime: 0,
  });
}

export function useOptOuts() {
  return useQuery({ queryKey: ["league", "opt-outs"], queryFn: () => http.get<OptOutItem[]>(`${base}/opt-outs`), staleTime: 0 });
}

/** Every league mutation refreshes every league query (they are small). */
function useLeagueMutation<TVars, TResult = void>(request: (vars: TVars) => Promise<TResult>) {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: request,
    onSuccess: async () => {
      await qc.invalidateQueries({ queryKey: ["league"] });
    },
  });
}

export const useCreateSeason = () => useLeagueMutation((body: SeasonBody) => http.post<{ id: string }>(`${base}/seasons`, body));
export const useUpdateSeason = (id: string) => useLeagueMutation((body: SeasonBody) => http.put(seasonUrl(id), body));
export const useSetCompetition = (id: string) =>
  useLeagueMutation((v: { competitionId: string; category: string }) =>
    http.put(`${seasonUrl(id)}/competitions/${encodeURIComponent(v.competitionId.trim())}`, { category: v.category }),
  );
export const useRemoveCompetition = (id: string) =>
  useLeagueMutation((competitionId: string) => http.delete(`${seasonUrl(id)}/competitions/${encodeURIComponent(competitionId)}`));
export const useProcessCompetition = (id: string) =>
  useLeagueMutation((v: { competitionId: string; refresh: boolean }) =>
    http.post<LeagueJob>(`${seasonUrl(id)}/competitions/${encodeURIComponent(v.competitionId)}/process`, { refresh: v.refresh }),
  );
export const useStartProposal = (id: string) =>
  useLeagueMutation((rebalance: boolean) => http.post<LeagueJob>(`${seasonUrl(id)}/start-proposal`, { rebalance }));
export const useStartSeason = (id: string) => useLeagueMutation(() => http.post(`${seasonUrl(id)}/start`, {}));
export const useRescore = (id: string) => useLeagueMutation(() => http.post<LeagueJob>(`${seasonUrl(id)}/rescore`, {}));
export const useCloseProposal = (id: string) => useLeagueMutation(() => http.post<LeagueJob>(`${seasonUrl(id)}/close-proposal`, {}));
export const useCloseSeason = (id: string) => useLeagueMutation(() => http.post(`${seasonUrl(id)}/close`, {}));
export const useAdjust = (id: string) =>
  useLeagueMutation((v: { accountId: string; points: number; reason: string }) => http.post(`${seasonUrl(id)}/adjustments`, v));
export const useAddOptOut = () => useLeagueMutation((wcaId: string) => http.post(`${base}/opt-outs`, { wcaId: wcaId.trim().toUpperCase() }));
export const useRemoveOptOut = () => useLeagueMutation((accountId: string) => http.delete(`${base}/opt-outs/${accountId}`));

/** Standings CSV (both tracks); not a league mutation, so nothing is invalidated. */
export function useExportStandings(id: string) {
  return useMutation({ mutationFn: () => http.download(`${seasonUrl(id)}/export`, {}) });
}

// Familiares requests (PR 4b): inbox, card with the WCA profile, approve from a season, reject with a reason.
const familyUrl = `${base}/family-requests`;

export function useFamilyRequests() {
  return useQuery({ queryKey: ["league", "family-requests"], queryFn: () => http.get<FamilyRequestsView>(familyUrl), staleTime: 0 });
}

export function useFamilyRequest(id: string) {
  return useQuery({
    queryKey: ["league", "family-request", id],
    queryFn: () => http.get<FamilyRequestDetail>(`${familyUrl}/${id}`),
    staleTime: 0,
  });
}

export const useApproveFamilyRequest = (id: string) =>
  useLeagueMutation((seasonId: string) => http.post<FamilyApproval>(`${familyUrl}/${id}/approve`, { seasonId }));
export const useRejectFamilyRequest = (id: string) =>
  useLeagueMutation((reason: string) => http.post(`${familyUrl}/${id}/reject`, { reason }));

// Members without a WCA ID (PR 5b): reminders and "¿Eres tú?" matches.
export type UnlinkedMembersView = components["schemas"]["UnlinkedMembersView"];
export type UnlinkedMember = components["schemas"]["UnlinkedMember"];
export type WcaMatchItem = components["schemas"]["WcaMatchItem"];
export type RemindersSent = components["schemas"]["RemindersSent"];
const wcaPendingUrl = `${base}/wca-pending`;

export function useWcaPending() {
  return useQuery({ queryKey: ["league", "wca-pending"], queryFn: () => http.get<UnlinkedMembersView>(wcaPendingUrl), staleTime: 0 });
}

export const useSendWcaReminders = () =>
  useLeagueMutation((accountIds: string[] | null) => http.post<RemindersSent>(`${wcaPendingUrl}/remind`, { accountIds }));
export const useDismissWcaMatch = () => useLeagueMutation((id: string) => http.delete(`${wcaPendingUrl}/matches/${id}`));
