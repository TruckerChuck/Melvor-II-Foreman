import { api } from "../api/client";
import type { FightNeed, PlanGoal, PlanStep, QueueFight, QueueGear, QueueOutfit, QueueStep } from "../api/types";
import { changes } from "./slayerSets";
import { useFetch } from "./useFetch";

/** A plan's fight as the queue does it: in a set it puts on, or in what you wear (no set); or why it can't. rate: kills or the skill's XP an hour. */
export interface Geared {
  fight: QueueFight;
  set?: QueueOutfit;
  rate: number;
  /** Why it's left to you (absent: it isn't). */
  why?: string;
}

/** What makes two fights the same one to dress for. */
export const needKey = (n: FightNeed) => [n.id, n.style, n.stance, n.minHit, n.trains].map((x) => x ?? "").join("|");

/** What a goal's fight has to be fought with. One fight can be for several goals (advances), so it keeps to what each of them asks. */
export function needOf(s: PlanStep, goals: ReadonlyMap<string, PlanGoal>): FightNeed {
  const of = [s.goalId, ...Object.keys(s.advances ?? {})].flatMap((id) => goals.get(id) ?? []).filter((g) => g.kind === "kill" && !s.item);
  return {
    id: s.enemy!.id,
    style: of.find((g) => g.style)?.style,
    stance: of.find((g) => g.stance)?.stance,
    minHit: of.find((g) => g.measure === "hits")?.minHit,
  };
}

const short = (id: string) => id.slice(id.indexOf(":") + 1).toLowerCase();

/** The fight in the best that the queue in the game can put on. */
export function geared(g: QueueGear, need: FightNeed, canDress: boolean): Geared {
  if (canDress && g.best && g.bestSet) return { fight: g.best, set: g.bestSet, rate: g.bestRate };
  if (g.worn.ok && g.fits && (need.trains === undefined || g.wornRate > 0)) return { fight: g.worn, rate: g.wornRate };
  const why = g.best
    ? "update the queue in your game, so that it can change your gear for it"
    : !g.worn.ok && g.fits
      ? (g.worn.why ?? "it could kill you")
      : need.minHit !== undefined
        ? `nothing you have in the bank hits it for ${need.minHit}`
        : `nothing you have in the bank fights it safely ${need.trains ? `for ${short(need.trains)} XP` : `with ${short(need.stance ?? need.style ?? "something that counts")}`}`;
  return { fight: g.worn, rate: g.wornRate, why };
}

/** What each of a plan's fights is fought in, worked out when the window opens. canDress: undefined while the game's queue wasn't looked at yet. */
export function useFightGear(needs: FightNeed[], canDress: boolean | undefined, version: string) {
  const found = useFetch(needs.length ? () => api.queueGear(needs) : null, `queue-gear|${needs.map((n) => `${needKey(n)}|${Math.ceil(n.kills ?? 0)}`).join(",")}|${version}`);
  const gear = new Map<string, Geared>();
  for (const n of needs) {
    const g = found.value?.fights.find((f, i) => f.id === n.id && needKey(needs[i] ?? n) === needKey(n)) ?? undefined;
    if (g) gear.set(needKey(n), geared(g, n, !!canDress));
  }
  return { gear, worn: found.value?.worn, looking: needs.length > 0 && (canDress === undefined || (!found.value && !found.error)), error: found.error };
}

/** For each step, what the queue changes before it: what it puts on, or that it's back in what you wear. */
export function dressing(steps: QueueStep[], worn: QueueOutfit | undefined): (string | undefined)[] {
  let now = worn;
  return steps.map((s) => {
    if (!s.fight || !worn || !now) return undefined;
    if (s.sets) {
      now = { gear: [] };
      return "in what each monster is weak to";
    }
    const next = s.set ?? worn;
    const { on, off } = changes(now, next);
    const style = next.stance !== now.stance ? next.stanceName : undefined;
    const spell = next.spell !== now.spell ? next.spellName : undefined;
    const back = !s.set && now !== worn;
    const mixed = now.gear.length === 0;
    now = next;
    if (mixed && !s.set) return "back in what you're wearing now";
    if (on.length === 0 && off.length === 0 && !style && !spell) return undefined;
    if (back) return "back in what you're wearing now";
    const names = on.length ? `puts on ${on.join(", ")}` : off.length ? `takes off ${off.join(", ")}` : "";
    return [names, style ? `style ${style}` : "", spell ? `spell ${spell}` : ""].filter(Boolean).join(", ");
  });
}
