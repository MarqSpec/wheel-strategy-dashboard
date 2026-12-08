import type { ActionFunctionArgs, LoaderFunctionArgs } from "react-router";

import { markKeySubmitted, takeKeySubmitted } from "../api/apiKey.ts";
import { ApiError, setApiKey, type Call } from "../api/client.ts";
import { getHistory, type HistoryQuery, type HistoryView } from "../api/history.ts";

// The History tab's loader and action: the measures for the ticker and dates in the address, so a filtered
// view is a link; the action only takes the API key. The tab reads and shows, nothing more (D-8).

export type HistoryData =
  | { kind: "needs-key"; message?: string }
  | {
      kind: "history";
      query: HistoryQuery;
      /** Every ticker that can be chosen. */
      tickers: string[];
      /** The measures; null when the filter was refused. */
      view: HistoryView | null;
      /** Why the filter was refused, by field. */
      fieldErrors: Readonly<Record<string, readonly string[]>>;
      /** The sample size under which a figure is thin, as the API gave it. */
      thinBelow: number;
    };

const DATE = /^\d{4}-\d{2}-\d{2}$/;

/** The filter in the address, trimmed; a missing field is empty. */
export function queryOf(url: URL): HistoryQuery {
  const read = (name: string) => url.searchParams.get(name)?.trim() ?? "";
  return { ticker: read("ticker").toUpperCase(), from: read("from"), to: read("to") };
}

/** The field errors this tab can find before asking the API; the API checks the same and more. */
export function checkQuery(query: HistoryQuery): Record<string, string[]> {
  const errors: Record<string, string[]> = {};
  if (query.from !== "" && !DATE.test(query.from)) {
    errors.from = ["Enter a date as yyyy-mm-dd, or leave it empty."];
  }
  if (query.to !== "" && !DATE.test(query.to)) {
    errors.to = ["Enter a date as yyyy-mm-dd, or leave it empty."];
  } else if (query.from !== "" && query.to !== "" && !errors.from && query.to < query.from) {
    errors.to = ["Enter a date on or after From."];
  }
  return errors;
}

export async function historyLoader({ request }: LoaderFunctionArgs): Promise<HistoryData> {
  const query = queryOf(new URL(request.url));
  // Every read of this one run answers the key this tab's form just submitted, if it did.
  const call = { signal: request.signal, keySubmitted: takeKeySubmitted("history") };
  try {
    const found = checkQuery(query);
    if (Object.keys(found).length > 0) {
      return await refused(query, found, call);
    }
    try {
      const view = await getHistory(query, call);
      return { kind: "history", query, tickers: view.tickers, view, fieldErrors: {}, thinBelow: view.thinBelow };
    } catch (error) {
      if (error instanceof ApiError && error.category === "Validation") {
        return await refused(query, error.fieldErrors, call);
      }
      throw error;
    }
  } catch (error) {
    if (error instanceof ApiError && error.category === "Unauthorized") {
      return { kind: "needs-key", message: error.message };
    }
    throw error;
  }
}

/** A refused filter: its errors, and the tickers to choose from and the thin threshold, read from the unfiltered measures. */
async function refused(
  query: HistoryQuery,
  fieldErrors: Readonly<Record<string, readonly string[]>>,
  call: Call,
): Promise<HistoryData> {
  const overall = await getHistory({ ticker: "", from: "", to: "" }, call);
  return { kind: "history", query, tickers: overall.tickers, view: null, fieldErrors, thinBelow: overall.thinBelow };
}

export async function historyAction({ request }: ActionFunctionArgs): Promise<null> {
  const form = await request.formData();
  if (form.get("intent") === "api-key") {
    const key = form.get("apiKey");
    setApiKey(typeof key === "string" ? key : null);
    markKeySubmitted("history");
  }
  return null;
}
