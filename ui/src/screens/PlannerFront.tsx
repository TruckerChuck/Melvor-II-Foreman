import { useMemo, useState, type KeyboardEvent, type ReactNode } from "react";
import { api } from "../api/client";
import type { CalcSkill, EnemySummary, ItemSummary, PlanGoal, PlanQuantity, PlanStep, PlanUnlock } from "../api/types";
import { BusyBar } from "../components/BusyBar";
import { ItemIcon } from "../components/ItemIcon";
import { useGameData } from "../data/GameDataContext";
import { planRank } from "../data/planRank";
import { addGoalBefore, addGoalTab, moveTab, newGoalId, planSnapshot, removeTab, restorePlan, selectTab, setGoalMeta, type PlanTab } from "../data/planStore";
import { useFetch } from "../data/useFetch";
import { formatHours, formatNumber } from "../lib/format";
import { rankItems } from "../lib/rankItems";
import { indexTab, phases, rowFraction, stretches, tabRoots } from "./plannerFlat";
import { n, planHours, qty, tabName, type LiveInfo, type TabStats } from "./plannerLogic";
import { GoalDot } from "./PlannerTabs";
import { readTicks, toggleTick } from "./plannerTicks";

/**
 * The Planner's first page: a box to say what you want, the one thing to do now, what comes after it, and the goals with what
 * holds each of them up. The numbers behind it are further down (PlannerOverview).
 */

// ---- add a goal by typing -----------------------------------------------------------------------------------------

const COMBAT: Record<string, string> = {
  Attack: "MelvorBase:Attack",
  Strength: "MelvorBase:Strength",
  Defence: "MelvorBase:Defence",
  Hitpoints: "MelvorBase:Hitpoints",
  Ranged: "MelvorBase:Ranged",
  Magic: "MelvorBase:Magic",
  Prayer: "MelvorBase:Prayer",
  Slayer: "MelvorBase:Slayer",
};
const MAX_LEVEL = 99;

interface Choice {
  key: string;
  icon?: string;
  title: string;
  note?: string;
  goal: () => PlanGoal;
}

/** "runite bar 200" → its words and the number (first or last). */
function parse(text: string): { words: string; count?: number } {
  const m = /^\s*(?:x\s*)?([\d,. ]*\d)?\s*(.*?)\s*(?:\bto\b|\blevel\b|[x×])?\s*(\d[\d,.]*)?\s*$/i.exec(text);
  const number = m?.[3] ?? m?.[1];
  const count = number ? Number(number.replace(/[^\d]/g, "")) : undefined;
  return { words: (m?.[2] ?? text).trim().toLowerCase(), count: count && count > 0 ? count : undefined };
}

function choices(text: string, skills: CalcSkill[], items: ItemSummary[], enemies: EnemySummary[]): Choice[] {
  const { words, count } = parse(text);
  if (!words) return [];
  const named = (name: string) => name.toLowerCase().split(/[\s(-]+/).some((w) => w.startsWith(words)) || name.toLowerCase().startsWith(words);
  const out: Choice[] = [];
  for (const s of skills.filter((s) => named(s.name) && s.level < MAX_LEVEL)) {
    const next = Math.min(MAX_LEVEL, (Math.floor(s.level / 5) + 1) * 5);
    for (const to of count && count > s.level && count <= MAX_LEVEL ? [count] : [...new Set([s.level + 1, next])])
      out.push({
        key: `${s.key}${to}`,
        icon: s.icon,
        title: `${s.name} to level ${to}`,
        note: `you're ${s.level}`,
        goal: () => ({ id: newGoalId(), kind: "level", skill: s.key, target: to, method: "selfsufficient" }),
      });
  }
  if (count && count <= MAX_LEVEL)
    for (const [name, id] of Object.entries(COMBAT).filter(([name]) => named(name)))
      out.push({ key: id, icon: `Assets/Icons/${name === "Defence" ? "Defence_64" : name}.png`, title: `${name} to level ${count}`, note: "finds the best place to train", goal: () => ({ id: newGoalId(), kind: "combat", skills: [id], target: count }) });
  const foes = enemies.filter((e) => e.lootTotal !== undefined && named(e.name)).sort((a, b) => a.combatLevel - b.combatLevel);
  const things = rankItems(items, words).list;
  for (const i of things.slice(0, 7))
    out.push({
      key: i.id,
      icon: i.icon,
      title: `Get ${i.name} ×${formatNumber(count ?? 1)}`,
      note: i.owned ? `${formatNumber(i.owned)} in your bank` : i.category,
      goal: () => ({ id: newGoalId(), kind: "item", item: i.id, quantity: count ?? 1, useBank: true }),
    });
  for (const e of foes.slice(0, 5))
    out.push({
      key: e.id,
      icon: e.icon,
      title: `Fight ${e.name} ×${formatNumber(count ?? 100)}`,
      note: `combat level ${e.combatLevel}${e.lootTotal ? `, ${e.lootFound} of ${e.lootTotal} drops found` : ""}`,
      goal: () => ({ id: newGoalId(), kind: "kill", enemies: [e.id], label: e.name, count: count ?? 100 }),
    });
  return out;
}

/** "What do you want to do?": type an item, a skill and a level, or a monster, and pick the goal. */
export function GoalSearch({ skills, autoFocus = false }: { skills: CalcSkill[]; autoFocus?: boolean }) {
  const { items, version } = useGameData();
  const [text, setText] = useState("");
  const [at, setAt] = useState(0);
  const enemies = useFetch(text ? api.enemies : null, text ? `enemies@${version}` : "");
  const list = useMemo(() => choices(text, skills, items, enemies.value ?? []), [text, skills, items, enemies.value]);
  const fighting = text && !parse(text).count ? Object.keys(COMBAT).find((c) => parse(text).words && c.toLowerCase().startsWith(parse(text).words)) : undefined;
  const add = (c: Choice) => {
    addGoalTab([c.goal()], undefined, true);
    setText("");
    setAt(0);
  };
  const onKey = (e: KeyboardEvent) => {
    if (e.key === "ArrowDown" || e.key === "ArrowUp") {
      e.preventDefault();
      setAt((i) => (list.length ? (i + (e.key === "ArrowDown" ? 1 : list.length - 1)) % list.length : 0));
    } else if (e.key === "Enter" && list[at]) add(list[at]);
    else if (e.key === "Escape") setText("");
  };
  return (
    <div className="plan-search" data-help="planner.search">
      <input
        className="input plan-search-input"
        type="search"
        autoFocus={autoFocus}
        aria-label="Add a goal"
        placeholder="Add a goal: try “herblore 45”, “adamant crossbow” or “jack o lantern 200”"
        value={text}
        onChange={(e) => {
          setText(e.target.value);
          setAt(0);
        }}
        onKeyDown={onKey}
      />
      {text.trim() ? (
        <div className="plan-search-list" role="listbox">
          {fighting ? <p className="plan-search-hint">For {fighting}, add the level you want: “{fighting.toLowerCase()} 65”.</p> : null}
          {list.map((c, i) => (
            <button key={c.key} type="button" role="option" aria-selected={i === at} className={`plan-search-row${i === at ? " is-active" : ""}`} onMouseEnter={() => setAt(i)} onClick={() => add(c)}>
              <ItemIcon icon={c.icon} name={c.title.replace(/^(Get|Fight) /, "")} size={22} />
              <span>{c.title}</span>
              {c.note ? <span className="planner-hint">{c.note}</span> : null}
            </button>
          ))}
          {list.length === 0 && !fighting ? <p className="plan-search-hint">{enemies.loading ? "Looking…" : "Nothing by that name. Try fewer letters."}</p> : null}
        </div>
      ) : null}
    </div>
  );
}

// ---- ideas for an empty plan --------------------------------------------------------------------------------------

/** What next's closest levels and guild ranks, to start a plan with one click. */
export function PlanIdeas() {
  const { version } = useGameData();
  const next = useFetch(api.next, `next@${version.split("@")[0]}`);
  const [busy, setBusy] = useState<string>();
  if (next.error) return null;
  if (!next.value) return <BusyBar messages={["Looking for good first goals..."]} />;
  const levels = next.value.levels.slice(0, 4);
  const ranks = next.value.ranks.filter((r) => r.hours !== undefined && r.tasks.length > 0).slice(0, 4);
  return (
    <div className="plan-ideas" data-help="planner.ideas">
      <h2 className="next-heading">Or start with one of these</h2>
      <div className="plan-ideas-grid">
        {levels.map((l) => (
          <button
            key={l.skill + l.level}
            type="button"
            className="plan-idea"
            onClick={() => addGoalTab([{ id: newGoalId(), kind: "level", skill: l.skill, target: l.level, method: "selfsufficient" }], undefined, true)}
          >
            <ItemIcon icon={l.skillRef.icon} name={l.skillRef.name} size={28} />
            <span>
              <b>
                {l.skillRef.name} to {l.level}
              </b>
              <span className="planner-hint">
                {formatHours(l.hours)} · opens {l.train?.action ?? l.items[0]?.item.name}
              </span>
            </span>
          </button>
        ))}
        {ranks.map((r) => (
          <button
            key={r.skill}
            type="button"
            className="plan-idea"
            disabled={busy === r.skill}
            onClick={() => {
              setBusy(r.skill);
              void planRank(r, true).finally(() => setBusy(undefined));
            }}
          >
            <ItemIcon icon={r.skillRef.icon} name={r.skillRef.name} size={28} />
            <span>
              <b>{r.rank}</b>
              <span className="planner-hint">
                {formatHours(r.hours!)} · {r.skillRef.name} guild{r.rewards[0] ? `, ${r.rewards[0]}` : ""}
              </span>
            </span>
          </button>
        ))}
      </div>
    </div>
  );
}

// ---- the list of things to do -------------------------------------------------------------------------------------

const VERBS: Record<string, string> = {
  smithing: "Smith",
  mining: "Mine",
  herblore: "Brew",
  cooking: "Cook",
  fletching: "Fletch",
  crafting: "Craft",
  runecrafting: "Craft",
  beastcrafting: "Craft",
  fishing: "Fish",
  woodcutting: "Cut",
  firemaking: "Burn",
  thieving: "Steal from",
  hunting: "Hunt",
  agility: "Run",
  astrology: "Study",
  farming: "Grow",
};

interface Todo {
  key: string;
  tab: PlanTab;
  goal: string;
  icon?: string;
  title: string;
  /** How far to take it: "until Smithing 65", "×261". */
  until: string;
  uses: PlanQuantity[];
  makes: PlanQuantity[];
  hours: number;
  fraction?: number;
  done: boolean;
  now: boolean;
  tick: string;
}

/** The names the plan gives a potion-free version of an action are for its own bookkeeping. */
const plain = (name: string) => name.replace(/ \(no consumables\)$/, "");

/** Steps that are a click in the game and take no time: buying, opening, upgrading. */
function clicks(roots: PlanStep[]): { step: PlanStep; title: string; quantity: number; uses: PlanQuantity[] }[] {
  const out = new Map<string, { step: PlanStep; title: string; quantity: number; uses: PlanQuantity[] }>();
  const walk = (s: PlanStep) => {
    s.children.forEach(walk);
    const kind = s.source?.slice(0, s.source.indexOf(":"));
    if (s.segments.length || !s.item || !(kind === "shop" || kind === "open" || kind === "upgrade") || s.produced.length === 0) return;
    const opened = kind === "open" ? s.consumed[0] : undefined;
    const made = s.produced.find((q) => q.item.id === s.item!.id)?.quantity ?? 0;
    const known = out.get(s.source!);
    out.set(s.source!, {
      step: s,
      title: opened ? `Open ${opened.item.name}` : kind === "shop" ? `Buy ${s.item.name}` : `Upgrade to ${s.item.name}`,
      quantity: (known?.quantity ?? 0) + (opened?.quantity ?? made),
      uses: opened ? [] : [...s.consumed, ...(s.currencies ?? []).map((c) => ({ ...c, quantity: Math.abs(c.quantity) }))],
    });
  };
  roots.forEach(walk);
  return [...out.values()];
}

/** Every goal's steps in the order to do them, one line per action. Steps nothing can do are left to the goal's own line. */
function todos(tabs: PlanTab[], steps: Map<string, PlanStep>, live: LiveInfo | undefined, ticks: Record<string, string[]>, name: (t: PlanTab) => string): Todo[] {
  const out: Todo[] = [];
  for (const tab of tabs) {
    const mine = new Set(ticks[tab.id] ?? []);
    const goal = name(tab);
    // A goal to reach a level says how far each action goes; the others say how many.
    const levelling = new Set(tab.goals.filter((g) => g.kind === "level" || g.kind === "technique").map((g) => g.id));
    const at = out.length;
    for (const r of phases(indexTab(tab, steps).rows).flatMap((p) => p.rows)) {
      if (r.kind === "missing") continue;
      const fraction = rowFraction(r, live);
      const over = mine.has(r.key) || (fraction !== undefined && fraction >= 0.999);
      const parts = r.kind === "action" ? stretches(r) : [];
      const base = { tab, goal };
      const byLevel = r.kind === "train" || r.steps.every((s) => levelling.has(s.goalId) && !s.item);
      const count = (makes: PlanQuantity[], actions: number) => (makes.length === 1 ? `×${qty(makes[0].quantity)}` : `${n(actions)} times`);
      if (parts.length > 1) {
        parts.forEach((g, i) => {
          const tick = `${r.key}#${i}`;
          const skill = [...r.levels.values()][0]?.skill;
          const xp = skill && live?.xp[skill.id];
          const level = xp === undefined ? undefined : levelOf(xp);
          out.push({
            ...base,
            key: `${tab.id}|${tick}`,
            tick,
            icon: g.row.icon,
            title: `${VERBS[g.skill] ?? "Do"} ${plain(g.row.name ?? "")}`,
            until: byLevel && g.toLevel > g.fromLevel && skill ? `until ${skill.name} ${g.toLevel}` : count(g.makes ?? [], g.actions),
            uses: g.uses ?? [],
            makes: byLevel ? (g.makes ?? []) : [],
            hours: g.hours,
            done: over || mine.has(tick) || (byLevel && level !== undefined && g.toLevel > g.fromLevel && level >= g.toLevel),
            now: !!live?.action && g.row.name === live.action,
          });
        });
        continue;
      }
      const made = [...r.produced.values()];
      const main = made.find((q) => r.mains.has(q.item.id));
      const level = byLevel ? [...r.levels.values()].find((l) => l.to > l.from) : undefined;
      const seg = r.firstSeg;
      out.push({
        ...base,
        key: `${tab.id}|${r.key}`,
        tick: r.key,
        icon: main?.item.icon ?? seg?.row.icon ?? r.enemy?.icon,
        title: r.kind === "action" ? `${(seg && VERBS[seg.skill]) ?? "Do"} ${plain(seg?.row.name ?? r.title)}` : `Fight ${r.enemy?.name ?? r.title}`,
        until:
          r.kills > 0
            ? `${n(r.kills)} kills`
            : main && r.mains.size === 1
              ? main.item.name === plain(seg?.row.name ?? "")
                ? `×${qty(main.quantity)}`
                : `for ${qty(main.quantity)} ${main.item.name}`
              : r.kind === "action" && r.actions > 0 && !level
                ? count(made, r.actions)
                : level
                  ? `until ${level.skill.name} ${level.to}`
                  : "",
        uses: [...r.consumed.values()],
        makes: main || made.length === 1 ? [] : made,
        hours: r.hours,
        fraction,
        done: over,
        now: !!live?.action && (r.rowNames.has(live.action) || r.enemy?.name === live.action),
      });
    }
    for (const c of clicks(tabRoots(tab, steps)).reverse()) {
      const id = c.step.item!.id;
      const tick = `click:${c.step.source}`;
      // Right before the first step that uses it. What's bought needs nothing first; the rest comes at the end when nothing uses it.
      const user = out.findIndex((t, i) => i >= at && t.uses.some((q) => q.item.id === id));
      out.splice(user >= 0 ? user : c.title.startsWith("Buy") ? at : out.length, 0, {
        tab,
        goal,
        key: `${tab.id}|${tick}`,
        tick,
        icon: c.step.item!.icon,
        title: c.title,
        until: `×${qty(c.quantity)}`,
        uses: c.uses,
        makes: [],
        hours: 0,
        done: mine.has(tick),
        now: false,
      });
    }
  }
  return out;
}

/** The game's level for an amount of XP. */
function levelOf(xp: number): number {
  let points = 0;
  for (let l = 1; l < 120; l++) {
    points += Math.floor(l + 300 * 2 ** (l / 7));
    if (Math.floor(points / 4) > xp) return l;
  }
  return 120;
}

function clock(hours: number, from: number): string {
  const d = new Date(from + hours * 3_600_000);
  const time = d.toLocaleTimeString([], { hour: "numeric", minute: "2-digit" });
  const days = Math.round((new Date(d).setHours(0, 0, 0, 0) - new Date(from).setHours(0, 0, 0, 0)) / 86_400_000);
  return days === 0 ? time : days === 1 ? `${time} tomorrow` : days < 7 ? `${d.toLocaleDateString([], { weekday: "long" })} ${time}` : d.toLocaleDateString([], { month: "short", day: "numeric" });
}

const SHOWN = 6;

function things(list: PlanQuantity[], max = 4): string {
  const shown = [...list].sort((a, b) => b.quantity - a.quantity).slice(0, max);
  return shown.map((q) => `${qty(q.quantity)} ${q.item.name ?? ""}`).join(", ") + (list.length > max ? ` and ${list.length - max} more` : "");
}

function TodoList({ list, live, savedAt, onTick: tick }: { list: Todo[]; live?: LiveInfo; savedAt: number; onTick: (t: Todo) => void }) {
  const [all, setAll] = useState(false);
  const [showDone, setShowDone] = useState(false);
  // With one goal, naming it on every line says nothing.
  const several = new Set(list.map((t) => t.tab.id)).size > 1;
  const open = list.filter((t) => !t.done);
  const done = list.filter((t) => t.done);
  if (list.length === 0) return null;
  if (open.length === 0) return <section className="plan-now plan-now--done">Everything in your plan is done. Nice work.</section>;
  // What he's doing already is what to do now, wherever it is in the plan.
  const first = open.find((t) => t.now) ?? open[0];
  const rest = open.filter((t) => t !== first);
  const left = (t: Todo) => t.hours * (1 - (t.fraction ?? 0));
  const total = open.reduce((h, t) => h + left(t), 0);
  const shown = all ? rest : rest.slice(0, SHOWN);
  return (
    <>
      <section className="plan-now" data-help="planner.now">
        <div className="plan-now-head">
          <span className="plan-now-label">{first.now ? "▶ You're doing this now" : "Do this now"}</span>
          <button type="button" className="plan-goal-link" onClick={() => selectTab(first.tab.id)}>
            <GoalDot color={first.tab.meta.color} /> for {first.goal}
          </button>
        </div>
        <div className="plan-now-main">
          <ItemIcon icon={first.icon} name={first.title.replace(/^\w+ /, "")} size={52} />
          <div className="plan-now-text">
            <div className="plan-now-title">
              {first.title} <span className="plan-until">{first.until}</span>
            </div>
            <div className="plan-now-sub">
              {time(left(first))}
              {first.uses.length ? ` · uses ${things(first.uses)}` : ""}
              {first.makes.length ? ` · makes ${things(first.makes, 2)}` : ""}
            </div>
            {!first.now && live?.action ? (
              <div className="plan-now-sub">
                Your character is on {live.action} right now.
              </div>
            ) : null}
          </div>
          <div className="plan-now-side">
            <b>{clock(left(first), savedAt)}</b>
            <span className="planner-hint">done if you start now</span>
            <button type="button" className="btn btn--small" title="Tick it off and move on to the next step" onClick={() => tick(first)}>
              ✓ Done
            </button>
          </div>
        </div>
        {first.fraction !== undefined ? (
          <span className="planner-tab-track" aria-hidden="true">
            <span style={{ width: `${(first.fraction * 100).toFixed(1)}%`, background: first.tab.meta.color }} />
          </span>
        ) : null}
      </section>
      <section className="planner-card" data-help="planner.after">
        <div className="planner-card-head">
          <h3>{rest.length ? "Then" : "That's the last step"}</h3>
          <span className="planner-hint">
            {formatHours(total)} in all, done about {clock(total, savedAt)} if you keep at it
          </span>
        </div>
        <ol className="plan-todo">
          {shown.map((t) => (
            <TodoRow key={t.key} t={t} several={several} onTick={() => tick(t)} />
          ))}
        </ol>
        <div className="plan-more">
          {rest.length > SHOWN ? (
            <button type="button" className="btn btn--ghost btn--small" onClick={() => setAll(!all)}>
              {all ? "Show fewer" : `Show all ${rest.length}`}
            </button>
          ) : null}
          {done.length ? (
            <button type="button" className="btn btn--ghost btn--small" onClick={() => setShowDone(!showDone)}>
              {showDone ? "Hide what's done" : `${done.length} done`}
            </button>
          ) : null}
        </div>
        {showDone ? (
          <ol className="plan-todo is-done">
            {done.map((t) => (
              <TodoRow key={t.key} t={t} several={several} onTick={() => tick(t)} />
            ))}
          </ol>
        ) : null}
      </section>
    </>
  );
}

const time = (h: number) => (h > 1e-9 ? formatHours(h) : "no time");

function TodoRow({ t, several, onTick }: { t: Todo; several: boolean; onTick: () => void }) {
  return (
    <li className={`plan-todo-row${several ? "" : " is-single"}`}>
      <input type="checkbox" checked={t.done} aria-label={`${t.title}: done`} onChange={onTick} />
      <ItemIcon icon={t.icon} name={t.title.replace(/^\w+ /, "")} size={28} />
      <span className="plan-todo-title">
        {t.title} <span className="plan-until">{t.until}</span>
        {t.uses.length ? <span className="planner-hint plan-todo-uses">uses {things(t.uses, 3)}</span> : null}
      </span>
      {several ? (
        <button type="button" className="plan-goal-link" title="Open this goal" onClick={() => selectTab(t.tab.id)}>
          <GoalDot color={t.tab.meta.color} /> {t.goal}
        </button>
      ) : null}
      <span className="plan-todo-time">{time(t.hours)}</span>
    </li>
  );
}

// ---- goals and what holds them up ---------------------------------------------------------------------------------

/** What stops a goal, in plain words, and the level that would open it. */
export interface Stop {
  text: string;
  unlock?: PlanUnlock;
}

function find(steps: PlanStep[], test: (s: PlanStep) => boolean): PlanStep | undefined {
  for (const s of steps) {
    if (test(s)) return s;
    const deeper = find(s.children, test);
    if (deeper) return deeper;
  }
  return undefined;
}

export function stopOf(roots: PlanStep[]): Stop | undefined {
  const locked = find(roots, (s) => !s.reached && !!s.unlock);
  if (locked?.unlock) {
    const u = locked.unlock;
    const what = `${u.skillRef.name} ${u.level}. You're ${u.now}.`;
    return { text: locked === roots[0] ? `Needs ${what}` : `${u.action} needs ${what}`, unlock: u };
  }
  const stuck = find(roots, (s) => !s.reached);
  if (!stuck) return undefined;
  const why = stuck.sources.find((s) => !s.available && s.note)?.note;
  if (why) return { text: `${why[0].toUpperCase()}${why.slice(1)}.` };
  const short = stuck.missing[0];
  if (short) return { text: `Nothing you can do yet gives ${short.item.name ?? "this"} (${qty(short.quantity)} needed).` };
  if (stuck.enemy || /kills?/.test(stuck.title)) return { text: "The gear you own can't win this fight yet." };
  return { text: stuck.notes[0] ?? "Something this needs isn't open yet." };
}

/** Says why a goal is stuck, with a button that puts the missing level in front of it. */
export function StopNote({ stop, tab }: { stop: Stop; tab: PlanTab }) {
  const u = stop.unlock;
  return (
    <span className="plan-stop" data-help="planner.stuck">
      <span>{stop.text}</span>
      {u ? (
        <button
          type="button"
          className="btn btn--small"
          onClick={(e) => {
            e.stopPropagation();
            addGoalBefore(tab.id, { id: newGoalId(), kind: "level", skill: u.skill, target: u.level, method: "selfsufficient" });
          }}
        >
          Add {u.skillRef.name} {u.level} first
        </button>
      ) : null}
    </span>
  );
}

function GoalList({ tabs, stats, steps, name }: { tabs: PlanTab[]; stats: Map<string, TabStats>; steps: Map<string, PlanStep>; name: (t: PlanTab) => string }) {
  const [undo, setUndo] = useState<{ what: string; plan: ReturnType<typeof planSnapshot> }>();
  const active = tabs.filter((t) => !t.meta.done);
  const move = (t: PlanTab, dir: -1 | 1) => {
    const to = active[active.indexOf(t) + dir];
    if (to) moveTab(tabs.indexOf(t), tabs.indexOf(to));
  };
  const act = (what: string, run: () => void) => {
    setUndo({ what, plan: planSnapshot() });
    run();
  };
  return (
    <section className="planner-card" data-help="planner.goals">
      <div className="planner-card-head">
        <h3>Your goals</h3>
        <span className="planner-hint">Done from the top down. Each one can use what the ones above it make.</span>
      </div>
      {undo ? (
        <div className="plan-undo">
          {undo.what}
          <button
            type="button"
            className="btn btn--ghost btn--small"
            onClick={() => {
              restorePlan(undo.plan);
              setUndo(undefined);
            }}
          >
            Undo
          </button>
        </div>
      ) : null}
      <ol className="plan-goals">
        {active.map((t, i) => {
          const s = stats.get(t.id);
          const stop = stopOf(tabRoots(t, steps));
          const part = s?.fraction;
          return (
            <li key={t.id} className={`plan-goal${stop ? " is-stuck" : ""}`}>
              <span className="plan-goal-order">
                <button type="button" disabled={i === 0} title="Do this one earlier" aria-label={`Move ${name(t)} up`} onClick={() => move(t, -1)}>
                  ▲
                </button>
                <button type="button" disabled={i === active.length - 1} title="Do this one later" aria-label={`Move ${name(t)} down`} onClick={() => move(t, 1)}>
                  ▼
                </button>
              </span>
              <button type="button" className="plan-goal-main" title="Open this goal" onClick={() => selectTab(t.id)}>
                <span className="plan-goal-name">
                  <GoalDot color={t.meta.color} /> {name(t)}
                  {s?.now ? <span className="planner-tab-now"> ▶ now</span> : null}
                </span>
                {part !== undefined && part > 0.001 ? (
                  <span className="planner-tab-track" aria-hidden="true">
                    <span style={{ width: `${(part * 100).toFixed(1)}%`, background: t.meta.color }} />
                  </span>
                ) : null}
              </button>
              <span className="plan-goal-state">{stop ? <StopNote stop={stop} tab={t} /> : s?.planned ? (s.hours > 1e-9 ? planHours(s.hours) : "ready, nothing left to do") : "working it out…"}</span>
              <span className="plan-goal-acts">
                <button type="button" className="btn btn--ghost btn--small" title="Mark it done and take it out of the plan" onClick={() => act(`${name(t)} marked done.`, () => setGoalMeta(t.id, { done: true }))}>
                  ✓
                </button>
                <button type="button" className="btn btn--ghost btn--small" title="Remove this goal" aria-label={`Remove ${name(t)}`} onClick={() => act(`Removed ${name(t)}.`, () => removeTab(t.id))}>
                  ✕
                </button>
              </span>
            </li>
          );
        })}
      </ol>
    </section>
  );
}

/** The first page with goals in the plan. */
export function PlannerFront({
  tabs,
  stats,
  skills,
  steps,
  live,
  stale,
  children,
}: {
  tabs: PlanTab[];
  stats: Map<string, TabStats>;
  skills: CalcSkill[];
  steps: Map<string, PlanStep>;
  live?: LiveInfo;
  stale: boolean;
  /** The numbers behind the plan, folded away. */
  children: ReactNode;
}) {
  const { lookup } = useGameData();
  const [now] = useState(() => Date.now());
  const [, redraw] = useState(0);
  const name = (t: PlanTab) => tabName(t, skills, lookup);
  const active = tabs.filter((t) => !t.meta.done);
  const list = todos(active, steps, live, readTicks(), name);
  return (
    <div className={`plan-front${stale ? " is-stale" : ""}`}>
      <TodoList
        list={list}
        live={live}
        savedAt={now}
        onTick={(t) => {
          toggleTick(t.tab.id, t.tick);
          redraw((i) => i + 1);
        }}
      />
      <GoalList tabs={tabs} stats={stats} steps={steps} name={name} />
      <details className="planner-card plan-details" data-help="planner.details">
        <summary>Materials, levels and the rest of the numbers</summary>
        {children}
      </details>
    </div>
  );
}
