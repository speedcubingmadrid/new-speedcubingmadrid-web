import { describe, expect, it } from "vitest";
import {
  categoryLabel,
  groupByDivision,
  jobActive,
  jobOutcome,
  maxPointsRange,
  movementLabel,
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
