import { http, HttpResponse } from "msw";
import { describe, expect, it } from "vitest";
import { z } from "zod";

import { server } from "../test/server.ts";
import { syntheticKey } from "../test/syntheticKey.ts";
import { markKeySubmitted } from "./apiKey.ts";
import { ApiError, hasApiKey, request, setApiKey } from "./client.ts";

const Body = z.object({ ok: z.boolean() });

describe("request", () => {
  it("should retry a read when the API fails transiently", async () => {
    let calls = 0;
    server.use(
      http.get("/api/thing", () => {
        calls++;
        return calls === 1 ? new HttpResponse(null, { status: 503 }) : HttpResponse.json({ ok: true });
      }),
    );

    await expect(request("GET", "/api/thing", Body)).resolves.toEqual({ ok: true });
    expect(calls).toBe(2);
  });

  it("should send a write once when the API fails transiently", async () => {
    let calls = 0;
    server.use(
      http.post("/api/thing", () => {
        calls++;
        return new HttpResponse(null, { status: 503 });
      }),
    );

    await expect(request("POST", "/api/thing", Body, {})).rejects.toMatchObject({ category: "Transient" });
    expect(calls).toBe(1);
  });

  it("should carry the problem's field errors when the API refuses a request", async () => {
    server.use(
      http.post("/api/thing", () =>
        HttpResponse.json({ title: "Validation", errors: { strike: ["Enter the strike."] } }, { status: 400 }),
      ),
    );

    const error = await request("POST", "/api/thing", Body, {}).catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ApiError);
    expect(error).toMatchObject({ category: "Validation", fieldErrors: { strike: ["Enter the strike."] } });
  });

  it("should retry once without a stored key when that key is rejected", async () => {
    const stored = syntheticKey("stored-key", "abcdef");
    setApiKey(stored);
    const seen: Array<string | null> = [];
    server.use(
      http.get("/api/thing", ({ request }) => {
        const key = request.headers.get("X-Api-Key");
        seen.push(key);
        return key === null ? HttpResponse.json({ ok: true }) : new HttpResponse(null, { status: 401 });
      }),
    );

    await expect(request("GET", "/api/thing", Body)).resolves.toEqual({ ok: true });
    expect(seen).toEqual([stored, null]);
    expect(hasApiKey()).toBe(false);
  });

  it("should not retry a key the call says the viewer just submitted", async () => {
    const stored = syntheticKey("stored-key", "abcdef");
    setApiKey(stored);
    let calls = 0;
    server.use(
      http.get("/api/thing", () => {
        calls += 1;
        return new HttpResponse(null, { status: 401 });
      }),
    );

    await expect(request("GET", "/api/thing", Body, undefined, { keySubmitted: true })).rejects.toMatchObject({
      category: "Unauthorized",
    });
    expect(calls).toBe(1);
    expect(hasApiKey()).toBe(true);
  });

  it("should retry a stored key without it when another action marked a submit the call does not carry", async () => {
    const stored = syntheticKey("stored-key", "abcdef");
    setApiKey(stored);
    markKeySubmitted("positions");
    const seen: Array<string | null> = [];
    server.use(
      http.get("/api/thing", ({ request }) => {
        const key = request.headers.get("X-Api-Key");
        seen.push(key);
        return key === null ? HttpResponse.json({ ok: true }) : new HttpResponse(null, { status: 401 });
      }),
    );

    await expect(request("GET", "/api/thing", Body)).resolves.toEqual({ ok: true });
    expect(seen).toEqual([stored, null]);
  });

  it("should keep a stored key when the keyless retry is also refused", async () => {
    const stored = syntheticKey("stored-key", "abcdef");
    setApiKey(stored);
    server.use(http.get("/api/thing", () => new HttpResponse(null, { status: 401 })));

    await expect(request("GET", "/api/thing", Body)).rejects.toMatchObject({ category: "Unauthorized" });
    expect(hasApiKey()).toBe(true);
  });

  it("should keep the stored key when the API answers 403", async () => {
    const stored = syntheticKey("stored-key", "abcdef");
    setApiKey(stored);
    server.use(
      http.get("/api/thing", () =>
        HttpResponse.json(
          { detail: "Forbidden: a keyless write needs the X-Correlation-Id header." },
          { status: 403 },
        ),
      ),
    );

    await expect(request("GET", "/api/thing", Body)).rejects.toMatchObject({
      category: "Forbidden",
      message: "Forbidden: a keyless write needs the X-Correlation-Id header.",
    });
    expect(hasApiKey()).toBe(true);
  });

  it("should report an Error when the answer is not the shape the page reads", async () => {
    server.use(http.get("/api/thing", () => HttpResponse.json({ ok: "yes" })));

    await expect(request("GET", "/api/thing", Body)).rejects.toMatchObject({ category: "Error" });
  });
});
