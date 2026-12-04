import { describe, expect, it, vi } from "vitest";
import {
  ApiRequestError,
  createHttpClient,
  filenameFromDisposition,
} from "./http";

function jsonResponse(status: number, body: unknown): Response {
  return new Response(body === undefined ? null : JSON.stringify(body), {
    status,
    headers: { "content-type": "application/json" },
  });
}

const csrfOk = () =>
  jsonResponse(200, { headerName: "X-CSRF-TOKEN", token: "t1" });

describe("http client", () => {
  it("sends GET without CSRF and parses JSON", async () => {
    const fetchImpl = vi
      .fn<typeof fetch>()
      .mockResolvedValue(jsonResponse(200, { a: 1 }));
    const http = createHttpClient(fetchImpl);
    expect(await http.get("/api/admin/me")).toEqual({ a: 1 });
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });

  it("adds the CSRF header on mutations", async () => {
    const fetchImpl = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(csrfOk())
      .mockResolvedValueOnce(jsonResponse(200, { ok: true }));
    const http = createHttpClient(fetchImpl);
    await http.post("/api/admin/x", { b: 2 });
    const init = fetchImpl.mock.calls[1]?.[1];
    expect((init?.headers as Record<string, string>)["X-CSRF-TOKEN"]).toBe(
      "t1",
    );
    expect(init?.credentials).toBe("same-origin");
  });

  it("refreshes the token once when the API rejects it", async () => {
    const fetchImpl = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(csrfOk())
      .mockResolvedValueOnce(jsonResponse(403, { code: "csrf_invalid" }))
      .mockResolvedValueOnce(csrfOk())
      .mockResolvedValueOnce(jsonResponse(200, { ok: true }));
    const http = createHttpClient(fetchImpl);
    expect(await http.post("/api/admin/x", {})).toEqual({ ok: true });
    expect(fetchImpl).toHaveBeenCalledTimes(4);
  });

  it("reports 401 to the session handler and throws", async () => {
    const onUnauthorized = vi.fn();
    const fetchImpl = vi
      .fn<typeof fetch>()
      .mockResolvedValue(jsonResponse(401, { code: "x" }));
    const http = createHttpClient(fetchImpl, onUnauthorized);
    await expect(http.get("/api/admin/members")).rejects.toBeInstanceOf(
      ApiRequestError,
    );
    expect(onUnauthorized).toHaveBeenCalledOnce();
  });

  it("exposes the ProblemDetails code (409 concurrency_conflict)", async () => {
    const fetchImpl = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(csrfOk())
      .mockResolvedValueOnce(
        jsonResponse(409, { title: "Conflicto", code: "concurrency_conflict" }),
      );
    const http = createHttpClient(fetchImpl);
    await expect(http.put("/api/admin/people/1", {})).rejects.toMatchObject({
      status: 409,
      code: "concurrency_conflict",
    });
  });

  it("downloads files with their name", async () => {
    const fetchImpl = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(csrfOk())
      .mockResolvedValueOnce(
        new Response("abc", {
          headers: {
            "content-disposition": 'attachment; filename="socios.csv"',
          },
        }),
      );
    const result = await createHttpClient(fetchImpl).download(
      "/api/admin/members/export",
      {},
    );
    expect(result.filename).toBe("socios.csv");
    expect(await result.blob.text()).toBe("abc");
  });
});

describe("filenameFromDisposition", () => {
  it("handles plain, encoded and missing headers", () => {
    expect(filenameFromDisposition("attachment; filename=a.csv")).toBe("a.csv");
    expect(
      filenameFromDisposition("attachment; filename*=UTF-8''s%C3%B3cios.xlsx"),
    ).toBe("sócios.xlsx");
    expect(filenameFromDisposition(null)).toBeNull();
  });
});

describe("http client: forms and deletes", () => {
  it("posts a FormData without a JSON content type and with the CSRF header", async () => {
    const fetchImpl = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(csrfOk())
      .mockResolvedValueOnce(jsonResponse(201, { id: "x" }));
    const form = new FormData();
    form.append("title", "Acta");
    const result = await createHttpClient(fetchImpl).postForm<{ id: string }>(
      "/api/admin/member-documents",
      form,
    );
    expect(result).toEqual({ id: "x" });
    const init = fetchImpl.mock.calls[1]?.[1];
    expect(init?.body).toBe(form);
    const headers = init?.headers as Record<string, string>;
    expect(headers["content-type"]).toBeUndefined();
    expect(headers["X-CSRF-TOKEN"]).toBe("t1");
  });

  it("sends DELETE with the CSRF header and accepts 204", async () => {
    const fetchImpl = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(csrfOk())
      .mockResolvedValueOnce(new Response(null, { status: 204 }));
    expect(
      await createHttpClient(fetchImpl).delete("/api/admin/member-documents/1"),
    ).toBeUndefined();
    const init = fetchImpl.mock.calls[1]?.[1];
    expect(init?.method).toBe("DELETE");
    expect((init?.headers as Record<string, string>)["X-CSRF-TOKEN"]).toBe(
      "t1",
    );
  });
});
