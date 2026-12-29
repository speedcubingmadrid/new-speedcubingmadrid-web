import { describe, expect, it } from "vitest";
import {
  canCloseSessions,
  canResetTwoFactor,
  canUnlinkWca,
  canUnlock,
  lockLabel,
  twoFactorLabel,
  usernameMatches,
} from "./security";

const base = {
  twoFactorEnabled: false,
  twoFactorPending: false,
  recoveryCodesRemaining: 0,
  lockedOut: false,
  sessionsActive: 0,
};

describe("security actions availability", () => {
  it("offers the 2FA reset only when 2FA is on or half set up", () => {
    expect(canResetTwoFactor(base)).toBe(false);
    expect(canResetTwoFactor({ ...base, twoFactorEnabled: true })).toBe(true);
    expect(canResetTwoFactor({ ...base, twoFactorPending: true })).toBe(true);
  });
  it("enables unlock only for a locked account", () => {
    expect(canUnlock(base)).toBe(false);
    expect(canUnlock({ ...base, lockedOut: true })).toBe(true);
  });
  it("offers the WCA unlink only for a linked account", () => {
    expect(canUnlinkWca({ wcaLinked: false })).toBe(false);
    expect(canUnlinkWca({ wcaLinked: true })).toBe(true);
  });
  it("enables closing sessions only when there are open ones", () => {
    expect(canCloseSessions(base)).toBe(false);
    expect(canCloseSessions({ ...base, sessionsActive: 2 })).toBe(true);
  });
});

describe("labels", () => {
  it("describes the second factor", () => {
    expect(twoFactorLabel(base)).toBe("Desactivada");
    expect(twoFactorLabel({ ...base, twoFactorPending: true })).toBe(
      "Sin terminar de activar",
    );
    expect(
      twoFactorLabel({
        ...base,
        twoFactorEnabled: true,
        recoveryCodesRemaining: 10,
      }),
    ).toBe("Activada (10 códigos de recuperación)");
    expect(
      twoFactorLabel({
        ...base,
        twoFactorEnabled: true,
        recoveryCodesRemaining: 1,
      }),
    ).toBe("Activada (1 código de recuperación)");
  });
  it("shows the lock end in Madrid time", () => {
    expect(lockLabel({ lockedOut: false, lockedUntil: null })).toBe("No");
    expect(lockLabel({ lockedOut: true, lockedUntil: null })).toBe("Sí");
    expect(
      lockLabel({ lockedOut: true, lockedUntil: "2026-11-22T13:35:00Z" }),
    ).toBe("Sí, hasta las 14:35");
  });
});

describe("usernameMatches", () => {
  it("compares the typed user name exactly after trimming", () => {
    expect(usernameMatches(" ana.garcia ", "ana.garcia")).toBe(true);
    expect(usernameMatches("Ana.Garcia", "ana.garcia")).toBe(false);
    expect(usernameMatches("", "")).toBe(false);
  });
});
