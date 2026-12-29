// Form schemas (zod). Messages are Spanish; the API validates again.
import { z } from "zod";

const required = "Campo obligatorio";
const dateText = z
  .string()
  .regex(/^\d{4}-\d{2}-\d{2}$/, "Indica una fecha válida");

/** Reason recorded in the audit / sensitive-access log (3-200 characters). */
export const reasonSchema = z
  .string()
  .trim()
  .min(3, "Indica el motivo (mínimo 3 caracteres)")
  .max(200, "Máximo 200 caracteres");

export const reasonFormSchema = z.object({ reason: reasonSchema });
export type ReasonForm = z.infer<typeof reasonFormSchema>;

/** "10", "10,50" and "10.5" -> number; NaN when invalid. */
export function parseAmount(text: string): number {
  const normalized = text.trim().replace(",", ".");
  if (!/^\d+(\.\d{1,2})?$/.test(normalized)) return Number.NaN;
  return Number(normalized);
}

export const manualMembershipSchema = z.object({
  paidOn: dateText,
  amount: z
    .string()
    .refine(
      (v) => parseAmount(v) > 0,
      "Indica un importe válido (por ejemplo 10 o 10,50)",
    ),
  method: z.enum(["cash", "transfer", "bizum"]),
  note: z.string().trim().max(200, "Máximo 200 caracteres"),
  sendWelcome: z.boolean(),
});
export type ManualMembershipForm = z.infer<typeof manualMembershipSchema>;

export const terminateSchema = z.object({
  effective: z.enum(["period_end", "immediate"]),
  stripeAction: z.enum(["cancel", "none"]),
  reason: reasonSchema,
  sendEmail: z.boolean(),
});
export type TerminateForm = z.infer<typeof terminateSchema>;

export const historicalSinceSchema = z.object({
  date: dateText,
  reason: reasonSchema,
});
export type HistoricalSinceForm = z.infer<typeof historicalSinceSchema>;

export const personEditSchema = z.object({
  firstName: z
    .string()
    .trim()
    .min(1, required)
    .max(100, "Máximo 100 caracteres"),
  lastName: z
    .string()
    .trim()
    .min(1, required)
    .max(100, "Máximo 100 caracteres"),
  wcaId: z
    .string()
    .trim()
    .toUpperCase()
    .refine(
      (v) => v === "" || /^\d{4}[A-Z]{4}\d{2}$/.test(v),
      "WCA ID no válido (por ejemplo 2015PEPE01)",
    ),
});
export type PersonEditForm = z.infer<typeof personEditSchema>;

export const EXPORT_COLUMNS = [
  { value: "firstName", label: "Nombre", sensitive: false },
  { value: "lastName", label: "Apellidos", sensitive: false },
  { value: "username", label: "Usuario", sensitive: false },
  { value: "email", label: "Correo electrónico", sensitive: false },
  { value: "wcaId", label: "WCA ID", sensitive: false },
  { value: "state", label: "Estado", sensitive: false },
  { value: "memberSince", label: "Socio desde", sensitive: false },
  { value: "memberUntil", label: "Socio hasta", sensitive: false },
  {
    value: "renewsAutomatically",
    label: "Renovación automática",
    sensitive: false,
  },
  { value: "isMinor", label: "Menor", sensitive: false },
  { value: "origin", label: "Origen", sensitive: false },
  { value: "nif", label: "NIF", sensitive: true },
  { value: "phone", label: "Teléfono", sensitive: true },
] as const;

export const exportSchema = z
  .object({
    format: z.enum(["xlsx", "csv"]),
    columns: z.array(z.string()).min(1, "Elige al menos una columna"),
    includeSensitive: z.boolean(),
    reason: z.string().trim().max(200, "Máximo 200 caracteres"),
  })
  .superRefine((value, ctx) => {
    const sensitive = new Set<string>(
      EXPORT_COLUMNS.filter((c) => c.sensitive).map((c) => c.value),
    );
    if (
      !value.includeSensitive &&
      value.columns.some((c) => sensitive.has(c))
    ) {
      ctx.addIssue({
        code: "custom",
        path: ["columns"],
        message:
          'Las columnas sensibles requieren marcar "Incluir datos sensibles"',
      });
    }
    if (value.includeSensitive && value.reason.length < 3) {
      ctx.addIssue({
        code: "custom",
        path: ["reason"],
        message: "Indica el motivo (mínimo 3 caracteres)",
      });
    }
  });
export type ExportForm = z.infer<typeof exportSchema>;

/** "Añadir tutor" in the person file: the guardian's user name and the reason. */
export const addGuardianSchema = z.object({
  guardianUsername: z.string().trim().min(1, required).max(60, "Máximo 60 caracteres"),
  reason: reasonSchema,
});
export type AddGuardianForm = z.infer<typeof addGuardianSchema>;
