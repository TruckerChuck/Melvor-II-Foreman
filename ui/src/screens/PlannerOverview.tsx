import { useState } from "react";
import type { CalcSkill, PlanDemand, PlanResult, PlanSharedStep, PlanStep } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { useGameData } from "../data/GameDataContext";
import { addGoalTab, computePlan, newGoalId, selectTab, setMergeShared, usePlan, type PlanTab } from "../data/planStore";
import { formatHours, formatNumber } from "../lib/format";
import { Quantities } from "./PlannerCommon";
import { n, planHours, tabName, type TabStats } from "./plannerLogic";
import { GoalDot } from "./PlannerTabs";

/** Goal id prefix of merged mode's shared-item steps (host: PlanMerge.Prefix). */
const SHARED_PREFIX = "shared:";

/**
 * The numbers behind the plan, under the first page: the order and time of each goal, the materials goals share (one
 * column per goal), steps several goals have, levels gained, the shopping list, and what the plan does to the bank,
 * farming and ranching.
 */
export function PlannerOverview({
  tabs,
  stats,
  skills,
  result,
}: {
  /** Every tab, in plan order (done ones included). */
  tabs: PlanTab[];
  stats: Map<string, TabStats>;
  skills: CalcSkill[];
  result?: PlanResult;
}) {
  const { lookup, version } = useGameData();
  const active = tabs.filter((t) => !t.meta.done);
  const total = result?.totalHours ?? 0;
  const ids = new Set(active.map((t) => t.id));
  const demand = (result?.demand ?? []).filter((d) => Object.keys(d.perGoal).some((g) => ids.has(g)));
  const shared = demand.filter((d) => Object.entries(d.perGoal).filter(([g, v]) => ids.has(g) && v.need > 1e-9).length >= 2);
  const name = (t: PlanTab) => tabName(t, skills, lookup);
  const plan = usePlan();
  // Merged mode: the shared items' steps run first, outside every goal tab.
  const first = (result?.steps ?? []).filter((s) => s.goalId.startsWith(SHARED_PREFIX));
  const firstHours = first.reduce((a, s) => a + s.totalHours, 0);
  const unmerged = result?.unmergedHours;
  const differs = unmerged !== undefined && unmerged !== null && Math.abs(unmerged - total) > Math.max(1 / 60, total * 0.005);
  return (
    <div className="planner-overview">
      <p className="planner-hint" data-help="planner.summary">
        {result ? `${formatHours(total)} in all. ` : ""}
        {first.length ? (differs ? `What several goals need is made first; without that it would be about ${formatHours(unmerged!)}. ` : "What several goals need is made first. ") : ""}
        {shared.length ? `${shared.length} material${shared.length === 1 ? " is" : "s are"} used by more than one goal. ` : ""}
        <button type="button" className="btn btn--ghost btn--small" data-help="planner.recompute" title="Plan the remaining work again from your save as it is now" onClick={() => void computePlan(version)}>
          Work it out again
        </button>
      </p>

      {active.length ? (
        <section className="planner-card" data-help="planner.order">
          <div className="planner-card-head">
            <h3>Order &amp; time</h3>
            <span className="planner-hint">each goal starts from the levels and bank the one before leaves</span>
          </div>
          <div className="planner-orderbar">
            {first.length ? (
              <span
                className="planner-orderbar-seg planner-orderbar-seg--shared"
                style={{ flexGrow: total > 0 ? Math.max(firstHours / total, 0.012) * 100 : 1 }}
                title={`Shared steps, run first — ${formatHours(firstHours)}`}
              />
            ) : null}
            {active.map((t) => {
              const h = stats.get(t.id)?.hours ?? 0;
              return (
                <button
                  key={t.id}
                  type="button"
                  className="planner-orderbar-seg"
                  style={{ flexGrow: total > 0 ? Math.max(h / total, 0.012) * 100 : 1, background: t.meta.color }}
                  title={`${tabName(t, skills, lookup)} — ${stats.get(t.id)?.planned ? formatHours(h) : "not planned yet"}`}
                  onClick={() => selectTab(t.id)}
                />
              );
            })}
          </div>
          <div className="planner-orderbar-legend">
            {first.length ? (
              <span className="planner-legend-item">
                <GoalDot color="var(--muted, #8b93a7)" />
                Shared steps first
                <span className="planner-hint">{formatHours(firstHours)}</span>
              </span>
            ) : null}
            {active.map((t, i) => (
              <button key={t.id} type="button" className="planner-legend-item" onClick={() => selectTab(t.id)}>
                <GoalDot color={t.meta.color} />
                {i + 1}. {tabName(t, skills, lookup)}
                <span className="planner-hint">{stats.get(t.id)?.planned ? planHours(stats.get(t.id)!.hours) : "—"}</span>
              </button>
            ))}
          </div>
        </section>
      ) : null}

      {demand.length && active.length > 1 ? <MaterialsAcross demand={demand} tabs={active} name={name} /> : null}
      {first.length ? <RunFirst steps={first} /> : null}
      {result?.sharedSteps?.length || plan.mergeShared ? <SharedSteps steps={result?.sharedSteps ?? []} tabs={active} merged={plan.mergeShared} /> : null}

      {result ? <PlanSummary result={result} tabs={active} /> : null}

      {result?.notes.length ? (
        <details className="planner-card planner-bank">
          <summary>How these numbers are worked out</summary>
          <ul className="planner-notes">
            {result.notes.map((t) => (
              <li key={t}>{t}</li>
            ))}
          </ul>
        </details>
      ) : null}
    </div>
  );
}

function PlanSummary({ result, tabs }: { result: PlanResult; tabs: PlanTab[] }) {
  const gained = result.skills.filter((s) => s.toLevel > s.fromLevel);
  const techniques = (result.techniques ?? []).filter((s) => s.toLevel > s.fromLevel);
  const buyers = (itemId: string) => {
    const d = result.demand?.find((x) => x.item.id === itemId);
    return d ? tabs.filter((t) => (d.perGoal[t.id]?.buy ?? 0) > 1e-9) : [];
  };
  return (
    <>
      {gained.length || techniques.length ? (
        <section className="planner-card" data-help="planner.levels">
          <div className="planner-card-head">
            <h3>Levels gained</h3>
          </div>
          <span className="planner-levels">
            {gained.map((s) => (
              <span key={s.skill.id} className="planner-level-chip" title={`${n(s.xpGained)} XP`}>
                <ItemIcon icon={s.skill.icon} name={s.skill.name} size={16} />
                {s.skill.name} {s.fromLevel}→{s.toLevel}
              </span>
            ))}
            {techniques.map((s) => (
              <span key={s.skill.id} className="planner-level-chip" data-help="planner.techniques" title={`${n(s.xpGained)} technique XP`}>
                <ItemIcon icon={s.skill.icon} name={s.skill.name} size={16} />
                {s.skill.name} technique {s.fromLevel}→{s.toLevel}
              </span>
            ))}
          </span>
        </section>
      ) : null}
      {result.shopping.length ? (
        <section className="planner-card" data-help="planner.shopping">
          <div className="planner-card-head">
            <h3>Shopping list</h3>
            <span className="planner-hint">needed by a goal, made by no step</span>
          </div>
          <table className="planner-table">
            <tbody>
              {result.shopping.map((l) => (
                <tr key={l.item.id}>
                  <td>
                    <ObjectRefChip objectRef={l.item} quantity={Math.ceil(l.quantity - 1e-9)} />
                  </td>
                  <td className="planner-buyers">
                    {buyers(l.item.id).map((t) => (
                      <button key={t.id} type="button" className="planner-legend-item" title="Needed by this goal" onClick={() => selectTab(t.id)}>
                        <GoalDot color={t.meta.color} />
                      </button>
                    ))}
                  </td>
                  <td className="num">{l.hours !== undefined && l.hours !== null ? `≈ ${formatHours(l.hours)} from scratch` : "no skilling source"}</td>
                  <td>
                    <button
                      type="button"
                      className="btn btn--ghost btn--small"
                      title="Add a goal to get these (its inputs first)"
                      onClick={() => addGoalTab([{ id: newGoalId(), kind: "item", item: l.item.id, quantity: Math.ceil(l.quantity - 1e-9), useBank: true }])}
                    >
                      + Goal
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </section>
      ) : null}
      {result.passive?.length ? (
        <section className="planner-card" data-help="planner.passive">
          <div className="planner-card-head">
            <h3>Farming &amp; Ranching — alongside the plan</h3>
          </div>
          <table className="planner-table">
            <tbody>
              {result.passive.map((p) => (
                <tr key={p.lane}>
                  <td>{p.name}</td>
                  <td className="num" title="Hours of growing or production the plan used">
                    {formatHours(p.hours)}
                  </td>
                  <td className="num" title="Hours steps waited on it">
                    {p.waited > 1e-6 ? `waited ${formatHours(p.waited)}` : "no wait"}
                  </td>
                  <td>
                    <Quantities list={p.gave} />
                  </td>
                  <td>{p.took.length ? <Quantities list={p.took.map((q) => ({ ...q, quantity: -q.quantity }))} signed /> : null}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </section>
      ) : null}
      {result.ranchUpkeep?.length ? (
        <details className="planner-card planner-bank" data-help="planner.upkeep">
          <summary>Ranching upkeep over the plan ({formatHours(result.totalHours)}) — not in the steps</summary>
          {result.ranchUpkeep.map((u) => (
            <div key={u.kind} className="planner-line">
              <span className="planner-hint">{u.kind}</span> <Quantities list={u.items} />
            </div>
          ))}
        </details>
      ) : null}
      {result.currencies?.length ? (
        <details className="planner-card planner-bank" data-help="planner.currencies">
          <summary>Spent in the shop (GP taken as free)</summary>
          <Quantities list={result.currencies} />
        </details>
      ) : null}
      {result.free?.length ? (
        <details className="planner-card planner-bank" data-help="planner.free">
          <summary>Free items used (whitelist)</summary>
          <Quantities list={result.free} />
        </details>
      ) : null}
      {result.bankChange.length ? (
        <details className="planner-card planner-bank" data-help="planner.bankChange">
          <summary>
            Bank change after all goals:{" "}
            <span className="planner-pos">+{result.bankChange.filter((q) => q.quantity > 0).length} items</span>,{" "}
            <span className="planner-neg">−{result.bankChange.filter((q) => q.quantity < 0).length} items</span>
          </summary>
          <Quantities list={result.bankChange} signed />
        </details>
      ) : null}
    </>
  );
}

const qty = (v: number) => Math.ceil(v - 1e-9);

type MaterialsFilter = "shared" | "missing" | "all";

/**
 * Materials across goals: one row per item, one column per goal (what it needs), then the total, what your bank holds,
 * what is still needed and how much the bank covers. Shared (needed by two or more goals) by default.
 */
function MaterialsAcross({ demand, tabs, name }: { demand: PlanDemand[]; tabs: PlanTab[]; name: (t: PlanTab) => string }) {
  const { lookup } = useGameData();
  const [filter, setFilter] = useState<MaterialsFilter>("shared");
  const rows = demand
    .map((d) => {
      const per = tabs.map((t) => d.perGoal[t.id]?.need ?? 0);
      const total = per.reduce((a, b) => a + b, 0);
      const bank = lookup(d.item.id, "Item")?.owned ?? 0;
      return { d, per, total, bank, still: Math.max(0, total - bank), users: per.filter((x) => x > 1e-9).length };
    })
    .filter((r) => r.total > 1e-9);
  const lists: Record<MaterialsFilter, typeof rows> = {
    shared: rows.filter((r) => r.users >= 2),
    missing: rows.filter((r) => r.still > 1e-9),
    all: rows,
  };
  const shown = lists[filter];
  const btn = (f: MaterialsFilter, label: string) => (
    <button type="button" className={`segmented-btn${filter === f ? " segmented-btn--active" : ""}`} aria-pressed={filter === f} onClick={() => setFilter(f)}>
      {label} ({lists[f].length})
    </button>
  );
  return (
    <section className="planner-card" data-help="planner.materials">
      <div className="planner-card-head">
        <div>
          <h3>Materials across goals</h3>
          <span className="planner-hint">One row per item, one column per goal — the total is what all goals need together.</span>
        </div>
        <span className="segmented">
          {btn("shared", "Shared")}
          {btn("missing", "Missing")}
          {btn("all", "All")}
        </span>
      </div>
      {shown.length ? (
        <div className="planner-matrix-wrap">
          <table className="planner-matrix">
            <thead>
              <tr>
                <th>Item</th>
                {tabs.map((t) => (
                  <th key={t.id} className="num" title={name(t)}>
                    <GoalDot color={t.meta.color} /> <span className="planner-matrix-goal">{name(t)}</span>
                  </th>
                ))}
                <th className="num">Total</th>
                <th className="num" title="In your bank now">
                  In bank
                </th>
                <th className="num" title="Total less what the bank holds">
                  Still need
                </th>
                <th>Covered by bank</th>
              </tr>
            </thead>
            <tbody>
              {shown.map((r) => (
                <tr key={r.d.item.id}>
                  <td>
                    <ObjectRefChip objectRef={r.d.item} />
                  </td>
                  {r.per.map((v, i) => (
                    <td key={tabs[i].id} className={`num${v > 1e-9 ? "" : " planner-matrix-none"}`}>
                      {v > 1e-9 ? formatNumber(qty(v)) : "—"}
                    </td>
                  ))}
                  <td className="num planner-matrix-total">{formatNumber(qty(r.total))}</td>
                  <td className="num">{formatNumber(r.bank)}</td>
                  <td className={`num${r.still > 1e-9 ? " planner-matrix-still" : ""}`}>{r.still > 1e-9 ? formatNumber(qty(r.still)) : "—"}</td>
                  <td>
                    <span className="planner-cover" title={`${Math.round(Math.min(1, r.bank / r.total) * 100)} % covered by your bank`}>
                      <span style={{ width: `${(Math.min(1, r.bank / r.total) * 100).toFixed(1)}%` }} />
                    </span>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : (
        <p className="planner-hint">{filter === "shared" ? "No item is needed by two goals." : filter === "missing" ? "Your bank covers everything." : "Nothing."}</p>
      )}
    </section>
  );
}

/** Steps two or more goals have, merged: what they do, who they feed and the combined time. */
/** Merged mode's shared items, made first for every goal that uses them (they belong to no goal tab). */
function RunFirst({ steps }: { steps: PlanStep[] }) {
  return (
    <section className="planner-card" data-help="planner.runFirst">
      <div className="planner-card-head">
        <div>
          <h3>Run first — shared steps for every goal</h3>
          <span className="planner-hint">What two or more goals make, made once up front; the goals then take it from the bank.</span>
        </div>
      </div>
      <ul className="planner-shared">
        {steps.map((s) => (
          <li key={s.goalId} className="planner-shared-row">
            <span className="planner-step-icon" aria-hidden="true">
              <ItemIcon icon={s.item?.icon ?? s.segments[0]?.row.icon ?? s.enemy?.icon ?? s.unlock?.icon} name={s.item?.name ?? s.title} size={22} />
            </span>
            <span className="planner-shared-title">
              <b>{s.item?.name ?? s.title}</b>{" "}
              <span className="planner-step-qty">×{formatNumber(qty(s.produced.find((p) => p.item.id === s.item?.id)?.quantity ?? 0))}</span>
              {s.children.length ? <span className="planner-hint"> · {s.children.length} sub-steps</span> : null}
            </span>
            <span className="planner-flat-time">{formatHours(s.totalHours)}</span>
          </li>
        ))}
      </ul>
    </section>
  );
}

function SharedSteps({ steps, tabs, merged }: { steps: PlanSharedStep[]; tabs: PlanTab[]; merged: boolean }) {
  const ids = new Set(tabs.map((t) => t.id));
  const list = steps.filter((s) => Object.keys(s.perGoal).filter((g) => ids.has(g)).length >= 2);
  if (!list.length && !merged) return null;
  return (
    <section className="planner-card" data-help="planner.sharedSteps">
      <div className="planner-card-head">
        <div>
          <h3>Shared steps — done for several goals</h3>
          <span className="planner-hint">The same action (or fight) in more than one goal, added up. Goals still run in order.</span>
        </div>
        <label className="planner-pop-check" data-help="planner.mergeShared" title="Items several goals make: planned once, up front, for all of them">
          <input type="checkbox" checked={merged} onChange={(e) => setMergeShared(e.target.checked)} />
          Run these first
        </label>
      </div>
      {!list.length ? <p className="planner-hint">Nothing else is shared between goals.</p> : null}
      <ul className="planner-shared">
        {list.map((s) => {
          const parts = tabs.filter((t) => s.perGoal[t.id]);
          const total = parts.reduce((a, t) => a + s.perGoal[t.id].quantity, 0);
          const kills = parts.reduce((a, t) => a + s.perGoal[t.id].kills, 0);
          const icon = s.item?.icon ?? s.row?.icon ?? s.enemy?.icon;
          return (
            <li key={s.key} className="planner-shared-row">
              <span className="planner-step-icon" aria-hidden="true">
                <ItemIcon icon={icon} name={s.title} size={22} />
              </span>
              <span className="planner-shared-title">
                {s.enemy ? "Fight " : s.skillName ? `${s.skillName}: ` : ""}
                <b>{s.enemy?.name ?? s.title}</b>{" "}
                <span className="planner-step-qty">
                  {kills > 0 ? `×${formatNumber(qty(kills))} kills` : total > 0 ? `×${formatNumber(qty(total))}` : ""}
                </span>
              </span>
              <span className="planner-shared-goals">
                {parts.map((t) => (
                  <button
                    key={t.id}
                    type="button"
                    className="planner-legend-item"
                    title={`${formatHours(s.perGoal[t.id].hours)} for this goal`}
                    onClick={() => selectTab(t.id)}
                  >
                    <GoalDot color={t.meta.color} />
                  </button>
                ))}
              </span>
              <span className="planner-flat-time">{formatHours(parts.reduce((a, t) => a + s.perGoal[t.id].hours, 0))}</span>
            </li>
          );
        })}
      </ul>
    </section>
  );
}
