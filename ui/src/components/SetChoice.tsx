import type { QueueFight } from "../api/types";
import { changes, type MasterSets, type Wear } from "../data/slayerSets";
import { formatNumber } from "../lib/format";
import { Select } from "./Select";

const list = (names: string[]) => (names.length > 1 ? `${names.slice(0, -1).join(", ")} and ${names[names.length - 1]}` : (names[0] ?? ""));

/** What to wear for a master's tasks: the best you own for each monster, your best single set for all of them, or what you have on. */
export function SetChoice({ master, name, sets, can }: { master: string; name: string; sets: MasterSets; can: { dress: boolean; swap: boolean } }) {
  const s = sets.sets.get(master);
  if (!s) return sets.looking ? <span className="live-sub">Looking for your best set for {name}…</span> : null;
  const food = s.food?.name ?? "food";
  const rates = (f: QueueFight) => `${formatNumber(Math.round(f.killsPerHour))} kills, ${formatNumber(Math.round(f.foodPerHour))} ${food} an hour`;
  if (can.dress && can.swap && s.each && s.tasks)
    return (
      <span className="queue-set" data-help="queue.set">
        <Select className="select" aria-label={`${name}: what to wear`} value={sets.wear(master)} onChange={(v) => sets.setWear(master, v as Wear)}>
          <option value="best">{`Change gear for each monster: ${rates(s.each)}`}</option>
          <option value="worn">{`Keep on what you wear: ${rates(s.worn)}`}</option>
        </Select>
        {sets.wear(master) === "best" ? (
          <details className="queue-list-steps">
            <summary>What it wears for each</summary>
            <ul>
              {s.tasks.map((t) => (
                <li key={t.enemy.id}>
                  {t.enemy.name}: {t.set ? list([...changes(s.wornSet, t.set).on, ...(t.set.stanceName && t.set.stance !== s.wornSet.stance ? [`style ${t.set.stanceName}`] : [])]) : "what you're wearing"}{" "}
                  <span className="live-sub">
                    {formatNumber(Math.round(t.killsPerHour))} kills an hour{t.set ? `, not ${formatNumber(Math.round(t.wornKillsPerHour))}` : ""}
                  </span>
                </li>
              ))}
            </ul>
          </details>
        ) : null}
      </span>
    );
  if (!s.best || !s.bestSet) return <span className="live-sub">{s.tasks && can.dress ? `No single set is better than what you wear for all of ${name}'s tasks. If another one is better for the task you have now, that goes on for it.` : `What you're wearing is about the best you own for ${name}'s tasks.`}</span>;
  const { on, off } = changes(s.wornSet, s.bestSet);
  const style = [s.bestSet.stanceName && s.bestSet.stance !== s.wornSet.stance ? `style ${s.bestSet.stanceName}` : "", s.bestSet.spellName && s.bestSet.spell !== s.wornSet.spell ? `spell ${s.bestSet.spellName}` : ""].filter(Boolean);
  const what = `${list(on)}${off.length ? ` instead of ${list(off)}` : ""}${style.length ? `${on.length ? ", " : ""}${style.join(", ")}` : ""}`;
  if (!can.dress)
    return (
      <span className="live-sub" data-help="queue.set">
        Your best set for {name} does {rates(s.best)}, instead of {rates(s.worn)}: {what}. Put it on yourself before you send this, or update the queue in your game (close the game first) and it does that for you.
      </span>
    );
  return (
    <span className="queue-set" data-help="queue.set">
      <Select className="select" aria-label={`${name}: what to wear`} value={sets.wear(master)} onChange={(v) => sets.setWear(master, v as Wear)}>
        <option value="best">{`Wear your best set: ${rates(s.best)}`}</option>
        <option value="worn">{`Keep on what you wear: ${rates(s.worn)}`}</option>
      </Select>
      {sets.wear(master) === "best" ? <span className="live-sub">Puts on {what}.</span> : null}
    </span>
  );
}
