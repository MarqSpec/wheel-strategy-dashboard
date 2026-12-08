import { render, screen, within } from "@testing-library/react";
import { describe, expect, it } from "vitest";

import { KpiStrip, KpiTile } from "./KpiStrip.tsx";

// The KPI strip the four tabs share: each tile is a term with its figure and what the figure is, painted from
// the theme's variables through its tone class.

function tile(name: string) {
  return screen.getByText(name, { selector: "dt" }).closest(".kpi-tile") as HTMLElement;
}

describe("KpiStrip", () => {
  it("should name the strip and list each tile's label, figure and caption when tiles are given", () => {
    render(
      <KpiStrip label="Scan summary">
        <KpiTile label="Tickers listed" value="3" sub="put collateral ≤ cash" />
        <KpiTile label="Highest annualized" value="21.5%" sub="GLBX · before fees" />
      </KpiStrip>,
    );

    const strip = screen.getByRole("region", { name: "Scan summary" });
    expect(within(strip).getAllByRole("term").map((term) => term.textContent)).toEqual([
      "Tickers listed",
      "Highest annualized",
    ]);
    expect(within(strip).getAllByRole("definition").map((d) => d.textContent)).toEqual([
      "3",
      "put collateral ≤ cash",
      "21.5%",
      "GLBX · before fees",
    ]);
  });

  it("should leave the caption out when a tile has none", () => {
    render(
      <KpiStrip label="Summary">
        <KpiTile label="Cycles" value="4" />
      </KpiStrip>,
    );

    expect(screen.getAllByRole("definition").map((d) => d.textContent)).toEqual(["4"]);
  });

  it("should mark a tile with its tone when one is given, and as neutral when none is", () => {
    render(
      <KpiStrip label="Summary">
        <KpiTile label="Realized P&L" value="−$120.00" tone="negative" />
        <KpiTile label="Symbols read" value="412" tone="attention" />
        <KpiTile label="Cash" value="$25,000.00" />
      </KpiStrip>,
    );

    expect(tile("Realized P&L")).toHaveClass("kpi-tile", "kpi-tile--negative");
    expect(tile("Symbols read")).toHaveClass("kpi-tile", "kpi-tile--attention");
    expect(tile("Cash")).toHaveClass("kpi-tile", "kpi-tile--neutral");
  });
});
