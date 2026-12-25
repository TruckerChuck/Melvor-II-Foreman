import type { ItemSummary } from "../api/types";

const PICKER_MAX = 200;

/**
 * Items whose name contains every word typed, best first: the whole name starts with the text, then a word starts with
 * it, then anywhere; then by name. At most PICKER_MAX shown (the rest counted).
 */
export function rankItems(items: ItemSummary[], q: string): { list: ItemSummary[]; more: number } {
  const s = q.trim().toLowerCase();
  if (!s) return { list: [], more: 0 };
  const words = s.split(/\s+/);
  const scored: { item: ItemSummary; rank: number }[] = [];
  for (const i of items) {
    if (i.type !== "Item") continue;
    const name = i.name.toLowerCase();
    if (!words.every((w) => name.includes(w))) continue;
    const rank = name.startsWith(s) ? 0 : name.split(/[\s(-]+/).some((w) => w.startsWith(words[0])) ? 1 : 2;
    scored.push({ item: i, rank });
  }
  scored.sort((a, b) => a.rank - b.rank || a.item.name.localeCompare(b.item.name));
  return { list: scored.slice(0, PICKER_MAX).map((x) => x.item), more: Math.max(0, scored.length - PICKER_MAX) };
}
