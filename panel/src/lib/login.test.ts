import { describe, expect, it } from "vitest";
import { googleLoginUrl, loginErrorMessage } from "./login";

describe("login", () => {
  it("maps the callback error codes to Spanish messages", () => {
    expect(loginErrorMessage(null)).toBeNull();
    expect(loginErrorMessage("not_allowed")).toContain("no tiene acceso");
    expect(loginErrorMessage("wrong_domain")).toContain("@speedcubingmadrid.org");
    expect(loginErrorMessage("something_new")).toBe(loginErrorMessage("failed"));
  });

  it("returns to the current panel page without the error", () => {
    expect(googleLoginUrl("/admin/ficha/1", "?login_error=failed&tab=x")).toBe(
      "/api/auth/admin-google?returnUrl=" + encodeURIComponent("/admin/ficha/1?tab=x"),
    );
    expect(googleLoginUrl("/admin/")).toBe(
      "/api/auth/admin-google?returnUrl=" + encodeURIComponent("/admin/"),
    );
  });

  it("never returns outside the panel", () => {
    expect(googleLoginUrl("/cuenta")).toBe(
      "/api/auth/admin-google?returnUrl=" + encodeURIComponent("/admin/"),
    );
  });
});
