// @vitest-environment node
import { parseSync } from "vite";
import { describe, expect, it } from "vitest";

import indexHtml from "../index.html?raw";
import { recommendationWordsIn } from "./test/recommendationWords.ts";

// FR-19: no copy the dashboard can show is worded as a recommendation to buy, sell or act. Rendering finds only the
// copy of the states a test reaches, so this reads every string the shipped source holds instead: the text between
// tags, every string and template literal, and each attribute the user can be shown (a title, an aria-label, a
// placeholder). It leaves out what never reaches the screen: import paths, types, object keys, and attributes such as
// className, id and htmlFor. Vite's own parser (oxc) reads the source, so a JSX text node is found as JSX, not by a
// pattern.

const sources = import.meta.glob<string>(
  ["./**/*.ts", "./**/*.tsx", "!./**/*.test.ts", "!./**/*.test.tsx", "!./test/**", "!./**/*.d.ts"],
  { query: "?raw", import: "default", eager: true },
);

/** Attributes a user never reads: what they hold names an element, a style or a route, not copy. */
const HIDDEN_ATTRIBUTES = new Set([
  "className",
  "id",
  "htmlFor",
  "name",
  "type",
  "role",
  "key",
  "to",
  "href",
  "method",
  "action",
  "autoComplete",
  "inputMode",
  "aria-labelledby",
  "aria-describedby",
  "aria-controls",
  "d",
  "viewBox",
]);

/** Type-level nodes: a string there is a type, never shown. */
const TYPE_NODES = new Set([
  "TSTypeAnnotation",
  "TSTypeAliasDeclaration",
  "TSInterfaceDeclaration",
  "TSTypeParameterInstantiation",
  "TSLiteralType",
]);

interface Node {
  type: string;
  [key: string]: unknown;
}

const isNode = (value: unknown): value is Node =>
  typeof value === "object" && value !== null && typeof (value as { type?: unknown }).type === "string";

/** Every string a source file holds that the dashboard can show. */
function shownStrings(file: string, source: string): string[] {
  const parsed = parseSync(file, source, { lang: file.endsWith(".tsx") ? "tsx" : "ts" });
  if (parsed.errors.length > 0) {
    throw new Error(`${file} did not parse: ${parsed.errors.map((e) => e.message).join("; ")}`);
  }
  const found: string[] = [];
  const visit = (value: unknown): void => {
    if (Array.isArray(value)) {
      value.forEach((item) => visit(item));
      return;
    }
    if (!isNode(value) || TYPE_NODES.has(value.type)) {
      return;
    }
    if (value.type === "JSXText" && typeof value.value === "string") {
      found.push(value.value.replace(/\s+/g, " ").trim());
    } else if (value.type === "Literal" && typeof value.value === "string") {
      found.push(value.value);
    } else if (value.type === "TemplateElement") {
      found.push((value.value as { cooked: string | null }).cooked ?? "");
    } else if (value.type === "JSXAttribute") {
      const name = value.name as Node & { name?: unknown; namespace?: unknown };
      const attribute = typeof name.name === "string" ? name.name : "";
      if (HIDDEN_ATTRIBUTES.has(attribute) || attribute.startsWith("data-")) {
        return;
      }
    }
    const hidden = new Set<string>();
    if (/^(Import|Export(Named|All))Declaration$|^ImportExpression$/.test(value.type)) {
      hidden.add("source");
    }
    if (value.type === "Property" && value.computed !== true) {
      hidden.add("key");
    }
    for (const [key, child] of Object.entries(value)) {
      if (!hidden.has(key)) {
        visit(child);
      }
    }
  };
  visit(parsed.program);
  return found.filter((text) => text.trim() !== "");
}

const title = /<title>([^<]*)<\/title>/.exec(indexHtml)?.[1] ?? "";
const copy = [
  ...Object.entries(sources).flatMap(([file, source]) => shownStrings(file, source).map((text) => ({ file, text }))),
  { file: "../index.html", text: title },
];

describe("recommendationWordsIn", () => {
  it.each([
    ["Buy this put while it is cheap", "buy"],
    ["Sell the 110 put now", "sell"],
    ["You should roll this cycle", "should"],
    ["We recommend ACME", "recommend"],
    ["Recommended for this budget", "recommend"],
    ["Best pick of the scan", "best pick"],
    ["ACME has an edge here", "edge"],
    ["Grade A setup", "grade"],
    ["Forecast: the put expires worthless", "forecast"],
    ["Entry signal fired", "signal"],
  ])("should find the refused word when %j is seeded into the copy", (text, word) => {
    expect(recommendationWordsIn(text)).toEqual([word]);
  });

  it.each([
    "Sell cash-secured put",
    "Sell CSP of 2026-10-20",
    "Sell covered call",
    "Buy to close",
    "Buy-back / share",
    "premium received less buy-backs and commissions",
    "No figure on this tab is an edge, a grade or a forecast.",
  ])("should allow %j when it is a fixed term", (text) => {
    expect(recommendationWordsIn(text)).toEqual([]);
  });

  it("should still find a refused word when it stands beside an allowed term", () => {
    expect(recommendationWordsIn("Buy to close, then buy the shares back")).toEqual(["buy"]);
  });

  it.each(["sellCashSecuredPut", "AbortSignal", "Sells fill at mid", "an upgrade", "the knowledge base"])(
    "should find nothing when a refused word is only part of %j",
    (text) => {
      expect(recommendationWordsIn(text)).toEqual([]);
    },
  );
});

describe("the dashboard's copy", () => {
  it("should read every source file the dashboard ships when it collects the copy", () => {
    const files = Object.keys(sources);
    expect(files).toEqual(expect.arrayContaining(["./routes/Scanner.tsx", "./routes/Positions.tsx", "./components/legs.ts"]));
    expect(files.some((file) => file.includes(".test.") || file.startsWith("./test/"))).toBe(false);
    expect(copy.map(({ text }) => text)).toEqual(
      expect.arrayContaining(["Loading positions…", "Buy to close", "Wheel Strategy Dashboard"]),
    );
  });

  it("should word nothing as a recommendation when any string the dashboard can show is read", () => {
    const worded = copy
      .map(({ file, text }) => ({ file, text, words: recommendationWordsIn(text) }))
      .filter(({ words }) => words.length > 0);

    expect(worded).toEqual([]);
  });
});
