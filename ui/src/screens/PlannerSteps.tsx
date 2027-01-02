import { useMemo, useState, type ReactNode } from "react";
import type { PlanQuantity, PlanStep } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { planTabs, selectTab, usePlan, type PlanTab } from "../data/planStore";
import { usePlannerLayout, type PlannerView } from "../data/plannerLayout";
import { formatHours, formatNumber } from "../lib/format";
import {
  phases,
  rowFraction,
  rowTime,
  stretches,
  laterInputs,
  type FlatLive,
  type FlatRow,
  type LaterInput,
  type Ref,
  type TabIndex,
} from "./plannerFlat";
import { GoalDot } from "./PlannerTabs";
import { readTicks, saveTicks } from "./plannerTicks";

/**
 * A goal tab's Steps view: its targets' steps flattened (inputs first, same steps merged) and put in phases (Gather, Prepare,
 * Make, Fight, Buy), with the step being done now highlighted and what other goals share each step; a side
 * column with this goal's materials, levels and what it leaves for the next goal. Also the Materials ledger.
 */

function qty(v: number): number {
  return Math.ceil(v - 1e-9);
}

// ---- view toggle --------------------------------------------------------------------------------------------------

export function PlannerViewToggle({
  value,
  onChange,
}: {
  value: PlannerView;
  onChange: (v: PlannerView) => void;
}) {
  const btn = (v: PlannerView, label: string, title: string) => (
    <button
      type="button"
      className={`segmented-btn${value === v ? " segmented-btn--active" : ""}`}
      aria-pressed={value === v}
      title={title}
      onClick={() => onChange(v)}
    >
      {label}
    </button>
  );
  return (
    <span className="segmented planner-view-toggle" data-help="planner.view">
      {btn(
        "steps",
        "Steps",
        "The goal as a checklist in phases, inputs first, same steps merged",
      )}
      {btn(
        "tree",
        "Tree",
        "Every step under the item it makes; pick how each item is got",
      )}
      {btn(
        "materials",
        "Materials",
        "What this goal spends, starts with, makes and leaves",
      )}
    </span>
  );
}

// ---- ticks --------------------------------------------------------------------------------------------------------

function useTicks(tabId: string) {
  const [done, setDone] = useState<Set<string>>(
    () => new Set(readTicks()[tabId] ?? []),
  );
  const save = (next: Set<string>) => {
    setDone(next);
    saveTicks(tabId, next);
  };
  return {
    done,
    toggle: (key: string) => {
      const next = new Set(done);
      if (next.has(key)) next.delete(key);
      else next.add(key);
      save(next);
    },
    clear: () => save(new Set()),
  };
}

function hasSettings(s: PlanStep): boolean {
  return (
    !!(s.item && (s.sources?.length || s.source)) ||
    !!s.enemy ||
    !!s.droppedBy?.length ||
    !!s.options?.length
  );
}

/** "Iron Ore ×34, Coal ×68" */
function listText(list: PlanQuantity[]): string {
  return list
    .map((q) => `${q.item.name ?? q.item.id} ×${formatNumber(qty(q.quantity))}`)
    .join(", ");
}

/** Items shown before "+N more" in a step's lists. */
const LIST_SHOWN = 6;

/** "uses Iron Ore ×34, Coal ×68 +12 more": the biggest few, the rest behind a toggle. */
function QtyList({
  label,
  list,
  className,
}: {
  label: string;
  list: PlanQuantity[];
  className?: string;
}) {
  const [all, setAll] = useState(false);
  const sorted = useMemo(
    () => [...list].sort((a, b) => b.quantity - a.quantity),
    [list],
  );
  const shown = all ? sorted : sorted.slice(0, LIST_SHOWN);
  const more = sorted.length - shown.length;
  return (
    <span className={className}>
      {label} {listText(shown)}
      {more > 0 || all ? (
        <button
          type="button"
          className="planner-qty-more"
          onClick={() => setAll(!all)}
          title={
            all ? "Show the biggest few" : listText(sorted.slice(LIST_SHOWN))
          }
        >
          {all ? "less" : `+${more} more`}
        </button>
      ) : null}
    </span>
  );
}

/** Stretches listed open at most this many; more start folded into a one-line route. */
const STRETCHES_OPEN = 4;

/**
 * A step that switches actions (a level goal): each stretch in order with its levels, actions, time, why the plan
 * switched to it, and what it uses and makes.
 */
function Stretches({
  no,
  row,
  onOpenCalc,
}: {
  no: number;
  row: FlatRow;
  onOpenCalc: (skill: string, row: string) => void;
}) {
  const list = stretches(row);
  const [open, setOpen] = useState(list.length <= STRETCHES_OPEN);
  if (list.length < 2) return null;
  if (!open)
    return (
      <div className="planner-stretch-route">
        {list.map((g, i) => (
          <span key={i}>
            {i ? " → " : ""}
            {g.row.name} {g.fromLevel}–{g.toLevel}
          </span>
        ))}{" "}
        <button
          type="button"
          className="planner-qty-more"
          onClick={() => setOpen(true)}
        >
          show the {list.length} stretches
        </button>
      </div>
    );
  return (
    <ol className="planner-stretches" data-help="planner.stretches">
      {list.map((g, i) => (
        <li key={i} className="planner-stretch">
          <div className="planner-stretch-head">
            <span className="planner-flat-no">
              {no}
              {String.fromCharCode(97 + (i % 26))}
            </span>
            <ItemIcon icon={g.row.icon} name={g.row.name} size={16} />
            <button
              type="button"
              className="planner-link"
              title="Open in Calculators"
              onClick={() => onOpenCalc(g.skill, g.row.id)}
            >
              {g.row.name}
            </button>
            <span className="planner-stretch-facts">
              level {g.fromLevel} → {g.toLevel} ·{" "}
              {formatNumber(Math.round(g.actions))} actions ·{" "}
              {formatHours(g.hours)}
              {g.bankInputs === true ? " · bank inputs" : ""}
            </span>
          </div>
          {g.reason ? (
            <div className="planner-stretch-why">{g.reason}</div>
          ) : null}
          {g.uses?.length || g.makes?.length ? (
            <div className="planner-step-sub">
              {g.uses?.length ? <QtyList label="uses" list={g.uses} /> : null}
              {g.uses?.length && g.makes?.length ? " · " : null}
              {g.makes?.length ? (
                <QtyList label="makes" list={g.makes} />
              ) : null}
            </div>
          ) : null}
        </li>
      ))}
      {list.length > STRETCHES_OPEN ? (
        <li>
          <button
            type="button"
            className="planner-qty-more"
            onClick={() => setOpen(false)}
          >
            fold the stretches
          </button>
        </li>
      ) : null}
    </ol>
  );
}

/** Another goal that has the same step or needs the same item. */
export interface OtherGoal {
  tab: PlanTab;
  name: string;
  index: TabIndex;
}

// ---- steps view ---------------------------------------------------------------------------------------------------

export function GoalSteps({
  tab,
  index,
  others,
  live,
  onOpenCalc,
  renderSettings,
}: {
  tab: PlanTab;
  index: TabIndex;
  others: OtherGoal[];
  live?: FlatLive;
  onOpenCalc: (skill: string, row: string) => void;
  /** The tree view's source / fight / setup controls for one step, shown behind a row's gear button. */
  renderSettings: (step: PlanStep) => ReactNode;
}) {
  const rows = index.rows;
  const layout = usePlannerLayout();
  const groups = useMemo(
    () =>
      layout.phases ? phases(rows) : [{ key: "all", label: "Steps", rows }],
    [rows, layout.phases],
  );
  const ticks = useTicks(tab.id);
  const [open, setOpen] = useState<string | undefined>();
  const later = useMemo(
    () => laterInputs(groups.flatMap((g) => g.rows)),
    [groups],
  );

  if (!rows.length)
    return <p className="planner-hint">Nothing to do for this goal (yet).</p>;

  const state = new Map(
    rows.map((r) => {
      const fraction = rowFraction(r, live);
      const auto = fraction !== undefined && fraction >= 0.999;
      return [
        r,
        { fraction, auto, done: ticks.done.has(r.key) || auto },
      ] as const;
    }),
  );
  const doneCount = rows.filter((r) => state.get(r)!.done).length;
  const hoursLeft = rows.reduce(
    (h, r) => h + (state.get(r)!.done ? 0 : r.hours),
    0,
  );
  let no = 0;

  return (
    <div
      className={`planner-steps${layout.compact ? " is-compact" : ""}`}
      data-help="planner.steps"
    >
      <div className="planner-flat-head">
        <span>
          {doneCount} of {rows.length} steps
        </span>
        <span className="planner-flat-track" aria-hidden="true">
          <span
            style={{
              width: `${((doneCount / rows.length) * 100).toFixed(1)}%`,
              background: tab.meta.color,
            }}
          />
        </span>
        <span>{formatHours(hoursLeft)} left</span>
        {ticks.done.size ? (
          <button
            type="button"
            className="btn btn--ghost btn--small"
            title="Untick every step of this goal"
            onClick={ticks.clear}
          >
            Clear ticks
          </button>
        ) : null}
      </div>
      <div className="planner-phases">
        {groups.map((p, pi) => {
          const allDone = p.rows.every((r) => state.get(r)!.done);
          const hours = p.rows.reduce((h, r) => h + r.hours, 0);
          return (
            <section
              key={p.key}
              className={`planner-phase${allDone ? " is-done" : ""}`}
            >
              <header className="planner-phase-head" data-help="planner.phase">
                <span>
                  {pi + 1} · {p.label}
                </span>
                <span
                  className={allDone ? "planner-phase-done" : "planner-hint"}
                >
                  {allDone ? "done · " : ""}
                  {formatHours(hours)}
                </span>
              </header>
              <ol className="planner-phase-rows">
                {p.rows.map((r) => {
                  no++;
                  const { fraction, auto, done } = state.get(r)!;
                  return (
                    <StepRow
                      key={r.key}
                      no={no}
                      row={r}
                      fraction={fraction}
                      auto={auto}
                      done={done}
                      now={
                        !!live?.action &&
                        (r.rowNames.has(live.action) ||
                          r.title === live.action ||
                          r.enemy?.name === live.action)
                      }
                      shared={others.filter((o) => o.index.keys.has(r.key))}
                      later={later.get(r)}
                      open={open === r.key}
                      onOpen={() => setOpen(open === r.key ? undefined : r.key)}
                      onTick={() => ticks.toggle(r.key)}
                      onOpenCalc={onOpenCalc}
                      renderSettings={renderSettings}
                    />
                  );
                })}
              </ol>
            </section>
          );
        })}
      </div>
      <Notes rows={rows} />
    </div>
  );
}

function Notes({ rows }: { rows: FlatRow[] }) {
  const notes = useMemo(() => {
    const all = new Set<string>();
    for (const r of rows)
      for (const s of r.steps) s.notes.forEach((t) => all.add(t));
    return [...all];
  }, [rows]);
  return notes.length ? (
    <ul className="planner-step-notes">
      {notes.map((t) => (
        <li key={t}>{t}</li>
      ))}
    </ul>
  ) : null;
}

const MEASURE: Record<string, string> = {
  kills: "kills",
  damage: "damage",
  hits: "big hits",
  evades: "evades",
};

/** A fight shared by several combat goals: what it advances of each (one counter per goal, ticking together). */
function FightBlock({ row }: { row: FlatRow }) {
  const plan = usePlan();
  const adv = new Map<string, number>();
  for (const s of row.steps)
    for (const [id, v] of Object.entries(s.advances ?? {}))
      adv.set(id, (adv.get(id) ?? 0) + v);
  if (adv.size < 2) return null;
  const tabs = planTabs(plan.goals, plan.meta);
  return (
    <div className="planner-fight-block" data-help="planner.fightBlock">
      <span className="planner-hint">One fight for {adv.size} goals:</span>
      {[...adv].map(([id, v]) => {
        const goal = plan.goals.find((g) => g.id === id);
        const tab = tabs.find((t) => t.goals.some((g) => g.id === id));
        return (
          <span key={id} className="planner-fight-counter">
            {tab ? <GoalDot color={tab.meta.color} /> : null}{" "}
            {goal?.label ?? "Fight"} <b>{formatNumber(Math.round(v))}</b>{" "}
            {MEASURE[goal?.measure ?? "kills"]}
          </span>
        );
      })}
    </div>
  );
}

function StepRow({
  no,
  row: r,
  fraction,
  auto,
  done,
  now,
  shared,
  later,
  open,
  onOpen,
  onTick,
  onOpenCalc,
  renderSettings,
}: {
  no: number;
  row: FlatRow;
  /** Inputs a step shown later makes: that step (or stretch) runs first. */
  later?: LaterInput[];
  fraction?: number;
  auto: boolean;
  done: boolean;
  now: boolean;
  shared: OtherGoal[];
  open: boolean;
  onOpen: () => void;
  onTick: () => void;
  onOpenCalc: (skill: string, row: string) => void;
  renderSettings: (step: PlanStep) => ReactNode;
}) {
  const outputs = [...r.produced.values()];
  // A task to do an action so often isn't about an item, but what the action is named after is still what it makes.
  const isMain = (q: PlanQuantity) => r.mains.has(q.item.id) || (r.mains.size === 0 && q.item.name === r.title);
  const mains = outputs.filter(isMain);
  const extras = outputs.filter((q) => !isMain(q));
  const inputs = [...r.consumed.values()];
  const free = [...r.free.values()];
  const missing = [...r.missing.values()];
  const settingsStep = r.steps.find(hasSettings);
  const levels = [...r.levels.values()].filter((l) => l.to > l.from);
  // Several actions in turn: each stretch lists its own uses and makes (and its calculator link).
  const split = r.kind === "action" && stretches(r).length > 1;
  const main: Ref | undefined =
    mains[0]?.item ?? [...r.mains.values()][0] ?? missing[0]?.item;
  const icon = main?.icon ?? r.firstSeg?.row.icon ?? r.enemy?.icon ?? r.steps.find((s) => s.unlock)?.unlock?.icon;
  const sub: ReactNode[] = [];
  // The title says the level range when the stretches are listed.
  for (const l of split && levels.length === 1 ? [] : levels)
    sub.push(
      <span key={`l${l.skill.id}`}>
        {l.skill.name} {l.from} → {l.to}
      </span>,
    );
  // How often to do it, when that isn't how many it makes; and why it uses fewer ingredients than that.
  const kept = Math.round((r.firstSeg?.kept ?? 0) * 100);
  if (r.actions && !split && (!mains.length || (inputs.length > 0 && Math.abs(r.actions - mains[0].quantity) >= 1)))
    sub.push(
      <span key="a">
        {formatNumber(Math.round(r.actions))} actions
        {kept > 0 && inputs.length ? ` (${kept} % keep the ingredients)` : ""}
      </span>,
    );
  else if (r.actions && !mains.length) sub.push(<span key="a">{formatNumber(Math.round(r.actions))} actions</span>);
  if (r.kills)
    sub.push(<span key="k">{formatNumber(Math.round(r.kills))} kills</span>);
  if (inputs.length && !split)
    sub.push(<QtyList key="u" label="uses" list={inputs} />);
  if (free.length)
    sub.push(
      <span
        key="f"
        className="planner-flat-free-k"
        title="Whitelisted: taken as free"
      >
        free {listText(free)}
      </span>,
    );
  if (extras.length && !split)
    sub.push(<QtyList key="x" label="also makes" list={extras} />);
  if (split)
    sub.push(<span key="s">{stretches(r).length} actions in turn, below</span>);
  if (later?.length)
    sub.push(
      <span
        key="later"
        className="planner-step-later"
        data-help="planner.later"
      >
        {later
          .map(
            (x) =>
              `${x.item.name ?? x.item.id} ×${formatNumber(qty(x.quantity))} from ${x.from}`,
          )
          .join(", ")}
        : run {[...new Set(later.map((x) => x.from))].join(", ")} before this
        step
      </span>,
    );
  if (missing.length && r.kind !== "missing")
    sub.push(
      <span key="m" className="planner-step-missing">
        missing {listText(missing)}
      </span>,
    );
  if (r.steps.length > 1)
    sub.push(<span key="n">{r.steps.length} steps merged</span>);
  return (
    <li
      className={`planner-step-row${done ? " is-done" : ""}${now ? " is-now" : ""}${r.kind === "missing" || r.missing.size ? " is-missing" : ""}`}
    >
      <input
        type="checkbox"
        className="planner-flat-check"
        checked={done}
        disabled={auto}
        title={auto ? "Done, by your save" : "Tick when done"}
        aria-label={`${r.title} done`}
        onChange={onTick}
      />
      <span className="planner-step-icon" aria-hidden="true">
        <ItemIcon icon={icon} name={main?.name ?? r.title} size={22} />
      </span>
      <div className="planner-step-main">
        <div className="planner-step-titleline">
          <span className="planner-flat-no">{no}</span>
          {split && levels.length === 1 ? (
            <b>
              {levels[0].skill.name} {levels[0].from} → {levels[0].to}
            </b>
          ) : r.kind === "action" && r.firstSeg && !split ? (
            <button
              type="button"
              className="planner-link"
              title="Open in Calculators"
              onClick={() => onOpenCalc(r.firstSeg!.skill, r.firstSeg!.row.id)}
            >
              <b>{r.title}</b>
            </button>
          ) : r.enemy ? (
            <>
              <span className="planner-flat-verb">
                {r.kind === "train" ? "Train at" : "Fight"}
              </span>
              <ObjectRefChip objectRef={r.enemy} />
            </>
          ) : r.kind === "missing" && main ? (
            <span>
              Get <b>{main.name}</b>{" "}
              <span className="planner-hint">
                — made by no step: on the shopping list
              </span>
            </span>
          ) : (
            <b>{r.title}</b>
          )}
          {mains.map((q) => (
            <span key={q.item.id} className="planner-step-qty">
              {r.kind === "action" && q.item.name === r.title
                ? ""
                : ` ${q.item.name ?? ""}`}{" "}
              ×{formatNumber(qty(q.quantity))}
            </span>
          ))}
          {r.kind === "missing" && missing[0] ? (
            <span className="planner-step-qty">
              ×{formatNumber(qty(missing[0].quantity))}
            </span>
          ) : null}
        </div>
        {sub.length ? (
          <div className="planner-step-sub">
            {sub.flatMap((x, i) =>
              i ? [<span key={`s${i}`}> · </span>, x] : [x],
            )}
          </div>
        ) : null}
        {split ? <Stretches no={no} row={r} onOpenCalc={onOpenCalc} /> : null}
        <FightBlock row={r} />
        {open && settingsStep ? (
          <div className="planner-flat-settings">
            {renderSettings(settingsStep)}
          </div>
        ) : null}
      </div>
      <div className="planner-step-side">
        {shared.map((o) => (
          <button
            key={o.tab.id}
            type="button"
            className="planner-also"
            data-help="planner.also"
            title={`Also a step of ${o.name}`}
            onClick={() => selectTab(o.tab.id)}
          >
            <GoalDot color={o.tab.meta.color} /> also in {o.name}
          </button>
        ))}
        {fraction !== undefined && !done && (fraction > 0.005 || now) ? (
          <span
            className={`planner-step-progress${now ? " is-now" : ""}`}
            title={`${Math.round(fraction * 100)} % done, by your save`}
          >
            <span className="planner-step-progress-label">
              {now ? "▶ now · " : ""}
              {Math.round(fraction * 100)} %
            </span>
            <span className="planner-flat-bar">
              <span style={{ width: `${(fraction * 100).toFixed(1)}%` }} />
            </span>
          </span>
        ) : now && !done ? (
          <span className="planner-step-progress is-now">
            <span className="planner-step-progress-label">▶ now</span>
          </span>
        ) : null}
        <span className="planner-flat-time">{rowTime(r)}</span>
        {settingsStep ? (
          <button
            type="button"
            className={`btn btn--ghost btn--small${open ? " is-open" : ""}`}
            title="How this step is done (source, setup, gear)"
            aria-expanded={open}
            onClick={onOpen}
          >
            ⚙
          </button>
        ) : null}
      </div>
    </li>
  );
}

// ---- side column --------------------------------------------------------------------------------------------------

/** Sums over a tab's step trees. */
function tabTotals(roots: PlanStep[]) {
  const bank = new Map<string, number>();
  const make = new Map<string, number>();
  const missing = new Map<string, number>();
  const refs = new Map<string, Ref>();
  const levels = new Map<string, { skill: Ref; from: number; to: number }>();
  const walk = (s: PlanStep) => {
    for (const q of s.fromBank) {
      refs.set(q.item.id, q.item);
      bank.set(q.item.id, (bank.get(q.item.id) ?? 0) + q.quantity);
    }
    for (const q of s.produced) {
      refs.set(q.item.id, q.item);
      make.set(q.item.id, (make.get(q.item.id) ?? 0) + q.quantity);
    }
    for (const q of s.missing) {
      refs.set(q.item.id, q.item);
      missing.set(q.item.id, (missing.get(q.item.id) ?? 0) + q.quantity);
    }
    for (const q of s.consumed) refs.set(q.item.id, q.item);
    if (s.item) refs.set(s.item.id, s.item);
    for (const k of s.skills) {
      const l = levels.get(k.skill.id);
      levels.set(
        k.skill.id,
        l
          ? {
              ...l,
              from: Math.min(l.from, k.fromLevel),
              to: Math.max(l.to, k.toLevel),
            }
          : { skill: k.skill, from: k.fromLevel, to: k.toLevel },
      );
    }
    s.children.forEach(walk);
  };
  roots.forEach(walk);
  return {
    bank,
    make,
    missing,
    refs,
    levels: [...levels.values()].filter((l) => l.to > l.from),
  };
}

export function GoalSide({
  roots,
  index,
  next,
  left,
}: {
  roots: PlanStep[];
  index: TabIndex;
  /** The goal after this one, and what of it this goal hands over. */
  next?: OtherGoal;
  /** Item → count left in the bank after this goal (plan start + made − spent by this and earlier goals). */
  left: Map<string, number>;
}) {
  const t = useMemo(() => tabTotals(roots), [roots]);
  const items = [...index.need.entries()].filter(([, q]) => q > 1e-9);
  // Steps also take what earlier steps made "from the bank", and what you still have to get: only the rest came from your own bank.
  const bankOf = (id: string, need: number) =>
    Math.max(
      0,
      Math.min(
        (t.bank.get(id) ?? 0) - (t.make.get(id) ?? 0),
        t.missing.has(id)
          ? need - (t.make.get(id) ?? 0) - t.missing.get(id)!
          : Infinity,
      ),
    );
  const nextRoots = next ? next.index : undefined;
  const handed = nextRoots
    ? [...nextRoots.need.keys()].filter(
        (id) => t.make.has(id) || t.bank.has(id),
      )
    : [];
  const nextLevels = next
    ? t.levels.filter((l) =>
        next.index.rows.some((r) => r.levels.has(l.skill.id)),
      )
    : [];
  return (
    <aside className="planner-side">
      {items.length ? (
        <section className="planner-card" data-help="planner.goalMaterials">
          <h3 className="planner-side-title">Materials</h3>
          <table className="planner-side-table">
            <thead>
              <tr>
                <th>Item</th>
                <th title="What this goal's steps spend, and what its item targets ask for">
                  Need
                </th>
                <th title="Taken from your own bank (not what this goal made)">
                  Bank
                </th>
                <th title="Made by this goal's steps">Make</th>
              </tr>
            </thead>
            <tbody>
              {items.map(([id, need]) => (
                <tr key={id}>
                  <td>
                    <ObjectRefChip
                      objectRef={
                        t.refs.get(id) ?? { id, type: "Item", name: id }
                      }
                    />
                  </td>
                  <td className="num">{formatNumber(qty(need))}</td>
                  <td className="num">
                    {bankOf(id, need) > 1e-9
                      ? formatNumber(qty(bankOf(id, need)))
                      : "—"}
                  </td>
                  <td className="num planner-side-make">
                    {t.make.get(id) ? formatNumber(qty(t.make.get(id)!)) : t.missing.has(id) ? null : "—"}
                    {t.missing.has(id) ? (
                      <span
                        className="planner-ledger-neg"
                        title="Nothing in this plan gets these: they're for you to get"
                      >
                        {" "}
                        {formatNumber(qty(t.missing.get(id)!))} short
                      </span>
                    ) : null}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </section>
      ) : null}
      {t.levels.length ? (
        <section className="planner-card">
          <h3 className="planner-side-title">Levels gained</h3>
          <span className="planner-levels">
            {t.levels.map((l) => (
              <span key={l.skill.id} className="planner-level-chip">
                <ItemIcon icon={l.skill.icon} name={l.skill.name} size={14} />
                {l.skill.name} {l.from} → {l.to}
              </span>
            ))}
          </span>
        </section>
      ) : null}
      {next ? (
        <section className="planner-card" data-help="planner.leaves">
          <h3 className="planner-side-title">Leaves for the next goal</h3>
          <p className="planner-side-text">
            {next.name} starts
            {nextLevels.length
              ? ` at ${nextLevels.map((l) => `${l.skill.name} ${l.to}`).join(", ")}`
              : " from here"}
            {handed.length
              ? ` with ${handed.map((id) => `${formatNumber(Math.max(0, Math.floor((left.get(id) ?? 0) + 1e-9)))} ${t.refs.get(id)?.name ?? id}`).join(", ")} left`
              : ""}
            .
          </p>
          <button
            type="button"
            className="planner-link planner-side-next"
            onClick={() => selectTab(next.tab.id)}
          >
            Go to {next.name} →
          </button>
        </section>
      ) : null}
    </aside>
  );
}

// ---- materials ledger ---------------------------------------------------------------------------------------------

export function PlanLedger({
  steps,
  startBank,
}: {
  steps: PlanStep[];
  startBank?: Record<string, number>;
}) {
  const data = useMemo(() => {
    const refs = new Map<string, Ref>();
    const order: string[] = [];
    const need = new Map<string, number>();
    const make = new Map<string, number>();
    const short = new Map<string, number>();
    const mains = new Set<string>();
    const note = (item: Ref, listed: boolean) => {
      if (!refs.has(item.id)) refs.set(item.id, item);
      if (listed && !order.includes(item.id)) order.push(item.id);
    };
    const add = (m: Map<string, number>, q: PlanQuantity) =>
      m.set(q.item.id, (m.get(q.item.id) ?? 0) + q.quantity);
    const walk = (s: PlanStep) => {
      s.children.forEach(walk);
      s.consumed.forEach((q) => (note(q.item, true), add(need, q)));
      s.missing.forEach((q) => (note(q.item, true), add(short, q)));
      s.produced.forEach((q) => (note(q.item, false), add(make, q)));
      if (s.item) {
        mains.add(s.item.id);
        note(s.item, false);
      }
    };
    steps.forEach(walk);
    for (const id of mains) if (!order.includes(id)) order.push(id);
    const byproducts = [...make.keys()].filter(
      (id) => !need.has(id) && !mains.has(id),
    );
    return { refs, order, need, make, short, byproducts };
  }, [steps]);

  if (!data.order.length) return null;

  return (
    <details
      className="planner-summary planner-ledger"
      open
      data-help="planner.ledger"
    >
      <summary>Materials ledger</summary>
      <table className="planner-ledger-table">
        <thead>
          <tr>
            <th>Item</th>
            <th title="Spent by the plan's steps">Need</th>
            <th title="In your bank when the plan was worked out">Start</th>
            <th title="Made by the plan's steps">Make</th>
            <th title="Start + make − need">Left</th>
          </tr>
        </thead>
        <tbody>
          {data.order.map((id) => {
            const need = data.need.get(id) ?? 0;
            const make = data.make.get(id) ?? 0;
            const start = startBank?.[id];
            const short = data.short.get(id) ?? 0;
            const left = start === undefined ? undefined : start + make - need;
            return (
              <tr key={id} className={short > 0 ? "is-short" : undefined}>
                <td>
                  <ObjectRefChip objectRef={data.refs.get(id)!} />
                </td>
                <td className="num">{need ? formatNumber(qty(need)) : "—"}</td>
                <td className="num">
                  {start === undefined ? "—" : formatNumber(start)}
                </td>
                <td className="num">{make ? formatNumber(qty(make)) : "—"}</td>
                <td
                  className={`num${short > 0 || (left !== undefined && left < -1e-9) ? " planner-ledger-neg" : ""}`}
                >
                  {short > 0
                    ? `−${formatNumber(qty(short))} short`
                    : left === undefined
                      ? "—"
                      : formatNumber(Math.floor(left + 1e-9))}
                </td>
              </tr>
            );
          })}
        </tbody>
      </table>
      {data.byproducts.length ? (
        <div className="planner-line">
          <span className="planner-line-k">Byproducts</span>
          <span className="planner-qty">
            {data.byproducts.map((id) => (
              <ObjectRefChip
                key={id}
                objectRef={data.refs.get(id)!}
                quantity={qty(data.make.get(id) ?? 0)}
              />
            ))}
          </span>
        </div>
      ) : null}
    </details>
  );
}
