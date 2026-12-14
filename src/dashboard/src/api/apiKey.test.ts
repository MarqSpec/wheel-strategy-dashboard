import { describe, expect, it } from "vitest";

import { syntheticKey } from "../test/syntheticKey.ts";
import { API_KEY_STORAGE_KEY, getApiKey, markKeySubmitted, setApiKey, takeKeySubmitted } from "./apiKey.ts";

const KEY = syntheticKey("shared-key", "abcdef01");

describe("apiKey", () => {
  it("should keep one key in localStorage for every reader", () => {
    setApiKey(`  ${KEY}  `);

    expect(getApiKey()).toBe(KEY);
    expect(localStorage.getItem(API_KEY_STORAGE_KEY)).toBe(KEY);

    setApiKey(null);
    expect(getApiKey()).toBeNull();
    expect(localStorage.getItem(API_KEY_STORAGE_KEY)).toBeNull();
  });

  it("should apply another tab's write of the same key", () => {
    localStorage.setItem(API_KEY_STORAGE_KEY, KEY);
    window.dispatchEvent(new StorageEvent("storage", { key: API_KEY_STORAGE_KEY, newValue: KEY }));

    expect(getApiKey()).toBe(KEY);
  });

  it("should forget the key when another tab clears storage", () => {
    setApiKey(KEY);
    localStorage.clear();
    window.dispatchEvent(new StorageEvent("storage", { key: null, newValue: null }));

    expect(getApiKey()).toBeNull();
  });

  it("should give a submit mark only to the tab that set it, once", () => {
    setApiKey(KEY);
    markKeySubmitted("positions");

    expect(takeKeySubmitted("scanner")).toBe(false);
    expect(takeKeySubmitted("positions")).toBe(true);
    expect(takeKeySubmitted("positions")).toBe(false);
  });

  it("should mark no submit when no key is stored, or once the key is forgotten", () => {
    markKeySubmitted("history");
    expect(takeKeySubmitted("history")).toBe(false);

    setApiKey(KEY);
    markKeySubmitted("history");
    setApiKey(null);
    expect(takeKeySubmitted("history")).toBe(false);
  });

  it("should leave no mark from a no-key submit after another tab forgot the key", () => {
    setApiKey(KEY);
    markKeySubmitted("rules");
    localStorage.clear();
    window.dispatchEvent(new StorageEvent("storage", { key: null, newValue: null }));
    markKeySubmitted("rules");

    expect(getApiKey()).toBeNull();
    expect(takeKeySubmitted("rules")).toBe(false);
  });
});
