import type { EntryRules, ScanCandidate } from "../api/scanner.ts";
import { dollars, marketDateTime, price } from "../format.ts";

// What a scanned put's figures were computed from (FR-3, FR-7, FR-19), shared by the table's hover popover and the
// side panel. Each line says what a figure is, never what to do.

export const count = new Intl.NumberFormat("en-US");

/** The rule set a put was chosen under. */
export interface RulesContext {
  ruleSetName: string;
  rules: EntryRules;
}

/** The rules a put was chosen under, in one line. */
export function rulesLine({ ruleSetName, rules }: RulesContext): string {
  return (
    `${ruleSetName}: DTE ${rules.minDaysToExpiry}–${rules.maxDaysToExpiry}, ` +
    `Δ ${rules.minDelta.toFixed(2)}–${rules.maxDelta.toFixed(2)}, OI ≥ ${count.format(rules.minOpenInterest)}, ` +
    `spread ≤ ${rules.maxSpreadPercent}% of mid`
  );
}

/** The inputs of a put's projected annualized return, label by label. */
export function returnInputs(c: ScanCandidate, context: RulesContext) {
  const credit = c.premiumPerShare * 100;
  return [
    { label: "Premium credit", value: `${price(c.premiumPerShare)} × 100 = ${dollars(credit)}, at the bid-ask mid` },
    { label: "Collateral", value: `100 × ${price(c.strike)} = ${dollars(c.collateral)}` },
    { label: "DTE", value: String(c.dte) },
    { label: "Formula", value: `${price(credit)} ÷ ${price(c.collateral)} × 365 ÷ ${c.dte}` },
    { label: "Fees", value: "not taken off: the return is before fees" },
    { label: "Chosen under", value: rulesLine(context) },
    { label: "Data", value: `${c.freshness.toUpperCase()}, ${marketDateTime(c.quotedAt)}` },
  ];
}

/** What a ticker's close sparkline shows, for anyone who cannot see it. */
export function closesLabel(c: ScanCandidate): string {
  const first = c.closes[0];
  const last = c.closes.at(-1);
  return first === undefined || last === undefined
    ? `${c.underlying}: no daily closes`
    : `${c.underlying}: ${c.closes.length} daily closes, ${price(first.close)} on ${first.date} to ${price(last.close)} on ${last.date}`;
}

type LiquidityPoint = ScanCandidate["liquidity"][number];

export interface LiquiditySeries {
  tag: string;
  title: string;
  name: string;
  value: (p: LiquidityPoint) => number | null;
  format: (value: number) => string;
}

// FR-7: the put's liquidity is three lines, its option volume, open interest and spread %, one above the other.
export const LIQUIDITY: readonly LiquiditySeries[] = [
  {
    tag: "Vol",
    title: "Volume",
    name: "daily volume",
    value: (p) => p.volume,
    format: (v) => `${count.format(v)} contracts`,
  },
  {
    tag: "OI",
    title: "Open interest",
    name: "open interest",
    value: (p) => p.openInterest,
    format: (v) => `${count.format(v)} contracts`,
  },
  {
    tag: "Spr",
    title: "Spread % of mid",
    name: "spread",
    value: (p) => p.spreadPercent,
    format: (v) => `${v.toFixed(1)}% of mid`,
  },
];

/** The newest value a series has; null when it has none. */
export function lastKnown(c: ScanCandidate, series: LiquiditySeries): number | null {
  const known = c.liquidity.map(series.value).filter((v): v is number => v !== null);
  return known.at(-1) ?? null;
}

/** What a liquidity sparkline shows, for anyone who cannot see it. */
export function liquidityLabel(c: ScanCandidate, series: LiquiditySeries): string {
  const known = c.liquidity.map(series.value).filter((v): v is number => v !== null);
  const last = known.at(-1);
  return last === undefined
    ? `${c.underlying} put: no ${series.name}`
    : `${c.underlying} put: ${series.name} over ${known.length} days, last ${series.format(last)}`;
}
