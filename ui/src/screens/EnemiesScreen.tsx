import { useMemo, useState } from "react";
import { api } from "../api/client";
import type { AreaInfo, EnemyDetail, EnemySummary } from "../api/types";
import { countFound, DropTable } from "../components/DropTable";
import { LocationCrumbs } from "../components/EdgeRow";
import { EffectText } from "../components/EffectText";
import { AttackText, EquipmentPanel } from "../components/EquipmentPanel";
import { ItemIcon } from "../components/ItemIcon";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";

type Selection = { kind: "area" | "enemy"; id: string };

export interface EnemiesScreenProps {
  hostConnected: boolean;
  onOpenItem: (id: string) => void;
  /** Open on this enemy or area (Ctrl+click from elsewhere); `seq` makes repeated jumps re-focus. */
  focus?: { kind: "enemy" | "area"; id: string; seq: number };
}

type Found = { found: number; total: number };

const complete = (n?: Found) => n !== undefined && n.found >= n.total;
const missingSome = (n?: Found) => n !== undefined && n.found < n.total;

/** What an enemy drops, out of the save's found items (undefined: nothing to find, or no save). */
const loot = (e: EnemySummary) => (e.lootTotal === undefined ? undefined : { found: e.lootFound ?? 0, total: e.lootTotal });

/** A dungeon's reward, or everything the enemies of an area drop together. */
function areaLoot(area: AreaInfo, enemies: EnemySummary[]) {
  if (area.kind === "dungeon") return countFound(area.rewards ?? []);
  const all = enemies.map(loot).filter((l) => l !== undefined);
  return all.length === 0 ? undefined : { found: all.reduce((n, l) => n + l.found, 0), total: all.reduce((n, l) => n + l.total, 0) };
}

/** "3/5", or a tick once every drop is found. */
function LootMark({ of }: { of?: Found }) {
  if (!of) return null;
  return complete(of) ? (
    <span className="found-mark" title="You've found every drop here">
      ✓
    </span>
  ) : (
    <span className="loot-count" title={`You've found ${of.found} of ${of.total} drops here`}>
      {of.found}/{of.total}
    </span>
  );
}

/** Enemies grouped by area category → area/dungeon → enemy, with area and enemy details. */
export function EnemiesScreen({ hostConnected, onOpenItem, focus }: EnemiesScreenProps) {
  const { version } = useGameData();
  const areas = useFetch(hostConnected ? api.areas : null, `areas@${version}`);
  const enemies = useFetch(hostConnected ? api.enemies : null, `enemies@${version}`);
  const [query, setQuery] = useState("");
  const [missingOnly, setMissingOnly] = useState(false);
  const [selection, setSelection] = useState<Selection | undefined>(focus ? { kind: focus.kind, id: focus.id } : undefined);
  const [focusSeq, setFocusSeq] = useState(focus?.seq);
  if (focus && focus.seq !== focusSeq) {
    // A new jump while the screen is already open: adjust state during render (no effect needed).
    setFocusSeq(focus.seq);
    setSelection({ kind: focus.kind, id: focus.id });
  }
  const [collapsed, setCollapsed] = useState<ReadonlySet<string>>(new Set());

  const byId = useMemo(() => new Map((enemies.value ?? []).map((e) => [e.id, e])), [enemies.value]);

  // category → areas (data order), each filtered by the search (area name or enemy name).
  const groups = useMemo(() => {
    const needle = query.trim().toLowerCase();
    const result = new Map<string, { area: AreaInfo; enemies: EnemySummary[] }[]>();
    const placed = new Set<string>();
    for (const area of areas.value ?? []) {
      const list = area.enemies.map((e) => byId.get(e.id)).filter((e): e is EnemySummary => e !== undefined);
      list.forEach((e) => placed.add(e.id));
      const areaHit = !needle || area.name.toLowerCase().includes(needle);
      // A dungeon's enemies drop nothing: whether there's anything left to get is down to its reward.
      const missing = (e: EnemySummary) => missingSome(area.kind === "dungeon" ? areaLoot(area, list) : loot(e));
      const shown = list.filter((e) => (areaHit || e.name.toLowerCase().includes(needle)) && (!missingOnly || missing(e)));
      if (shown.length === 0 && (!areaHit || missingOnly)) continue;
      const bucket = result.get(area.category) ?? [];
      bucket.push({ area, enemies: shown });
      result.set(area.category, bucket);
    }
    const orphans = (enemies.value ?? []).filter((e) => !placed.has(e.id) && !missingOnly && (!needle || e.name.toLowerCase().includes(needle)));
    if (orphans.length > 0) {
      result.set("Other", [
        {
          area: { id: "other", kind: "area", name: "Not in any area", category: "Other", effects: [], enemies: [] },
          enemies: orphans,
        },
      ]);
    }
    return [...result.entries()];
  }, [areas.value, enemies.value, byId, query, missingOnly]);

  if (!hostConnected) {
    return (
      <div className="screen">
        <div className="empty-state">
          <div className="empty-state-title">Enemies need the tool running</div>
          <div className="empty-state-text">Start Melvor-II-Foreman.exe (or `melvor-cli serve`) to load enemy data.</div>
        </div>
      </div>
    );
  }

  const toggle = (key: string) =>
    setCollapsed((prev) => {
      const next = new Set(prev);
      if (next.has(key)) next.delete(key);
      else next.add(key);
      return next;
    });
  const current = selection ?? (groups[0]?.[1][0] ? { kind: "area" as const, id: groups[0][1][0].area.id } : undefined);
  const selectedArea = current?.kind === "area" ? areas.value?.find((a) => a.id === current.id) : undefined;

  return (
    <div className="screen enemies-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Enemies</h1>
          <p className="screen-subtitle">
            By area. Dungeons are runs of waves ending in a boss; enemies there drop no loot, the dungeon gives its reward on
            completion.
          </p>
        </div>
        <div className="items-toolbar">
          <label className="field" data-help="enemies.search">
            <span className="field-label">Search</span>
            <input className="input search-input" type="search" value={query} placeholder="Enemy or area…" onChange={(e) => setQuery(e.target.value)} />
          </label>
          <label className="toggle" data-help="enemies.missing">
            <input type="checkbox" checked={missingOnly} onChange={(e) => setMissingOnly(e.target.checked)} />
            Missing drops only
          </label>
        </div>
      </header>
      <div className="enemies-body">
        <div className="enemy-list" data-help="enemies.list">
          {areas.loading && !areas.value ? <p className="empty-inline">Loading…</p> : null}
          {groups.map(([category, list]) => (
            <section key={category} className="area-category">
              <button type="button" className="area-category-head" onClick={() => toggle(category)}>
                {collapsed.has(category) ? "▸" : "▾"} {category}
                <span className="tab-count">{list.length}</span>
              </button>
              {collapsed.has(category)
                ? null
                : list.map(({ area, enemies: inArea }) => (
                    <div key={area.id} className="area-block">
                      <button
                        type="button"
                        className={current?.kind === "area" && current.id === area.id ? "area-row area-row--active" : "area-row"}
                        onClick={() => setSelection({ kind: "area", id: area.id })}
                      >
                        <span className="area-row-name">{area.name}</span>
                        {area.kind === "dungeon" ? <span className="chip chip--warn">Dungeon</span> : null}
                        {area.requirement ? (
                          <span className="area-row-lock" title={`Requires ${area.requirement}`}>
                            🔒
                          </span>
                        ) : null}
                        <LootMark of={areaLoot(area, area.enemies.map((e) => byId.get(e.id)).filter((e) => e !== undefined))} />
                      </button>
                      {inArea.map((e) => (
                        <button
                          key={`${area.id}:${e.id}`}
                          type="button"
                          className={current?.kind === "enemy" && current.id === e.id ? "enemy-row enemy-row--active" : "enemy-row"}
                          onClick={() => setSelection({ kind: "enemy", id: e.id })}
                        >
                          <ItemIcon icon={e.icon} name={e.name} size={24} />
                          <span className="enemy-row-main">
                            <span className="enemy-row-name">{e.name}</span>
                          </span>
                          {area.kind === "dungeon" ? null : <LootMark of={loot(e)} />}
                          <span className="enemy-row-level" title="Combat level">
                            {e.combatLevel}
                          </span>
                        </button>
                      ))}
                    </div>
                  ))}
            </section>
          ))}
        </div>
        <div className="enemy-detail-wrap">
          {selectedArea ? (
            <AreaDetailView area={selectedArea} onOpenEnemy={(id) => setSelection({ kind: "enemy", id })} onOpenItem={onOpenItem} />
          ) : current?.kind === "enemy" ? (
            <EnemyDetailView id={current.id} onOpenItem={onOpenItem} />
          ) : null}
        </div>
      </div>
    </div>
  );
}

function AreaDetailView({ area, onOpenEnemy, onOpenItem }: { area: AreaInfo; onOpenEnemy: (id: string) => void; onOpenItem: (id: string) => void }) {
  return (
    <div className="enemy-detail">
      <header className="detail-header">
        <div className="detail-heading">
          <div className="detail-eyebrow">
            {area.category}
            {area.difficulty ? ` · ${area.difficulty}` : ""}
          </div>
          <h1 className="detail-title">{area.name}</h1>
          <p className={area.requirement ? "area-req" : "area-req area-req--none"}>
            {area.requirement ? `🔒 To enter: ${area.requirement}` : "No entry requirement"}
          </p>
        </div>
      </header>

      {area.effects.length > 0 ? (
        <section className="panel">
          <header className="panel-head">
            <h2 className="panel-title">Area effects</h2>
          </header>
          <div className="panel-body">
            <ul className="effect-list">
              {area.effects.map((l, i) => (
                <li key={i}>
                  <EffectText line={l} />
                </li>
              ))}
            </ul>
          </div>
        </section>
      ) : null}

      {area.kind === "dungeon" && area.waves ? (
        <>
          <section className="panel">
            <header className="panel-head">
              <div>
                <h2 className="panel-title">Run</h2>
                <p className="panel-subtitle">Fought in this order. Enemies here drop no loot.</p>
              </div>
            </header>
            <div className="panel-body">
              <ol className="wave-list">
                {area.waves.map((w, i) => (
                  <li key={i} className={w.boss ? "wave wave--boss" : "wave"}>
                    <span className="wave-count">{w.count}×</span>
                    {w.enemies.map((we, j) => (
                      <button key={we.enemy.id} type="button" className="wave-enemy" onClick={() => onOpenEnemy(we.enemy.id)}>
                        {j > 0 ? <span className="edge-plus">or</span> : null}
                        <ItemIcon icon={we.enemy.icon} name={we.enemy.name} size={22} />
                        {we.enemy.name}
                        <span className="enemy-row-level">lvl {we.enemy.combatLevel}</span>
                      </button>
                    ))}
                    {w.boss ? <span className="chip chip--bad">Boss</span> : null}
                  </li>
                ))}
              </ol>
            </div>
          </section>
          <section className="panel">
            <header className="panel-head">
              <div>
                <h2 className="panel-title">Reward on completion</h2>
                <p className="panel-subtitle">Given after the boss is defeated.</p>
              </div>
            </header>
            <div className="panel-body">
              {area.rewards && area.rewards.length > 0 ? <DropTable drops={area.rewards} onOpenItem={onOpenItem} /> : <p className="empty-inline">No reward.</p>}
            </div>
          </section>
        </>
      ) : (
        <section className="panel">
          <header className="panel-head">
            <h2 className="panel-title">Enemies</h2>
            <span className="panel-count">{area.enemies.length}</span>
          </header>
          <div className="panel-body">
            {area.enemies.map((e) => (
              <button key={e.id} type="button" className="enemy-row" onClick={() => onOpenEnemy(e.id)}>
                <ItemIcon icon={e.icon} name={e.name} size={28} />
                <span className="enemy-row-main">
                  <span className="enemy-row-name">{e.name}</span>
                  <span className="enemy-row-meta">Hitpoints {e.hitpoints}</span>
                </span>
                <span className="enemy-row-level">lvl {e.combatLevel}</span>
              </button>
            ))}
          </div>
        </section>
      )}
    </div>
  );
}

function EnemyDetailView({ id, onOpenItem }: { id: string; onOpenItem: (id: string) => void }) {
  const { version } = useGameData();
  const { value: e, error } = useFetch<EnemyDetail>(() => api.enemy(id), `${id}@${version}`);
  if (error) return <p className="empty-inline">{error}</p>;
  if (!e) return <p className="empty-inline">Loading…</p>;
  // Its table says what it would drop, but in a dungeon it never does.
  const drops = e.noLoot ? e.drops.map((d) => ({ ...d, found: undefined })) : e.drops;
  const found = countFound(drops);
  return (
    <div className="enemy-detail">
      <header className="detail-header">
        <div className="detail-icon-wrap">
          <ItemIcon icon={e.icon} name={e.name} size={80} />
        </div>
        <div className="detail-heading">
          <div className="detail-eyebrow">Combat level {e.combatLevel}</div>
          <h1 className="detail-title">{e.name}</h1>
          <div className="detail-facts">
            {e.levels.map((l) => (
              <span className="fact" key={l.skill}>
                <span className="fact-label">{l.skill}</span>
                <strong>{l.level}</strong>
              </span>
            ))}
          </div>
          <div className="detail-facts">
            <span className="fact">
              <span className="fact-label">Style</span>
              <strong>{e.attackStyles.join(", ") || "—"}</strong>
            </span>
            {e.damageType ? (
              <span className="fact">
                <span className="fact-label">Damage</span>
                <strong>{e.damageType}</strong>
              </span>
            ) : null}
            {e.element ? (
              <span className="fact">
                <span className="fact-label">Element</span>
                <strong>{e.element}</strong>
              </span>
            ) : null}
          </div>
        </div>
      </header>

      {e.noLoot ? <div className="banner banner--warn">{e.noLoot}</div> : null}

      <section className="panel">
        <header className="panel-head">
          <div>
            <h2 className="panel-title">Where</h2>
            {e.requirement ? <p className="panel-subtitle">Requires {e.requirement}</p> : null}
          </div>
        </header>
        <div className="panel-body">
          {e.locations.map((p, i) => (
            <div className="edge-row" key={i}>
              <LocationCrumbs paths={[p]} />
            </div>
          ))}
          {e.dungeons.length > 0 && !e.noLoot ? (
            <p className="empty-inline">Also in {e.dungeons.join(", ")} (dungeon: no loot there).</p>
          ) : null}
        </div>
      </section>

      <section className={e.noLoot ? "panel panel--muted" : "panel"}>
        <header className="panel-head">
          <div>
            <h2 className="panel-title">Drops</h2>
            <p className="panel-subtitle">{e.noLoot ? "Never dropped: see above." : "Odds per kill. Click an item to open it."}</p>
          </div>
          {found ? (
            <span className={complete(found) ? "chip chip--good" : "chip chip--warn"} data-help="enemies.found">
              {complete(found) ? "✓ All found" : `${found.found} of ${found.total} found`}
            </span>
          ) : (
            <span className="panel-count">{e.drops.length}</span>
          )}
        </header>
        <div className="panel-body">
          <DropTable drops={drops} onOpenItem={onOpenItem} />
        </div>
      </section>

      {e.attacks.length > 0 || e.passives.length > 0 ? (
        <section className="panel">
          <header className="panel-head">
            <h2 className="panel-title">Attacks &amp; passives</h2>
          </header>
          <div className="panel-body">
            <ul className="effect-list">
              {e.attacks.map((a) => (
                <li key={a.id}>
                  <AttackText attack={a} />
                </li>
              ))}
              {e.passives.map((p) => (
                <li key={p.name}>
                  <strong>{p.name}</strong> (passive):{" "}
                  {p.lines.map((l, i) => (
                    <span key={i}>
                      {i > 0 ? "; " : ""}
                      <EffectText line={l} />
                    </span>
                  ))}
                </li>
              ))}
            </ul>
          </div>
        </section>
      ) : null}

      {e.stats.length > 0 ? (
        <EquipmentPanel
          title="Combat stats"
          equipment={{ slot: "", slotName: "Equipment bonuses", occupiesSlots: [], stats: e.stats, effects: [], attacks: [] }}
        />
      ) : null}
    </div>
  );
}
