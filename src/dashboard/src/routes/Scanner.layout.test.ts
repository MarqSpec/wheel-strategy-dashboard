/// <reference types="node" />
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

import { describe, expect, it } from "vitest";

// below 760 px the inputs side panel stacks under the table and the KPI tiles wrap. jsdom lays nothing out, so
// this reads the shipped rules. Vitest stubs a CSS import, so the sheets are read from disk.

const here = dirname(fileURLToPath(import.meta.url));
const read = (name: string) => readFileSync(join(here, name), "utf8").replace(/\/\*[\s\S]*?\*\//g, "");

/** The body of the rule for a selector inside the media query that applies below 760 px. */
function narrowRule(css: string, selector: string): string {
  const media = /@media\s*\(max-width:\s*759px\)\s*\{([\s\S]*?\})\s*\}/g;
  for (const block of css.matchAll(media)) {
    for (const rule of block[1].matchAll(/([^{}]+)\{([^{}]*)\}/g)) {
      if (rule[1].split(",").some((s) => s.trim() === selector)) {
        return rule[2];
      }
    }
  }
  return "";
}

describe("Scanner layout below 760 px", () => {
  it("should stack the side panel under the table", () => {
    const rule = narrowRule(read("Scanner.css"), ".scanner .results-layout");

    expect(rule).toMatch(/flex-direction:\s*column/);
  });

  it("should wrap the KPI tiles two to a row", () => {
    const rule = narrowRule(read("../index.css"), ".kpi-strip dl");

    expect(rule).toMatch(/grid-template-columns:\s*repeat\(2,/);
  });
});
