import "@testing-library/jest-dom/vitest";
import { cleanup } from "@testing-library/react";
import { afterAll, afterEach, beforeAll } from "vitest";

import { setApiKey } from "../api/client.ts";
import { server } from "./server.ts";

// Every test runs against MSW at the fetch boundary; a request no handler answers fails the test.
beforeAll(() => server.listen({ onUnhandledFrame: "error" }));
afterEach(() => {
  cleanup();
  server.resetHandlers();
  setApiKey(null);
});
afterAll(() => server.close());
