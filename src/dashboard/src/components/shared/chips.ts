import type { Chip } from "./tone.ts";

// The chips a run's status and its data's freshness are shown as. Shared so every tab draws a state the same
// way: COMPLETE solid, PARTIAL and CANCELLED as attention, FAILED as negative; DELAYED as attention and SIMULATED in
// its own colours, and no chip for live data (FR-17).

/** The statuses a scan or backtest run reports. */
export type RunStatus = "running" | "complete" | "partial" | "cancelled" | "failed";

const RUN_STATUS: Record<RunStatus, Chip> = {
  complete: { text: "COMPLETE", variant: "solid" },
  partial: { text: "PARTIAL", variant: "attention" },
  cancelled: { text: "CANCELLED", variant: "attention" },
  failed: { text: "FAILED", variant: "negative" },
  running: { text: "RUNNING", variant: "outline" },
};

/** The chip for a run's status. */
export function chipForRunStatus(status: RunStatus): Chip {
  return RUN_STATUS[status];
}

/** The chip for data that is not live; null for live data, which carries no badge (FR-17). */
export function chipForFreshness(freshness: "live" | "delayed" | "simulated"): Chip | null {
  switch (freshness) {
    case "live":
      return null;
    case "delayed":
      return { text: "DELAYED", variant: "attention" };
    case "simulated":
      return { text: "SIMULATED", variant: "simulated" };
  }
}
