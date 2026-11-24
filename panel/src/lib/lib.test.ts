import { describe, expect, it } from "vitest";
import {
  auditActionLabel,
  auditDetail,
  buildQuery,
  formatDate,
  formatMoney,
  pageCount,
  stateLabel,
} from "./format";
import {
  exportSchema,
  manualMembershipSchema,
  parseAmount,
  personEditSchema,
  reasonSchema,
  terminateSchema,
} from "./schemas";

describe("format", () => {
  it("formats dates without time zone shifts", () => {
    expect(formatDate("2026-03-14")).toBe("14 mar 2026");
    expect(formatDate(null)).toBe("—");
    expect(formatDate("garbage")).toBe("—");
  });
  it("formats money in euros", () => {
    expect(formatMoney(10)).toMatch(/10,00\s?€/);
  });
  it("builds query strings skipping empty values", () => {
    expect(buildQuery({ q: "ana", page: 2, state: "", minor: undefined })).toBe(
      "?q=ana&page=2",
    );
    expect(buildQuery({ q: "" })).toBe("");
  });
  it("labels states and counts pages", () => {
    expect(stateLabel("scheduled_cancellation")).toBe("Baja programada");
    expect(stateLabel("other")).toBe("other");
    expect(pageCount(0, 50)).toBe(1);
    expect(pageCount(101, 50)).toBe(3);
  });
});

describe("schemas", () => {
  it("requires a 3-200 character reason", () => {
    expect(reasonSchema.safeParse("ok").success).toBe(false);
    expect(reasonSchema.safeParse("  alta en mano ").success).toBe(true);
    expect(reasonSchema.safeParse("x".repeat(201)).success).toBe(false);
  });
  it("parses amounts with comma or dot", () => {
    expect(parseAmount("10,50")).toBe(10.5);
    expect(parseAmount("10")).toBe(10);
    expect(parseAmount("abc")).toBeNaN();
    expect(parseAmount("1.234")).toBeNaN();
  });
  it("validates the manual membership form", () => {
    const ok = {
      paidOn: "2026-11-20",
      amount: "10",
      method: "cash",
      note: "",
      sendWelcome: false,
    };
    expect(manualMembershipSchema.safeParse(ok).success).toBe(true);
    expect(
      manualMembershipSchema.safeParse({ ...ok, amount: "0" }).success,
    ).toBe(false);
    expect(
      manualMembershipSchema.safeParse({ ...ok, method: "card" }).success,
    ).toBe(false);
    expect(
      manualMembershipSchema.safeParse({ ...ok, paidOn: "20/11/2026" }).success,
    ).toBe(false);
  });
  it("validates the termination form", () => {
    const ok = {
      effective: "immediate",
      stripeAction: "none",
      reason: "a petición",
      sendEmail: false,
    };
    expect(terminateSchema.safeParse(ok).success).toBe(true);
    expect(terminateSchema.safeParse({ ...ok, reason: "" }).success).toBe(
      false,
    );
  });
  it("validates and normalises the person edit form", () => {
    const parsed = personEditSchema.parse({
      firstName: " Ana ",
      lastName: "Pérez",
      wcaId: "2015pepe01",
    });
    expect(parsed).toEqual({
      firstName: "Ana",
      lastName: "Pérez",
      wcaId: "2015PEPE01",
    });
    expect(
      personEditSchema.safeParse({ firstName: "A", lastName: "B", wcaId: "" })
        .success,
    ).toBe(true);
    expect(
      personEditSchema.safeParse({
        firstName: "A",
        lastName: "B",
        wcaId: "bad",
      }).success,
    ).toBe(false);
  });
  it("requires a reason and the flag for sensitive export columns", () => {
    const base = {
      format: "xlsx",
      columns: ["email"],
      includeSensitive: false,
      reason: "",
    };
    expect(exportSchema.safeParse(base).success).toBe(true);
    expect(exportSchema.safeParse({ ...base, columns: ["nif"] }).success).toBe(
      false,
    );
    expect(
      exportSchema.safeParse({
        ...base,
        columns: ["nif"],
        includeSensitive: true,
      }).success,
    ).toBe(false);
    expect(
      exportSchema.safeParse({
        ...base,
        columns: ["nif"],
        includeSensitive: true,
        reason: "gestoría",
      }).success,
    ).toBe(true);
    expect(exportSchema.safeParse({ ...base, columns: [] }).success).toBe(
      false,
    );
  });
});

describe("audit helpers", () => {
  it("labels known actions and keeps unknown ones", () => {
    expect(auditActionLabel("sensitive.view")).toBe(
      "Consulta de datos sensibles",
    );
    expect(auditActionLabel("x.y")).toBe("x.y");
  });

  it("summarises reason and field names only", () => {
    expect(auditDetail(null)).toBe("");
    expect(
      auditDetail({ reason: "Ver edad", fields: ["a", "b"], other: "ignored" }),
    ).toBe("Motivo: Ver edad · Campos: a, b");
  });
});
