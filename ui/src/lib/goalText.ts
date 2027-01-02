/**
 * What you type for a goal: its words, and how many or to what level ("runite bar 200", "200 runite bar", "herblore to 45"). A number that is a part of
 * a name isn't one: "slow potion p2", "2h sword".
 */
export function goalText(text: string): { words: string; count?: number } {
  const typed = text.trim().toLowerCase();
  const after = /^(.+?)(?:\s+|(?=×))(?:to\s+)?(?:level\s+)?(?:[x×]\s*)?(\d[\d,.]*)\s*[x×]?$/.exec(typed);
  const before = after ? null : /^(?:[x×]\s*)?(\d[\d,. ]*?)(?:\s*[x×])?(?:\s+(.*))?$/.exec(typed);
  const number = after?.[2] ?? before?.[1];
  const count = number ? Number(number.replace(/\D/g, "")) : undefined;
  // Halfway through typing the number.
  const words = (after?.[1] ?? (before ? (before[2] ?? "") : typed)).replace(/\s+(?:to|level|to level|[x×])$/, "").trim();
  return { words, count: count && count > 0 ? count : undefined };
}
