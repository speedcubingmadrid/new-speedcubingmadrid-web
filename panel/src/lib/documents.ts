// Helpers of the "Documentos de socios" screen. Pure, unit tested; the API validates everything again (magic bytes included).
import { z } from "zod";
import type { DocumentCategory } from "../api/types";

export const DEFAULT_MAX_BYTES = 20 * 1024 * 1024;

export const CATEGORY_OPTIONS: { value: DocumentCategory; label: string }[] = [
  { value: "actas", label: "Actas" },
  { value: "cuentas", label: "Cuentas" },
  { value: "otros", label: "Otros" },
];

export function categoryLabel(category: string): string {
  return (
    CATEGORY_OPTIONS.find((option) => option.value === category)?.label ??
    category
  );
}

/** Extensions the API accepts (it decides by content, this only gives early feedback). */
export const ALLOWED_EXTENSIONS = [
  "pdf",
  "xlsx",
  "docx",
  "odt",
  "ods",
  "png",
  "jpg",
  "jpeg",
] as const;

export const FILE_ACCEPT = ALLOWED_EXTENSIONS.map((ext) => `.${ext}`).join(",");

/** "850 B", "12,4 KB", "3,2 MB". */
export function formatSize(bytes: number): string {
  if (!Number.isFinite(bytes) || bytes < 0) return "—";
  const format = (value: number) =>
    new Intl.NumberFormat("es-ES", { maximumFractionDigits: 1 }).format(value);
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${format(bytes / 1024)} KB`;
  return `${format(bytes / (1024 * 1024))} MB`;
}

/** Spanish message when the chosen file cannot be uploaded, or null when it looks fine. */
export function fileProblem(
  file: { name: string; size: number },
  maxBytes: number = DEFAULT_MAX_BYTES,
): string | null {
  if (file.size === 0) return "El archivo está vacío.";
  if (file.size > maxBytes)
    return `El archivo supera el máximo de ${formatSize(maxBytes)}.`;
  const extension = file.name.includes(".")
    ? file.name.split(".").pop()?.toLowerCase()
    : undefined;
  if (
    !extension ||
    !(ALLOWED_EXTENSIONS as readonly string[]).includes(extension)
  ) {
    return "Solo se admiten PDF, Word, Excel, OpenDocument, PNG y JPG.";
  }
  return null;
}

export const documentSchema = z.object({
  title: z
    .string()
    .trim()
    .min(3, "Mínimo 3 caracteres")
    .max(150, "Máximo 150 caracteres"),
  category: z.enum(["actas", "cuentas", "otros"]),
  date: z.string().regex(/^\d{4}-\d{2}-\d{2}$/, "Indica una fecha válida"),
});
export type DocumentForm = z.infer<typeof documentSchema>;

/** Multipart body of `POST /api/admin/member-documents` (text fields first, then the file). */
export function buildUploadForm(values: DocumentForm, file: File): FormData {
  const form = new FormData();
  form.append("title", values.title.trim());
  form.append("category", values.category);
  form.append("date", values.date);
  form.append("file", file, file.name);
  return form;
}
