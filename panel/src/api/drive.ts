// "Guardar en Drive" (board): the member export and the VAT report as a Google Sheet in the board's Drive folder.
// Offered only when `/api/admin/me` says `driveExport` (the server has a folder configured).
import { useMutation } from "@tanstack/react-query";
import { http, useMe } from "./client";
import type { VatExportBody } from "./reports";
import type { components } from "./schema.gen";

export type DriveSaved = components["schemas"]["DriveExportResponse"];
type MemberExportBody = components["schemas"]["ExportBody"];

export function useDriveExportEnabled(): boolean {
  return useMe().data?.driveExport === true;
}

export function useSaveMembersToDrive() {
  return useMutation({
    mutationFn: (body: MemberExportBody) => http.post<DriveSaved>("/api/admin/members/export/drive", body),
  });
}

export function useSaveVatToDrive() {
  return useMutation({
    mutationFn: (body: VatExportBody) => http.post<DriveSaved>("/api/admin/reports/vat/export/drive", body),
  });
}
