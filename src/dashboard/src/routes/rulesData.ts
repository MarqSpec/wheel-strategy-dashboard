import type { ActionFunctionArgs, LoaderFunctionArgs } from "react-router";

import { markKeySubmitted, takeKeySubmitted } from "../api/apiKey.ts";
import { ApiError, setApiKey } from "../api/client.ts";
import { archiveRuleSet, createRuleSet, editRuleSet, listRuleSets, type RuleSet, type RuleSetRequest } from "../api/rules.ts";

// The Rules tab's loader and action (FR-26): every saved rule set, archived ones included, and the create, edit and
// archive the forms send. An edit saves the next version and leaves the one it replaces as it was; nothing is deleted
// (D-30). Nothing here places an order (D-8).

export type RulesData =
  | { kind: "needs-key"; message?: string }
  | { kind: "forbidden"; message: string }
  | { kind: "rules"; ruleSets: RuleSet[] };

/** The form's inputs by name; each is the API's field a refusal names, so the refusal lands beside its input. */
export const FIELD = {
  name: "name",
  minDaysToExpiry: "rules.entry.minDaysToExpiry",
  maxDaysToExpiry: "rules.entry.maxDaysToExpiry",
  minDelta: "rules.entry.minDelta",
  maxDelta: "rules.entry.maxDelta",
  minOpenInterest: "rules.entry.minOpenInterest",
  maxSpreadPercent: "rules.entry.maxSpreadPercent",
  profitTakePercent: "rules.cutoffs.profitTakePercent",
  rollAtDaysToExpiry: "rules.cutoffs.rollAtDaysToExpiry",
  rollWhenStrikeTested: "rules.cutoffs.rollWhenStrikeTested",
  stopLossMultiple: "rules.cutoffs.stopLossMultiple",
} as const;

/** What a form sends back: done, or why the API refused it with the fields it named. */
export type RuleSetFormResult = { ok: true; saved?: RuleSet } | {
      ok: false;
      message?: string;
      fieldErrors: Readonly<Record<string, readonly string[]>>;
    };

export async function rulesLoader({ request }: LoaderFunctionArgs): Promise<RulesData> {
  // The read answers the key this tab's form just submitted, if it did.
  const call = { signal: request.signal, keySubmitted: takeKeySubmitted("rules") };
  try {
    return { kind: "rules", ruleSets: await listRuleSets(true, call) };
  } catch (error) {
    if (error instanceof ApiError && error.category === "Unauthorized") {
      return { kind: "needs-key", message: error.message };
    }
    if (error instanceof ApiError && error.category === "Forbidden") {
      return { kind: "forbidden", message: error.message };
    }
    throw error;
  }
}

/**
 * A number the user typed, or null when blank or not a number: null is sent as it is, so the API names the field
 * ("Enter a value.") and the form shows it there.
 */
function numberOf(form: FormData, name: string): number | null {
  const value = form.get(name);
  const text = typeof value === "string" ? value.trim() : "";
  const parsed = text === "" ? Number.NaN : Number(text);
  return Number.isFinite(parsed) ? parsed : null;
}

/** The rule set the form describes; the API checks every bound (FR-26) and names each field it refuses. */
export function ruleSetFromForm(form: FormData): RuleSetRequest {
  const name = form.get(FIELD.name);
  return {
    name: typeof name === "string" ? name.trim() : "",
    rules: {
      entry: {
        minDaysToExpiry: numberOf(form, FIELD.minDaysToExpiry),
        maxDaysToExpiry: numberOf(form, FIELD.maxDaysToExpiry),
        minDelta: numberOf(form, FIELD.minDelta),
        maxDelta: numberOf(form, FIELD.maxDelta),
        minOpenInterest: numberOf(form, FIELD.minOpenInterest),
        maxSpreadPercent: numberOf(form, FIELD.maxSpreadPercent),
      },
      cutoffs: {
        profitTakePercent: numberOf(form, FIELD.profitTakePercent),
        rollAtDaysToExpiry: numberOf(form, FIELD.rollAtDaysToExpiry),
        rollWhenStrikeTested: form.get(FIELD.rollWhenStrikeTested) === "on",
        stopLossMultiple: numberOf(form, FIELD.stopLossMultiple),
      },
    },
  };
}

/** The API's refusal shown in the form; a transient or unknown failure goes to the error boundary. */
function refusal(error: unknown): RuleSetFormResult {
  if (error instanceof ApiError && error.category !== "Transient" && error.category !== "Error") {
    return {
      ok: false,
      message: error.message,
      fieldErrors: error.category === "Validation" ? { ...error.fieldErrors } : {},
    };
  }
  throw error;
}

export async function rulesAction({ request }: ActionFunctionArgs): Promise<RuleSetFormResult> {
  const form = await request.formData();
  const intent = form.get("intent");

  if (intent === "api-key") {
    const key = form.get("apiKey");
    setApiKey(typeof key === "string" && key.trim() !== "" ? key.trim() : null);
    markKeySubmitted("rules");
    return { ok: true };
  }

  const id = Number(form.get("ruleSetId"));
  try {
    if (intent === "archive") {
      return { ok: true, saved: await archiveRuleSet(id) };
    }
    const body = ruleSetFromForm(form);
    return { ok: true, saved: intent === "edit" ? await editRuleSet(id, body) : await createRuleSet(body) };
  } catch (error) {
    return refusal(error);
  }
}
