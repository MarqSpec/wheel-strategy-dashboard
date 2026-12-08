import { z } from "zod";

import { request, type Call } from "./client.ts";

// The rule-set routes (INTERFACES.md, FR-26, D-30): list the saved rule sets, save a new one, save the next
// version of one, and archive one. An edit never changes a saved version, and nothing is deleted. Nothing here places
// an order (D-8).

const EntryRules = z.object({
  minDaysToExpiry: z.number(),
  maxDaysToExpiry: z.number(),
  minDelta: z.number(),
  maxDelta: z.number(),
  minOpenInterest: z.number(),
  maxSpreadPercent: z.number(),
});

const Cutoffs = z.object({
  profitTakePercent: z.number(),
  rollAtDaysToExpiry: z.number(),
  rollWhenStrikeTested: z.boolean(),
  stopLossMultiple: z.number(),
});

export const RuleSet = z.object({
  /** This version's id: what a scan, a cycle or a backtest names. */
  id: z.number(),
  /** The rule set every version of it shares. */
  setId: z.number(),
  version: z.number(),
  name: z.string(),
  rules: z.object({ entry: EntryRules, cutoffs: Cutoffs }),
  createdAt: z.string(),
  archivedAt: z.string().nullable(),
});
export type RuleSet = z.infer<typeof RuleSet>;
export type Rules = RuleSet["rules"];

const RuleSets = z.array(RuleSet);

/** The name of the rule set saved when work first runs without naming one; it keeps its name and is never archived. */
export const DEFAULT_RULE_SET = "Default";

/** The longest name the API keeps. */
export const MAX_NAME = 100;

/** A rule a form left blank is sent as null, so the API names its field ("Enter a value.") rather than guess it. */
type Blankable<T> = { [K in keyof T]: T[K] extends number ? number | null : T[K] };

/** A rule set as the form sends it. */
export interface RuleSetRequest {
  name: string;
  rules: { entry: Blankable<Rules["entry"]>; cutoffs: Blankable<Rules["cutoffs"]> };
}

/** Each rule set's newest version, by name; the archived ones too when asked. */
export function listRuleSets(includeArchived: boolean, call?: Call): Promise<RuleSet[]> {
  return request("GET", `/api/rules/${includeArchived ? "?archived=true" : ""}`, RuleSets, undefined, call);
}

/** Saves a new rule set at version 1. */
export function createRuleSet(body: RuleSetRequest): Promise<RuleSet> {
  return request("POST", "/api/rules/", RuleSet, body);
}

/** Saves the next version of the rule set whose newest version is `id`; that version is kept as it was. */
export function editRuleSet(id: number, body: RuleSetRequest): Promise<RuleSet> {
  return request("POST", `/api/rules/${id}/versions`, RuleSet, body);
}

/** Archives the rule set whose newest version is `id`: nothing new can pick it, and what uses it keeps working. */
export function archiveRuleSet(id: number): Promise<RuleSet> {
  return request("POST", `/api/rules/${id}/archive`, RuleSet);
}
