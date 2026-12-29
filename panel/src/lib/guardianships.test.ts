import { describe, expect, it } from "vitest";
import { addGuardianSchema } from "./schemas";

describe("addGuardianSchema", () => {
  it("needs a user name and a 3-200 character reason", () => {
    expect(addGuardianSchema.safeParse({ guardianUsername: " ana ", reason: "Fallecimiento del tutor" }).success).toBe(true);
    expect(addGuardianSchema.safeParse({ guardianUsername: "", reason: "Motivo válido" }).success).toBe(false);
    expect(addGuardianSchema.safeParse({ guardianUsername: "ana", reason: "no" }).success).toBe(false);
  });

  it("trims the user name", () => {
    const parsed = addGuardianSchema.parse({ guardianUsername: "  ana  ", reason: "Motivo válido" });
    expect(parsed.guardianUsername).toBe("ana");
  });
});
