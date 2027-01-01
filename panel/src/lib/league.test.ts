import { describe, expect, it } from "vitest";
import {
  categoryLabel,
  eventName,
  familyKindLabel,
  familyStatusColor,
  familyStatusLabel,
  formatWcaResult,
  groupByDivision,
  jobActive,
  jobKindLabel,
  jobOutcome,
  maxPointsRange,
  movementLabel,
  remindersSentText,
  seasonStatusLabel,
  trackLabel,
} from "./league";

describe("league helpers", () => {
  it("labels statuses, categories, tracks and movements", () => {
    expect(seasonStatusLabel("running")).toBe("En curso");
    expect(categoryLabel("gold")).toBe("Oro (×3)");
    expect(trackLabel("family")).toBe("Familiares");
    expect(movementLabel("up")).toBe("Sube");
    expect(movementLabel("stay")).toBe("");
  });

  it("knows when a job is still going", () => {
    expect(jobActive("queued")).toBe(true);
    expect(jobActive("running")).toBe(true);
    expect(jobActive("succeeded")).toBe(false);
    expect(jobActive(undefined)).toBe(false);
  });

  it("describes a finished job", () => {
    expect(
      jobOutcome({
        kind: "start_proposal",
        status: "succeeded",
        summary: JSON.stringify({ standard: 25, family: 4, familyHeld: true, divisionSizes: [10, 15] }),
      }),
    ).toBe("25 participantes en 2 divisiones (10, 15); Familiares: 4.");
    expect(jobOutcome({ kind: "process_competition", status: "succeeded", summary: '{"scored":12,"fullTies":2}' })).toBe(
      "12 personas puntúan; 2 con empate total.",
    );
    expect(jobOutcome({ kind: "process_competition", status: "failed", errorCode: "results_not_published" })).toBe(
      "La WCA todavía no ha publicado los resultados.",
    );
    expect(jobOutcome({ kind: "close_proposal", status: "succeeded", summary: null })).toBe("Hecho.");
    expect(jobOutcome({ kind: "rescore", status: "running" })).toBe("En marcha…");
  });

  it("groups by division with Familiares last", () => {
    const groups = groupByDivision([
      { track: "family", division: 1, id: "f" },
      { track: "standard", division: 2, id: "b" },
      { track: "standard", division: 1, id: "a" },
    ]);
    expect(groups.map((g) => g.title)).toEqual(["División 1", "División 2", "Familiares"]);
  });

  it("gives the allowed range of X", () => {
    expect(maxPointsRange(10)).toEqual({ min: 5, max: 9 });
    expect(maxPointsRange(7)).toEqual({ min: 4, max: 6 });
  });
});

describe("Familiares helpers", () => {
  it("labels requests", () => {
    expect([familyKindLabel("join"), familyKindLabel("leave")]).toEqual(["Entrar", "Salir"]);
    expect(["pending", "approved", "rejected", "cancelled"].map(familyStatusLabel)).toEqual(["Pendiente", "Aprobada", "Rechazada", "Retirada"]);
    expect(familyStatusColor("approved")).toBe("green");
    expect(eventName("pyram")).toBe("Pyraminx");
    expect(eventName("xyz")).toBe("xyz");
  });

  it("formats WCA results like the WCA", () => {
    expect(formatWcaResult("333", "single", 705)).toBe("7.05");
    expect(formatWcaResult("333", "average", 6230)).toBe("1:02.30");
    expect(formatWcaResult("666", "average", 360000)).toBe("1:00:00.00");
    expect(formatWcaResult("333fm", "single", 28)).toBe("28");
    expect(formatWcaResult("333fm", "average", 3033)).toBe("30,33");
    // 0DDTTTTTMM: 99 − 8 points = 91, 3456 s, 1 missed → 9/10 in 57:36.
    expect(formatWcaResult("333mbf", "single", 910345601)).toBe("9/10 57:36");
    expect(formatWcaResult("333", "average", null)).toBe("—");
    expect(formatWcaResult("333", "single", -1)).toBe("—");
  });
});

describe("nightly job", () => {
  it("names the nightly job", () => {
    expect(jobKindLabel("nightly")).toBe("Proceso nocturno");
  });
});

describe("members without a WCA ID", () => {
  it("summarises the reminders sent", () => {
    expect(remindersSentText(3, 0)).toBe("Recordatorio enviado a 3 socios.");
    expect(remindersSentText(1, 1)).toBe("Recordatorio enviado a 1 socio (1 ya lo había recibido hoy).");
    expect(remindersSentText(0, 2)).toBe("No se ha enviado ningún recordatorio (2 ya lo habían recibido hoy).");
  });
});
