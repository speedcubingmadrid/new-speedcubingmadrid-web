import { describe, expect, it } from "vitest";
import { canErase, confirmationMatches, isOwnAccount, requesterName } from "./privacy";

describe("requesterName", () => {
  it("joins the names and handles erased accounts", () => {
    expect(requesterName({ firstName: "Ana", lastName: "García", accountErased: false })).toBe("Ana García");
    expect(requesterName({ firstName: null, lastName: null, accountErased: false })).toBe("Sin nombre");
    expect(requesterName({ firstName: "Cuenta", lastName: "eliminada", accountErased: true })).toBe("Cuenta ya borrada");
  });
});

describe("canErase", () => {
  it("only offers erasure for open requests of existing accounts", () => {
    expect(canErase({ status: "open", accountErased: false, username: "ana.garcia" })).toBe(true);
    expect(canErase({ status: "handled", accountErased: false, username: "ana.garcia" })).toBe(false);
    expect(canErase({ status: "open", accountErased: true, username: null })).toBe(false);
  });
});

describe("confirmationMatches", () => {
  it("compares the typed user name exactly (trimmed, case sensitive)", () => {
    expect(confirmationMatches(" ana.garcia ", "ana.garcia")).toBe(true);
    expect(confirmationMatches("Ana.Garcia", "ana.garcia")).toBe(false);
    expect(confirmationMatches("", null)).toBe(false);
  });
});

describe("isOwnAccount", () => {
  it("is true only for the account linked to the admin session", () => {
    expect(isOwnAccount("a", "a")).toBe(true);
    expect(isOwnAccount("a", "b")).toBe(false);
    expect(isOwnAccount("a", null)).toBe(false);
    expect(isOwnAccount("a", undefined)).toBe(false);
  });
});
