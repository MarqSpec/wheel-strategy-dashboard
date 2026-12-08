/// <reference types="node" />
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

import { describe, expect, it } from "vitest";

// D-23: in Wireframe an attention figure is ink like any other, so the tile itself carries the mark, a dashed
// ink border (Adam, 2026-12-07: "Add the dashed border"). Terminal's amber figure is the mark there, so its tile
// border stays the plain line. jsdom resolves no custom properties, so this reads the shipped sheet from disk.

const here = dirname(fileURLToPath(import.meta.url));
const css = readFileSync(join(here, "index.css"), "utf8").replace(/\/\*[\s\S]*?\*\//g, "");

/** The declarations of the first rule whose selector list contains the selector. */
function rule(selector: string): string {
  for (const match of css.matchAll(/([^{}]+)\{([^{}]*)\}/g)) {
    if (match[1].split(",").some((s) => s.trim() === selector)) {
      return match[2];
    }
  }
  return "";
}

/** A custom property's value in a theme's block. */
function themeValue(theme: "wireframe" | "terminal", name: string): string | undefined {
  const declarations = rule(`[data-theme="${theme}"]`);
  return declarations.match(new RegExp(`${name}:\\s*([^;]+);`))?.[1].trim();
}

describe("attention KPI tile border", () => {
  it("should draw the attention tile's border from the theme's attention-tile variables", () => {
    expect(rule(".kpi-tile--attention")).toMatch(
      /border:\s*1px var\(--attention-tile-style, solid\) var\(--attention-tile-line, var\(--line\)\)/,
    );
  });

  it("should dash the attention tile's border in ink in Wireframe", () => {
    expect(themeValue("wireframe", "--attention-tile-style")).toBe("dashed");
    expect(themeValue("wireframe", "--attention-tile-line")).toBe("var(--attention)");
    expect(themeValue("wireframe", "--attention")).toBe("var(--ink)");
  });

  it("should keep the plain solid tile border in Terminal", () => {
    expect(themeValue("terminal", "--attention-tile-style")).toBe("solid");
    expect(themeValue("terminal", "--attention-tile-line")).toBe("var(--line)");
  });
});
