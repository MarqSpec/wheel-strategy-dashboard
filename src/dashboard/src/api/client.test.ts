import { http, HttpResponse } from "msw";
import { describe, expect, it } from "vitest";
import { z } from "zod";

import { server } from "../test/server.ts";
import { ApiError, request } from "./client.ts";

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

  it("should report an Error when the answer is not the shape the page reads", async () => {
    server.use(http.get("/api/thing", () => HttpResponse.json({ ok: "yes" })));

    await expect(request("GET", "/api/thing", Body)).rejects.toMatchObject({ category: "Error" });
  });
});
