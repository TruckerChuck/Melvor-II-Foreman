import { useState } from "react";
import { api } from "../api/client";
import type { GameQueueState } from "../api/types";
import { inGameOf, type Going } from "../data/inGame";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { clock } from "../lib/clock";
import { formatHours } from "../lib/format";
import { FoodWarning } from "./FoodWarning";

const HOUR = 3_600_000;
export const GOING: Record<Going, string> = { waiting: "Waiting for your game to open", paused: "Paused in your game", closed: "In your game, while it's closed", running: "▶ Running in your game" };

/** What to know about how it stands. began: when the game was closed. */
export function goingNote(going: Going, began: number | undefined, when: (time: number) => string): string {
  return going === "waiting"
    ? "It starts by itself."
    : going === "paused"
      ? "Press Start on the box in the game to go on."
      : going === "closed"
        ? `As it was at ${when(began!)}. The time away counts when you open the game.`
        : "";
}

/** What can go wrong with the list in the game: gear you took off since, and food that won't last. */
export function GameWarnings({ queue }: { queue: GameQueueState }) {
  const { version } = useGameData();
  const { doing, list } = queue;
  const going = !!doing && (!doing.taken || doing.state === "running" || doing.state === "paused");
  // Looked at again when the save or the step changes: what's in the bank then.
  const food = useFetch(list && going ? () => api.queueFoodLeft() : null, `queue-food-left|${!!list && going}|${version}|${list?.steps.length}|${doing?.at}|${doing?.taken}`);
  if (!list || !going) return null;
  return (
    <>
      {list.tookOff ? (
        <p className="queue-list-why" role="alert">
          {`You took off ${list.tookOff.join(", ")} since you sent this list. ${list.putsBack ? "The queue puts it back on for the fights" : "The queue in your game leaves the fights out because of that"}. To fight in what you have on now, send the list again.`}
        </p>
      ) : null}
      <FoodWarning short={food.value} />
    </>
  );
}

/** Takes the list out of the game. Yours here stays. */
export function ClearGame({ onDone }: { onDone: (q: GameQueueState) => void }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();
  return (
    <>
      <button
        type="button"
        className="btn btn--ghost btn--small"
        data-help="planner.clearGame"
        title="Your character stops with it. The list here stays."
        disabled={busy}
        onClick={() => {
          setBusy(true);
          api
            .queueClear()
            .then(onDone)
            .catch((e: unknown) => setError(e instanceof Error ? e.message : "That didn't work."))
            .finally(() => setBusy(false));
        }}
      >
        Clear it in the game
      </button>
      {error ? <span className="queue-error">{error}</span> : null}
    </>
  );
}

/** A list in the game that isn't the Planner's: one goal, or a fight, sent by itself. Nothing when there's none. */
export function InGameNow({ queue, now, onQueue }: { queue: GameQueueState; now: number; onQueue: (q: GameQueueState) => void }) {
  const there = inGameOf(queue, now);
  if (!there || queue.doing?.state === "done") return null;
  const when = (time: number) => clock((time - now) / HOUR, now);
  return (
    <section className="planner-card game-now" data-help="planner.inGame" aria-label="In your game">
      <div className="planner-card-head">
        <h3>{GOING[there.going]}</h3>
        <span className="planner-hint">{goingNote(there.going, there.began, when)} Sending your list takes its place.</span>
        <ClearGame onDone={onQueue} />
      </div>
      <GameWarnings queue={queue} />
      <ol className="game-now-list">
        {there.rows.map((r, i) => (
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
