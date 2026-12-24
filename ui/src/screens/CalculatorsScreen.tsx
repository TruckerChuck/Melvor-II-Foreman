import { Fragment, useEffect, useMemo, useRef, useState } from "react";
import { api } from "../api/client";
import type { CalcColumn, CalcProgressRate, CalcRow, CalcSurvival, CalcTable, ItemRateInfo, StatBreakdownInfo } from "../api/types";
import { IconPicker, itemChoice } from "../components/IconPicker";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { RoutePanel } from "../components/RoutePanel";
import { ToolbeltPopup } from "../components/ToolbeltPopup";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { formatNumber } from "../lib/format";
import { AddToPlanButton } from "../components/AddToPlanButton";
import { newGoalId } from "../data/planStore";
import { Select } from "../components/Select";

/** A row to open (from the acquisition tree's "calc" links) or a level to get to (What next); seq makes repeated jumps re-trigger. */
export interface CalcTarget {
  skill: string;
  row?: string;
  to?: number;
  seq: number;
}

export function CalculatorsScreen({ hostConnected, target }: { hostConnected: boolean; target?: CalcTarget }) {
  const { version } = useGameData();
  const skills = useFetch(hostConnected ? api.calcSkills : null, `skills@${version}`);
  const [skill, setSkill] = useState(target?.skill ?? "woodcutting");
  useEffect(() => {
    if (target) setSkill(target.skill);
  }, [target]);
  if (!hostConnected) {
    return (
      <div className="screen">
        <div className="empty-state">
          <div className="empty-state-title">Calculators need the tool running</div>
          <div className="empty-state-text">They use your save's levels and modifiers.</div>
        </div>
      </div>
    );
  }
  return (
    <div className="screen calc-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Calculators</h1>
          <p className="screen-subtitle">Rates per hour from the game's own formulas and your save's levels and modifiers.</p>
        </div>
      </header>
      <div className="tabs calc-tabs" role="tablist" data-help="calc.tabs">
        {(skills.value ?? []).map((s) => (
          <button
            key={s.key}
            type="button"
            role="tab"
            aria-selected={skill === s.key}
            className={skill === s.key ? "tab tab--active" : "tab"}
            onClick={() => setSkill(s.key)}
          >
            <ItemIcon icon={s.icon} name={s.name} size={16} />
            {s.name}
            <span className="tab-count">{s.level}</span>
          </button>
        ))}
      </div>
      <SkillCalc key={skill} skill={skill} version={version} focusRow={target?.skill === skill ? target : undefined} />
    </div>
  );
}

/** The skill's toolbelt as chips (the save's items, or the ones picked here), an editor, and the calculator's caveats. */
function ToolbeltBar({
  calc,
  overrides,
  onOpen,
  onReset,
}: {
  calc: CalcTable;
  overrides: Record<string, string | null>;
  onOpen: () => void;
  onReset: () => void;
}) {
  const slots = calc.toolbelt ?? [];
  const equipped = slots.flatMap((slot) => {
    const changed = slot.id in overrides;
    const id = changed ? overrides[slot.id] : slot.current?.id;
    if (!id) return [];
    const ref = changed ? slot.choices.find((c) => c.item.id === id)?.item : slot.current;
    return ref ? [{ slot, ref, changed, quantity: changed ? undefined : slot.quantity }] : [];
  });
  const removed = slots.filter((s) => s.id in overrides && !overrides[s.id] && s.current).length;
  const changes = Object.keys(overrides).length;
  return (
    <div className="calc-toolbelt">
      <div className="calc-toolbelt-head">
        <span className="calc-toolbelt-title">Toolbelt</span>
        {changes > 0 ? (
          <span className="chip chip--warn">
            {changes} change{changes === 1 ? "" : "s"} (not in save){removed > 0 ? ` · ${removed} removed` : ""}
          </span>
        ) : (
          <span className="calc-toolbelt-sub">from your save</span>
        )}
        {slots.length > 0 ? (
          <button type="button" className="btn btn--small" data-help="calc.toolbelt" onClick={onOpen}>
            Open Toolbelt
          </button>
        ) : null}
        {changes > 0 ? (
          <button type="button" className="btn btn--ghost btn--small" onClick={onReset}>
            Reset to save
          </button>
        ) : null}
      </div>
      {equipped.length === 0 ? (
        <p className="empty-inline">{slots.length === 0 ? "This skill has no toolbelt." : "Nothing equipped."}</p>
      ) : (
        <div className="calc-toolbelt-chips">
          {equipped.map((e) => (
            <span key={e.slot.id} className={e.changed ? "calc-toolbelt-chip calc-toolbelt-chip--changed" : "calc-toolbelt-chip"} title={e.slot.name}>
              <ObjectRefChip objectRef={e.ref} quantity={e.quantity && e.quantity > 1 ? e.quantity : undefined} />
            </span>
          ))}
        </div>
      )}
      <div className="calc-toolbelt-foot">
        Shop upgrades, pets, astrology, guild ranks, worn equipment and other bonuses come from your save; expand a row to see
        exactly what was counted.
        {calc.notYetRead.length > 0 ? ` Not read from the save yet: ${calc.notYetRead.join(", ")}.` : ""}
        {calc.notModelled.length > 0 ? ` Not modelled: ${calc.notModelled.join(", ")}.` : ""}
        {calc.notes.length > 0 ? (
          <details className="banner-notes">
            <summary>
              {calc.notes.length} caveat{calc.notes.length === 1 ? "" : "s"}
            </summary>
            <ul>
              {calc.notes.map((n, i) => (
                <li key={i}>{n}</li>
              ))}
            </ul>
          </details>
        ) : null}
      </div>
    </div>
  );
}

const RISK_LABEL = { safe: "Safe", careful: "Careful", deadly: "Death risk" } as const;

/** Hitpoints vs the auto-eat threshold, and the three max-hit bands. */
function SurvivalBanner({ s }: { s: CalcSurvival }) {
  const careful = Math.ceil(0.9 * s.autoEatHp);
  return (
    <div className="banner survival-banner">
      <span>
        <strong>{formatNumber(s.maxHp)} HP</strong> · auto-eat when HP ≤ {formatNumber(s.autoEatHp - 1)} ({Math.round(s.threshold * 100)}%)
        {s.food ? (
          <>
            {" "}
            with <ObjectRefChip objectRef={s.food} />
          </>
        ) : (
          <strong className="risk-text--deadly"> · no food to auto-eat (none selected, or none left in the bank), so any hit can kill</strong>
        )}
      </span>
      <span className="survival-bands">
        Max hit: <span className="risk risk--safe">Safe &lt; {formatNumber(careful)}</span>
        <span className="risk risk--careful">
          Careful {formatNumber(careful)}–{formatNumber(s.autoEatHp - 1)}
        </span>
        <span className="risk risk--deadly">Death risk ≥ {formatNumber(s.autoEatHp)}</span>
        <span className="survival-note">Only actions that can fail are rated; a hit lands only on a failure.</span>
      </span>
    </div>
  );
}

function formatValue(v: number | null | undefined, col: CalcColumn): string {
  if (v === null || v === undefined || Number.isNaN(v)) return "—";
  switch (col.format) {
    case "seconds":
      return `${(v / 1000).toFixed(2)}s`;
    case "percent":
      return `${(v * 100).toFixed(v >= 0.995 || v === 0 ? 0 : 1)}%`;
    case "int":
      return formatNumber(Math.round(v));
    case "hours":
      return v < 1 ? `${Math.round(v * 60)} min` : v < 48 ? `${v.toFixed(1)} h` : `${(v / 24).toFixed(1)} d`;
    default:
      return v >= 100 ? formatNumber(Math.round(v)) : v >= 10 ? v.toFixed(1) : v.toFixed(2);
  }
}

function SkillCalc({ skill, version, focusRow }: { skill: string; version: string; focusRow?: CalcTarget }) {
  const [options, setOptions] = useState<Record<string, string | undefined>>({});
  // Toolbelt slots changed in the popup (slot → item, null: emptied), sent as "tb:<slot>" options.
  const [toolbelt, setToolbelt] = useState<Record<string, string | null>>({});
  const [toolbeltOpen, setToolbeltOpen] = useState(false);
  const query = useMemo(
    () => ({ ...options, ...Object.fromEntries(Object.entries(toolbelt).map(([slot, item]) => [`tb:${slot}`, item ?? "none"])) }),
    [options, toolbelt],
  );
  const calc = useFetch(() => api.calc(skill, query), `${skill}@${version}@${JSON.stringify(query)}`);
  const [sortKey, setSortKey] = useState<string>("level");
  const [open, setOpen] = useState<string | undefined>();
  const [onlyUnlocked, setOnlyUnlocked] = useState(false);
  const [collapsed, setCollapsed] = useState<Record<string, boolean>>({});
  // "Show which action gives me the most of this item": an item filter sorts rows by its gives/h.
  const { items } = useGameData();
  const [itemFilter, setItemFilter] = useState<string | undefined>();
  const itemOptions = useMemo(() => items.map((i) => ({ id: i.id, name: i.name, icon: i.icon })), [items]);
  const pickedItem = itemFilter ? items.find((i) => i.id === itemFilter) : undefined;
  const bodyRef = useRef<HTMLDivElement>(null);
  const loaded = !!calc.value;
  // Jump from the tree: open the row and scroll to it once the table is there.
  useEffect(() => {
    const row = focusRow?.row;
    if (!row || !loaded) return;
    setOpen(row);
    setCollapsed({});
    requestAnimationFrame(() =>
      bodyRef.current?.querySelector(`[data-row="${CSS.escape(row)}"]`)?.scrollIntoView({ block: "center" }),
    );
  }, [focusRow, loaded]);

  const table = calc.value;
  const primary = table?.columns.find((c) => c.primary);
  const givesOf = (r: CalcRow) => (itemFilter ? r.items.find((x) => x.item.id === itemFilter)?.perHour ?? 0 : 0);
  const rows = useMemo(() => {
    const list = (table?.rows ?? []).filter((r) => !onlyUnlocked || r.unlocked);
    // An item filter sorts by that item's gives/h, descending (rows that don't give it go last).
    if (itemFilter) return [...list].sort((a, b) => givesOf(b) - givesOf(a) || a.name.localeCompare(b.name));
    const col = table?.columns.find((c) => c.key === sortKey);
    const key = (r: CalcRow) => (col ? -(r.values[col.key] ?? -Infinity) : r.levelRequired);
    // Ascending for "next node in" / hits (smaller is better), descending for rates.
    const asc = col?.key === "next" || col?.key === "hits";
    return [...list].sort((a, b) => (asc ? -1 : 1) * (key(a) - key(b)) || a.name.localeCompare(b.name));
  }, [table, sortKey, onlyUnlocked, itemFilter]);

  // Sections by area (in order of their lowest level requirement), rows keep the chosen sort inside.
  const sections = useMemo(() => {
    if (!table?.groupRows) return [{ name: "", rows }];
    const map = new Map<string, CalcRow[]>();
    for (const r of rows) {
      const g = r.group ?? "Other";
      map.set(g, [...(map.get(g) ?? []), r]);
    }
    const minLevel = (list: CalcRow[]) => Math.min(...list.map((r) => r.levelRequired));
    return [...map.entries()].map(([name, list]) => ({ name, rows: list })).sort((a, b) => minLevel(a.rows) - minLevel(b.rows));
  }, [table, rows]);

  if (!table) return <p className="empty-inline calc-body">{calc.error ?? "Calculating…"}</p>;
  const best = primary ? Math.max(...table.rows.filter((r) => r.unlocked).map((r) => r.values[primary.key] ?? 0), 0) : undefined;
  const colCount = table.columns.length + 3 + (itemFilter ? 1 : 0);

  return (
    <div className="calc-body" ref={bodyRef}>
      {skill === "farming" || skill === "ranching" ? null : <RoutePanel skill={skill} level={table.level} version={version} aim={focusRow} />}
      <ToolbeltBar calc={table} overrides={toolbelt} onOpen={() => setToolbeltOpen(true)} onReset={() => setToolbelt({})} />
      {toolbeltOpen ? (
        <ToolbeltPopup
          skill={skill}
          skillName={table.name}
          skillIcon={table.icon}
          slots={table.toolbelt ?? []}
          overrides={toolbelt}
          onChange={setToolbelt}
          onClose={() => setToolbeltOpen(false)}
        />
      ) : null}
      {table.survival ? <SurvivalBanner s={table.survival} /> : null}
      <div className="calc-controls">
        {table.options.map((o) =>
          o.toggle ? (
            <label key={o.key} className="toggle" title={o.hint}>
              <input
                type="checkbox"
                checked={options[o.key] === "on"}
                onChange={(e) => setOptions((p) => ({ ...p, [o.key]: e.target.checked ? "on" : undefined }))}
              />
              {o.label}
            </label>
          ) : o.choices.length > 0 && o.choices.every((c) => c.type === "Item") ? (
            <div key={o.key} className="field field--inline">
              <span className="field-label">{o.label}</span>
              <IconPicker
                value={options[o.key]}
                options={o.choices.map(itemChoice)}
                noneLabel={o.noneLabel ?? "None"}
                onChange={(id) => setOptions((p) => ({ ...p, [o.key]: id }))}
              />
            </div>
          ) : (
          <label key={o.key} className="field field--inline">
            <span className="field-label">{o.label}</span>
            <Select className="select" value={options[o.key] ?? ""} onChange={(v) => setOptions((p) => ({ ...p, [o.key]: v || undefined }))}>
              <option value="">{o.noneLabel ?? "None"}</option>
              {o.choices.map((c) => (
                <option key={c.id} value={c.id}>
                  {c.name}
                </option>
              ))}
            </Select>
          </label>
          ),
        )}
        <div className="field field--inline" data-help="calc.item">
          <span className="field-label">Item</span>
          <IconPicker
            value={itemFilter}
            options={itemOptions}
            noneLabel="Any item"
            placeholder="Sort by gives / h of…"
            onChange={setItemFilter}
          />
        </div>
        <label className="toggle" data-help="calc.unlocked">
          <input type="checkbox" checked={onlyUnlocked} onChange={(e) => setOnlyUnlocked(e.target.checked)} />
          Only what I can do
        </label>
      </div>
      <table className="calc-table">
        <thead data-help="calc.table">
          <tr>
            <th>Action</th>
            <th className={sortKey === "level" ? "sortable sorted" : "sortable"} onClick={() => setSortKey("level")}>
              Requires
            </th>
            {table.columns.map((c) => (
              <th
                key={c.key}
                className={[c.sortable ? "sortable" : "", sortKey === c.key ? "sorted" : ""].join(" ")}
                onClick={() => c.sortable && setSortKey(c.key)}
              >
                {c.label}
              </th>
            ))}
            {itemFilter ? (
              <th className="sorted" title={`Rows sorted by how much ${pickedItem?.name ?? "this item"} they give per hour`}>
                <ItemIcon icon={pickedItem?.icon} name={pickedItem?.name ?? "item"} size={14} /> Gives / h
              </th>
            ) : null}
            <th>Gives / h</th>
          </tr>
        </thead>
        <tbody>
          {sections.map((sec) => (
            <Fragment key={sec.name || "all"}>
              {sec.name ? (
                <tr className="calc-section-row" onClick={() => setCollapsed((c) => ({ ...c, [sec.name]: !c[sec.name] }))}>
                  <td colSpan={colCount}>
                    <span className="calc-caret">{collapsed[sec.name] ? "▸" : "▾"}</span> {sec.name}
                    <span className="calc-section-count">
                      {sec.rows.filter((r) => r.unlocked).length} / {sec.rows.length} available
                    </span>
                  </td>
                </tr>
              ) : null}
              {collapsed[sec.name]
                ? null
                : sec.rows.map((r) => (
                    <CalcRowView
                      key={r.id}
                      r={r}
                      table={table}
                      open={open === r.id}
                      best={!!primary && r.unlocked && (r.values[primary.key] ?? 0) === best}
                      colCount={colCount}
                      itemGives={itemFilter ? givesOf(r) : undefined}
                      onToggle={() => setOpen(open === r.id ? undefined : r.id)}
                    />
                  ))}
            </Fragment>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function CalcRowView(props: {
  r: CalcRow;
  table: CalcTable;
  open: boolean;
  best: boolean;
  colCount: number;
  /** Per-hour rate of the selected item filter (absent when no item is chosen). */
  itemGives?: number;
  onToggle: () => void;
}) {
  const { r, table, open, best, colCount, itemGives, onToggle } = props;
  const chips = compactRates(r.items);
  return (
    <>
      <tr
        data-row={r.id}
        className={[
          r.unlocked ? "" : "calc-row--locked",
          open ? "calc-row--open" : "",
          best ? "calc-row--best" : "",
        ].join(" ")}
        onClick={onToggle}
      >
        <td>
          <span className="calc-name">
            <span className="calc-caret">{open ? "▾" : "▸"}</span>
            <ItemIcon icon={r.icon} name={r.name} size={22} />
            <span>
              {r.name}
              {(r.tags ?? []).map((t) => (
                <span key={t.id} className="calc-tag" title={t.name}>
                  <ItemIcon icon={t.icon} name={t.name} size={14} />
                </span>
              ))}
              {r.detail || (!table.groupRows && r.group) ? <span className="calc-group">{r.detail ?? r.group}</span> : null}
            </span>
          </span>
        </td>
        <td title={r.requirement}>{r.levelRequired > 0 ? `Lvl ${r.levelRequired}` : (r.requirement ?? "—")}</td>
        {table.columns.map((c) => (
          <td key={c.key}>
            {c.key === "maxhit" ? (
              <span className={r.risk ? `risk risk--${r.risk}` : "risk risk--none"} title={r.risk ? RISK_LABEL[r.risk] : "Never fails, so never hit"}>
                {formatValue(r.values[c.key], c)}
                {r.risk ? ` · ${RISK_LABEL[r.risk]}` : ""}
              </span>
            ) : c.primary ? (
              <strong>{formatValue(r.values[c.key], c)}</strong>
            ) : (
              formatValue(r.values[c.key], c)
            )}
          </td>
        ))}
        {itemGives !== undefined ? (
          <td className={itemGives > 0 ? "" : "calc-item--none"}>
            {itemGives > 0 ? formatNumber(Math.round(itemGives * 100) / 100) : "—"}
          </td>
        ) : null}
        <td>
          <Rates rates={chips.slice(0, 4)} />
          {chips.length > 4 ? <span className="calc-more">+{chips.length - 4}</span> : null}
        </td>
      </tr>
      {open ? (
        <tr className="calc-breakdown-row">
          <td colSpan={colCount}>
            <div className="calc-plan">
              <AddToPlanButton
                label={`+ Plan: level ${table.name} with this`}
                title={`A goal to reach level ${Math.min(120, table.level + 1)} in ${table.name} using only this action (change the level in the Planner)`}
                goals={() => [
                  { id: newGoalId(), kind: "level", skill: table.skill, target: Math.min(120, table.level + 1), method: "chosen", rows: [r.id] },
                ]}
              />
              <AddToPlanButton
                label="+ Plan: do ×100"
                title="A goal to do this 100 times (change the count in the Planner)"
                goals={() => [{ id: newGoalId(), kind: "action", skill: table.skill, rowId: r.id, rowName: r.name, count: 100 }]}
              />
            </div>
            <div className="calc-detail">
              {r.requirement ? <p className="calc-req">Requires: {r.requirement}</p> : null}
              <RateList title="Gives per hour" rates={r.items} />
              {r.progress?.length ? <ProgressList title="Technique XP per hour" rates={r.progress} /> : null}
              {r.costs.length > 0 ? <RateList title="Spends per hour" rates={r.costs} /> : null}
            </div>
            <Breakdown stats={r.breakdown} />
          </td>
        </tr>
      ) : null}
    </>
  );
}

/** "3.2 h" / "4.1 d" / "12 min" for a number of hours. */
function hoursText(h: number): string {
  return h < 1 ? `${Math.max(1, Math.round(h * 60))} min` : h < 48 ? `${h.toFixed(1)} h` : `${formatNumber(Math.round((h / 24) * 10) / 10)} d`;
}

/** Per-hour amount; rare ones (under 0.1 / h) as "1 / 3.2 h" so they don't read as 0.00. */
function rateText(x: ItemRateInfo): string {
  if (x.perHour > 0 && x.perHour < 0.1) return `1 / ${hoursText(1 / x.perHour)}`;
  return x.perHour >= 10 ? formatNumber(Math.round(x.perHour)) : x.perHour.toFixed(2);
}

/** "1 in 1,667" for a tiny expected amount per craft/action. */
function oneIn(perAction: number): string {
  return `1 in ${formatNumber(Math.round(1 / perAction))}`;
}

function chanceText(c: number): string {
  return c < 0.01 ? oneIn(c) : `${(c * 100).toFixed(1)}%`;
}

/** Rates with every pool's items merged into one entry (icon of its likeliest item) for the compact row view. */
function compactRates(rates: ItemRateInfo[]): ItemRateInfo[] {
  const out: ItemRateInfo[] = [];
  const pools = new Map<string, ItemRateInfo>();
  for (const x of rates) {
    if (!x.pool) {
      out.push(x);
      continue;
    }
    const p = pools.get(x.pool);
    if (p) {
      pools.set(x.pool, { ...p, perHour: p.perHour + x.perHour, chance: p.chance + x.chance, share: 1 });
    } else {
      const merged = { ...x, item: { ...x.item, name: x.pool } };
      pools.set(x.pool, merged);
      out.push(merged);
    }
  }
  return out.map((x) => (x.pool ? pools.get(x.pool)! : x));
}

function Rates({ rates }: { rates: ItemRateInfo[] }) {
  return (
    <>
      {rates.map((x, i) => (
        <span
          key={`${x.item.id}-${i}`}
          className="calc-extra"
          title={x.pool ? `Any ${x.pool}: ${oneIn(x.chance)} ${x.when.replace(/^per /, "")}s · ${rateText(x)}` : `${x.item.name}: ${(x.chance * 100).toFixed(2)}% ${x.when}`}
        >
          <ItemIcon icon={x.item.icon} name={x.item.name} size={16} />
          {rateText(x)}
        </span>
      ))}
    </>
  );
}

export function RateList({ title, rates }: { title: string; rates: ItemRateInfo[] }) {
  const plain = rates.filter((x) => !x.pool);
  const pools = new Map<string, ItemRateInfo[]>();
  for (const x of rates) if (x.pool) pools.set(x.pool, [...(pools.get(x.pool) ?? []), x]);
  return (
    <div className="rate-list">
      <h4 className="skill-title">{title}</h4>
      {plain.map((x, i) => (
        <div className="rate-row" key={`${x.item.id}-${i}`}>
          <ObjectRefChip objectRef={x.item} />
          <span className="rate-value">{rateText(x)}{rateText(x).startsWith("1 / ") ? "" : " / h"}</span>
          <span className="rate-when">
            {x.when}
            {x.chance < 1 ? ` · ${chanceText(x.chance)}` : ""}
          </span>
        </div>
      ))}
      {[...pools.entries()].map(([pool, list]) => {
        const perHour = list.reduce((s, x) => s + x.perHour, 0);
        const perCraft = list.reduce((s, x) => s + x.chance, 0);
        const unit = list[0].when.replace(/^per /, "");
        return (
          <div className="rate-pool" key={pool}>
            <div className="rate-pool-head">
              <strong>Any {pool}</strong>
              <span className="rate-value">{oneIn(perCraft)} {unit}s</span>
              <span className="rate-when">about 1 every {hoursText(1 / perHour)}</span>
            </div>
            <div className="rate-pool-hint">When one drops it is one of these (weighted):</div>
            {[...list]
              .sort((a, b) => (b.share ?? 0) - (a.share ?? 0))
              .map((x, i) => (
                <div className="rate-row rate-row--pool" key={`${x.item.id}-${i}`}>
                  <ObjectRefChip objectRef={x.item} />
                  <span className="rate-value">{((x.share ?? 0) * 100).toFixed(1)}%</span>
                  <span className="rate-when">
                    {oneIn(x.chance)} {unit}s · 1 every {hoursText(1 / x.perHour)}
                  </span>
                </div>
              ))}
          </div>
        );
      })}
    </div>
  );
}

function ProgressList({ title, rates }: { title: string; rates: CalcProgressRate[] }) {
  return (
    <div className="rate-list">
      <h4 className="skill-title">{title}</h4>
      {rates.map((x) => (
        <div className="rate-row" key={x.target.id}>
          <ObjectRefChip objectRef={x.target} />
          <span className="rate-value">{x.perHour >= 10 ? formatNumber(Math.round(x.perHour)) : x.perHour.toFixed(2)} / h</span>
          <span className="rate-when">
            {formatNumber(Math.round(x.perAction * 100) / 100)} {x.note} · lvl {x.level}/{x.cap}
            {x.level >= x.cap ? " (maxed)" : x.hoursToNext != null ? ` · next level in ${hoursText(x.hoursToNext)}` : ""}
          </span>
        </div>
      ))}
    </div>
  );
}

function fmt(v: number): string {
  return Math.abs(v) < 1 && v !== 0 ? `${(v * 100).toFixed(2).replace(/\.?0+$/, "")}%` : `${Math.round(v * 1000) / 1000}`;
}

/** Every stat: value, formula, and each modifier total with its sources. */
function Breakdown({ stats }: { stats: StatBreakdownInfo[] }) {
  return (
    <div className="breakdown">
      {stats.map((s) => (
        <div className="breakdown-stat" key={s.name}>
          <div className="breakdown-head">
            <strong>{s.name}</strong> = {Math.round(s.value * 1000) / 1000}
            <span className="breakdown-formula">{s.formula}</span>
          </div>
          {s.parts.map((p) => (
            <div className="breakdown-part" key={p.stat}>
              <span className="breakdown-part-name">
                {p.stat}: <strong>{p.total === 0 ? "0" : fmt(p.total)}</strong>
              </span>
              {p.entries.length === 0 ? <span className="breakdown-none">no modifiers</span> : null}
              {p.entries.map((e, i) => (
                <span key={i} className={e.notCounted ? "breakdown-entry breakdown-entry--skipped" : "breakdown-entry"} title={e.notCounted}>
                  {e.value > 0 ? "+" : ""}
                  {fmt(e.value)} {e.kind}: {e.source}
                  {e.notCounted ? " (not counted)" : ""}
                </span>
              ))}
            </div>
          ))}
        </div>
      ))}
    </div>
  );
}
