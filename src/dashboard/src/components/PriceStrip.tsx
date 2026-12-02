import type { Cycle } from "../api/positions.ts";
import { price } from "../format.ts";

// A small price strip: breakeven (or cost basis once assigned), the strikes and the current price, placed along
// one axis so the distance between them reads at a glance (positions.html).

interface Mark {
  label: string;
  value: number;
  now?: boolean;
}

/** The marks the strip shows for cycle, lowest first. */
function stripMarks(cycle: Cycle): Mark[] {
  const marks: Mark[] = [];
  if (cycle.sharesHeld > 0 && cycle.costBasis !== null) {
    marks.push({ label: "cost basis", value: cycle.costBasis });
    if (cycle.putStrike !== null) {
      marks.push({ label: "assigned at", value: cycle.putStrike });
    }
  } else if (cycle.breakeven !== null) {
    marks.push({ label: "breakeven", value: cycle.breakeven });
  }
  if (cycle.openOption !== null) {
    marks.push({
      label: cycle.openOption.right === "put" ? "put strike" : "call strike",
      value: cycle.openOption.strike,
    });
  }
  if (cycle.prices.underlying !== null) {
    marks.push({ label: "now", value: cycle.prices.underlying.value, now: true });
  }
  return marks.sort((a, b) => a.value - b.value);
}

export function PriceStrip({ cycle }: { cycle: Cycle }) {
  const marks = stripMarks(cycle);
  if (marks.length === 0) {
    return null;
  }

  const low = marks[0].value;
  const high = marks[marks.length - 1].value;
  const pad = Math.max((high - low) * 0.1, high * 0.01, 0.01);
  const position = (value: number) => ((value - (low - pad)) / (high - low + 2 * pad)) * 100;

  return (
    <ul className="price-strip" aria-label={`Price strip for ${cycle.underlying}`}>
      {marks.map((mark) => (
        <li
          key={mark.label}
          className={mark.now ? "mark now" : "mark"}
          style={{ left: `${position(mark.value).toFixed(1)}%` }}
        >
          {mark.label} {price(mark.value)}
        </li>
      ))}
    </ul>
  );
}
