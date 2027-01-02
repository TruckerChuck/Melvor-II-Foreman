import type { PlanStep } from "../api/types";

/**
 * Hours that a goal can take on top of its average when its drops come late (1 time in 10 it's even more). They aren't all late at once, so several rare
 * drops together are less of a gamble than one. undefined: luck hardly matters.
 */
export function unlucky(roots: PlanStep[], hours: number): number | undefined {
  const all = (s: PlanStep): number => (s.unlucky ?? 0) ** 2 + s.children.reduce((n, c) => n + all(c), 0);
  const more = Math.sqrt(roots.reduce((n, s) => n + all(s), 0));
  return more >= Math.max(0.1, hours * 0.25) ? more : undefined;
}
