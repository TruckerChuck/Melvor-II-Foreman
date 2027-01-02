import type { QueueShort, QueueStock } from "../api/types";
import { formatHours, formatNumber } from "../lib/format";
import { Select } from "./Select";

const n = (x: number) => formatNumber(Math.round(x));

/** What the fights of a list run out of, and how much of it is made before they begin. Nothing when there's enough. */
export function StockFirst({ stock, hours, can, byHand, onHours }: { stock?: QueueStock; hours: number; can: (s: QueueShort) => boolean; byHand: string[]; onHours: (hours: number) => void }) {
  if (!stock || stock.short.length === 0) return null;
  const made = stock.short.filter((s) => !s.cannot && can(s));
  const left = stock.short.filter((s) => !made.includes(s));
  return (
    <div className="queue-hand queue-stock" data-help="queue.stock">
      <label className="queue-row">
        <span>When food, arrows or runes run out</span>
        <Select className="select" aria-label="What to make before the fights" value={String(hours)} onChange={(v) => onHours(Number(v))}>
          <option value="0">make just enough first</option>
          {[4, 8, 12, 24].map((h) => (
            <option key={h} value={String(h)}>{`make ${h} hours' worth first`}</option>
          ))}
          <option value="-1">make nothing, and stop there</option>
        </Select>
      </label>
      {hours >= 0 && made.length > 0 ? (
        <ul className="queue-foes">
          {made.map((s) => (
            <li key={s.item.id}>
              {s.item.name}: you have {n(s.have)} and the fights use about {n(s.need)}{s.have > s.need ? ", or a lot more when a drop takes longer than usual" : ""}. The queue makes {n(s.make)} more first, enough for {formatHours(s.lasts)} of them.
              {s.other
                ? s.other.fromBank && s.other.hours <= 0
                  ? ` You already have ${n(s.other.count)} ${s.other.item.name}, which heal as much: pick it for fights in the game to use that.`
                  : ` ${s.other.fromBank ? `Your bank has or can cook ${n(s.other.count)} ${s.other.item.name} instead` : `${s.other.item.name} is quicker to catch and cook`} (about ${formatHours(s.other.hours)}): pick it for fights in the game to use that.`
                : ""}
            </li>
          ))}
        </ul>
      ) : null}
      {left.map((s) => (
        <p key={s.item.id}>
          {s.item.name}: you have {n(s.have)} and the fights use about {n(s.need)}{s.have > s.need ? ", or a lot more when a drop takes longer than usual" : ""}. {s.cannot ? `${s.cannot}.` : "Put more of it on yourself: the queue in your game can't fill up what you're wearing."}
          {s.other ? ` ${s.other.item.name} would do: pick it for fights in the game.` : ""}
        </p>
      ))}
      {hours >= 0 && byHand.length > 0 ? <p>For that, do these yourself first: {byHand.join(", ")}.</p> : null}
    </div>
  );
}
