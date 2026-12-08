import { useState, type ReactNode } from "react";

import type { ScanCandidate } from "../api/scanner.ts";
import { dollars, percent, price } from "../format.ts";
import {
  closesLabel,
  count,
  LIQUIDITY,
  liquidityLabel,
  returnInputs,
  type RulesContext,
} from "./candidateFigures.ts";
import { ScoreInputs } from "./ScoreInputs.tsx";
import { Sparkline } from "./Sparkline.tsx";

// The scan's candidates (FR-3, FR-7): one row per ticker with the put chosen under the rule set, every column
// sortable, each score showing its inputs on hover (FR-19), and the two sparklines. The ticker is a button that
// selects its row, so the side panel shows its inputs from the keyboard too (D-23); the annualized return
// carries a bar scaled to the highest return in the run. No row opens or places a trade (D-8).

interface Context extends RulesContext {
  /** The highest projected annualized return in the run; each return's bar is its share of this. */
  highest: number;
  selectedId: number | null;
  onSelect: (id: number) => void;
}

interface Column {
  key: string;
  header: string;
  /** The value a column sorts on; null (no value) sorts last whichever way the column is sorted. */
  sort: (c: ScanCandidate) => number | string | null;
  cell: (c: ScanCandidate, context: Context) => ReactNode;
}

/** A return's share of the highest, as a CSS width; a return of zero or less, or no positive highest, draws none. */
function barWidth(value: number, highest: number): string {
  const share = highest > 0 ? Math.min(1, Math.max(0, value) / highest) : 0;
  return `${Number((share * 100).toFixed(1))}%`;
}

const COLUMNS: Column[] = [
  {
    key: "ticker",
    header: "Ticker",
    sort: (c) => c.underlying,
    cell: (c, context) => (
      <button
        type="button"
        className="ticker-select"
        aria-pressed={context.selectedId === c.id}
        onClick={() => context.onSelect(c.id)}
      >
        {c.underlying}
      </button>
    ),
  },
  { key: "price", header: "Price", sort: (c) => c.underlyingPrice, cell: (c) => price(c.underlyingPrice) },
  { key: "strike", header: "Strike", sort: (c) => c.strike, cell: (c) => price(c.strike) },
  { key: "expiry", header: "Expiry", sort: (c) => c.expiry, cell: (c) => c.expiry },
  { key: "dte", header: "DTE", sort: (c) => c.dte, cell: (c) => c.dte },
  {
    key: "delta",
    header: "Delta",
    sort: (c) => (c.delta === null ? null : Math.abs(c.delta)),
    cell: (c) => (c.delta === null ? "—" : c.delta.toFixed(2)),
  },
  { key: "premium", header: "Premium", sort: (c) => c.premiumPerShare, cell: (c) => price(c.premiumPerShare) },
  {
    key: "collateral",
    header: "Collateral",
    sort: (c) => c.collateral,
    cell: (c) => (
      <ScoreInputs
        title={`${c.underlying} · collateral ${dollars(c.collateral)}`}
        inputs={[{ label: "Collateral", value: `100 × ${price(c.strike)} = ${dollars(c.collateral)}` }]}
      >
        {count.format(c.collateral)}
      </ScoreInputs>
    ),
  },
  {
    key: "return",
    header: "Annualized return",
    sort: (c) => c.projectedAnnualizedReturn,
    cell: (c, context) => (
      <span className="return-cell">
        <span className="return-bar" aria-hidden="true">
          <span style={{ width: barWidth(c.projectedAnnualizedReturn, context.highest) }} />
        </span>
        <ScoreInputs
          title={`${c.underlying} · annualized return ${percent(c.projectedAnnualizedReturn)}`}
          inputs={returnInputs(c, context)}
        >
          {percent(c.projectedAnnualizedReturn)}
        </ScoreInputs>
      </span>
    ),
  },
  {
    key: "openInterest",
    header: "Open interest",
    sort: (c) => c.openInterest,
    cell: (c) => (c.openInterest === null ? "—" : count.format(c.openInterest)),
  },
  { key: "spread", header: "Spread %", sort: (c) => c.spreadPercent, cell: (c) => c.spreadPercent.toFixed(1) },
];

type Sort = { key: string; direction: "ascending" | "descending" };

function sorted(candidates: readonly ScanCandidate[], sort: Sort | null): readonly ScanCandidate[] {
  const column = COLUMNS.find((c) => c.key === sort?.key);
  if (sort === null || column === undefined) {
    return candidates;
  }
  const sign = sort.direction === "ascending" ? 1 : -1;
  return [...candidates].sort((a, b) => {
    const x = column.sort(a);
    const y = column.sort(b);
    // A missing value is never read as zero: it goes after every real one, in either direction (FR-17).
    if (x === null || y === null) {
      return x === y ? 0 : x === null ? 1 : -1;
    }
    return sign * (typeof x === "string" ? x.localeCompare(String(y)) : x - Number(y));
  });
}

export function CandidateTable({
  candidates,
  caption,
  ruleSetName,
  rules,
  selectedId,
  onSelect,
}: {
  candidates: readonly ScanCandidate[];
  caption: string;
  selectedId: number | null;
  onSelect: (id: number) => void;
} & RulesContext) {
  // The API lists the highest projected annualized return first; that order stands until a header is pressed.
  const [sort, setSort] = useState<Sort | null>(null);
  const highest = Math.max(0, ...candidates.map((c) => c.projectedAnnualizedReturn));
  const context: Context = { ruleSetName, rules, highest, selectedId, onSelect };

  const press = (key: string) =>
    setSort((current) =>
      current?.key === key
        ? { key, direction: current.direction === "ascending" ? "descending" : "ascending" }
        : { key, direction: key === "ticker" || key === "expiry" ? "ascending" : "descending" },
    );

  return (
    <div className="table-wrap">
      <table className="candidates">
        <caption>{caption}</caption>
        <thead>
          <tr>
            {COLUMNS.map((column) => (
              <th key={column.key} scope="col" aria-sort={sort?.key === column.key ? sort.direction : undefined}>
                <button type="button" className="sort" onClick={() => press(column.key)}>
                  {column.header}
                </button>
              </th>
            ))}
            <th scope="col">90-day closes</th>
            <th scope="col">Liquidity</th>
          </tr>
        </thead>
        <tbody>
          {sorted(candidates, sort).map((c) => (
            <tr key={c.id} className={c.id === selectedId ? "is-selected" : undefined}>
              {COLUMNS.map((column) =>
                column.key === "ticker" ? (
                  <th key={column.key} scope="row">
                    {column.cell(c, context)}
                  </th>
                ) : (
                  <td key={column.key}>{column.cell(c, context)}</td>
                ),
              )}
              <td>
                <Sparkline values={c.closes.map((p) => p.close)} label={closesLabel(c)} />
              </td>
              <td>
                <div className="liquidity">
                  {LIQUIDITY.map((series) => (
                    <div key={series.tag} className="liquidity-line">
                      <span className="spark-tag" aria-hidden="true">
                        {series.tag}
                      </span>
                      <Sparkline
                        values={c.liquidity.map(series.value)}
                        label={liquidityLabel(c, series)}
                        height={LIQUIDITY_HEIGHT}
                      />
                    </div>
                  ))}
                </div>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

const LIQUIDITY_HEIGHT = 12;
