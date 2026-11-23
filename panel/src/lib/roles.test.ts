import { describe, expect, it } from "vitest";
import { roleLabel, sameRoles, toggleRole } from "./roles";

describe("roles", () => {
  it("labels roles in Spanish and falls back to the raw value", () => {
    expect(roleLabel("board")).toBe("Junta directiva");
    expect(roleLabel("content_editor")).toBe("Editor de contenido");
    expect(roleLabel("x")).toBe("x");
  });
  it("toggles roles keeping the canonical order", () => {
    expect(toggleRole(["content_editor"], "board", true)).toEqual([
      "board",
      "content_editor",
    ]);
    expect(toggleRole(["board", "content_editor"], "board", false)).toEqual([
      "content_editor",
    ]);
    expect(toggleRole([], "board", false)).toEqual([]);
  });
  it("compares role sets regardless of order", () => {
    expect(
      sameRoles(["board", "content_editor"], ["content_editor", "board"]),
    ).toBe(true);
    expect(sameRoles(["board"], [])).toBe(false);
  });
});
