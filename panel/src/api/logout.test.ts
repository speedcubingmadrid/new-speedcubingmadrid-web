import { QueryClient, QueryObserver } from "@tanstack/react-query";
import { describe, expect, it, vi } from "vitest";
import { ME_KEY, performLogout, sessionState } from "./client";
import { ApiRequestError } from "./http";

async function signedInClient() {
  const qc = new QueryClient();
  qc.setQueryData(ME_KEY, { email: "a@example.test" });
  qc.setQueryData(["people", "", 1], { items: [] });
  // The `useMe` observer stays mounted while the user signs out: it must see the change (this is what shows the gate).
  const observer = new QueryObserver(qc, {
    queryKey: ME_KEY,
    queryFn: () => Promise.resolve(null),
    staleTime: Infinity,
  });
  const seen: unknown[] = [];
  const unsubscribe = observer.subscribe((result) => seen.push(result.data));
  await Promise.resolve();
  return { qc, seen, unsubscribe };
}

describe("logout", () => {
  it("drops the session so the mounted observer renders the login gate, and clears the other cached data", async () => {
    const { qc, seen, unsubscribe } = await signedInClient();
    sessionState.seen = true;
    const resetCsrf = vi.fn();

    await performLogout(() => Promise.resolve(), qc, resetCsrf);

    expect(seen.at(-1)).toBeNull();
    expect(qc.getQueryData(ME_KEY)).toBeNull();
    expect(qc.getQueryData(["people", "", 1])).toBeUndefined();
    expect(sessionState.seen).toBe(false);
    expect(resetCsrf).toHaveBeenCalledOnce();
    unsubscribe();
  });

  it("also leaves when the API answers 401 (already signed out)", async () => {
    const { qc, seen, unsubscribe } = await signedInClient();
    await performLogout(
      () => Promise.reject(new ApiRequestError(401)),
      qc,
      () => undefined,
    );
    expect(seen.at(-1)).toBeNull();
    unsubscribe();
  });

  it("keeps the session and reports the error on other failures", async () => {
    const { qc, unsubscribe } = await signedInClient();
    await expect(
      performLogout(
        () => Promise.reject(new ApiRequestError(500)),
        qc,
        () => undefined,
      ),
    ).rejects.toBeInstanceOf(ApiRequestError);
    expect(qc.getQueryData(ME_KEY)).not.toBeNull();
    unsubscribe();
  });
});
