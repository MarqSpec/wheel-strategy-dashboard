// One API key for every tab, under a single localStorage key (D-17). The server decides whether a key is
// required: this page tries without one, and asks only after a 401. A stored key the server rejects is tried
// once more with no key, the way the futures dashboard does, so a keyless API still opens; a key the tab's form just
// submitted is not, so the viewer sees it refused.

export const API_KEY_STORAGE_KEY = "wheel-strategy-dashboard.api-key";

/** The tabs that show the key form; each one's action marks a submit for that tab's loader alone. */
export type KeyFormTab = "positions" | "scanner" | "history" | "backtest" | "rules";

let apiKey: string | null = readStored();
// The tabs whose key form was just submitted. Each tab's loader takes only its own mark and passes it to the reads
// it makes next, so a 401 there shows that rejection instead of retrying without the key. No other request sees it.
const submitted = new Set<KeyFormTab>();
const listeners = new Set<() => void>();

function readStored(): string | null {
  try {
    const value = localStorage.getItem(API_KEY_STORAGE_KEY);
    return value !== null && value.trim() !== "" ? value.trim() : null;
  } catch {
    return null;
  }
}

function writeStored(value: string | null): void {
  try {
    if (value === null) {
      localStorage.removeItem(API_KEY_STORAGE_KEY);
    } else {
      localStorage.setItem(API_KEY_STORAGE_KEY, value);
    }
  } catch {
    // A browser that blocks storage still keeps the key for this page.
  }
}

function publish(next: string | null, persist: boolean): void {
  apiKey = next;
  if (next === null) {
    // With no key there is no submitted key for a loader to answer.
    submitted.clear();
  }
  if (persist) {
    writeStored(next);
  }
  for (const listener of listeners) {
    listener();
  }
}

/** The key every tab presents, or null when none is stored. */
export function getApiKey(): string | null {
  return apiKey;
}

/** Remembers the key for every tab, under the one storage key. Null forgets it. */
export function setApiKey(key: string | null): void {
  publish(key?.trim() ? key.trim() : null, true);
}

/** True when a key is stored. */
export function hasApiKey(): boolean {
  return apiKey !== null;
}

/** Forgets the stored key. A 401 retry uses this; a 403 does not. */
export function clearApiKey(): void {
  publish(null, true);
}

/**
 * The tab's key form was just submitted: the reads its loader makes next answer that submit. A submit with no key
 * marks nothing, and no mark can outlive the key, because forgetting the key clears every mark (publish).
 */
export function markKeySubmitted(tab: KeyFormTab): void {
  if (apiKey !== null) {
    submitted.add(tab);
  }
}

/** Reads and clears the tab's own submit mark; another tab's mark stays where it is. */
export function takeKeySubmitted(tab: KeyFormTab): boolean {
  return submitted.delete(tab);
}

/** Notifies when the stored key changes. */
export function subscribeApiKey(listener: () => void): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

if (typeof window !== "undefined") {
  // Other tabs of this origin. This tab does not receive the event for its own write.
  window.addEventListener("storage", (event) => {
    // clear() in another tab sends a null key and forgets the stored key.
    if (event.key !== null && event.key !== API_KEY_STORAGE_KEY) {
      return;
    }
    publish(event.key !== null && event.newValue?.trim() ? event.newValue.trim() : null, false);
  });
}
