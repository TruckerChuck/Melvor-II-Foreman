import { useEffect, useState } from "react";
import { api } from "../api/client";
import type { RouteLeg, SkillRoute } from "../api/types";
import { newGoalId } from "../data/planStore";
import { useFetch } from "../data/useFetch";
import { formatHours, formatNumber } from "../lib/format";
import { AddToPlanButton } from "./AddToPlanButton";
import { ObjectRefChip } from "./ObjectRefChip";
import { SourceNote } from "./SourceNote";

const MAX_LEVEL = 99;
const LEGS_SHOWN = 6;

export interface RoutePanelProps {
  /** Calculator key. */
  skill: string;
  level: number;
  version: string;
  /** The level to start with (from a tip on What next); seq makes the same tip count again. */
  aim?: { to?: number; seq: number };
}

/** "Fastest way to level N" on top of a calculator: what to do from which level, what to get for it first, and how long it takes. */
export function RoutePanel({ skill, level, version, aim }: RoutePanelProps) {
  const [goal, setGoal] = useState(aim?.to ?? MAX_LEVEL);
  useEffect(() => {
    if (aim?.to) setGoal(aim.to);
  }, [aim]);
  const [all, setAll] = useState(false);
  const to = goal;
  const ahead = Number.isInteger(to) && to > level && to <= MAX_LEVEL;
  const route = useFetch(ahead ? () => api.calcRoute(skill, to) : null, `${skill}@${level}@${to}@${version}`);
  if (level >= MAX_LEVEL) return null;
  const r = ahead && route.value?.to === to ? route.value : undefined;
  const legs = all ? r?.legs : r?.legs.slice(0, LEGS_SHOWN);
  const more = (r?.legs.length ?? 0) - LEGS_SHOWN;

  return (
    <section className="route" aria-live="polite" data-help="calc.route">
      <div className="route-head">
        <h2 className="route-title">
          <label>
            Fastest way to level{" "}
            <input
              className="input route-goal"
              type="number"
              min={level + 1}
              max={MAX_LEVEL}
              value={Number.isNaN(goal) ? "" : goal}
              onChange={(e) => setGoal(e.target.valueAsNumber)}
            />
          </label>
          {r && !r.stuck && r.legs.length > 0 ? <strong>{formatHours(r.hours)}</strong> : null}
        </h2>
        {r && r.legs.length > 0 ? (
          <AddToPlanButton title="Plan this level, with everything it needs" goals={[{ id: newGoalId(), kind: "level", skill, target: to, method: "fastest" }]} />
        ) : null}
      </div>
      {!ahead ? <p className="empty-inline">Type a level from {level + 1} to {MAX_LEVEL}.</p> : null}
      {ahead && !r ? <p className="empty-inline">{route.error && !route.loading ? route.error : "Working it out…"}</p> : null}
      {r && r.legs.length === 0 ? <p className="empty-inline">Nothing you can do right now trains this and is safe to leave running.</p> : null}
      {legs && legs.length > 0 ? (
        <ol className="route-legs">
          {legs.map((l, i) => (
            <Leg key={i} l={l} />
          ))}
        </ol>
      ) : null}
      {more > 0 ? (
        <button type="button" className="btn btn--ghost btn--small" onClick={() => setAll(!all)}>
          {all ? "Show fewer steps" : `Show ${more} more ${more === 1 ? "step" : "steps"}`}
        </button>
      ) : null}
      {r && r.legs.length > 0 ? <p className="route-note">{note(r)}</p> : null}
    </section>
  );
}

function note(r: SkillRoute): string {
  const stays = r.stays ? "Keeps you on what you're doing now: switching to something faster would save less than 5 minutes. " : "";
  const safe = `${stays}Leaves out anything that can kill you while you're away.`;
  if (r.stuck) return `Your bank gets you to level ${r.stuck}. After that, everything that trains this needs something you can't get yet. ${safe}`;
  if (!r.needsItems) return safe;
  return `${r.getHours > 0 ? `${formatHours(r.getHours)} of that is getting materials your bank is short of.` : "You already have the materials for all of it."} ${safe}`;
}

function Leg({ l }: { l: RouteLeg }) {
  return (
    <li className="route-leg">
      <span className="route-levels">{l.to > l.from ? `${l.from} to ${l.to}` : `at ${l.from}`}</span>
      <div>
        <ObjectRefChip objectRef={l.row} /> <span className="live-sub">× {formatNumber(l.actions)}</span>
        {l.get.map((g) => (
          <div key={g.item.id} className="route-get">
            First get {formatNumber(g.quantity)} <ObjectRefChip objectRef={g.item} />
            {g.source && g.source.from.name !== g.item.name ? <SourceNote source={g.source} start="from" /> : g.source?.skill ? ` with ${g.source.skill.name}` : ""}, {formatHours(g.hours)}
          </div>
        ))}
      </div>
      <span className="route-time">{formatHours(l.hours)}</span>
    </li>
  );
}
