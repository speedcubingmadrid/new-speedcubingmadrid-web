// API DTO types: aliases of the schemas generated from the API's OpenAPI document (`npm run gen:api`, see D-059).
// Never hand-write a DTO here; the only hand-written types are the ones the document cannot express (each says why).
import type { components } from "./schema.gen";

type Schemas = components["schemas"];

/**
 * Web roles. The API documents roles as plain `string` (the server validates the set), so the union is narrowed by hand:
 * OpenAPI has no enum for it.
 */
export type AdminRole = "board" | "content_editor";

/** Categories of the members-only documents. Narrowed by hand for the same reason as `AdminRole`. */
export type DocumentCategory = "actas" | "cuentas" | "otros";

export type Me = Omit<Schemas["AdminMeResponse"], "roles"> & {
  roles: AdminRole[];
};

export type PersonListItem = Omit<Schemas["PersonListItem"], "roles"> & {
  /** Web roles of the member account. */
  roles: AdminRole[];
};

export type PersonFile = Omit<Schemas["PersonFile"], "roles"> & {
  roles: AdminRole[];
};

export type MemberListItem = Schemas["MemberListItem"];
export type Dashboard = Schemas["DashboardResponse"];
export type PeriodItem = Schemas["PeriodItem"];
export type PaymentItem = Schemas["PaymentItem"];
export type ConsentItem = Schemas["ConsentItem"];
export type MemberFile = Schemas["MemberFileResponse"];
export type MemberReveal = Schemas["RevealResponse"];

/**
 * Row of the audit log. `data` is only present in the per-person history. The API sends a free-form JSON object that OpenAPI
 * can only describe as `unknown`, so it is narrowed by hand to the object the panel reads.
 */
export type AuditEntry = Omit<Schemas["AuditEntryDto"], "data"> & {
  data: Record<string, unknown> | null;
};
export type RecurringJob = Schemas["RecurringJobInfo"];
export type SystemStatus = Omit<Schemas["SystemResponse"], "audit"> & {
  audit: AuditEntry[];
};

/** Members-only document as the admin API lists it (`GET /api/admin/member-documents`). */
export type MemberDocument = Omit<Schemas["AdminDocumentItem"], "category"> & {
  category: DocumentCategory;
};

/** Link of the members' area to a Google Drive folder or file (`GET /api/admin/member-links`, D-068). */
export type MemberLink = Omit<Schemas["AdminLinkItem"], "category"> & {
  category: DocumentCategory;
};

/** `maxBytes` is the upload limit enforced by the API. */
export type MemberDocumentList = Omit<
  Schemas["AdminDocumentsResponse"],
  "items"
> & {
  items: MemberDocument[];
};

/** UI state of the member list filters (query-string strings); it is not an API schema. `minor` is '' | 'true' | 'false'. */
export interface MemberFilters {
  q: string;
  state: string;
  origin: string;
  minor: string;
  joinedFrom: string;
  joinedTo: string;
}
