import { useState } from "react";
import { api } from "../api/client";
import type { GameQueueState } from "../api/types";
import { useGameData } from "../data/GameDataContext";
import { inGameOf, type Row } from "../data/inGame";
import { timeUp } from "../data/queueList";
import { useFetch } from "../data/useFetch";
import { clock } from "../lib/clock";
import { formatHours, formatNumber } from "../lib/format";
import { ItemIcon } from "./ItemIcon";

const HOUR = 3_600_000;
/** Less than this isn't worth a report. */
const LEAST = 1;
const many = (n: number, one: string, more = `${one}s`) => `${formatNumber(n)} ${n === 1 ? one : more}`;

/** What happened since the list was sent, or since you last read this: what got done and when, levels, new items, and what was left out and why. */
export function MorningReport({ queue, now, canSend, onSend }: { queue?: GameQueueState; now: number; canSend: boolean; onSend: () => void }) {
  const { version } = useGameData();
  const [read, setRead] = useState(0);
  const found = useFetch(() => api.report(), `report|${version}|${queue?.doing?.at ?? ""}|${read}`);
  const r = found.value;
  if (!r || !queue) return null;
  const since = Date.parse(r.since);
  const hours = (Date.parse(r.until) - since) / HOUR;
  const there = queue.doing?.taken ? inGameOf(queue, now) : undefined;
  // An older queue in the game doesn't say when.
  const ended = (there?.rows ?? []).filter((x) => (x.state === "done" || x.state === "short") && (x.at === undefined || x.at >= since));
  const done = ended.filter((x) => x.state === "done");
  const left = ended.filter((x) => x.state === "short");
  const levels = r.levels.filter((l) => l.to > l.from);
  const gained = levels.reduce((n, l) => n + l.to - l.from, 0);
  if (hours < LEAST || (ended.length === 0 && r.levels.length === 0 && r.found.length === 0)) return null;
  const when = (time: number) => clock((time - now) / HOUR, now);
  const doing = there?.rows.find((x) => x.state === "now");
  const over = queue.doing?.state === "done";
  const sum = [
    done.length ? `${many(done.length, "thing")} done` : "",
    left.length ? `${formatNumber(left.length)} not finished` : "",
    gained ? many(gained, "level") : "",
    r.found.length ? many(r.found.length, "new item") : "",
  ].filter(Boolean);
  const line = (x: Row) => (
    <li key={`${x.group}${x.name}${x.at}`} className={`is-${x.state}`}>
      <span className="game-now-mark" aria-hidden="true">
        {x.state === "done" ? "✓" : "!"}
      </span>
      <span>
        <b>{x.name}</b> {x.state === "short" ? <span className="queue-list-why">{x.sub}</span> : null}
      </span>
      <span className="planner-hint">{x.at !== undefined ? when(x.at) : ""}</span>
    </li>
  );
  return (
    <section className="planner-card plan-report" data-help="planner.report" aria-label="While you were away">
      <div className="planner-card-head">
        <h3>Since {when(since)}</h3>
        <span className="planner-hint">{sum.length ? `${sum.join(", ")}.` : `About ${formatHours(hours)} of play.`}</span>
        <span className="plan-list-acts">
          {canSend && (left.length > 0 || over) ? (
            <button type="button" className="btn btn--primary btn--small" onClick={onSend}>
              Send what's left again
            </button>
          ) : null}
          <button type="button" className="btn btn--ghost btn--small" title="Put it away. The next one starts from now." onClick={() => void api.reportSeen().then(() => setRead((n) => n + 1))}>
            Got it
          </button>
        </span>
      </div>
      {ended.length ? <ol className="plan-report-list">{[...left, ...done].map(line)}</ol> : null}
      {left.some((x) => /out of/.test(x.sub) && !timeUp(x.sub)) ? <p className="planner-hint">What ran out is made first when you send it again.</p> : null}
      {doing ? (
        <p>
          <b>Now:</b> {doing.name}
          {doing.sub ? <span className="planner-hint"> {doing.sub}</span> : null}
          {doing.hours > 0 && there!.going === "running" ? <span className="planner-hint">, done about {clock(doing.hours, now)}</span> : null}
        </p>
      ) : null}
      {levels.length ? (
        <p>
          <b>Levels:</b> {levels.map((l) => `${l.skill.name} ${l.from} to ${l.to}`).join(", ")}
        </p>
      ) : null}
      {r.found.length ? (
        <p className="plan-report-items">
          <b>New:</b>
          {r.found.slice(0, 12).map((i) => (
            <span key={i.id}>
              <ItemIcon icon={i.icon} name={i.name} size={20} /> {i.name}
            </span>
          ))}
          {r.found.length > 12 ? <span>and {r.found.length - 12} more</span> : null}
        </p>
      ) : null}
      {r.gains.length ? (
        <p className="plan-report-items">
          <b>More in your bank:</b>
          {r.gains.slice(0, 6).map((g) => (
            <span key={g.item.id}>
              <ItemIcon icon={g.item.icon} name={g.item.name} size={20} /> +{formatNumber(g.quantity)} {g.item.name}
            </span>
          ))}
        </p>
      ) : null}
    </section>
  );
}
