import type { QueueStep, QueueStepTools } from "../api/types";
import { putsOn, type ToolChoice } from "../data/useTools";
import { formatHours } from "../lib/format";
import { Select } from "./Select";

/** What goes on the toolbelts for a list, and how much that saves. */
export function ToolsFirst({ steps, found, choice, saves, looking, error, can, onPick }: { steps: QueueStep[]; found: QueueStepTools[]; choice: ToolChoice; saves: number; looking: boolean; error?: string; can: boolean; onPick: (c: ToolChoice) => void }) {
  if (!can || !steps.some((s) => !s.fight)) return null;
  const puts = putsOn(steps, found);
  const lines = steps.flatMap((s, i) => (puts[i] ? [{ name: s.name, what: puts[i], gone: found.find((f) => f.index === i)?.new.find((n) => n.lasts !== undefined) }] : []));
  return (
    <div className="queue-set" data-help="queue.tools">
      <label className="queue-row">
        <span>Tools and potions</span>
        <Select className="select" aria-label="Tools and potions" value={choice} onChange={(v) => onPick(v as ToolChoice)}>
          <option value="all">Put my best ones on for every job</option>
          <option value="tools">Only tools, no potions</option>
          <option value="off">Leave them as they are</option>
        </Select>
      </label>
      {looking ? <p className="live-sub">Looking for the best ones in your bank…</p> : null}
      {error ? <p className="queue-error">Your best tools couldn't be worked out, so they stay as they are: {error}</p> : null}
      {!looking && !error && choice !== "off" ? (
        lines.length === 0 ? (
          <p className="live-sub">You have the best ones on already.</p>
        ) : (
          <>
            <ul className="queue-foes">
              {lines.map((l, i) => (
                <li key={i}>
                  <span>
                    {l.what} <span className="live-sub">for {l.name}{l.gone ? `, lasts about ${formatHours(l.gone.lasts!)}` : ""}</span>
                  </span>
                </li>
              ))}
            </ul>
            {saves >= 0.05 ? <p className="live-sub">That saves about {formatHours(saves)}.</p> : null}
          </>
        )
      ) : null}
    </div>
  );
}
