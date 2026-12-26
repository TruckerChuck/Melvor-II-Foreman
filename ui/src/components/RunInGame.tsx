import { useEffect, useMemo, useState } from "react";
import { api } from "../api/client";
import type { GameQueueState, PlanGoal, PlanStep } from "../api/types";
import { gameQueue } from "../data/gameQueue";
import { formatHours } from "../lib/format";

/** How often the open window asks how the queue is doing. */
const POLL_MS = 2000;

const WHY_OFF: Partial<Record<GameQueueState["state"], string>> = {
  updated: "The game was updated, so the queue turned itself off. Turning it on again checks it against the new version first.",
  old: "This version of the app brings a newer queue. Close the game, then update it.",
  other: "Another mod loader is in your game folder. Only one can start the game, so take that one out first.",
  missing: "The game's files aren't where they should be. Check the game folder under Paths.",
  unsupported: "The game folder wasn't found. Set it under Paths.",
};

/** "Run in game" for a goal: what the queue will do, and turning the queue on the first time. */
export function RunInGame({ title, roots, goals }: { title: string; roots: PlanStep[]; goals: PlanGoal[] }) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <button type="button" className="btn btn--primary" data-help="planner.runInGame" disabled={roots.length === 0} onClick={() => setOpen(true)}>
        Run in game
      </button>
      {open ? <QueueDialog title={title} roots={roots} goals={goals} onClose={() => setOpen(false)} /> : null}
    </>
  );
}

function QueueDialog({ title, roots, goals, onClose }: { title: string; roots: PlanStep[]; goals: PlanGoal[]; onClose: () => void }) {
  const plan = useMemo(() => gameQueue(roots, goals), [roots, goals]);
  const [queue, setQueue] = useState<GameQueueState>();
  const [busy, setBusy] = useState(false);
  const [sent, setSent] = useState(false);
  const [error, setError] = useState<string>();
  useEffect(() => {
    let gone = false;
    const look = () =>
      api
        .gameQueue()
        .then((q) => !gone && setQueue(q))
        .catch((e: unknown) => !gone && setError(e instanceof Error ? e.message : "The app didn't answer."));
    void look();
    const timer = setInterval(look, POLL_MS);
    const key = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", key);
    return () => {
      gone = true;
      clearInterval(timer);
      window.removeEventListener("keydown", key);
    };
  }, [onClose]);
  const act = (run: () => Promise<GameQueueState>, then?: () => void) => {
    setBusy(true);
    setError(undefined);
    run()
      .then((q) => (setQueue(q), then?.()))
      .catch((e: unknown) => setError(e instanceof Error ? e.message : "That didn't work."))
      .finally(() => setBusy(false));
  };
  const state = queue?.state;
  const on = state === "on";
  const canTurnOn = state === "off" || state === "updated" || state === "old";
  const hours = plan.steps.reduce((h, s) => h + s.hours, 0);
  return (
    <div className="modal-backdrop" onMouseDown={onClose}>
      <div className="modal queue-modal" role="dialog" aria-modal="true" aria-labelledby="queue-title" onMouseDown={(e) => e.stopPropagation()}>
        <header className="modal-head">
          <h2 className="panel-title" id="queue-title">
            Run in game: {title}
          </h2>
          <button type="button" className="modal-close" aria-label="Close" onClick={onClose}>
            ✕
          </button>
        </header>
        <div className="modal-body">
          {canTurnOn ? (
            <div className="queue-off">
              <p>
                {WHY_OFF[state] ??
                  "The game has no queue of its own, so this adds a small one that runs inside it and does these steps for you, also while the game is closed."}
              </p>
              <p className="live-sub">
                It adds one file and one folder to your game folder and changes none of the game's own files. It never goes online. It's not made or approved by the
                Melvor team, so keep a copy of your save.
              </p>
            </div>
          ) : state && !on ? (
            <p>{WHY_OFF[state]}</p>
          ) : null}
          {plan.byHand.length > 0 ? (
            <p className="queue-hand">
              <strong>Do these yourself first:</strong> {plan.byHand.join(", ")}.
            </p>
          ) : null}
          {plan.steps.length > 0 ? (
            <ol className="queue-steps">
              {plan.steps.map((s, i) => (
                <li key={i}>
                  <span>
                    {s.name} <span className="live-sub">{s.until}</span>
                  </span>
                  <span className="route-time">{formatHours(s.hours)}</span>
                </li>
              ))}
            </ol>
          ) : (
            <p className="empty-inline">Nothing in this goal is something the queue can do: fights, farming and shopping stay with you.</p>
          )}
          {plan.steps.length > 0 ? (
            <p className="live-sub">
              About {formatHours(hours)}. If a step runs a little short of materials, it goes back for more. When it's all done it keeps doing the last step.
            </p>
          ) : null}
          {sent ? (
            <p className="queue-sent" role="status">
              {queue?.playing ? "Sent. It's running in the game now." : "Sent. It starts as soon as you open the game (restart it once if it's open)."}
            </p>
          ) : null}
          {on && queue?.doing?.taken && queue.doing.state !== "idle" ? <Doing doing={queue.doing} /> : null}
          {error ? (
            <p className="queue-error" role="alert">
              {error}
            </p>
          ) : null}
        </div>
        <footer className="update-modal-actions">
          {on || state === "updated" || state === "old" ? (
            <button type="button" className="btn btn--ghost" data-help="planner.queueOff" disabled={busy} onClick={() => act(() => api.gameQueuePower(false), () => setSent(false))}>
              Take the queue out of the game
            </button>
          ) : null}
          {canTurnOn ? (
            <button type="button" className="btn btn--primary" disabled={busy} onClick={() => act(() => api.gameQueuePower(true))}>
              {busy ? "Working…" : state === "old" ? "Update the queue" : "Add the queue to the game"}
            </button>
          ) : null}
          {on ? (
            <button
              type="button"
              className="btn btn--primary"
              disabled={busy || plan.steps.length === 0}
              onClick={() => act(() => api.gameQueueSend({ title, steps: plan.steps, keepGoing: true }), () => setSent(true))}
            >
              {sent ? "Send again" : "Start in game"}
            </button>
          ) : null}
        </footer>
      </div>
    </div>
  );
}

function Doing({ doing }: { doing: NonNullable<GameQueueState["doing"]> }) {
  const at = Math.min(doing.at + 1, doing.count);
  return (
    <p className="live-sub">
      In the game: {doing.title}, {doing.state === "done" ? "all done" : `step ${at} of ${doing.count}, ${Math.floor(doing.share * 100)}%`}
      {doing.state === "paused" ? ` (${doing.text.replace(/\.$/, "").toLowerCase() || "paused"})` : ""}.
    </p>
  );
}
