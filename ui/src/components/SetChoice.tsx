import type { QueueFight } from "../api/types";
import { changes, type MasterSets, type Wear } from "../data/slayerSets";
import { formatNumber } from "../lib/format";
import { Select } from "./Select";

const list = (names: string[]) => (names.length > 1 ? `${names.slice(0, -1).join(", ")} and ${names[names.length - 1]}` : (names[0] ?? ""));

/** What to wear for a master's tasks: your best single set for all of them, or what you have on. */
export function SetChoice({ master, name, sets, canDress }: { master: string; name: string; sets: MasterSets; canDress: boolean }) {
  const s = sets.sets.get(master);
  if (!s) return sets.looking ? <span className="live-sub">Looking for your best set for {name}…</span> : null;
  if (!s.best || !s.bestSet) return <span className="live-sub">What you're wearing is about the best you own for {name}'s tasks.</span>;
  const food = s.food?.name ?? "food";
  const rates = (f: QueueFight) => `${formatNumber(Math.round(f.killsPerHour))} kills, ${formatNumber(Math.round(f.foodPerHour))} ${food} an hour`;
  const { on, off } = changes(s.wornSet, s.bestSet);
  const style = [s.bestSet.stanceName && s.bestSet.stance !== s.wornSet.stance ? `style ${s.bestSet.stanceName}` : "", s.bestSet.spellName && s.bestSet.spell !== s.wornSet.spell ? `spell ${s.bestSet.spellName}` : ""].filter(Boolean);
  const what = `${list(on)}${off.length ? ` instead of ${list(off)}` : ""}${style.length ? `${on.length ? ", " : ""}${style.join(", ")}` : ""}`;
  if (!canDress)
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
