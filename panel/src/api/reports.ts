// VAT report (board): JSON for the screen, file download (the payer NIF only with a reason, under recent_auth).
import { useMutation, useQuery } from "@tanstack/react-query";
import { http } from "./client";
import type { components } from "./schema.gen";

export type VatReport = components["schemas"]["VatReportResponse"];
export type VatReportRow = components["schemas"]["VatReportRow"];
export type VatReportTotals = components["schemas"]["VatReportTotals"];
export type VatExportBody = components["schemas"]["VatExportBody"];

export function useVatReport(year: number, quarter: number | null) {
  const query = quarter ? `?year=${year}&quarter=${quarter}` : `?year=${year}`;
  return useQuery({
    queryKey: ["vat-report", year, quarter],
    queryFn: () => http.get<VatReport>(`/api/admin/reports/vat${query}`),
    staleTime: 0,
  });
}

export function useVatExport() {
  return useMutation({
    mutationFn: (body: VatExportBody) => http.download("/api/admin/reports/vat/export", body),
  });
}
