import { useCallback, useEffect, useState, type ReactNode } from "react";
import { isRouteErrorResponse, useFetcher, useLoaderData, useRouteError } from "react-router";

import { ApiError } from "../api/client.ts";
import { DEFAULT_RULE_SET, MAX_NAME, type RuleSet, type Rules as RuleValues } from "../api/rules.ts";
import { ApiKeyForm } from "../components/ApiKeyForm.tsx";
import { marketDateTime } from "../format.ts";
import "./Rules.css";
import { FIELD, type RuleSetFormResult, type RulesData } from "./rulesData.ts";

// The Rules tab (FR-26): the saved rule sets with their entry rules and cutoffs, a form that saves a new one or the
// next version of one, and archive. An edit never changes a saved version, so the scans, cycles and backtests that
// used it keep it, and an open cycle stays on the version it opened with (D-30). Nothing is deleted, and nothing here
// places an order (D-8).

/** Shown while the tab's first load runs. */
export function RulesLoading() {
  return <p>Loading rule sets…</p>;
}

/** The tab's error state: the rule sets could not be read. */
export function RulesError() {
  const error = useRouteError();
  const detail =
    error instanceof ApiError
      ? error.message
      : isRouteErrorResponse(error)
        ? `${error.status} ${error.statusText}`
        : "Something went wrong.";
  return (
    <main className="rules">
      <h1 className="page-title">Rules</h1>
      <div className="error" role="alert">
        <p>
          <strong>The rule sets couldn&apos;t be loaded</strong>
        </p>
        <p>{detail}</p>
      </div>
    </main>
  );
}

function entryLine({ entry }: RuleValues): string {
  return (
    `DTE ${entry.minDaysToExpiry}–${entry.maxDaysToExpiry} · delta ${entry.minDelta}–${entry.maxDelta} · ` +
    `open interest ≥ ${entry.minOpenInterest} · spread ≤ ${entry.maxSpreadPercent}%`
  );
}

function cutoffsLine({ cutoffs }: RuleValues): string {
  return (
    `profit-take ${cutoffs.profitTakePercent}% · roll at ${cutoffs.rollAtDaysToExpiry} DTE · ` +
    `strike tested ${cutoffs.rollWhenStrikeTested ? "on" : "off"} · stop ${cutoffs.stopLossMultiple}× premium`
  );
}

const NUMBER_FIELDS: { name: string; label: string; step: string; value: (rules: RuleValues) => number }[] = [
  { name: FIELD.minDaysToExpiry, label: "Fewest days to expiry", step: "1", value: (r) => r.entry.minDaysToExpiry },
  { name: FIELD.maxDaysToExpiry, label: "Most days to expiry", step: "1", value: (r) => r.entry.maxDaysToExpiry },
  { name: FIELD.minDelta, label: "Lowest delta", step: "0.01", value: (r) => r.entry.minDelta },
  { name: FIELD.maxDelta, label: "Highest delta", step: "0.01", value: (r) => r.entry.maxDelta },
  { name: FIELD.minOpenInterest, label: "Least open interest", step: "1", value: (r) => r.entry.minOpenInterest },
  { name: FIELD.maxSpreadPercent, label: "Widest spread, % of mid", step: "0.1", value: (r) => r.entry.maxSpreadPercent },
  {
    name: FIELD.profitTakePercent,
    label: "Profit-take, % of max profit",
    step: "1",
    value: (r) => r.cutoffs.profitTakePercent,
  },
  { name: FIELD.rollAtDaysToExpiry, label: "Roll at days to expiry", step: "1", value: (r) => r.cutoffs.rollAtDaysToExpiry },
  { name: FIELD.stopLossMultiple, label: "Stop at × premium", step: "0.1", value: (r) => r.cutoffs.stopLossMultiple },
];

const KNOWN = new Set<string>(Object.values(FIELD));

/** Saves a new rule set, or the next version of `editing`; the API names each field it refuses. */
function RuleSetForm({ editing, start, onDone }: { editing?: RuleSet; start?: RuleValues; onDone: () => void }) {
  const fetcher = useFetcher<RuleSetFormResult>();
  const result = fetcher.state === "idle" ? fetcher.data : undefined;
  useEffect(() => {
    if (result?.ok) {
      onDone();
    }
  }, [result, onDone]);

  const errors = result?.ok === false ? result.fieldErrors : {};
  const other = Object.entries(errors)
    .filter(([name]) => !KNOWN.has(name))
    .flatMap(([, list]) => list);
  const rules = editing?.rules ?? start;
  const isDefault = editing?.name === DEFAULT_RULE_SET;
  const title = editing ? `Edit ${editing.name}` : "New rule set";

  function field(name: string, label: string, control: (a11y: Record<string, unknown>) => ReactNode) {
    const id = `rules-${name}`;
    const messages = errors[name];
    return (
      <p className="field" key={name}>
        <label htmlFor={id}>{label}</label>
        {control({
          id,
          name,
          "aria-invalid": messages ? true : undefined,
          "aria-describedby": messages ? `${id}-error` : undefined,
        })}
        {messages && (
          <span id={`${id}-error`} className="field-error">
            {messages.join(" ")}
          </span>
        )}
      </p>
    );
  }

  return (
    <fetcher.Form method="post" className="panel rule-set-form" aria-label={title} noValidate>
      <h2>{title}</h2>
      <input type="hidden" name="intent" value={editing ? "edit" : "create"} />
      {editing && <input type="hidden" name="ruleSetId" value={editing.id} />}
      {editing && (
        <p className="note">
          Saves version {editing.version + 1}. Version {editing.version} stays as it is: the scans, cycles and backtests
          that used it keep it, and an open cycle stays on it. New work takes the new version.
        </p>
      )}
      {field(FIELD.name, "Name", (a) => (
        <input {...a} defaultValue={editing?.name} maxLength={MAX_NAME} autoComplete="off" readOnly={isDefault} />
      ))}
      {isDefault && <p className="note">The Default rule set keeps its name.</p>}
      <fieldset className="fields">
        <legend>Entry rules</legend>
        {NUMBER_FIELDS.slice(0, 6).map((f) =>
          field(f.name, f.label, (a) => (
            <input {...a} type="number" step={f.step} inputMode="decimal" defaultValue={rules ? f.value(rules) : undefined} />
          )),
        )}
      </fieldset>
      <fieldset className="fields">
        <legend>Cutoffs</legend>
        {NUMBER_FIELDS.slice(6, 8).map((f) =>
          field(f.name, f.label, (a) => (
            <input {...a} type="number" step={f.step} inputMode="decimal" defaultValue={rules ? f.value(rules) : undefined} />
          )),
        )}
        {field(FIELD.rollWhenStrikeTested, "Roll when the strike is tested", (a) => (
          <input {...a} type="checkbox" defaultChecked={rules?.cutoffs.rollWhenStrikeTested ?? true} />
        ))}
        {NUMBER_FIELDS.slice(8).map((f) =>
          field(f.name, f.label, (a) => (
            <input {...a} type="number" step={f.step} inputMode="decimal" defaultValue={rules ? f.value(rules) : undefined} />
          )),
        )}
      </fieldset>
      {result?.ok === false && (other.length > 0 || Object.keys(errors).length === 0) && (
        <p role="alert">{other.length > 0 ? other.join(" ") : result.message}</p>
      )}
      <p className="actions">
        <button type="submit" disabled={fetcher.state !== "idle"}>
          {editing ? "Save new version" : "Save rule set"}
        </button>
        <button type="button" onClick={onDone}>
          Cancel
        </button>
      </p>
    </fetcher.Form>
  );
}

/** Archive asks once: nothing is deleted, but no new cycle, scan or backtest can pick the rule set afterwards. */
function ArchiveControl({ ruleSet }: { ruleSet: RuleSet }) {
  const fetcher = useFetcher<RuleSetFormResult>();
  const [asking, setAsking] = useState(false);
  const result = fetcher.state === "idle" ? fetcher.data : undefined;
  if (!asking) {
    return (
      <button type="button" onClick={() => setAsking(true)}>
        Archive
      </button>
    );
  }
  return (
    <fetcher.Form method="post" aria-label={`Archive ${ruleSet.name}`}>
      <input type="hidden" name="intent" value="archive" />
      <input type="hidden" name="ruleSetId" value={ruleSet.id} />
      <span className="note">
        No new cycle, scan or backtest can pick it; what already uses it keeps working. Nothing is deleted.{" "}
      </span>
      <button type="submit" disabled={fetcher.state !== "idle"}>
        Archive {ruleSet.name}
      </button>{" "}
      <button type="button" onClick={() => setAsking(false)}>
        Keep it
      </button>
      {result?.ok === false && <span role="alert"> {result.message}</span>}
    </fetcher.Form>
  );
}

function RuleSetTable({
  caption,
  ruleSets,
  onEdit,
}: {
  caption: string;
  ruleSets: RuleSet[];
  onEdit?: (ruleSet: RuleSet) => void;
}) {
  return (
    <table>
      <caption>{caption}</caption>
      <thead>
        <tr>
          <th scope="col">Name</th>
          <th scope="col">Version</th>
          <th scope="col">Entry rules</th>
          <th scope="col">Cutoffs</th>
          <th scope="col">{onEdit ? "Change" : "Archived"}</th>
        </tr>
      </thead>
      <tbody>
        {ruleSets.map((ruleSet) => (
          <tr key={ruleSet.id}>
            <th scope="row">{ruleSet.name}</th>
            <td>
              v{ruleSet.version} <span className="sub">saved {marketDateTime(ruleSet.createdAt)}</span>
            </td>
            <td>{entryLine(ruleSet.rules)}</td>
            <td>{cutoffsLine(ruleSet.rules)}</td>
            <td>
              {onEdit ? (
                <>
                  <button type="button" onClick={() => onEdit(ruleSet)} aria-label={`Edit ${ruleSet.name}`}>
                    Edit
                  </button>{" "}
                  {ruleSet.name !== DEFAULT_RULE_SET && <ArchiveControl ruleSet={ruleSet} />}
                </>
              ) : (
                marketDateTime(ruleSet.archivedAt ?? ruleSet.createdAt)
              )}
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

type FormState = { mode: "closed" } | { mode: "new" } | { mode: "edit"; ruleSet: RuleSet };

export function Rules() {
  const data = useLoaderData<RulesData>();
  const [form, setForm] = useState<FormState>({ mode: "closed" });
  const close = useCallback(() => setForm({ mode: "closed" }), []);

  if (data.kind === "needs-key") {
    return (
      <main className="rules">
        <h1 className="page-title">Rules</h1>
        <ApiKeyForm message={data.message} />
      </main>
    );
  }
  if (data.kind === "forbidden") {
    return (
      <main className="rules">
        <h1 className="page-title">Rules</h1>
        <p role="alert">{data.message}</p>
      </main>
    );
  }

  const active = data.ruleSets.filter((r) => r.archivedAt === null);
  const archived = data.ruleSets.filter((r) => r.archivedAt !== null);
  const start = active.find((r) => r.name === DEFAULT_RULE_SET)?.rules;
  return (
    <main className="rules">
      <h1 className="page-title">Rules</h1>
      <p className="note">
        The Scanner, Positions and Backtest forms pick from these. An edit saves the next version and changes none
        already saved, so every scan, cycle and backtest keeps the rules it ran with. A rule set is archived, never
        deleted.
      </p>
      <section className="panel" aria-labelledby="rules-active-heading">
        <h2 id="rules-active-heading">Rule sets · {active.length}</h2>
        {active.length === 0 ? (
          <p className="empty">No rule set saved yet. The Default one is saved when a scan, cycle or backtest first runs.</p>
        ) : (
          <RuleSetTable
            caption="Each rule set's newest version"
            ruleSets={active}
            onEdit={(ruleSet) => setForm({ mode: "edit", ruleSet })}
          />
        )}
        {form.mode === "closed" && (
          <p className="actions">
            <button type="button" onClick={() => setForm({ mode: "new" })}>
              New rule set
            </button>
          </p>
        )}
      </section>
      {form.mode !== "closed" && (
        <RuleSetForm
          key={form.mode === "edit" ? `edit-${form.ruleSet.id}` : "new"}
          editing={form.mode === "edit" ? form.ruleSet : undefined}
          start={start}
          onDone={close}
        />
      )}
      {archived.length > 0 && (
        <section className="panel" aria-labelledby="rules-archived-heading">
          <h2 id="rules-archived-heading">Archived · {archived.length}</h2>
          <RuleSetTable caption="Kept for the work that used them; nothing new can pick them" ruleSets={archived} />
        </section>
      )}
    </main>
  );
}
