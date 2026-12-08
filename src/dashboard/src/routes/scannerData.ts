import type { ActionFunctionArgs, LoaderFunctionArgs } from "react-router";

import { markKeySubmitted, takeKeySubmitted } from "../api/apiKey.ts";
import { ApiError, setApiKey } from "../api/client.ts";
import {
  getScan,
  latestScan,
  listRuleSets,
  pauseSchedule,
  pinScheduleFilter,
  resumeSchedule,
  scanSchedule,
  startScan,
  type Freshness,
  type RuleSetChoice,
  type ScanFilter,
  type ScanRun,
  type ScanSchedule,
} from "../api/scanner.ts";
import { filterFromForm, saveFilter, savedFilter } from "./scanFilter.ts";

// The Scanner tab's loader and action: the newest scan with its candidates, the schedule, the saved rule sets
// and the filter to show; the action starts a scan and waits for it to end, pins the filter the scheduled scan
// repeats, or pauses and resumes the schedule (D-29). Reading the market is all a scan does (D-8).

export type ScannerData =
  | { kind: "needs-key"; message?: string }
  | {
      kind: "scanner";
      /** The newest scan that has ended; null before the first one. */
      latest: ScanRun | null;
      schedule: ScanSchedule;
      /** The saved rule sets; empty when the key cannot read them, and the default rule set applies. */
      ruleSets: RuleSetChoice[];
      /** The filter the form shows: the last one started in this browser, else the newest scan's. */
      filter: ScanFilter | null;
    };

/**
 * What the scan form gets back: the scan it started, once that has ended, or that it pinned the filter for the
 * scheduled scan; its field errors; or why the scan was not started or did not end. A pause or resume that was refused
 * comes back with `schedule` set, so its message shows by the schedule and not on the filter.
 */
export type ScanFormResult =
  | { ok: true; runId?: number; pinned?: boolean }
  | { ok: false; message?: string; fieldErrors: Readonly<Record<string, readonly string[]>>; schedule?: boolean };

/** Wait between reads of a running scan the form started. */
export const POLL_MS = 2_000;

export async function scannerLoader({ request }: LoaderFunctionArgs): Promise<ScannerData> {
  // Every read of this one run answers the key this tab's form just submitted, if it did.
  const call = { signal: request.signal, keySubmitted: takeKeySubmitted("scanner") };
  try {
    const [latest, schedule, ruleSets] = await Promise.all([
      latestScan(call).catch(orNullOn("NotFound")),
      scanSchedule(call),
      // The rule sets are a Positions route; a key that holds only scanner permissions scans under the default.
      listRuleSets(call).catch((error: unknown) => {
        if (error instanceof ApiError && error.category === "Forbidden") {
          return [];
        }
        throw error;
      }),
    ]);
    return { kind: "scanner", latest, schedule, ruleSets, filter: savedFilter() ?? latest?.filter ?? null };
  } catch (error) {
    if (error instanceof ApiError && error.category === "Unauthorized") {
      return { kind: "needs-key", message: error.message };
    }
    throw error;
  }
}

function orNullOn(category: ApiError["category"]) {
  return (error: unknown): null => {
    if (error instanceof ApiError && error.category === category) {
      return null;
    }
    throw error;
  };
}

export async function scannerAction({ request }: ActionFunctionArgs): Promise<ScanFormResult> {
  const form = await request.formData();
  if (form.get("intent") === "api-key") {
    const key = form.get("apiKey");
    setApiKey(typeof key === "string" ? key : null);
    markKeySubmitted("scanner");
    return { ok: true };
  }
  const intent = form.get("intent");
  if (intent === "pause" || intent === "resume") {
    try {
      await (intent === "pause" ? pauseSchedule() : resumeSchedule());
    } catch (error) {
      if (refused(error)) {
        return { ok: false, message: error.message, fieldErrors: {}, schedule: true };
      }
      throw error;
    }
    return { ok: true };
  }

  const built = filterFromForm(form);
  if (built.errors) {
    const again = intent === "pin" ? "pin it again" : "scan again";
    return { ok: false, message: `Correct the fields named and ${again}.`, fieldErrors: built.errors };
  }

  if (intent === "pin") {
    try {
      await pinScheduleFilter(built.filter);
    } catch (error) {
      if (refused(error)) {
        return formRefusal(error);
      }
      throw error;
    }
    saveFilter(built.filter);
    return { ok: true, pinned: true };
  }

  let run: ScanRun;
  try {
    run = await startScan(built.filter);
  } catch (error) {
    if (refused(error)) {
      return formRefusal(error);
    }
    throw error;
  }
  saveFilter(built.filter);

  // The scan runs in the API's background; the tab reads it until it ends, then the loader shows it, failed or not.
  while (run.status === "running") {
    run = await getScan(run.id, { signal: request.signal });
    if (run.status === "running") {
      await new Promise((resolve) => setTimeout(resolve, POLL_MS));
    }
  }
  return { ok: true, runId: run.id };
}

/** A refusal the form shows (validation, permission, conflict); a failure to reach the API goes to the error state. */
function refused(error: unknown): error is ApiError {
  return error instanceof ApiError && error.category !== "Transient" && error.category !== "Error";
}

function formRefusal(error: ApiError): ScanFormResult {
  return {
    ok: false,
    message: error.message,
    fieldErrors: error.category === "Validation" ? { ...error.fieldErrors } : {},
  };
}

/** A freshness badge: what is not live, of what, and as of when (FR-17). */
export interface NotLive {
  freshness: Exclude<Freshness, "live">;
  of: "options" | "market data";
  asOf: string;
}

/**
 * The badge for the values shown when they are not live, with the oldest time read at that freshness (FR-17). It comes
 * from the least live data the scan read, share quotes and option chains alike, so a delayed share quote badges the
 * tab even when every option was live, and a scan that lists nothing still says how fresh its data was. A scan stored
 * before the API kept that falls back to its candidates' options.
 */
export function notLive(run: ScanRun | null): NotLive[] {
  if (run === null) {
    return [];
  }
  if (run.freshness !== null) {
    return run.freshness !== "live" && run.quotedAt !== null
      ? [{ freshness: run.freshness, of: "market data", asOf: run.quotedAt }]
      : [];
  }

  const oldest = new Map<Exclude<Freshness, "live">, string>();
  for (const c of run.candidates) {
    if (c.freshness !== "live") {
      const seen = oldest.get(c.freshness);
      if (seen === undefined || Date.parse(c.quotedAt) < Date.parse(seen)) {
        oldest.set(c.freshness, c.quotedAt);
      }
    }
  }
  return [...oldest].map(([freshness, asOf]) => ({ freshness, of: "options", asOf }));
}
