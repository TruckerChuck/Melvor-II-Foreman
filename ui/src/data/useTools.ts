import { useState } from "react";
import { api } from "../api/client";
import type { QueueStep, QueueStepTools } from "../api/types";
import { useFetch } from "./useFetch";

/** What may go on for a list: everything, only what doesn't get used up, or nothing. */
export type ToolChoice = "all" | "tools" | "off";

const KEY = "melvor-calc.queueTools";

function load(): ToolChoice {
  const kept = localStorage.getItem(KEY);
  return kept === "tools" || kept === "off" ? kept : "all";
}

/** The best tools and potions for each step, put into the steps, with the hours they take then. ready: false while it isn't known yet whether there's anything to ask. */
export function useTools(steps: QueueStep[], can: boolean, ready: boolean, version: string) {
  const [choice, setChoice] = useState<ToolChoice>(load);
  const ask = can && ready && choice !== "off" && steps.some((s) => !s.fight);
  const key = JSON.stringify(steps.map((s) => [s.skill, s.row, s.stop, s.item, s.hours]));
  const found = useFetch<QueueStepTools[]>(ask ? () => api.queueTools(steps, choice === "all") : null, `queue-tools|${ask}|${version}|${choice}|${key}`);
  const current = ask && !found.loading && !found.error ? (found.value ?? []) : [];
  const by = new Map(current.map((t) => [t.index, t]));
  return {
    choice,
    pick: (c: ToolChoice) => {
      setChoice(c);
      try {
        localStorage.setItem(KEY, c);
      } catch {
        /* storage unavailable: only for this time */
      }
    },
    looking: ask && found.loading,
    error: ask ? found.error : undefined,
    steps: steps.map((s, i) => {
      const t = by.get(i);
      return t ? { ...s, tools: t.tools, hours: s.hours > 0 ? t.hours : s.hours } : s;
    }),
    found: current,
  };
}

/** What goes on before each step that the one before it in that skill didn't put on already: "Mining Potion (308)". */
export function putsOn(steps: QueueStep[], found: QueueStepTools[]): (string | undefined)[] {
  const on = new Map<string, Set<string>>();
  const by = new Map(found.map((t) => [t.index, t]));
  return steps.map((s, i) => {
    const t = by.get(i);
    if (!t) return undefined;
    const had = on.get(s.skill) ?? new Set<string>();
    on.set(s.skill, new Set(t.tools.flatMap((x) => x.id ?? [])));
    const names = t.new.filter((x) => !had.has(x.item.id)).map((x) => `${x.item.name}${x.count !== undefined ? ` (${Math.floor(x.count).toLocaleString("en-US")})` : ""}`);
    return names.length ? names.join(", ") : undefined;
  });
}
