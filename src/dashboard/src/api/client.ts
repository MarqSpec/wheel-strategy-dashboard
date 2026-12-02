import { z } from "zod";

import { config } from "../config.ts";

// The one module that calls the backend (CONVENTIONS.md §5 *The frontend's calls*): base URL, the API key
// and correlation id headers, a timeout on every request, the zod parse of the response, retries for idempotent
// reads only, and every failure mapped to a §4.3 category. Components never call fetch directly.

/** The §4.3 categories a failed call is reported as. */
export type ErrorCategory =
  | "Validation"
  | "Unauthorized"
  | "Forbidden"
  | "NotFound"
  | "Conflict"
  | "Transient"
  | "Error";

/** A failed call: its category, a message fit to show, and the field errors of a validation problem. */
export class ApiError extends Error {
  readonly category: ErrorCategory;
  readonly fieldErrors: Readonly<Record<string, readonly string[]>>;

  constructor(category: ErrorCategory, message: string, fieldErrors: Record<string, string[]> = {}) {
    super(message);
    this.name = "ApiError";
    this.category = category;
    this.fieldErrors = fieldErrors;
  }
}

// An RFC 9457 problem as the API writes it; anything else in the body is ignored.
const Problem = z.object({
  title: z.string().optional(),
  detail: z.string().optional(),
  errors: z.record(z.string(), z.array(z.string())).optional(),
});

const TIMEOUT_MS = 10_000;
const READ_RETRIES = 2;
const RETRY_BASE_MS = 250;

// The API key, held in this module's memory only: never in the bundle, storage, a URL or a log (D-15).
let apiKey: string | null = null;

/** Sets the key every later call presents in X-Api-Key; null forgets it. */
export function setApiKey(key: string | null): void {
  apiKey = key?.trim() ? key.trim() : null;
}

/** True when a key has been entered in this tab. */
export function hasApiKey(): boolean {
  return apiKey !== null;
}

type Method = "GET" | "POST" | "PUT";

/** Calls the API and returns its body parsed by schema; throws ApiError on any failure. */
export async function request<T>(
  method: Method,
  path: string,
  schema: z.ZodType<T>,
  body?: unknown,
  signal?: AbortSignal,
): Promise<T> {
  // Only idempotent reads are retried; a write is sent once (§5).
  const attempts = method === "GET" ? READ_RETRIES + 1 : 1;
  for (let attempt = 1; ; attempt++) {
    try {
      return await send(method, path, schema, body, signal);
    } catch (error) {
      const transient = error instanceof ApiError && error.category === "Transient";
      if (!transient || attempt >= attempts || signal?.aborted) {
        throw error;
      }
      await delay(RETRY_BASE_MS * 2 ** (attempt - 1));
    }
  }
}

async function send<T>(
  method: Method,
  path: string,
  schema: z.ZodType<T>,
  body: unknown,
  signal: AbortSignal | undefined,
): Promise<T> {
  const headers: Record<string, string> = {
    Accept: "application/json",
    "X-Correlation-Id": crypto.randomUUID(),
  };
  if (apiKey !== null) {
    headers["X-Api-Key"] = apiKey;
  }
  if (body !== undefined) {
    headers["Content-Type"] = "application/json";
  }

  const timeout = AbortSignal.timeout(TIMEOUT_MS);
  let response: Response;
  try {
    response = await fetch(`${config.apiBaseUrl}${path}`, {
      method,
      headers,
      body: body === undefined ? undefined : JSON.stringify(body),
      signal: signal ? AbortSignal.any([signal, timeout]) : timeout,
    });
  } catch {
    throw new ApiError("Transient", "Transient: the API did not answer; try again.");
  }

  if (!response.ok) {
    throw await toError(response);
  }

  const json: unknown = response.status === 204 ? null : await response.json().catch(() => undefined);
  const parsed = schema.safeParse(json);
  if (!parsed.success) {
    throw new ApiError("Error", "Error: the API answered in a shape this page does not read.");
  }
  return parsed.data;
}

async function toError(response: Response): Promise<ApiError> {
  const problem = Problem.safeParse(await response.json().catch(() => ({})));
  const detail = problem.success ? problem.data.detail : undefined;
  switch (response.status) {
    case 400:
    case 422:
      return new ApiError(
        "Validation",
        detail ?? "Validation: correct the fields named and send it again.",
        problem.success ? (problem.data.errors ?? {}) : {},
      );
    case 401:
      return new ApiError("Unauthorized", "Unauthorized: enter a valid API key.");
    case 403:
      return new ApiError("Forbidden", "Forbidden: this API key does not hold the permission this page needs.");
    case 404:
      return new ApiError("NotFound", detail ?? "NotFound: it no longer exists.");
    case 409:
      return new ApiError("Conflict", detail ?? "Conflict: it changed meanwhile; reload and try again.");
    case 429:
      return new ApiError("Transient", "Transient: too many requests; try again shortly.");
    default:
      return response.status >= 500
        ? new ApiError("Transient", "Transient: the API failed; try again.")
        : new ApiError("Error", "Error: the request failed.");
  }
}

function delay(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}
