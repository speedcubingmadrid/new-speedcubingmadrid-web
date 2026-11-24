import { describe, expect, it, vi } from "vitest";
import { createHttpClient } from "./http";
import { createReauthController, type ReauthResponse } from "./reauth";

function jsonResponse(status: number, body: unknown): Response {
  return new Response(body === undefined ? null : JSON.stringify(body), {
    status,
    headers: { "content-type": "application/json" },
  });
}

const csrfOk = () =>
  jsonResponse(200, { headerName: "X-CSRF-TOKEN", token: "t1" });
const reauthRequired = () =>
  jsonResponse(403, { code: "reauth_required", title: "Confirma" });

/** The same wiring as `api/client.ts`: the HTTP client asks the controller, the controller posts through the client. */
function wire(
  fetchImpl: typeof fetch,
  navigate: (url: string) => void = () => undefined,
) {
  const controller = createReauthController(
    () => http.post<ReauthResponse>("/api/admin/reauth"),
    navigate,
  );
  const http = createHttpClient(fetchImpl, undefined, () =>
    controller.request(),
  );
  return { http, controller };
}

describe("reauth flow", () => {
  it("opens the modal, re-authenticates on Continuar and retries the original request by itself", async () => {
    const fetchImpl = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(csrfOk()) // csrf for the reveal
      .mockResolvedValueOnce(reauthRequired()) // reveal, sign-in too old
      .mockResolvedValueOnce(jsonResponse(200, { status: "ok" })) // POST /api/admin/reauth
      .mockResolvedValueOnce(jsonResponse(200, { nif: "12345678Z" })); // reveal again
    const { http, controller } = wire(fetchImpl);

    const result = http.post<{ nif: string }>("/api/admin/members/1/reveal", {
      reason: "x",
    });
    await vi.waitFor(() => expect(controller.getState().open).toBe(true));
    await controller.confirm();

    expect(await result).toEqual({ nif: "12345678Z" });
    expect(controller.getState()).toEqual({
      open: false,
      busy: false,
      error: null,
    });
    const urls = fetchImpl.mock.calls.map((call) => call[0]);
    expect(urls).toEqual([
      "/api/admin/csrf",
      "/api/admin/members/1/reveal",
      "/api/admin/reauth",
      "/api/admin/members/1/reveal",
    ]);
  });

  it("rethrows reauth_required without retrying when the admin cancels", async () => {
    const fetchImpl = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(csrfOk())
      .mockResolvedValueOnce(reauthRequired());
    const { http, controller } = wire(fetchImpl);

    const result = http.post("/api/admin/members/1/reveal", {});
    const assertion = expect(result).rejects.toMatchObject({
      status: 403,
      code: "reauth_required",
    });
    await vi.waitFor(() => expect(controller.getState().open).toBe(true));
    controller.cancel();
    await assertion;
    expect(fetchImpl).toHaveBeenCalledTimes(2);
    expect(controller.getState().open).toBe(false);
  });

  it("retries only once: a second reauth_required is an error", async () => {
    const fetchImpl = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(csrfOk())
      .mockResolvedValueOnce(reauthRequired())
      .mockResolvedValueOnce(jsonResponse(200, { status: "ok" }))
      .mockResolvedValueOnce(reauthRequired());
    const { http, controller } = wire(fetchImpl);

    const result = http.post("/api/admin/members/export", {});
    const assertion = expect(result).rejects.toMatchObject({
      code: "reauth_required",
    });
    await vi.waitFor(() => expect(controller.getState().open).toBe(true));
    await controller.confirm();
    await assertion;
    expect(fetchImpl).toHaveBeenCalledTimes(4);
  });

  it("works for GET requests and shares one modal between concurrent calls", async () => {
    let revealed = 0;
    const fetchImpl = vi.fn<typeof fetch>().mockImplementation((input) => {
      const url = String(input);
      if (url === "/api/admin/reauth")
        return Promise.resolve(jsonResponse(200, { status: "ok" }));
      if (url === "/api/admin/csrf") return Promise.resolve(csrfOk());
      revealed += 1;
      return Promise.resolve(
        revealed <= 2 ? reauthRequired() : jsonResponse(200, { ok: url }),
      );
    });
    const { http, controller } = wire(fetchImpl);

    const a = http.get("/api/a");
    const b = http.get("/api/b");
    await vi.waitFor(() => expect(controller.getState().open).toBe(true));
    await controller.confirm();
    expect(await Promise.all([a, b])).toEqual([
      { ok: "/api/a" },
      { ok: "/api/b" },
    ]);
    expect(
      fetchImpl.mock.calls.filter((call) => call[0] === "/api/admin/reauth"),
    ).toHaveLength(1);
  });

  it("keeps the modal open with a message when the re-authentication call fails, and allows trying again", async () => {
    const post = vi
      .fn<() => Promise<ReauthResponse>>()
      .mockRejectedValueOnce(new Error("boom"))
      .mockResolvedValueOnce({ status: "ok" });
    const controller = createReauthController(post, () => undefined);

    const pending = controller.request();
    await controller.confirm();
    expect(controller.getState().open).toBe(true);
    expect(controller.getState().error).not.toBeNull();

    await controller.confirm();
    expect(await pending).toBe(true);
    expect(controller.getState().open).toBe(false);
  });

  it("navigates to the redirect URL when the API asks for an external sign-in (Google, M2.9)", async () => {
    const navigate = vi.fn();
    const controller = createReauthController(
      () =>
        Promise.resolve({
          redirectUrl: "https://accounts.example/auth?max_age=0",
        }),
      navigate,
    );
    void controller.request();
    await controller.confirm();
    expect(navigate).toHaveBeenCalledWith(
      "https://accounts.example/auth?max_age=0",
    );
    expect(controller.getState().busy).toBe(true);
    expect(controller.getState().open).toBe(true);
  });

  it("notifies subscribers", async () => {
    const controller = createReauthController(
      () => Promise.resolve({ status: "ok" }),
      () => undefined,
    );
    const listener = vi.fn();
    const off = controller.subscribe(listener);
    const pending = controller.request();
    controller.cancel();
    expect(await pending).toBe(false);
    expect(listener).toHaveBeenCalledTimes(2);
    off();
    void controller.request();
    expect(listener).toHaveBeenCalledTimes(2);
  });
});
