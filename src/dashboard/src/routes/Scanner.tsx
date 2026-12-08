import { useEffect, useState } from "react";
import {
  Form,
  isRouteErrorResponse,
  useActionData,
  useLoaderData,
  useNavigation,
  useRevalidator,
  useRouteError,
} from "react-router";

import { ApiError } from "../api/client.ts";
import type { RuleSetChoice, ScanFilter, ScanRun, ScanSchedule } from "../api/scanner.ts";
import { ApiKeyForm } from "../components/ApiKeyForm.tsx";
import { CandidateInputs } from "../components/CandidateInputs.tsx";
import { CandidateTable } from "../components/CandidateTable.tsx";
import { ScanFilterForm } from "../components/ScanFilterForm.tsx";
import { chipForRunStatus } from "../components/shared/chips.ts";
import { KpiStrip, KpiTile } from "../components/shared/KpiStrip.tsx";
import { StatusChip } from "../components/shared/StatusChip.tsx";
import { dollars, marketDateTime, percent } from "../format.ts";
import { useShellFreshness } from "../useShellFreshness.tsx";
import "./Scanner.css";
import { notLive, POLL_MS, type ScanFormResult, type ScannerData } from "./scannerData.ts";

// The Scanner tab (UC-1): the run line with its status and rule set as chips, a KPI strip, the filter on one row, and
// the newest scan's tickers whose put the cash can secure, each with the put chosen under the rule set, its inputs on
// hover and its sparklines, beside a side panel with the selected ticker's inputs (D-23). Copy says what a
// figure is, never what to do (FR-19), and nothing here opens or places a trade (D-8). The scheduled scan shows whether
// it is on, paused or off and the filter it repeats, and pauses or resumes there (FR-4, D-29).

/** Shown while the tab's first load runs. */
export function ScannerLoading() {
  return <p>Loading the scanner…</p>;
}

/** The tab's error state: the scan could not be read, and nothing older is shown in its place. */
export function ScannerError() {
  const error = useRouteError();
  const detail =
    error instanceof ApiError
      ? error.message
      : isRouteErrorResponse(error)
        ? `${error.status} ${error.statusText}`
        : "Something went wrong.";
  return (
    <main className="scanner">
      <h1 className="page-title">Scanner</h1>
      <div className="error" role="alert">
        <p>
          <strong>The scan couldn&apos;t be loaded</strong>
        </p>
        <p>{detail} The last stored scan is not shown until it can be read.</p>
      </div>
    </main>
  );
}

const count = new Intl.NumberFormat("en-US");

/** The filter the schedule repeats, in a line: the cash, the share-price range, the rule set and its overrides. */
function filterLine(filter: ScanFilter, ruleSets: RuleSetChoice[]): string {
  const parts = [`${dollars(filter.cash)} cash`];
  const min = filter.minSharePrice ?? null;
  const max = filter.maxSharePrice ?? null;
  if (min !== null || max !== null) {
    parts.push(`share price ${min === null ? "any" : dollars(min)} to ${max === null ? "any" : dollars(max)}`);
  }
  const id = filter.ruleSetId ?? null;
  const ruleSet = id === null ? "Default" : (ruleSets.find((r) => r.id === id)?.name ?? `rule set ${id}`);
  parts.push(`rule set ${ruleSet}`);
  const overrides = Object.values(filter.entry ?? {}).filter((value) => value !== null && value !== undefined).length;
  if (overrides > 0) {
    parts.push(`${overrides} entry ${overrides === 1 ? "rule" : "rules"} set over it`);
  }
  return parts.join(" · ");
}

/** The scheduled scan: on, paused or off; the filter it repeats; when it runs next; and Pause or Resume (FR-4, D-29). */
function ScheduleStatus({
  schedule,
  ruleSets,
  result,
}: {
  schedule: ScanSchedule;
  ruleSets: RuleSetChoice[];
  result: ScanFormResult | undefined;
}) {
  const navigation = useNavigation();
  const sending = navigation.state === "submitting" ? navigation.formData?.get("intent") : undefined;
  const state = !schedule.enabled ? "off" : schedule.paused ? "paused" : "on";
  const refusal = result?.ok === false && result.schedule === true ? result.message : undefined;
  return (
    <section className="panel schedule" aria-labelledby="schedule-heading">
      <h2 id="schedule-heading">Scheduled scan</h2>
      <p className="run-line">
        <strong className="badge">{state.toUpperCase()}</strong>{" "}
        {state === "off" && <>Scheduled scans are off in the API&apos;s configuration.</>}
        {state === "paused" && <>Paused: no scheduled scan starts until it is resumed.</>}
        {state === "on" && (
          <>
            Every {schedule.intervalMinutes} minutes in the market&apos;s sessions
            {schedule.nextRunAt !== null ? (
              <> · next scan {marketDateTime(schedule.nextRunAt)}.</>
            ) : schedule.filter === null ? (
              "."
            ) : (
              <> · no scan is scheduled: the market calendar has no session ahead or could not be read.</>
            )}
          </>
        )}
      </p>
      <p className="run-line">
        {schedule.filter === null ? (
          <>No filter pinned: no scheduled scan runs until one is (Use for scheduled scans).</>
        ) : (
          <>
            Repeats {filterLine(schedule.filter, ruleSets)}
            {schedule.filterPinnedAt !== null && <>, pinned {marketDateTime(schedule.filterPinnedAt)}</>}. A scan on
            demand does not change it.
          </>
        )}
      </p>
      {state !== "off" && (
        <Form method="post" className="actions">
          <button
            type="submit"
            name="intent"
            value={state === "paused" ? "resume" : "pause"}
            disabled={sending === "pause" || sending === "resume"}
          >
            {state === "paused" ? "Resume" : "Pause"}
          </button>
        </Form>
      )}
      {refusal && <p role="alert">{refusal}</p>}
    </section>
  );
}

/** The run line: when the scan ran, its status and rule set as chips, and how much a scan cut short read. */
function RunSummary({ run }: { run: ScanRun }) {
  const status = chipForRunStatus(run.status);
  const stopped = run.status === "partial" || run.status === "cancelled";
  return (
    <>
      <div className="run-header">
        <p className="run-line">
          Scan of {marketDateTime(run.startedAt)}
          {run.trigger === "scheduled" ? " (scheduled)" : ""}
        </p>
        {stopped ? (
          <output className="run-status">
            <StatusChip variant={status.variant}>{status.text}</StatusChip> {run.tickersRead} of {run.universeSize}{" "}
            symbols read
            {run.stopReason ? `: ${run.stopReason}` : "."}
          </output>
        ) : (
          <StatusChip variant={status.variant}>{status.text}</StatusChip>
        )}
        <StatusChip>Rule set: {run.ruleSetName}</StatusChip>
      </div>
      {run.slices.length > 1 && (
        <output className="note">
          One list from {run.slices.length} scans: each resumed the A to Z list where the one before it stopped short,
          the first at {marketDateTime(run.slices[run.slices.length - 1].startedAt)}. Each ticker is from the newest
          scan that read it.
        </output>
      )}
    </>
  );
}

/** The middle return of those listed; the mean of the middle two when the count is even. */
function median(values: readonly number[]): number | null {
  if (values.length === 0) {
    return null;
  }
  const ordered = [...values].sort((a, b) => a - b);
  const middle = Math.floor(ordered.length / 2);
  return ordered.length % 2 === 1 ? ordered[middle] : (ordered[middle - 1] + ordered[middle]) / 2;
}

/** The KPI strip: figures the scan already returned, each saying what it is (FR-19). */
function ScanKpis({ run }: { run: ScanRun }) {
  const returns = run.candidates.map((c) => c.projectedAnnualizedReturn);
  // The API lists the highest return first; the first of the highest is named.
  const top = run.candidates.reduce<ScanRun["candidates"][number] | null>(
    (best, c) => (best === null || c.projectedAnnualizedReturn > best.projectedAnnualizedReturn ? c : best),
    null,
  );
  const none = "no ticker listed";
  return (
    <KpiStrip label="Scan summary">
      <KpiTile label="Cash to secure" value={dollars(run.filter.cash)} sub="from this scan's filter" />
      <KpiTile label="Tickers listed" value={count.format(run.candidates.length)} sub="put collateral ≤ cash" />
      <KpiTile
        label="Highest annualized"
        value={top === null ? "—" : percent(top.projectedAnnualizedReturn)}
        sub={top === null ? none : `${top.underlying} · before fees`}
      />
      <KpiTile
        label="Median annualized"
        value={percent(median(returns))}
        sub={returns.length === 0 ? none : "across listed tickers"}
      />
      <KpiTile
        label="Symbols read"
        value={count.format(run.tickersRead)}
        sub={`of ${count.format(run.universeSize)} · ${run.status}`}
        tone={run.status === "complete" ? "neutral" : "attention"}
      />
    </KpiStrip>
  );
}

/** The listed tickers beside the selected one's inputs; the first listed is selected until another is pressed. */
function Listed({ run }: { run: ScanRun }) {
  const [selectedId, setSelectedId] = useState<number | null>(null);
  const selected = run.candidates.find((c) => c.id === selectedId) ?? run.candidates[0];
  const context = { ruleSetName: run.ruleSetName, rules: run.entryRules };
  return (
    <div className="results-layout">
      <section className="panel results" aria-labelledby="results-heading">
        <h2 id="results-heading">Tickers whose put {dollars(run.filter.cash)} can secure</h2>
        <CandidateTable
          candidates={run.candidates}
          caption={`${run.candidates.length} tickers, highest projected annualized return first until a column is sorted`}
          selectedId={selected.id}
          onSelect={setSelectedId}
          {...context}
        />
        <p className="note">
          Select a ticker to see the inputs its figures were computed from; hovering a score shows them too. A figure
          says what it is, not what to do.
        </p>
      </section>
      <CandidateInputs candidate={selected} context={context} />
    </div>
  );
}

function Results({ run }: { run: ScanRun | null }) {
  if (run === null) {
    return (
      <section className="panel" aria-labelledby="results-heading">
        <h2 id="results-heading">Candidates</h2>
        <div className="empty">
          <p>
            <strong>No scan has run yet</strong>
          </p>
          <p>Enter the cash available and scan; the newest scan shows here.</p>
        </div>
      </section>
    );
  }

  const cash = dollars(run.filter.cash);
  if (run.status === "failed") {
    return (
      <section className="panel" aria-labelledby="results-heading">
        <h2 id="results-heading">Candidates</h2>
        <div className="error" role="alert">
          <p>
            <strong>The scan of {marketDateTime(run.startedAt)} failed</strong>
          </p>
          <p>{run.stopReason ?? "The API gave no reason."}</p>
        </div>
      </section>
    );
  }

  if (run.candidates.length === 0) {
    return (
      <section className="panel" aria-labelledby="results-heading">
        <h2 id="results-heading">Tickers whose put {cash} can secure</h2>
        <div className="empty">
          <p>
            <strong>No ticker fits {cash} under these rules</strong>
          </p>
          <p>
            No optionable stock or ETF read had a put with 100 × strike ≤ {cash} that also meets the filter
            {run.status === "complete" ? "." : "; the scan read only part of the list."}
          </p>
        </div>
      </section>
    );
  }

  // A new scan starts with its own first ticker selected.
  return <Listed key={run.id} run={run} />;
}

export function Scanner() {
  const data = useLoaderData<ScannerData>();
  const result = useActionData<ScanFormResult>();
  const revalidator = useRevalidator();
  const running = data.kind === "scanner" && data.schedule.running;

  // The form is filled afresh only after a scan it started has ended, so a scheduled scan ending, or a scan refused,
  // keeps what is being typed.
  const [formKey, setFormKey] = useState<number | "form">("form");
  if (result?.ok === true && result.runId !== undefined && result.runId !== formKey) {
    setFormKey(result.runId);
  }

  // A scan the schedule started is read again until it ends; one the form started is waited for by the action.
  useEffect(() => {
    if (!running || revalidator.state !== "idle") {
      return;
    }
    const timer = setTimeout(() => void revalidator.revalidate(), POLL_MS);
    return () => clearTimeout(timer);
  }, [running, revalidator]);

  const live = data.kind === "scanner" ? notLive(data.latest) : [];
  const freshness = useShellFreshness(
    live.map((item) => item.freshness),
    live.length === 0 ? null : live.map((item) => `${item.of} as of ${marketDateTime(item.asOf)}`).join(" · "),
  );

  if (data.kind === "needs-key") {
    return (
      <main className="scanner">
        <h1 className="page-title">Scanner</h1>
        <ApiKeyForm message={data.message} />
      </main>
    );
  }

  const shown = data.latest !== null && data.latest.status !== "failed" ? data.latest : null;
  return (
    <main className="scanner">
      <h1 className="page-title">Scanner</h1>
      {freshness}
      {running && (
        <output className="note">A scan is running; the newest one that has ended is shown.</output>
      )}
      {shown && <RunSummary run={shown} />}
      {shown && <ScanKpis run={shown} />}
      <ScanFilterForm
        key={formKey}
        filter={data.filter}
        ruleSets={data.ruleSets}
        result={result}
      />
      <ScheduleStatus schedule={data.schedule} ruleSets={data.ruleSets} result={result} />
      <Results run={data.latest} />
    </main>
  );
}
