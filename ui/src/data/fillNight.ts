import type { NextLevel, NextRank, WhatNext } from "../api/types";

/** Something to fill a night with: a guild rank or a level. */
export type NightPick = { hours: number; skill: string } & ({ rank: NextRank } | { level: NextLevel });

/**
 * The closest guild ranks and levels, quickest first, until the hours are full. One of each skill, and none of a skill that's in the list already. When
 * nothing that's left fits any more, the shortest of it comes last and goes past the end: what the night does of it counts all the same.
 */
export function fillNight(next: WhatNext, hours: number, taken: ReadonlySet<string>): NightPick[] {
  const short = (id: string) => id.slice(id.indexOf(":") + 1).toLowerCase();
  const all: NightPick[] = [
    ...next.ranks.filter((r) => r.hours !== undefined && r.hours > 0 && r.tasks.some((t) => !t.along)).map((rank) => ({ hours: rank.hours!, skill: short(rank.skill), rank })),
    ...next.levels.filter((l) => l.hours > 0).map((level) => ({ hours: level.hours, skill: level.skill, level })),
  ].sort((a, b) => a.hours - b.hours);
  const used = new Set(taken);
  const out: NightPick[] = [];
  let left = hours;
  for (const p of all) {
    if (left < 0.5) break;
    if (used.has(p.skill)) continue;
    used.add(p.skill);
    out.push(p);
    left -= p.hours;
  }
  return out;
}
