import { useMemo, useState, type ReactNode } from "react";
import type { PlanGoal, PlanSource, PlanStep } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { selectTab, updateGoal, usePlan, type PlanTab } from "../data/planStore";
import { formatHours, formatNumber } from "../lib/format";
import type { TabIndex } from "./plannerFlat";
import type { OtherGoal } from "./PlannerSteps";
import { GoalDot } from "./PlannerTabs";
import { Select } from "../components/Select";

/**
 * A goal tab's Tree view: each target's step tree as an indented outline (item × quantity, how it's got, a bar split
 * into from bank / made / to buy, time). Selecting a node opens its detail: every way to get the item (pick one), the
 * goal's bank setting, which other goals need the item too, and the step's fight / setup / actions.
 */

const qty = (v: number) => Math.ceil(v - 1e-9);

function rate(v: number): string {
  return v >= 10 ? formatNumber(Math.round(v)) : v.toFixed(2);
}

function sourceKind(o: PlanSource): string {
  return o.kind ?? (o.key.startsWith("enemy:") ? "enemy" : "row");
}

/** Short verb for a source ("Smelt", "Fight", "Buy"…), for the node's picker. */
function verb(o: PlanSource | undefined): string {
  if (!o) return "Get";
  switch (sourceKind(o)) {
    case "enemy":
      return "Fight";
    case "shop":
      return "Shop";
    case "open":
      return "Open";
    case "upgrade":
      return "Upgrade";
    case "farm":
      return "Farm";
    case "ranch":
      return "Ranch";
    default:
      return o.skill?.name ?? "Make";
  }
}

function sourceText(o: PlanSource): string {
  const k = sourceKind(o);
  if (!o.available) return o.note ?? (o.perHour > 0 || o.skill || k !== "enemy" ? "locked" : "your gear kills none");
  const per = o.hoursPerUnit !== undefined && o.hoursPerUnit !== null ? ` · ${formatHours(o.hoursPerUnit)} per item with inputs` : "";
  const base = k === "row" || k === "enemy" ? `${rate(o.perHour)}/h` : "instant";
  const takes = o.takes?.length && k !== "open" ? ` · ${o.takes.map((q) => `${formatNumber(Math.round(q.quantity * 100) / 100)} ${q.item.name}`).join(" + ")} each` : "";
  return base + takes + per + (o.note ? ` · ${o.note}` : "");
}

/** The goal (target) a step belongs to, and its chosen source for the step's item. */
function useSource(step: PlanStep): { goal?: PlanGoal; chosen?: string; set: (key: string) => void } {
  const { goals } = usePlan();
  const goal = goals.find((g) => g.id === step.goalId);
  const itemId = step.item?.id;
  return {
    goal,
    chosen: itemId ? goal?.sources?.[itemId] : undefined,
    set: (key: string) => {
      if (!goal || !itemId) return;
      const next = { ...(goal.sources ?? {}) };
      if (key) next[itemId] = key;
      else delete next[itemId];
      updateGoal(goal.id, { sources: Object.keys(next).length ? next : undefined });
    },
  };
}

function qtyOf(list: PlanStep["produced"], id: string): number {
  return list.find((q) => q.item.id === id)?.quantity ?? 0;
}

/** Bank / made / to-buy split of an item step (fractions of its quantity). */
function split(s: PlanStep): { bank: number; made: number; buy: number; of: number } | undefined {
  if (!s.item) return undefined;
  const id = s.item.id;
  const bank = qtyOf(s.fromBank, id);
  const buy = qtyOf(s.missing, id);
  const free = qtyOf(s.free ?? [], id);
  const of = Math.max(s.quantity ?? 0, bank + buy + free, 1e-9);
  const made = Math.max(0, Math.min(qtyOf(s.produced, id), of - bank - buy)) + free;
  return { bank, made, buy, of };
}

function nodeTitle(s: PlanStep): { name: string; qty?: number } {
  if (s.item) return { name: s.item.name ?? s.title, qty: s.quantity || undefined };
  return { name: s.title };
}

function nodeSub(s: PlanStep): string {
  const parts: string[] = [];
  const segs = s.segments;
  if (segs.length) {
    const bySkill = new Map<string, { from: number; to: number }>();
    for (const g of segs) {
      const l = bySkill.get(g.skill);
      bySkill.set(g.skill, l ? { from: Math.min(l.from, g.fromLevel), to: Math.max(l.to, g.toLevel) } : { from: g.fromLevel, to: g.toLevel });
    }
    for (const sk of s.skills) {
      const l = s.skills.length === 1 ? [...bySkill.values()][0] : undefined;
      if (l || sk.toLevel > sk.fromLevel) parts.push(`${sk.skill.name} ${l?.from ?? sk.fromLevel}${(l?.to ?? sk.toLevel) > (l?.from ?? sk.fromLevel) ? ` → ${l?.to ?? sk.toLevel}` : ""}`);
    }
    const rows = [...new Set(segs.map((g) => g.row.name))];
    if (!s.item || rows.some((r) => r !== s.item?.name)) parts.push(rows.join(" / "));
  }
  if (s.enemy) parts.push(`${formatNumber(Math.round(s.kills))} kills of ${s.enemy.name}`);
  if (s.combat) parts.push(`train at ${s.combat.enemy.name}`);
  if (s.item) {
    const bank = qtyOf(s.fromBank, s.item.id);
    if (bank > 0) parts.push(`${formatNumber(qty(bank))} from bank`);
    const buy = qtyOf(s.missing, s.item.id);
    if (buy > 0) parts.push(s.sources.length ? `${formatNumber(qty(buy))} to buy` : "no source — on the shopping list");
  }
  if (s.wait) parts.push(`waits ${formatHours(s.wait)}`);
  return parts.join(" · ");
}

function stepIcon(s: PlanStep) {
  return s.item?.icon ?? s.segments[0]?.row.icon ?? s.enemy?.icon ?? s.combat?.enemy.icon ?? s.unlock?.icon;
}

/** Path ids of every node with children. */
function parents(roots: PlanStep[]): string[] {
  const out: string[] = [];
  const walk = (s: PlanStep, id: string) => {
    if (s.children.length) out.push(id);
    s.children.forEach((c, i) => walk(c, `${id}/${i}`));
  };
  roots.forEach((r, i) => walk(r, String(i)));
  return out;
}

function find(roots: PlanStep[], id: string | undefined): { step: PlanStep; parent?: PlanStep } | undefined {
  if (!id) return undefined;
  const path = id.split("/").map(Number);
  let step: PlanStep | undefined = roots[path[0]];
  let parent: PlanStep | undefined;
  for (const i of path.slice(1)) {
    parent = step;
    step = step?.children[i];
  }
  return step ? { step, parent } : undefined;
}

export function GoalTree({
  tab,
  roots,
  index,
  others,
  onOpenCalc,
  renderDetail,
}: {
  tab: PlanTab;
  roots: PlanStep[];
  index: TabIndex;
  others: OtherGoal[];
  onOpenCalc: (skill: string, row: string) => void;
  /** The step's fight, setup, actions and lines (no children, no source picker). */
  renderDetail: (step: PlanStep) => ReactNode;
}) {
  const [collapsed, setCollapsed] = useState<Set<string>>(new Set());
  const [selected, setSelected] = useState<string | undefined>(roots.length ? "0" : undefined);
  const all = useMemo(() => parents(roots), [roots]);
  const sel = find(roots, selected);
  const toggle = (id: string) => {
    const next = new Set(collapsed);
    if (next.has(id)) next.delete(id);
    else next.add(id);
    setCollapsed(next);
  };

  if (!roots.length) return <p className="planner-hint">Nothing to show for this goal (yet).</p>;

  const node = (s: PlanStep, id: string, depth: number): ReactNode => {
    const { name, qty: q } = nodeTitle(s);
    const sp = split(s);
    const open = !collapsed.has(id);
    const shared = s.item ? others.filter((o) => o.index.items.has(s.item!.id) || o.index.need.has(s.item!.id)) : [];
    const stuck = !s.reached || (s.item && qtyOf(s.missing, s.item.id) > 0);
    return (
      <li key={id} className="planner-tree-item">
        <div
          className={`planner-tree-node${selected === id ? " is-selected" : ""}${stuck ? " is-missing" : ""}${depth === 0 ? " is-root" : ""}`}
          role="button"
          tabIndex={0}
          onClick={() => setSelected(id)}
          onKeyDown={(e) => (e.key === "Enter" || e.key === " ") && (e.preventDefault(), setSelected(id))}
        >
          {s.children.length ? (
            <button
              type="button"
              className="planner-tree-chev"
              aria-expanded={open}
              title={open ? "Collapse" : "Expand"}
              onClick={(e) => {
                e.stopPropagation();
                toggle(id);
              }}
            >
              {open ? "▾" : "▸"}
            </button>
          ) : (
            <span className="planner-tree-chev" />
          )}
          <span className="planner-step-icon" aria-hidden="true">
            <ItemIcon icon={stepIcon(s)} name={name} size={22} />
          </span>
          <span className="planner-tree-text">
            <span className="planner-tree-title">
              <b>{name}</b>
              {q ? <span className="planner-step-qty"> ×{formatNumber(qty(q))}</span> : null}
            </span>
            <span className="planner-tree-sub">
              {nodeSub(s)}
              {shared.length ? (
                <>
                  {nodeSub(s) ? " · " : ""}shared with{" "}
                  {shared.map((o) => (
                    <span key={o.tab.id} className="planner-tree-shared">
                      <GoalDot color={o.tab.meta.color} /> {o.name}
                    </span>
                  ))}
                </>
              ) : null}
            </span>
          </span>
          {s.item && (s.sources.length || s.source) ? <NodeSource step={s} /> : null}
          {sp ? (
            <span className="planner-split" title={`${formatNumber(qty(sp.bank))} from bank · ${formatNumber(qty(sp.made))} made · ${formatNumber(qty(sp.buy))} to buy`}>
              <span className="planner-split-bank" style={{ width: `${(sp.bank / sp.of) * 100}%` }} />
              <span className="planner-split-made" style={{ width: `${(sp.made / sp.of) * 100}%` }} />
              <span className="planner-split-buy" style={{ width: `${(sp.buy / sp.of) * 100}%` }} />
            </span>
          ) : (
            <span className="planner-split planner-split--none" />
          )}
          <span className="planner-flat-time">{s.totalHours > 0 ? formatHours(s.totalHours) : "—"}</span>
        </div>
        {s.children.length && open ? <ul className="planner-tree-children">{s.children.map((c, i) => node(c, `${id}/${i}`, depth + 1))}</ul> : null}
      </li>
    );
  };

  return (
    <div className="planner-tree-wrap">
      <div className="planner-tree-col">
        <div className="planner-tree-legend" data-help="planner.treeLegend">
          <span>
            <i className="planner-split-bank" /> from bank
          </span>
          <span>
            <i className="planner-split-made" /> made by a step
          </span>
          <span>
            <i className="planner-split-buy" /> to buy / missing
          </span>
          <span className="planner-hint">· Click a node to change how it is got</span>
          <span className="planner-tree-tools">
            <button type="button" className="btn btn--ghost btn--small" onClick={() => setCollapsed(new Set())}>
              Expand all
            </button>
            <button type="button" className="btn btn--ghost btn--small" onClick={() => setCollapsed(new Set(all))}>
              Collapse all
            </button>
          </span>
        </div>
        <ul className="planner-tree" data-help="planner.tree">
          {roots.map((r, i) => node(r, String(i), 0))}
        </ul>
      </div>
      {sel ? (
        <TreeDetail
          key={selected}
          step={sel.step}
          parent={sel.parent}
          tab={tab}
          index={index}
          others={others}
          onOpenCalc={onOpenCalc}
          renderDetail={renderDetail}
        />
      ) : null}
    </div>
  );
}

/** A node's source as a small picker ("Smithing ▾"). */
function NodeSource({ step }: { step: PlanStep }) {
  const { goal, chosen, set } = useSource(step);
  const current = step.sources.find((o) => o.key === (chosen ?? step.source));
  const label = chosen === "buy" || step.source === "buy" ? "Buy" : verb(current);
  return (
    <span className="planner-node-source" onClick={(e) => e.stopPropagation()}>
      <Select value={chosen ?? ""} disabled={!goal} title="How this item is got" onChange={(v) => set(v)} aria-label="Source">
        <option value="">{label} (fastest)</option>
        {step.sources.map((o) => (
          <option key={o.key} value={o.key} disabled={!o.available && o.key !== chosen}>
            {verb(o)}: {o.name}
          </option>
        ))}
        <option value="buy">Buy (outside the plan)</option>
      </Select>
    </span>
  );
}

function TreeDetail({
  step,
  parent,
  tab,
  index,
  others,
  onOpenCalc,
  renderDetail,
}: {
  step: PlanStep;
  parent?: PlanStep;
  tab: PlanTab;
  index: TabIndex;
  others: OtherGoal[];
  onOpenCalc: (skill: string, row: string) => void;
  renderDetail: (step: PlanStep) => ReactNode;
}) {
  const { goal, chosen, set } = useSource(step);
  const { name, qty: q } = nodeTitle(step);
  const itemId = step.item?.id;
  const neededBy = itemId ? others.filter((o) => (o.index.need.get(itemId) ?? 0) > 1e-9) : [];
  const mine = itemId ? (index.need.get(itemId) ?? 0) : 0;
  const seg = step.segments[0];
  const rowSource = (chosen ?? step.source)?.startsWith("row:") ? (chosen ?? step.source)! : undefined;
  const calc = seg ? { skill: seg.skill, row: seg.row.id, name: seg.row.name } : rowSource ? { skill: rowSource.slice(4, rowSource.indexOf("/")), row: rowSource.slice(rowSource.indexOf("/") + 1), name: "" } : undefined;
  return (
    <aside className="planner-card planner-tree-detail" data-help="planner.nodeDetail">
      <div className="planner-detail-head">
        <span className="planner-step-icon" aria-hidden="true">
          <ItemIcon icon={stepIcon(step)} name={name} size={28} />
        </span>
        <div>
          <div className="planner-detail-title">
            {name}
            {q ? ` ×${formatNumber(qty(q))}` : ""}
          </div>
          <div className="planner-hint">{parent ? `for ${nodeTitle(parent).name}` : "a target of this goal"}</div>
        </div>
      </div>
      {step.item && step.sources.length ? (
        <>
          <h4 className="planner-detail-k">Get it by</h4>
          <div className="planner-sources" role="radiogroup" data-help="planner.source">
            <label className={`planner-source-opt${!chosen ? " is-on" : ""}`}>
              <input type="radio" name={`src-${step.goalId}-${itemId}`} checked={!chosen} disabled={!goal} onChange={() => set("")} />
              <span>
                <b>Fastest</b>
                <span className="planner-hint"> — {step.source === "buy" ? "outside the plan" : (step.sources.find((o) => o.key === step.source)?.name ?? "none usable")}</span>
              </span>
            </label>
            {step.sources.map((o) => (
              <label key={o.key} className={`planner-source-opt${chosen === o.key ? " is-on" : ""}${o.available ? "" : " is-off"}`}>
                <input type="radio" name={`src-${step.goalId}-${itemId}`} checked={chosen === o.key} disabled={!goal || (!o.available && chosen !== o.key)} onChange={() => set(o.key)} />
                <span>
                  <b>
                    {o.name}
                    {o.skill ? ` — ${o.skill.name}` : sourceKind(o) === "enemy" ? " — Fight" : ""}
                  </b>
                  <span className="planner-source-text">{sourceText(o)}</span>
                </span>
              </label>
            ))}
            <label className={`planner-source-opt${chosen === "buy" ? " is-on" : ""}`}>
              <input type="radio" name={`src-${step.goalId}-${itemId}`} checked={chosen === "buy"} disabled={!goal} onChange={() => set("buy")} />
              <span>
                <b>Outside the plan</b>
                <span className="planner-source-text">buy it or get it by hand: it goes on the shopping list</span>
              </span>
            </label>
          </div>
        </>
      ) : null}
      {goal && goal.kind !== "note" && goal.kind !== "combat" && goal.kind !== "kill" ? (
        <label className="planner-pop-check" data-help="planner.useBank">
          <input type="checkbox" checked={goal.useBank ?? true} onChange={(e) => updateGoal(goal.id, { useBank: e.target.checked })} />
          Count the bank for this target
        </label>
      ) : null}
      {itemId && (neededBy.length || mine) ? (
        <>
          <h4 className="planner-detail-k">Needed by</h4>
          <table className="planner-side-table" data-help="planner.neededBy">
            <tbody>
              <tr>
                <td>
                  <GoalDot color={tab.meta.color} /> this goal
                </td>
                <td className="num">{formatNumber(qty(mine))}</td>
              </tr>
              {neededBy.map((o) => (
                <tr key={o.tab.id}>
                  <td>
                    <button type="button" className="planner-link" onClick={() => selectTab(o.tab.id)}>
                      <GoalDot color={o.tab.meta.color} /> {o.name}
                    </button>
                  </td>
                  <td className="num">{formatNumber(qty(o.index.need.get(itemId) ?? 0))}</td>
                </tr>
              ))}
              {neededBy.length ? (
                <tr className="planner-side-total">
                  <td>All goals</td>
                  <td className="num">{formatNumber(qty(mine + neededBy.reduce((a, o) => a + (o.index.need.get(itemId) ?? 0), 0)))}</td>
                </tr>
              ) : null}
            </tbody>
          </table>
        </>
      ) : null}
      <div className="planner-detail-body">{renderDetail(step)}</div>
      {calc ? (
        <button type="button" className="planner-link" onClick={() => onOpenCalc(calc.skill, calc.row)}>
          Open in the {calc.skill} calculator →
        </button>
      ) : null}
    </aside>
  );
}
