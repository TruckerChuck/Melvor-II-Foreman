import type { Drop } from "../api/types";
import { formatChance, formatNumber } from "../lib/format";
import { ObjectRefChip } from "./ObjectRefChip";

/** Items found out of the items there are to find, each counted once; undefined when the save can't say (no save, only currency). */
export function countFound(drops: Drop[]): { found: number; total: number } | undefined {
  const items = new Map(drops.filter((d) => d.found !== undefined).map((d) => [d.ref.id, d.found === true]));
  return items.size === 0 ? undefined : { found: [...items.values()].filter(Boolean).length, total: items.size };
}

/**
 * Items with amount and odds, what the save has already found ticked off. `perLabel` names the event ("kill", "opening"); with `average`, an
 * extra column shows the expected amount per event (average amount × chance).
 */
export function DropTable({ drops, onOpenItem, average = false, perLabel = "kill" }: {
  drops: Drop[];
  onOpenItem: (id: string) => void;
  average?: boolean;
  perLabel?: string;
}) {
  const marks = drops.some((d) => d.found !== undefined);
  return (
    <table className="drop-table">
      <thead>
        <tr>
          <th>Item</th>
          <th>Amount</th>
          <th>Chance</th>
          <th>1 in</th>
          {average ? <th>Avg per {perLabel}</th> : null}
          {marks ? <th className="drop-found">Found</th> : null}
        </tr>
      </thead>
      <tbody>
        {drops.map((d, i) => {
          const always = d.fixed || d.chance === undefined;
          const mid = d.min === undefined ? 1 : d.max !== undefined ? (d.min + d.max) / 2 : d.min;
          const avg = mid * (always ? 1 : (d.chance ?? 0));
          return (
            <tr
              key={`${d.ref.id}-${i}`}
              className={["drop-row", d.ref.type === "Item" ? "drop-row--link" : "", d.found === false ? "drop-row--missing" : ""].filter(Boolean).join(" ")}
              onClick={() => d.ref.type === "Item" && onOpenItem(d.ref.id)}
            >
              <td>
                <ObjectRefChip objectRef={d.ref} />
              </td>
              <td>
                {d.min === undefined ? "1" : formatNumber(d.min)}
                {d.max !== undefined && d.max !== d.min ? `–${formatNumber(d.max)}` : ""}
              </td>
              <td>{always ? "Always" : formatChance(d.chance ?? 0)}</td>
              <td>{always || (d.chance ?? 0) <= 0 ? "—" : formatNumber(Math.round(1 / (d.chance ?? 1)))}</td>
              {average ? <td>{avg >= 10 ? formatNumber(Math.round(avg)) : avg.toFixed(2)}</td> : null}
              {marks ? (
                <td className="drop-found">
                  {d.found === true ? <span className="found-mark">✓ Got it</span> : d.found === false ? <span className="chip chip--warn">Not yet</span> : null}
                </td>
              ) : null}
            </tr>
          );
        })}
      </tbody>
    </table>
  );
}
