import { useId, useState } from "react";
import { Form, useNavigation } from "react-router";

import { ENTRY_RULES, type EntryRules, type RuleSetChoice, type ScanFilter } from "../api/scanner.ts";
import { DEFAULT_ENTRY, FIELD, fieldText } from "../routes/scanFilter.ts";
import type { ScanFormResult } from "../routes/scannerData.ts";

// The Scanner's filter (FR-2, FR-3, FR-6): the cash, the share-price range, the rule set and any entry rule set
// over it for this scan. The form sends one ScanFilter document; the API's errors show on the field they name. The cash,
// the price range, the rule set and Scan sit on one row; the six entry rules fold under a disclosure whose summary
// shows the chosen rule set's values, open when this scan sets one or the API refused one (D-23). The same
// document can be pinned as the one the scheduled scan repeats, which starts no scan (FR-4, D-29).

const TOP_FIELDS = new Set<string>([FIELD.cash, FIELD.minSharePrice, FIELD.maxSharePrice, FIELD.ruleSetId]);

const ENTRY_LABELS: Record<(typeof ENTRY_RULES)[number], string> = {
  minDaysToExpiry: "DTE min",
  maxDaysToExpiry: "DTE max",
  minDelta: "Put delta min",
  maxDelta: "Put delta max",
  minOpenInterest: "Open interest min",
  maxSpreadPercent: "Spread max (% of mid)",
};

const count = new Intl.NumberFormat("en-US");

/** A rule set's entry rules in one line, for the disclosure's summary. */
function rulesSummary(rules: EntryRules): string {
  return (
    `DTE ${rules.minDaysToExpiry}–${rules.maxDaysToExpiry} · ` +
    `Δ ${rules.minDelta.toFixed(2)}–${rules.maxDelta.toFixed(2)} · ` +
    `OI ≥ ${count.format(rules.minOpenInterest)} · spread ≤ ${rules.maxSpreadPercent}%`
  );
}

function Field({
  name,
  label,
  defaultValue,
  placeholder,
  errors,
  step = "any",
}: {
  name: string;
  label: string;
  defaultValue: string;
  placeholder?: string;
  errors: Readonly<Record<string, readonly string[]>>;
  step?: string;
}) {
  const id = `scan-${name.replace(".", "-")}`;
  const error = errors[name]?.join(" ");
  return (
    <p className="field">
      <label htmlFor={id}>{label}</label>
      <input
        id={id}
        name={name}
        type="number"
        inputMode="decimal"
        step={step}
        defaultValue={defaultValue}
        placeholder={placeholder}
        aria-invalid={error ? true : undefined}
        aria-describedby={error ? `${id}-error` : undefined}
      />
      {error && (
        <span id={`${id}-error`} className="field-error">
          {error}
        </span>
      )}
    </p>
  );
}

export function ScanFilterForm({
  filter,
  ruleSets,
  result,
}: {
  filter: ScanFilter | null;
  ruleSets: RuleSetChoice[];
  result: ScanFormResult | undefined;
}) {
  const navigation = useNavigation();
  const sending = navigation.state === "submitting" ? navigation.formData?.get("intent") : undefined;
  // The Scan button is the form's first, so a field submitted with Enter scans.
  const scanning = sending === "scan";
  const pinning = sending === "pin";
  const [ruleSetId, setRuleSetId] = useState(
    fieldText(filter?.ruleSetId ?? ruleSets.find((r) => r.name === "Default")?.id),
  );
  // Pressing Reset remounts the entry fields blank, so every rule is the rule set's own again.
  const [resets, setResets] = useState(0);
  const own = result?.ok === false && result.schedule !== true ? result : undefined;
  const errors: Readonly<Record<string, readonly string[]>> = own?.fieldErrors ?? {};
  const otherErrors = Object.entries(errors).filter(([name]) => !name.startsWith("entry.") && !TOP_FIELDS.has(name));

  // Before the default rule set is first saved, "Default" sends no id and the API saves it.
  const hasDefault = ruleSets.some((r) => r.name === "Default");
  const chosen = ruleSetId === "" ? ruleSets.find((r) => r.name === "Default") : ruleSets.find((r) => String(r.id) === ruleSetId);
  const rules = chosen?.rules.entry ?? DEFAULT_ENTRY;
  const entry = resets === 0 ? filter?.entry : undefined;
  const entryErrors = Object.keys(errors).some((name) => name.startsWith("entry."));

  // Open when the filter shown sets an entry rule for this scan, and again whenever the API refuses one, so the field
  // it names is in view.
  const summaryId = useId();
  const [open, setOpen] = useState(() => Object.values(filter?.entry ?? {}).some((v) => v !== null && v !== undefined));
  const [seen, setSeen] = useState(result);
  if (result !== seen) {
    setSeen(result);
    if (entryErrors) {
      setOpen(true);
    }
  }

  return (
    <Form method="post" className="scan-filter" aria-label="Filter">
      <fieldset className="filter-row">
        <legend className="visually-hidden">Scan filter</legend>
        <Field name={FIELD.cash} label="Available cash" defaultValue={fieldText(filter?.cash)} errors={errors} />
        <Field
          name={FIELD.minSharePrice}
          label="Share price min"
          defaultValue={fieldText(filter?.minSharePrice)}
          placeholder="none"
          errors={errors}
        />
        <Field
          name={FIELD.maxSharePrice}
          label="Share price max"
          defaultValue={fieldText(filter?.maxSharePrice)}
          placeholder="none"
          errors={errors}
        />
        <p className="field">
          <label htmlFor="scan-ruleSetId">Rule set</label>
          <select
            id="scan-ruleSetId"
            name={FIELD.ruleSetId}
            value={ruleSetId}
            onChange={(event) => setRuleSetId(event.target.value)}
            aria-invalid={errors[FIELD.ruleSetId] ? true : undefined}
            aria-describedby={errors[FIELD.ruleSetId] ? "scan-ruleSetId-error" : undefined}
          >
            {!hasDefault && <option value="">Default</option>}
            {ruleSets.map((r) => (
              <option key={r.id} value={String(r.id)}>
                {r.name}
              </option>
            ))}
          </select>
          {errors[FIELD.ruleSetId] && (
            <span id="scan-ruleSetId-error" className="field-error">
              {errors[FIELD.ruleSetId].join(" ")}
            </span>
          )}
        </p>
        <p className="actions">
          <button type="submit" name="intent" value="scan" className="primary" disabled={scanning}>
            {scanning ? "Scanning…" : "Scan"}
          </button>
          <button type="submit" name="intent" value="pin" disabled={pinning}>
            {pinning ? "Pinning…" : "Use for scheduled scans"}
          </button>
        </p>
      </fieldset>

      <details
        className="entry-rules"
        open={open}
        onToggle={(event) => setOpen(event.currentTarget.open)}
        aria-labelledby={summaryId}
      >
        <summary id={summaryId}>
          Entry rules for this scan (blank keeps the rule set&apos;s) · {rulesSummary(rules)}
        </summary>
        <p className="note">One ScanFilter document (FR-6). The last one used is restored on reload.</p>
        <fieldset key={resets} className="fields">
          <legend className="visually-hidden">Entry rules set over the rule set</legend>
          {ENTRY_RULES.map((rule) => (
            <Field
              key={rule}
              name={FIELD.entry(rule)}
              label={ENTRY_LABELS[rule]}
              defaultValue={fieldText(entry?.[rule])}
              placeholder={String(rules[rule])}
              step={rule === "minDaysToExpiry" || rule === "maxDaysToExpiry" || rule === "minOpenInterest" ? "1" : "any"}
              errors={errors}
            />
          ))}
          <p className="actions">
            <button type="button" onClick={() => setResets((n) => n + 1)}>
              Reset to rule set
            </button>
          </p>
        </fieldset>
      </details>

      {own && (own.message || otherErrors.length > 0) && (
        <div role="alert">
          {own.message && <p>{own.message}</p>}
          {otherErrors.map(([name, messages]) => (
            <p key={name}>{messages.join(" ")}</p>
          ))}
        </div>
      )}
      {result?.ok === true && result.pinned === true && (
        <output className="note">Pinned: the scheduled scan repeats this filter; a scan on demand does not change it.</output>
      )}
    </Form>
  );
}
