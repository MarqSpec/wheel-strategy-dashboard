// FR-19: no copy is worded as a recommendation to buy, sell or act. These are the words the copy test refuses and the
// fixed terms it allows, as the maintainer chose (2026-12-06: the proposed list, with an allow-list for
// fixed terms such as "sell CSP" and "buy to close"). A change to either list is a change to FR-19's acceptance and is
// reviewed on its own pull request.

/**
 * The refused words. Buy, sell and should are refused in their bare, imperative form ("Buy this put", "You should
 * roll"); "Sells fill at mid" describes the backtest's fill model and is not an instruction.
 */
export const RECOMMENDATION_WORDS: readonly { word: string; pattern: RegExp }[] = [
  { word: "buy", pattern: /\bbuy\b/i },
  { word: "sell", pattern: /\bsell\b/i },
  { word: "should", pattern: /\bshould\b/i },
  { word: "recommend", pattern: /\brecommend\w*/i },
  { word: "best pick", pattern: /\bbest\s+picks?\b/i },
  { word: "edge", pattern: /\bedges?\b/i },
  { word: "grade", pattern: /\b(grade[sd]?|grading)\b/i },
  { word: "forecast", pattern: /\bforecast\w*/i },
  { word: "signal", pattern: /\bsignal(s|led|ed|ing)?\b/i },
];

/**
 * Fixed terms that name what a trade is, never what to do: a leg's name, the price an option is bought back at, and
 * the one sentence on History and Backtest that says no figure is an edge, a grade or a forecast. Each is removed,
 * whole and in any case, before the words are looked for, so a refused word beside one is still found.
 */
export const ALLOWED_TERMS: readonly string[] = [
  "Sell cash-secured put",
  "Sell CSP",
  "Sell covered call",
  "Buy to close",
  "buy-back",
  "No figure on this tab is an edge, a grade or a forecast.",
];

const escape = (text: string) => text.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
const ALLOWED = ALLOWED_TERMS.map((term) => new RegExp(`\\b${escape(term)}`, "gi"));

/** The refused words a piece of copy holds once its allowed terms are taken out; empty when it holds none. */
export function recommendationWordsIn(text: string): string[] {
  const rest = ALLOWED.reduce((left, term) => left.replace(term, " "), text);
  return RECOMMENDATION_WORDS.filter(({ pattern }) => pattern.test(rest)).map(({ word }) => word);
}
