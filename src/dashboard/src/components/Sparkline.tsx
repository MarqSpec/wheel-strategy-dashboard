// A small line of a series, oldest on the left (FR-7). A missing value (null) breaks the line rather than reading as
// zero (FR-17). The label says what the line shows, for anyone who cannot see it.

const WIDTH = 96;
const HEIGHT = 24;

/** The SVG path of the points, scaled to the box; each run of known values is one segment. */
function sparkPath(values: readonly (number | null)[], height: number): string {
  const known = values.filter((v): v is number => v !== null);
  if (known.length === 0) {
    return "";
  }
  const min = Math.min(...known);
  const span = Math.max(...known) - min || 1;
  const step = values.length > 1 ? WIDTH / (values.length - 1) : 0;
  let path = "";
  let drawing = false;
  values.forEach((value, i) => {
    if (value === null) {
      drawing = false;
      return;
    }
    const x = (i * step).toFixed(1);
    const y = (height - ((value - min) / span) * height).toFixed(1);
    path += `${drawing ? "L" : "M"}${x} ${y}`;
    drawing = true;
  });
  return path;
}

export function Sparkline({
  values,
  label,
  height = HEIGHT,
}: {
  values: readonly (number | null)[];
  label: string;
  height?: number;
}) {
  const path = sparkPath(values, height);
  return (
    <svg
      className="sparkline"
      role="img"
      aria-label={label}
      width={WIDTH}
      height={height}
      viewBox={`-1 -1 ${WIDTH + 2} ${height + 2}`}
    >
      {path !== "" && <path d={path} fill="none" stroke="currentColor" strokeWidth="1.2" />}
    </svg>
  );
}
