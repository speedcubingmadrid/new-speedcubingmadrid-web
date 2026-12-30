import { describe, expect, it } from "vitest";
import { conflictKindLabel, pendingCount, personName } from "./pendings";

describe("pendings", () => {
  it("labels the conflict kinds and keeps unknown ones", () => {
    expect(conflictKindLabel("signup")).toBe("Alta con la WCA");
    expect(conflictKindLabel("nightly")).toBe("Comprobación nocturna");
    expect(conflictKindLabel("otro")).toBe("otro");
  });

  it("names people and erased accounts", () => {
    expect(personName({ firstName: "Ana", lastName: "García" })).toBe("Ana García");
    expect(personName(null)).toBe("Cuenta eliminada");
  });

  it("counts", () => {
    expect(pendingCount(0)).toBe("Nada pendiente");
    expect(pendingCount(1)).toBe("1 pendiente");
    expect(pendingCount(4)).toBe("4 pendientes");
  });
});
