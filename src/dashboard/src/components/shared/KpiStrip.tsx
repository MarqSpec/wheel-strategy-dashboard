import type { ReactNode } from "react";

import type { Tone } from "./tone.ts";

// The KPI strip the four tabs share (D-23): a row of tiles under a tab's run line, each a figure with what it
// is, never what to do (FR-19). The strip is a description list, so a screen reader reads each label with its figure.
// Tiles wrap onto more rows as the page narrows. Painted from the theme's CSS variables.

/** A row of KPI tiles, named for the page outline. */
export function KpiStrip({ label, children }: { label: string; children: ReactNode }) {
  return (
    <section className="kpi-strip" aria-label={label}>
      <dl>{children}</dl>
    </section>
  );
}

/** One figure: its label, the figure, and an optional caption saying what it is measured over. */
export function KpiTile({
  label,
  value,
  sub,
  tone = "neutral",
}: {
  label: string;
  value: ReactNode;
  sub?: ReactNode;
  tone?: Tone;
}) {
  return (
    <div className={`kpi-tile kpi-tile--${tone}`}>
      <dt>{label}</dt>
      <dd className="kpi-value">{value}</dd>
      {sub !== undefined && <dd className="kpi-sub">{sub}</dd>}
    </div>
  );
}
