import { Fragment, useState } from "react";
import { api } from "../api/client";
import type { CombatRequest, FoodList, OptimizeCandidate, SlayerLoadout, SlayerMaster } from "../api/types";
import { CandidateGear } from "../components/combat/CandidateGear";
import { JobProgress } from "../components/combat/JobProgress";
import { ItemIcon } from "../components/ItemIcon";
import { FightInGame } from "../components/RunInGame";
import { foodSourcesKey, useFoodGroupToggles, useFoodSources } from "../data/foodSources";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { searchBusy, slayerFraction, type SlayerJobs, type SlayerSearch } from "../data/useSlayerJob";
import { formatNumber } from "../lib/format";

const SKILLS: [string, string][] = [
  ["MelvorBase:Slayer", "Slayer"],
  ["MelvorBase:Attack", "Attack"],
  ["MelvorBase:Strength", "Strength"],
  ["MelvorBase:Defence", "Defence"],
  ["MelvorBase:Ranged", "Ranged"],
  ["MelvorBase:Magic", "Magic"],
  ["MelvorBase:Hitpoints", "Hitpoints"],
  ["MelvorBase:Prayer", "Prayer"],
];
const USE_LABEL: Record<string, string> = { ammo: "Ammo", rune: "Runes", consumable: "Consumables" };

function k(v: number): string {
  return formatNumber(Math.round(v));
}

function rate(v: number): string {
  return v >= 100 ? k(v) : v >= 10 ? v.toFixed(1) : v.toFixed(2);
}

function styleName(id: string): string {
  return id.replace(/^MelvorBase:/, "");
}

/** Minutes (or hours) of making the best food to replace what an hour of the mix eats. */
function upkeepText(l: SlayerLoadout, foods: FoodList | undefined): string | undefined {
  const hp = foods?.rows.find((f) => f.item.id === l.food?.id)?.hp;
  const best = foods?.rows.reduce<number>((b, f) => Math.max(b, f.hpPerHour ?? 0), 0);
  if (!hp || !best || l.foodPerHour <= 0) return undefined;
  const min = ((l.foodPerHour * hp) / best) * 60;
  return min < 90 ? `${Math.round(min)} min` : `${(min / 60).toFixed(1)} h`;
}

/**
 * Slayer masters tab: every master you unlocked with the enemies it gives; "Find loadouts" on a master searches what
 * you'd get by taking whatever tasks it gives while AFK. The game picks a task's enemy uniformly among the master's
 * (blocked ones aside) and its length doesn't depend on the enemy, so in the long run every enemy gets as many kills: the
 * rates are one kill of each in turn, each fought in its own area, always on task. 12 loadouts per master (style ×
 * prayers × consumable toolbelt items), ranked by Slayer XP/h, items you own.
 */
export function CombatSlayer({ jobs, combat, onUse }: { jobs: SlayerJobs; combat?: CombatRequest; onUse: (c: OptimizeCandidate) => void }) {
  const { version } = useGameData();
  const masters = useFetch(api.combatSlayerMasters, `slayer-masters@${version}`);
  const sources = useFoodSources();
  const groups = useFoodGroupToggles();
  const foods = useFetch(() => api.food({ sources, groups }), `food@${version}@${foodSourcesKey(sources, groups)}`);

  return (
    <div className="csim-train">
      <section className="sim-section">
        <div className="csim-best-head">
          <h2 className="section-heading">Slayer masters</h2>
        </div>
        <p className="sim-hint">
          What each Slayer master you unlocked gives if you just take its tasks while AFK. A task's enemy is any of the
          master's (blocked ones left out) equally often, and its length doesn't depend on the enemy, so in the long run
          each enemy gets as many kills: the rates are one kill of each in turn, every enemy fought in its own area, always
          on task. “Find loadouts” searches one loadout per style, with and without prayers and consumable toolbelt items in
          the utility slots (never a potion), ranked by Slayer XP/h, items you own; it takes a minute or two.
        </p>
        {masters.error ? <p className="sim-error">{masters.error}</p> : null}
        {masters.value && masters.value.length === 0 ? <p className="empty-inline">No Slayer master you unlocked has an enemy to give.</p> : null}
      </section>
      {masters.value?.map((m) => (
        <MasterCard
          key={m.master.id}
          m={m}
          search={jobs.searches[m.master.id]}
          find={() => void jobs.start({ master: m.master.id, combat })}
          cancel={() => void jobs.cancel(m.master.id)}
          foods={foods.value}
          onUse={onUse}
        />
      ))}
    </div>
  );
}

function MasterCard({
  m: listed,
  search,
  find,
  cancel,
  foods,
  onUse,
}: {
  m: SlayerMaster;
  search?: SlayerSearch;
  find: () => void;
  cancel: () => void;
  foods?: FoodList;
  onUse: (c: OptimizeCandidate) => void;
}) {
  const status = search?.status;
  const m = status?.master ?? listed;
  const busy = searchBusy(search);
  const searched = !!status;
  const [open, setOpen] = useState(false);
  const best = m.loadouts.reduce<SlayerLoadout | undefined>(
    (b, l) => (l.best && l.deathsPerHour === 0 && l.slayerXpPerHour > (b?.slayerXpPerHour ?? 0) ? l : b),
    undefined,
  );
  const locked = m.enemies.filter((e) => e.locked);
  const start = () => {
    setOpen(true);
    find();
  };
  return (
    <section className="sim-section slayer-master" data-help="slayer.master">
      <div className="slayer-master-head">
        <ItemIcon icon={m.master.icon} name={m.master.name} size={28} />
        <strong>{m.master.name}</strong>
        <span className="csim-stance">
          Slayer {m.slayerLevel} · {m.enemies.length} enemies
        </span>
        {locked.length ? <span className="chip chip--warn">{locked.length} not open to you</span> : null}
        {best ? (
          <span>
            best <strong>{k(best.slayerXpPerHour)}</strong> Slayer XP/h ({styleName(best.style)})
          </span>
        ) : null}
        <span className="slayer-master-actions">
          <FightInGame kind="slayer" id={m.master.id} name={m.master.name ?? m.master.id} small />
          {searched && !busy ? (
            <button type="button" className="btn btn--ghost btn--small" onClick={() => setOpen((o) => !o)}>
              {open ? "Hide loadouts" : "Show loadouts"}
            </button>
          ) : null}
          {busy ? (
            <button type="button" className="btn btn--small" onClick={cancel}>
              Cancel
            </button>
          ) : (
            <button type="button" className={searched ? "btn btn--small" : "btn btn--primary btn--small"} data-help="slayer.find" onClick={start}>
              {searched ? "Find again" : "Find loadouts"}
            </button>
          )}
        </span>
      </div>
      <div className="slayer-enemies">
        {m.enemies.map((e) => (
          <span
            key={e.enemy.id}
            className={e.locked ? "slayer-enemy slayer-enemy--locked" : "slayer-enemy"}
            title={`${e.enemy.name} · lvl ${e.combatLevel}${e.area ? ` · ${e.area}` : ""}${e.locked ? ` — ${e.locked}; the master still gives it` : ""}`}
          >
            <ItemIcon icon={e.enemy.icon} name={e.enemy.name} size={22} />
            {e.enemy.name}
            <span className="csim-train-level">{e.combatLevel}</span>
          </span>
        ))}
        {m.blocked.length ? <span className="csim-stance">blocked: {m.blocked.map((b) => b.name).join(", ")}</span> : null}
      </div>
      {status && !status.finished ? (
        <JobProgress fraction={slayerFraction(status)}>
          Searching loadouts {status.done}/{status.total} · {(status.elapsedMs / 1000).toFixed(0)} s
        </JobProgress>
      ) : null}
      {search?.error ? <p className="sim-error">{search.error}</p> : null}
      {status?.error ? <p className={status.error === "Cancelled." ? "sim-hint" : "sim-error"}>{status.error}</p> : null}
      {status?.finished && !status.error ? (
        <p className="sim-hint">12 loadout searches in {(status.elapsedMs / 1000).toFixed(0)} s. Gear, levels or bank changes need “Find again”.</p>
      ) : null}
      {(open || busy) && m.loadouts.length > 0 ? <LoadoutTable m={m} foods={foods} onUse={onUse} /> : null}
    </section>
  );
}

function LoadoutTable({ m, foods, onUse }: { m: SlayerMaster; foods?: FoodList; onUse: (c: OptimizeCandidate) => void }) {
  const [openRow, setOpenRow] = useState<string>();
  const styles = [...new Set(m.loadouts.map((l) => l.style))];
  if (m.loadouts.length === 0) return <p className="empty-inline">Searching…</p>;
  return (
    <div className="slayer-table-wrap">
      <table className="calc-table slayer-table" data-help="slayer.table">
        <thead>
          <tr>
            <th>Loadout</th>
            <th>Slayer XP/h</th>
            <th>Other XP/h</th>
            <th>Kills/h</th>
            <th title="Gold Pieces dropped; + what the other drops sell for">GP/h</th>
            <th>Slayer coins/h</th>
            <th>Food/h</th>
            <th title="Time spent making the best food (Food tab) to replace what one hour eats">Food upkeep/h</th>
            <th>Prayer pts/h</th>
            <th>Ammo, runes, consumables/h</th>
            <th title="The hardest single hit any of the master's enemies can deal against this loadout">Enemy max hit</th>
          </tr>
        </thead>
        <tbody>
          {styles.map((style) => (
            <Fragment key={style}>
              <tr className="calc-breakdown-row slayer-style-row">
                <td colSpan={11}>{styleName(style)}</td>
              </tr>
              {m.loadouts
                .filter((l) => l.style === style)
                .map((l) => {
                  const key = `${l.style}|${l.prayers}|${l.consumables}`;
                  const isOpen = openRow === key;
                  return (
                    <Fragment key={key}>
                      <LoadoutRow l={l} foods={foods} open={isOpen} toggle={() => setOpenRow(isOpen ? undefined : key)} />
                      {isOpen ? (
                        <tr className="calc-breakdown-row">
                          <td colSpan={11}>
                            <LoadoutDetail l={l} onUse={onUse} />
                          </td>
                        </tr>
                      ) : null}
                    </Fragment>
                  );
                })}
            </Fragment>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function LoadoutRow({ l, foods, open, toggle }: { l: SlayerLoadout; foods?: FoodList; open: boolean; toggle: () => void }) {
  const label = (
    <span className="calc-name">
      <span className="calc-caret">{open ? "▾" : "▸"}</span>
      <span className={l.prayers ? "chip chip--good" : "chip"}>{l.prayers ? "prayers" : "no prayers"}</span>
      <span className={l.consumables ? "chip chip--good" : "chip"}>{l.consumables ? "consumables" : "no consumables"}</span>
    </span>
  );
  if (!l.best)
    return (
      <tr className="calc-row--locked" onClick={toggle}>
        <td>{label}</td>
        <td colSpan={10} className="slayer-note">
          {l.note ?? "Nothing found."}
        </td>
      </tr>
    );
  const others = SKILLS.filter(([id]) => id !== "MelvorBase:Slayer" && (l.xpBySkill[id] ?? 0) > 0);
  const uses = Object.entries(
    l.used.reduce<Record<string, typeof l.used>>((g, u) => ({ ...g, [u.when]: [...(g[u.when] ?? []), u] }), {}),
  );
  return (
    <tr className={open ? "calc-row--open" : l.deathsPerHour > 0 ? "calc-row--locked" : undefined} onClick={toggle}>
      <td>{label}</td>
      <td>
        <strong>{k(l.slayerXpPerHour)}</strong>
        {l.deathsPerHour > 0 ? <span className="risk-text--deadly"> dies {l.deathsPerHour.toFixed(2)}/h</span> : null}
      </td>
      <td className="slayer-xp">
        {others.map(([id, name]) => (
          <span key={id} title={name}>
            {name.slice(0, 3)} {k(l.xpBySkill[id])}
          </span>
        ))}
      </td>
      <td>{rate(l.killsPerHour)}</td>
      <td>
        {k(l.goldPerHour)}
        {l.sellGpPerHour > 0 ? <span className="csim-stance"> +{k(l.sellGpPerHour)}</span> : null}
      </td>
      <td>{k(l.slayerCoinsPerHour)}</td>
      <td title={l.food?.name}>{l.food ? rate(l.foodPerHour) : "–"}</td>
      <td>{upkeepText(l, foods) ?? "–"}</td>
      <td>{l.prayerPointsPerHour > 0 ? k(l.prayerPointsPerHour) : "–"}</td>
      <td className="slayer-used">
        {uses.length === 0
          ? "–"
          : uses.map(([when, list]) => (
              <span key={when} title={USE_LABEL[when] ?? when}>
                {list.map((u) => (
                  <span key={u.item.id} className="slayer-used-item" title={`${u.item.name}: ${rate(u.perHour)}/h`}>
                    <ItemIcon icon={u.item.icon} name={u.item.name} size={18} />
                    {k(u.perHour)}
                  </span>
                ))}
              </span>
            ))}
      </td>
      <td title={l.maxHitEnemy ? `${l.maxHitEnemy.name}` : undefined}>
        {k(l.maxHit)}
        {l.maxHitEnemy ? <span className="csim-stance"> {l.maxHitEnemy.name}</span> : null}
      </td>
    </tr>
  );
}

/** The loadout's gear and each enemy's part of the mix. */
function LoadoutDetail({ l, onUse }: { l: SlayerLoadout; onUse: (c: OptimizeCandidate) => void }) {
  const c = l.best;
  const time = l.enemies.reduce((s, e) => s + (e.killsPerHour > 0 ? 1 / e.killsPerHour : 0), 0);
  return (
    <div className="slayer-detail">
      {c ? (
        <div className="csim-candidate-head">
          <span className="csim-stance">
            {c.stance.name}
            {c.spell ? ` · ${c.spell.name}` : ""}
          </span>
          <CandidateGear c={c} />
          <button
            type="button"
            className="btn btn--small"
            onClick={(e) => {
              e.stopPropagation();
              onUse(c);
            }}
            title="Wear this loadout in the Combat sim (the tool's loadout, not the game's)"
          >
            Use this
          </button>
          {l.food ? (
            <span className="csim-stance">
              food: {l.food.name} · {k(l.damageTakenPerHour)} HP lost/h
            </span>
          ) : null}
        </div>
      ) : null}
      {l.note ? <p className="sim-hint">{l.note}</p> : null}
      <table className="calc-table slayer-enemy-table">
        <thead>
          <tr>
            <th>Enemy</th>
            <th>Area</th>
            <th>Kills/h</th>
            <th title="Share of the time spent on this enemy (as many kills of each)">Time share</th>
            <th>HP lost/h</th>
            <th>Max hit</th>
            <th>Deaths/h</th>
          </tr>
        </thead>
        <tbody>
          {l.enemies.map((e) => (
            <tr key={e.enemy.id} className={e.locked ? "calc-row--locked" : undefined} title={e.locked ? `${e.locked}; the master still gives it` : undefined}>
              <td>
                <span className="calc-name">
                  <ItemIcon icon={e.enemy.icon} name={e.enemy.name} size={18} /> {e.enemy.name}
                  <span className="csim-train-level">{e.combatLevel}</span>
                </span>
              </td>
              <td>{e.area}</td>
              <td>{c ? rate(e.killsPerHour) : "–"}</td>
              <td>{c && time > 0 && e.killsPerHour > 0 ? `${Math.round(100 / e.killsPerHour / time)}%` : "–"}</td>
              <td>{c ? k(e.damageTakenPerHour) : "–"}</td>
              <td>{c ? k(e.maxHit) : "–"}</td>
              <td className={e.deathsPerHour > 0 ? "risk-text--deadly" : undefined}>{c ? (e.deathsPerHour > 0 ? e.deathsPerHour.toFixed(2) : "0") : "–"}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
