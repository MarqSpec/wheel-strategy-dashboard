import { http, HttpResponse } from "msw";
import type { ActionFunctionArgs, LoaderFunctionArgs } from "react-router";
import { describe, expect, it } from "vitest";

import { hasApiKey } from "../api/client.ts";
import { server } from "../test/server.ts";
import { syntheticKey } from "../test/syntheticKey.ts";
import { positionsAction, positionsLoader } from "./positionsData.ts";
import { rulesAction, rulesLoader } from "./rulesData.ts";
import { scannerAction, scannerLoader } from "./scannerData.ts";

// The key form's submit belongs to the tab that showed it: only that tab's next loader run treats a 401 as the key
// just entered being refused. A read of any other action, even one that runs first, still retries without the key.

const KEY = syntheticKey("refused-key", "abcdef01");

/** Every route refuses every call, with or without a key, and records the key each call presented. */
function refuseEverything(): Array<{ path: string; key: string | null }> {
  const seen: Array<{ path: string; key: string | null }> = [];
  server.use(
    http.all("/api/*", ({ request }) => {
      seen.push({ path: new URL(request.url).pathname, key: request.headers.get("X-Api-Key") });
      return new HttpResponse(null, { status: 401 });
    }),
  );
  return seen;
}

// Only the request is read by these loaders and actions; the router fills in the rest.
function loaderArgs(path: string): LoaderFunctionArgs {
  return { request: new Request(`http://localhost${path}`) } as unknown as LoaderFunctionArgs;
}

function keyFormArgs(path: string, key: string): ActionFunctionArgs {
  const body = new FormData();
  body.set("intent", "api-key");
  body.set("apiKey", key);
  const request = new Request(`http://localhost${path}`, { method: "POST", body });
  return { request } as unknown as ActionFunctionArgs;
}

/** How many calls under prefix presented the key, and how many were retried without one. The reads run together. */
function tally(seen: Array<{ path: string; key: string | null }>, prefix = "/api/"): { keyed: number; keyless: number } {
  const calls = seen.filter((call) => call.path.startsWith(prefix));
  return {
    keyed: calls.filter((call) => call.key === KEY).length,
    keyless: calls.filter((call) => call.key === null).length,
  };
}

describe("key form submit", () => {
  it("should not let another tab's read that runs first take the submit", async () => {
    const seen = refuseEverything();
    await positionsAction(keyFormArgs("/positions", KEY));

    // Scanner's reads go first; none of them answers the Positions form, so each retries without the key.
    await expect(scannerLoader(loaderArgs("/scanner"))).resolves.toMatchObject({ kind: "needs-key" });
    expect(tally(seen, "/api/scanner/")).toEqual({ keyed: 2, keyless: 2 });
    expect(tally(seen, "/api/rules/")).toEqual({ keyed: 1, keyless: 1 });

    // The Positions loader that follows its own form still answers that submit: no retry, the key is kept.
    seen.length = 0;
    await expect(positionsLoader(loaderArgs("/positions"))).resolves.toMatchObject({
      kind: "needs-key",
      message: "Unauthorized: enter a valid API key.",
    });
    expect(tally(seen, "/api/positions/")).toEqual({ keyed: 3, keyless: 0 });
    expect(hasApiKey()).toBe(true);
  });

  it("should answer the submit on the tab's next loader run only, once", async () => {
    const seen = refuseEverything();
    await scannerAction(keyFormArgs("/scanner", KEY));

    await scannerLoader(loaderArgs("/scanner"));
    expect(tally(seen)).toEqual({ keyed: 3, keyless: 0 });

    // The next run, a poll or a revalidation, is no longer the submit's: a refused key is tried without it again.
    seen.length = 0;
    await scannerLoader(loaderArgs("/scanner"));
    expect(tally(seen)).toEqual({ keyed: 3, keyless: 3 });
  });

  it("should answer the Rules form's submit on the Rules tab's next read", async () => {
    const seen = refuseEverything();
    await rulesAction(keyFormArgs("/rules", KEY));

    await expect(rulesLoader(loaderArgs("/rules"))).resolves.toMatchObject({ kind: "needs-key" });
    expect(tally(seen, "/api/rules/")).toEqual({ keyed: 1, keyless: 0 });
    expect(hasApiKey()).toBe(true);
  });
});
