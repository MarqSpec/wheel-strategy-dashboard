import { useId } from "react";

import type { ScanCandidate } from "../api/scanner.ts";
import { percent, price } from "../format.ts";
import {
  closesLabel,
  LIQUIDITY,
  lastKnown,
  liquidityLabel,
  returnInputs,
  type RulesContext,
} from "./candidateFigures.ts";
import { chipForFreshness } from "./shared/chips.ts";
import { StatusChip } from "./shared/StatusChip.tsx";
import { Sparkline } from "./Sparkline.tsx";

// The side panel for the selected ticker (D-23): the inputs its annualized return was computed from (FR-19),
// its data's freshness (FR-17), a larger close sparkline and the put's volume, open interest and spread series (FR-7).
// The table's hover popover stays; this panel is the same inputs reached from the keyboard. It says what each figure
// is, never what to do, and nothing here opens or places a trade (D-8).

const CLOSES_WIDTH = 280;
const CLOSES_HEIGHT = 64;
const SERIES_WIDTH = 72;
const SERIES_HEIGHT = 20;

export function CandidateInputs({ candidate: c, context }: { candidate: ScanCandidate; context: RulesContext }) {
  const headingId = useId();
  const chip = chipForFreshness(c.freshness);
  return (
    <aside className="panel inputs-panel" aria-labelledby={headingId}>
      <div className="inputs-head">
        <h2 id={headingId}>
          {c.underlying} · put {price(c.strike)} · {c.expiry}
        </h2>
        {chip && <StatusChip variant={chip.variant}>{chip.text}</StatusChip>}
      </div>
      <p className="inputs-figure">
        <span className="inputs-value">{percent(c.projectedAnnualizedReturn)}</span>
        <span>annualized, before fees</span>
      </p>
      <figure className="inputs-closes">
        <Sparkline
          values={c.closes.map((p) => p.close)}
          label={closesLabel(c)}
          width={CLOSES_WIDTH}
          height={CLOSES_HEIGHT}
        />
        <figcaption>{c.closes.length}-day closes</figcaption>
      </figure>
      <dl className="inputs-list">
        {returnInputs(c, context).map((input) => (
          <div key={input.label}>
            <dt>{input.label}</dt>
            <dd>{input.value}</dd>
          </div>
        ))}
      </dl>
      <div className="inputs-series">
        {LIQUIDITY.map((series) => {
          const last = lastKnown(c, series);
          return (
            <div key={series.tag} className="inputs-series-cell">
              <span className="inputs-series-title">{series.title}</span>
              <Sparkline
                values={c.liquidity.map(series.value)}
                label={liquidityLabel(c, series)}
                width={SERIES_WIDTH}
                height={SERIES_HEIGHT}
              />
              <span className="inputs-series-last">{last === null ? "—" : series.format(last)}</span>
            </div>
          );
        })}
      </div>
    </aside>
  );
}
