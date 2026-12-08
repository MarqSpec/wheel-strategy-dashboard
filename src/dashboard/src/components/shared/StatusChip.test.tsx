import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";

import { chipForFreshness, chipForRunStatus } from "./chips.ts";
import { StatusChip } from "./StatusChip.tsx";

// The status chip the four tabs share: a short state in capitals, painted from the theme's variables through
// its variant class. The variant is how the chip is drawn, never what to do.

describe("StatusChip", () => {
  it("should draw an outlined chip when no variant is given", () => {
    render(<StatusChip>Rule set: Default</StatusChip>);

    expect(screen.getByText("Rule set: Default")).toHaveClass("badge", "chip", "chip--outline");
  });

  it.each([
    ["solid", ["chip--solid", "badge--solid"]],
    ["attention", ["chip--attention"]],
    ["negative", ["chip--negative"]],
    ["simulated", ["chip--simulated", "badge--simulated"]],
  ] as const)("should draw the %s variant with its classes when it is asked for", (variant, classNames) => {
    render(<StatusChip variant={variant}>STATE</StatusChip>);

    expect(screen.getByText("STATE")).toHaveClass("badge", "chip", ...classNames);
  });

  it("should give the chip an accessible description when a title is given", () => {
    render(<StatusChip title="412 of 530 symbols read">PARTIAL</StatusChip>);

    expect(screen.getByText("PARTIAL")).toHaveAttribute("title", "412 of 530 symbols read");
  });
});

describe("chipForRunStatus", () => {
  it.each([
    ["complete", "COMPLETE", "solid"],
    ["partial", "PARTIAL", "attention"],
    ["cancelled", "CANCELLED", "attention"],
    ["failed", "FAILED", "negative"],
    ["running", "RUNNING", "outline"],
  ] as const)("should show %s as %s in the %s variant", (status, text, variant) => {
    expect(chipForRunStatus(status)).toEqual({ text, variant });
  });
});

describe("chipForFreshness", () => {
  it.each([
    ["delayed", "DELAYED", "attention"],
    ["simulated", "SIMULATED", "simulated"],
  ] as const)("should show %s data as %s in the %s variant", (freshness, text, variant) => {
    expect(chipForFreshness(freshness)).toEqual({ text, variant });
  });

  it("should show no chip when the data is live", () => {
    expect(chipForFreshness("live")).toBeNull();
  });
});
