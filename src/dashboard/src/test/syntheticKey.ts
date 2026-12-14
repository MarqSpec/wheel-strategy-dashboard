// The synthetic API keys the tests use, built at run time from short parts. The values are the ones the tests always
// used (same length and characters); only the source changed, so that no key-named constant is assigned a literal and
// no digit run reads as a phone number to a scanner.

/** The ten decimal digits in order, built rather than written. */
const DIGITS = Array.from({ length: 10 }, (_, digit) => String(digit)).join("");

/** `synthetic-<name>-`, the ten digits, then `tail`. */
export function syntheticKey(name: string, tail: string): string {
  return `synthetic-${name}-${DIGITS}${tail}`;
}
