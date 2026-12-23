import { api } from "../api/client";
import type { GearItem, GearSlot } from "../api/types";
import { useFetch } from "../data/useFetch";
import { formatChance, formatNumber } from "../lib/format";
import { ObjectRefChip } from "./ObjectRefChip";

/** Below a skill's toolbelt: every item for each slot, what it does and where to get it. */
export function GearSources({ skill }: { skill: string }) {
  const gear = useFetch(() => api.calcGear(skill), `gear@${skill}`);
  if (!gear.value) return <p className="empty-inline">{gear.error ?? "Looking up where to get everything…"}</p>;
  return (
    <div className="gear-sources" data-help="calc.gearSources">
      <h3 className="next-heading">Where to get each piece</h3>
      {gear.value.map((s) => (
        <Slot key={s.id} s={s} />
      ))}
    </div>
  );
}

function Slot({ s }: { s: GearSlot }) {
  const locked = s.locked ? <span className="live-sub"> opens with {s.locked}</span> : null;
  if (s.sameAs)
    return (
      <p className="next-line">
        <strong>{s.name}</strong>
        {locked}: the same items as {s.sameAs}.
      </p>
    );
  return (
    <details className="gear-slot">
      <summary>
        {s.name} <span className="live-sub">{s.items.length} {s.items.length === 1 ? "item" : "items"}</span>
        {locked}
      </summary>
      {s.items.map((i) => (
        <Item key={i.item.id} i={i} />
      ))}
    </details>
  );
}

function Item({ i }: { i: GearItem }) {
  return (
    <div className="gear-item">
      <div>
        <ObjectRefChip objectRef={i.item} />
        {i.worn ? <span className="chip chip--good">equipped</span> : i.owned > 0 ? <span className="chip chip--good">{formatNumber(i.owned)} in bank</span> : null}
        {i.requirement ? <span className="live-sub"> needs {i.requirement}</span> : null}
      </div>
      {i.effects.length > 0 ? <p className="live-sub">{i.effects.join(", ")}{i.usedUp ? " (gets used up)" : ""}</p> : null}
      {i.sources.length === 0 ? <p className="live-sub">The game data doesn't say where this comes from.</p> : null}
      {i.sources.map((s) => (
        <p key={`${s.from.type}|${s.from.id}`} className="gear-source">
          <ObjectRefChip objectRef={s.from} />
          {s.skill ? <span className="live-sub">{s.skill.name}</span> : null}
          {s.chance !== undefined && s.chance < 1 ? <span className="live-sub">{formatChance(s.chance)}</span> : null}
          {s.perHour !== undefined ? <span className="live-sub">{s.perHour >= 1 ? `${formatNumber(Math.round(s.perHour))} an hour` : `one every ${(1 / s.perHour).toFixed(1)} h`}</span> : null}
          {!s.available ? <span className="chip chip--warn">locked{s.needs ? `: ${s.needs}` : ""}</span> : null}
          {s.deadly ? <span className="risk risk--deadly">Can kill you</span> : null}
        </p>
      ))}
      {i.moreSources > 0 ? <p className="live-sub">{i.moreSources} more on its Item detail page.</p> : null}
    </div>
  );
}
