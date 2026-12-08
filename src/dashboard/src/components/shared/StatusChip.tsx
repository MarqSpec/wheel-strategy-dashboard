import type { ReactNode } from "react";

import type { ChipVariant } from "./tone.ts";

// A short state shown as a chip, not prose (D-23): a run's status, a rule set, data's freshness, a cutoff that
// fired. It builds on the `.badge` styles, so Terminal's SIMULATED colours and the contrast tests cover it, and each
// variant paints from the theme's CSS variables, so Wireframe and Terminal both draw it.

const CLASS: Record<ChipVariant, string> = {
  outline: "chip--outline",
  solid: "chip--solid badge--solid",
  attention: "chip--attention",
  negative: "chip--negative",
  simulated: "chip--simulated badge--simulated",
};

export function StatusChip({
  variant = "outline",
  title,
  children,
}: {
  variant?: ChipVariant;
  /** A longer description, shown on hover; the chip's text stays the state itself. */
  title?: string;
  children: ReactNode;
}) {
  return (
    <span className={`badge chip ${CLASS[variant]}`} title={title}>
      {children}
    </span>
  );
}
