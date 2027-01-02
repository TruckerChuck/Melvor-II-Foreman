import type { GameQueueState } from "../api/types";

const HOUR = 3_600_000;

/** One line: a goal's steps together, or a step that's no goal's. from: about when it starts, as far as that can be said; at: when it ended. group: the line of the list it is. */
export interface Row {
  group?: string;
  then: boolean;
  at?: number;
  name: string;
  sub: string;
  hours: number;
  from?: number;
  state: "done" | "short" | "now" | "later";
  share: number;
}

type Step = NonNullable<GameQueueState["list"]>["steps"][number];

/**
 * The list sent last by goal, with what is done and about when the rest starts. missing: goals the game doesn't call done, and what they miss. ended:
 * why each step was over before it was there (null: it did all of it).
 */
export function rowsOf(steps: Step[], at: number, share: number, ended: (string | null)[], missing: Record<string, string>, began: number | undefined, times: string[] = []): Row[] {
  const groups: { first: number; steps: Step[] }[] = [];
  steps.forEach((s, i) => {
    const last = groups[groups.length - 1];
    if (last && !s.then && (s.group ? last.steps[0].group === s.group : s.goal && last.steps[0].goal === s.goal)) last.steps.push(s);
    else groups.push({ first: i, steps: [s] });
  });
  let time = began;
  return groups.map(({ first, steps: own }) => {
    const end = first + own.length;
    // Its steps can be over without the goal being there, also those before the last. Of something made for a later step, that one says if it was
    // enough. And the game has the last word.
    const short = own.flatMap((s, i) => (first + i < at && ended[first + i] && !(s.feeds && i < own.length - 1) ? [{ name: s.name, why: ended[first + i]! }] : []));
    const why = short.length > 0 ? skipped(short, own.length) : own[0].goal ? missing[own[0].goal] : undefined;
    const state = end <= at ? (why ? "short" : "done") : first <= at ? "now" : "later";
    const now = own[at - first] ?? own[0];
    const left = own.reduce((h, s, i) => h + (first + i < at ? 0 : first + i === at ? s.hours * (1 - share) : s.hours), 0);
    const from = state === "later" ? time : undefined;
    // Slayer tasks differ in length, and what comes when it's done has no end: after those, nobody knows when.
    if (state === "now" || state === "later") time = time !== undefined && own.every((s) => s.hours > 0) ? time + left * HOUR : undefined;
    const name = own[0].goal ?? own[0].name;
    const sub =
      state === "short"
        ? (why ?? "")
        : state === "done"
          ? ""
          : own[0].goal
            ? state === "now"
              ? `${now.name}, ${now.until ?? ""}${own.length > 1 ? ` (step ${at - first + 1} of ${own.length})` : ""}${short.length > 0 ? `. Not finished: ${skipped(short, own.length)}` : ""}`
              : own.length > 1
                ? `${own.length} steps, first ${now.name}`
                : `${now.name}, ${now.until ?? ""}`
            : (now.until ?? "");
    const over = end <= at ? Date.parse(times[end - 1] ?? "") : NaN;
    return { group: own[0].group, then: own[0].then, at: Number.isNaN(over) ? undefined : over, name, sub, hours: left, from, state, share: state === "now" ? share : 0 };
  });
}

/** Which steps of a goal it left before they were there, and why: "Will o' Wisp (out of Stinger Arrow)". A goal of one step is the step: only why. */
function skipped(short: { name: string; why: string }[], of: number): string {
  if (of === 1) return short[0].why;
  const by = new Map<string, string[]>();
  for (const s of short) by.set(s.why, [...new Set([...(by.get(s.why) ?? []), s.name])]);
  return [...by].map(([why, names]) => `${names.join(", ")} (${why})`).join("; ");
}

/** How the queue in the game stands: what it has is waiting for the game to open, paused, going on while the game is closed, or running. */
export type Going = "waiting" | "paused" | "closed" | "running";

/** What is in the game now: how it stands, its lines, and a time of it as the clock on the wall (undefined: nothing is). */
export function inGameOf(queue: GameQueueState | undefined, now: number): { going: Going; rows: Row[]; began?: number } | undefined {
  const { doing, list } = queue ?? {};
  if (!queue || !(queue.state === "on" || queue.state === "older") || !doing || !list || list.steps.length === 0) return undefined;
  const waiting = !doing.taken;
  if (!waiting && doing.state !== "running" && doing.state !== "paused" && doing.state !== "done") return undefined;
  const going: Going = waiting ? "waiting" : doing.state === "paused" ? "paused" : queue.playing ? "running" : "closed";
  // Closed, the game works out the time away when it opens: it goes on from when it was closed.
  const began = going === "closed" ? Date.parse(doing.written) : going === "running" ? now : undefined;
  // Waiting: nothing of it has begun.
  const rows = rowsOf(list.steps, waiting ? -1 : doing.state === "done" ? list.steps.length : doing.at, waiting ? 0 : doing.share, waiting ? [] : (doing.ended ?? []), waiting ? {} : (list.short ?? {}), began, waiting ? [] : doing.times);
  return { going, rows, began };
}
