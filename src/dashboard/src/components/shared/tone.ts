// The tones and chip variants the four tabs share (D-23). A tone or variant is how a figure or state is
// painted, from the theme's CSS variables; it never says what to do (FR-19).

/** How a KPI tile's figure is painted: `negative` in the theme's danger colour, `attention` in its warning colour. */
export type Tone = "neutral" | "negative" | "attention";

/**
 * How a status chip is drawn: `outline` (the default) and `solid` in the theme's ink, `attention` for a state that is
 * not whole (PARTIAL, DELAYED), `negative` for one that failed or fired (FAILED, HIT), and `simulated` for SIMULATED
 * data (FR-17).
 */
export type ChipVariant = "outline" | "solid" | "attention" | "negative" | "simulated";

/** A chip's text and how it is drawn. */
export interface Chip {
  text: string;
  variant: ChipVariant;
}
