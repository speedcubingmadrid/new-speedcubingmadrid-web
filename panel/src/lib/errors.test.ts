import { describe, expect, it } from "vitest";
import { ApiRequestError } from "../api/http";
import { errorMessage } from "./errors";

describe("errorMessage", () => {
  it("maps known codes", () => {
    expect(
      errorMessage(new ApiRequestError(409, "x", "concurrency_conflict")),
    ).toContain("modificado");
    expect(
      errorMessage(new ApiRequestError(409, "x", "already_member")),
    ).toContain("ya es socia");
  });
  it("maps statuses and unknown errors", () => {
    expect(errorMessage(new ApiRequestError(403))).toContain("permiso");
    expect(errorMessage(new ApiRequestError(0))).toContain("conectar");
    expect(errorMessage(new ApiRequestError(500))).toContain("inesperado");
    expect(errorMessage(new Error("boom"))).toContain("inesperado");
  });
  it("shows the API title for plain validation failures", () => {
    expect(errorMessage(new ApiRequestError(400, "Importe inválido"))).toBe(
      "Importe inválido",
    );
  });
});
