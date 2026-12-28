import { useEffect, useState } from "react";
import { api } from "../api/client";
import type { GameQueueState } from "../api/types";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { clock } from "../lib/clock";
import { formatHours } from "../lib/format";
import { FoodWarning } from "./FoodWarning";

/** How often it asks how the queue is doing. */
const LOOK_MS = 5000;
const HOUR = 3_600_000;

/** One line: a goal's steps together, or a step that's no goal's. from: about when it starts, as far as that can be said. */
interface Row {
  name: string;
  sub: string;
  hours: number;
  from?: number;
  state: "done" | "short" | "now" | "later";
  share: number;
}

type Step = NonNullable<GameQueueState["list"]>["steps"][number];

/** The list sent last by goal, with what is done and about when the rest starts. */
function rowsOf(steps: Step[], at: number, share: number, ended: (string | null)[], missing: Record<string, string>, began: number | undefined): Row[] {
  const groups: { first: number; steps: Step[] }[] = [];
  steps.forEach((s, i) => {
    const last = groups[groups.length - 1];
    if (last && s.goal && last.steps[0].goal === s.goal) last.steps.push(s);
    else groups.push({ first: i, steps: [s] });
  });
  let time = began;
  return groups.map(({ first, steps: own }) => {
    const end = first + own.length;
    // Its last step can be over without the goal being there: the game has the last word.
    const why = ended[end - 1] ?? (own[0].goal ? missing[own[0].goal] : undefined);
    const state = end <= at ? (why ? "short" : "done") : first <= at ? "now" : "later";
    const now = own[at - first] ?? own[0];
    const left = own.reduce((h, s, i) => h + (first + i < at ? 0 : first + i === at ? s.hours * (1 - share) : s.hours), 0);
    const from = state === "later" ? time : undefined;
    // Slayer tasks differ in length, and what comes when it's done has no end: after those, nobody knows when.
    if (state === "now" || state === "later") time = time !== undefined && own.every((s) => s.hours > 0) ? time + left * HOUR : undefined;
    const name = own[0].goal ?? own[0].name;
    const sub =
      state === "short"
        ? (why ?? "")
        : state === "done"
          ? ""
          : own[0].goal
            ? state === "now"
              ? `${now.name}, ${now.until ?? ""}${own.length > 1 ? ` (step ${at - first + 1} of ${own.length})` : ""}`
              : own.length > 1
                ? `${own.length} steps, first ${now.name}`
                : `${now.name}, ${now.until ?? ""}`
            : (now.until ?? "");
    return { name, sub, hours: left, from, state, share: state === "now" ? share : 0 };
  });
}

/** What the queue in the game is doing and everything that comes after it, on the Planner's first page. Nothing when there's no list. */
export function InGameNow() {
  const [queue, setQueue] = useState<GameQueueState>();
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    let gone = false;
    const look = () =>
      api
        .gameQueue()
        .then((q) => {
          if (gone) return;
          setQueue(q);
          setNow(Date.now());
        })
        .catch(() => undefined);
    void look();
    const timer = setInterval(look, LOOK_MS);
    return () => {
      gone = true;
      clearInterval(timer);
    };
  }, []);
  const { doing, list } = queue ?? {};
  const { version } = useGameData();
  // Looked at again when the save or the step changes: what's in the bank then.
  const food = useFetch(list && doing ? () => api.queueFoodLeft() : null, `queue-food-left|${version}|${list?.steps.length}|${doing?.at}|${doing?.taken}`);
  if (!queue || !(queue.state === "on" || queue.state === "older") || !doing || !list || list.steps.length === 0) return null;
  const waiting = !doing.taken;
  if (!waiting && doing.state !== "running" && doing.state !== "paused") return null;
  const paused = !waiting && doing.state === "paused";
  const closed = !waiting && !paused && !queue.playing;
  // Waiting: nothing of it has begun.
  const at = waiting ? -1 : doing.at;
  // Closed, the game works out the time away when it opens: it goes on from when it was closed.
  const began = waiting || paused ? undefined : closed ? Date.parse(doing.written) : now;
  const when = (time: number) => clock((time - now) / HOUR, now);
  const rows = rowsOf(list.steps, at, waiting ? 0 : doing.share, waiting ? [] : (doing.ended ?? []), waiting ? {} : (list.short ?? {}), began);
  const label = waiting ? "Waiting for your game to open" : paused ? "Paused in your game" : closed ? "In your game, while it's closed" : "▶ Running in your game";
  return (
    <section className="planner-card game-now" data-help="planner.inGame" aria-label="In your game">
      <div className="planner-card-head">
        <h3>{label}</h3>
        <span className="planner-hint">
          {waiting
            ? "It starts by itself."
            : paused
              ? "Press Start on the box in the game to go on."
              : closed
                ? `As it was at ${when(began!)}. The time away counts when you open the game.`
                : "Change it with a Run in game button."}
        </span>
      </div>
      {list.tookOff ? (
        <p className="queue-list-why" role="alert">
          {`You took off ${list.tookOff.join(", ")} since you sent this list. ${list.putsBack ? "The queue puts it back on for the fights" : "The queue in your game leaves the fights out because of that"}. To fight in what you have on now, open Run it all in game and press Replace the list.`}
        </p>
      ) : null}
      <FoodWarning short={food.value} />
      <ol className="game-now-list">
        {rows.map((r, i) => (
          <li key={i} className={`is-${r.state}`}>
            <span className="game-now-mark" aria-hidden="true">
              {r.state === "done" ? "✓" : r.state === "short" ? "!" : r.state === "now" ? "▶" : i + 1}
            </span>
            <span className="game-now-main">
              <b>{r.name}</b> {r.sub ? <span className="planner-hint">{r.sub}</span> : null}
              {r.state === "now" && r.share > 0 ? (
                <span className="planner-tab-track" role="img" aria-label={`${Math.floor(r.share * 100)}% of this step done`}>
                  <span style={{ width: `${(r.share * 100).toFixed(1)}%`, background: "var(--accent-strong)" }} />
                </span>
              ) : null}
            </span>
            <span className="planner-hint">{r.from !== undefined ? `from about ${when(r.from)}` : r.state === "now" ? "now" : ""}</span>
            <span className="plan-todo-time">{r.state !== "done" && r.state !== "short" && r.hours > 0 ? formatHours(r.hours) : ""}</span>
          </li>
        ))}
      </ol>
    </section>
  );
}
