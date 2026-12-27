import { useEffect, useMemo, useState, type ReactNode } from "react";
import { api } from "../api/client";
import type { FightKind, GameQueueState, PlanGoal, PlanStep, QueueFight, QueueStep, QueueThen } from "../api/types";
import { useGameData } from "../data/GameDataContext";
import { fightsIn, gameQueue, loadThen, rowKey, saveThen, thenSteps, type Then } from "../data/gameQueue";
import { computePlan, usePlan } from "../data/planStore";
import { useFetch } from "../data/useFetch";
import { formatHours, formatNumber } from "../lib/format";
import { ItemIcon } from "./ItemIcon";
import { Select } from "./Select";

/** How often the open window asks how the queue is doing. */
const POLL_MS = 2000;
/** How old a plan can be, with a newer save there, before it is worked out again. */
const REPLAN_MS = 30_000;
/** What makes the most gold is ranked over a night. */
const NIGHT = 8;

const WHY_OFF: Partial<Record<GameQueueState["state"], string>> = {
  updated: "The game was updated, so the queue turned itself off. Turning it on again checks it against the new version first.",
  old: "This version of the app needs a newer queue. Close the game, then update it.",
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
      {open ? <GoalDialog title={title} roots={roots} goals={goals} onClose={() => setOpen(false)} /> : null}
    </>
  );
}

/**
 * The plan worked out again from the save as it is when the window opens, and every so often while it stays open. The Planner keeps the plan you
 * began with, to measure your progress against it, and the queue does whatever it is sent: with that one it would make again what you made since.
 */
function useFreshPlan(): { fresh: boolean; error?: string } {
  const { version } = useGameData();
  const plan = usePlan();
  const [opened] = useState(() => ({ at: Date.now(), version, upToDate: plan.computedVersion === version && (!plan.status || plan.status.finished) }));
  useEffect(() => {
    if (!opened.upToDate) void computePlan(opened.version);
  }, [opened]);
  const { computedAt, computedVersion, status } = plan;
  useEffect(() => {
    if (computedVersion !== version && status?.finished && Date.now() - (computedAt ?? 0) > REPLAN_MS) void computePlan(version);
  }, [version, computedAt, computedVersion, status]);
  const fresh = opened.upToDate || (plan.computedAt ?? 0) >= opened.at;
  return { fresh, error: fresh ? undefined : plan.error };
}

function GoalDialog({ title, roots, goals, onClose }: { title: string; roots: PlanStep[]; goals: PlanGoal[]; onClose: () => void }) {
  const { version } = useGameData();
  const { fresh, error } = useFreshPlan();
  if (!fresh)
    return (
      <QueueDialog title={title} steps={[]} onClose={onClose}>
        {error ? <p className="queue-error">The plan couldn't be worked out from your save: {error}</p> : <p className="live-sub">Working the plan out from what you have now…</p>}
      </QueueDialog>
    );
  return <FreshGoal title={title} roots={roots} goals={goals} version={version} onClose={onClose} />;
}

function FreshGoal({ title, roots, goals, version, onClose }: { title: string; roots: PlanStep[]; goals: PlanGoal[]; version: string; onClose: () => void }) {
  const fights = useMemo(() => [...new Set(fightsIn(roots))], [roots]);
  const key = `queue-check|${fights.join(",")}|${version}`;
  const checked = useFetch(fights.length ? () => api.queueCheck(fights.map((id) => ({ kind: "enemy", id }))) : null, key);
  const waiting = fights.length > 0 && !checked.value && !checked.error;
  const plan = useMemo(() => gameQueue(roots, goals, new Map((checked.value ?? []).map((f) => [f.id, f]))), [roots, goals, checked.value]);
  return (
    <QueueDialog title={title} steps={waiting ? [] : plan.steps} onClose={onClose}>
      {waiting ? <p className="live-sub">Checking the fights with the gear you're wearing…</p> : null}
      {!waiting && plan.byHand.length > 0 ? (
        <p className="queue-hand">
          <strong>Do these yourself first:</strong> {plan.byHand.join(", ")}.
        </p>
      ) : null}
      {!waiting && plan.steps.length === 0 ? (
        <p className="empty-inline">{roots.length === 0 ? "This goal is done already." : "Nothing left in this goal is something the queue can do: farming and shopping stay with you."}</p>
      ) : null}
    </QueueDialog>
  );
}

const WHAT: Record<FightKind, { many: string; one: string; about: string }> = {
  slayer: { many: "tasks", one: "task", about: "It does the tasks as they come." },
  dungeon: { many: "runs", one: "run", about: "It runs the dungeon again and again." },
  enemy: { many: "kills", one: "kill", about: "It fights the same monster again and again." },
};

/** "Run in game" for a fight: a Slayer master's tasks, a dungeon or a monster. */
export function FightInGame({ kind, id, name, small }: { kind: FightKind; id: string; name: string; small?: boolean }) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <button type="button" className={small ? "btn btn--small" : "btn"} data-help="queue.fight" onClick={() => setOpen(true)}>
        Run in game
      </button>
      {open ? <FightDialog kind={kind} id={id} name={name} onClose={() => setOpen(false)} /> : null}
    </>
  );
}

function FightDialog({ kind, id, name, onClose }: { kind: FightKind; id: string; name: string; onClose: () => void }) {
  const { version } = useGameData();
  const check = useFetch(() => api.queueCheck([{ kind, id }]), `queue-check|${kind}|${id}|${version}`);
  const fight = check.value?.[0];
  const [stop, setStop] = useState<"actions" | "level" | "out">("actions");
  const [many, setMany] = useState(kind === "slayer" ? "5" : kind === "dungeon" ? "20" : "100");
  const [level, setLevel] = useState("");
  const what = WHAT[kind];
  const amount = Math.floor(Number(stop === "level" ? level : many)) || 0;
  const steps: QueueStep[] =
    !fight?.ok || (stop !== "out" && amount <= 0)
      ? []
      : [
          {
            skill: "combat",
            fight: kind,
            row: id,
            name: kind === "slayer" ? `Slayer: ${name}` : name,
            stop,
            amount: stop === "out" ? 0 : amount,
            trains: stop === "level" ? "MelvorBase:Slayer" : undefined,
            hours: stop === "out" ? (fight.lastsHours ?? 0) : stop === "actions" ? hoursFor(fight, amount) : 0,
            until: stop === "out" ? "until food or ammo runs out" : stop === "level" ? `until Slayer level ${amount}` : `${formatNumber(amount)} ${amount === 1 ? what.one : what.many}`,
          },
        ];
  return (
    <QueueDialog title={kind === "slayer" ? `Slayer: ${name}` : name} steps={steps} fight onClose={onClose}>
      {!fight ? <p className="live-sub">{check.error ?? "Checking it with the gear you're wearing…"}</p> : <FightFacts fight={fight} about={what.about} />}
      {fight?.ok ? (
        <div className="queue-row">
          <span>Do</span>
          {stop === "actions" ? (
            <input className="input sim-number sim-number--small" type="number" min={1} aria-label={`How many ${what.many}`} value={many} onChange={(e) => setMany(e.target.value)} />
          ) : null}
          <Select className="select" aria-label="Until when" value={stop} onChange={(v) => setStop(v as typeof stop)}>
            <option value="actions">{what.many}</option>
            {kind === "slayer" ? <option value="level">tasks until Slayer level</option> : null}
            <option value="out">as many as food and ammo allow</option>
          </Select>
          {stop === "level" ? (
            <input className="input sim-number sim-number--small" type="number" min={2} aria-label="Slayer level" placeholder="50" value={level} onChange={(e) => setLevel(e.target.value)} />
          ) : null}
        </div>
      ) : null}
    </QueueDialog>
  );
}

/** About how long: the tasks' lengths differ, so for them it's only known when the save says how much of the one at hand is left. */
function hoursFor(f: QueueFight, amount: number): number {
  if (f.kind === "dungeon") return f.runsPerHour > 0 ? amount / f.runsPerHour : 0;
  return f.kind === "enemy" && f.killsPerHour > 0 ? amount / f.killsPerHour : 0;
}

function FightFacts({ fight: f, about }: { fight: QueueFight; about: string }) {
  if (!f.ok) return <p className="queue-hand">{f.why}.</p>;
  const risky = (f.foes ?? []).filter((x) => !x.ok);
  const per = (n: number, unit: string) => (n > 0 ? [`${formatNumber(Math.round(n))} ${unit}`] : []);
  return (
    <>
      <p>
        {about} {f.task ? `Your task now: ${f.taskLeft > 0 ? `${formatNumber(f.taskLeft)} more ` : ""}${f.task.name}.` : ""}
      </p>
      <p className="live-sub">
        About {[...per(f.runsPerHour, "runs"), ...per(f.killsPerHour, "kills"), ...per(f.slayerXpPerHour, "Slayer XP"), ...per(f.xpPerHour, "combat XP"), ...per(f.gpPerHour, "GP")].join(", ")} an hour. The hardest hit is {f.maxHit}; you
        eat at {f.eatsAt - 1} HP.
      </p>
      {f.lastsHours !== undefined && f.outOf ? (
        <p>
          You have {f.outOf.name} for about <strong>{formatHours(f.lastsHours)}</strong>. When it's gone, it stops before you die.
        </p>
      ) : null}
      {risky.length > 0 ? (
        <div className="queue-hand">
          <strong>It stops if one of these comes up:</strong>
          <ul className="queue-foes">
            {risky.map((x) => (
              <li key={x.enemy.id}>
                <ItemIcon icon={x.enemy.icon} name={x.enemy.name} size={18} /> {x.enemy.name}: {x.why}
              </li>
            ))}
          </ul>
        </div>
      ) : null}
    </>
  );
}

const gold = (n: number) => (n >= 1e6 ? `${(n / 1e6).toFixed(1)}M` : n >= 1e4 ? `${Math.round(n / 1e3)}k` : formatNumber(Math.round(n)));

/** "When it's done": go on with the last thing, make money, or a fight. Remembered for the next time. */
function ThenPicker({ then, options, error, fight, onPick }: { then: Then; options?: QueueThen; error?: string; fight: boolean; onPick: (t: Then) => void }) {
  if (!options) return <p className="live-sub">{error ? "What to do when it's done couldn't be worked out, so it keeps doing the last step." : "Working out what makes the most money…"}</p>;
  const best = options.money[0];
  return (
    <label className="queue-row" data-help="queue.then">
      <span>When it's done</span>
      <Select className="select" aria-label="When it's done" value={then} onChange={(v) => onPick(v as Then)}>
        <option value="keep">{fight ? "Keep fighting" : "Keep doing the last step"}</option>
        {best ? <option value="money">{`Make money: ${best.name} (${gold(best.gp / options.hours)} GP/h)`}</option> : null}
        {options.money.slice(1).map((m) => (
          <option key={rowKey(m)} value={rowKey(m)}>
            {`${m.name} (${m.skill.name}, ${gold(m.gp / Math.max(m.hours, 0.01))} GP/h${m.runsOut ? ` for ${formatHours(m.hours)}` : ""})`}
          </option>
        ))}
        {options.slayer.map((f) => (
          <option key={f.id} value={`slayer:${f.id}`} disabled={!f.ok}>
            {`Slayer: ${f.name}${f.ok ? (f.lastsHours !== undefined ? ` (food and ammo for ${formatHours(f.lastsHours)})` : "") : " (could kill you)"}`}
          </option>
        ))}
        {options.dungeons.map((f) => (
          <option key={f.id} value={`dungeon:${f.id}`}>
            {`Dungeon: ${f.name}${f.lastsHours !== undefined ? ` (food and ammo for ${formatHours(f.lastsHours)})` : ""}`}
          </option>
        ))}
      </Select>
    </label>
  );
}

/** A choice from last time that's gone (a dungeon that got too hard) is the best gold. */
function known(then: Then, options: QueueThen | undefined): Then {
  if (!options || then === "keep" || then === "money") return then;
  const there =
    options.money.slice(1).some((m) => rowKey(m) === then) || options.slayer.some((f) => f.ok && `slayer:${f.id}` === then) || options.dungeons.some((f) => `dungeon:${f.id}` === then);
  return there ? then : options.money.length > 0 ? "money" : "keep";
}

function QueueDialog({ title, steps: own, fight = false, children, onClose }: { title: string; steps: QueueStep[]; fight?: boolean; children?: ReactNode; onClose: () => void }) {
  const { version } = useGameData();
  const [queue, setQueue] = useState<GameQueueState>();
  const [busy, setBusy] = useState(false);
  const [sent, setSent] = useState(false);
  const [error, setError] = useState<string>();
  const options = useFetch(() => api.queueThen(NIGHT), `queue-then|${version}`);
  // Food runs out, so after a fight it is money unless you say otherwise.
  const [picked, setPicked] = useState<Then>(() => loadThen() ?? (fight ? "money" : "keep"));
  const then = known(picked, options.value);
  const steps = own.length > 0 ? [...own, ...thenSteps(then, own, options.value)] : [];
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
  const act = (run: () => Promise<GameQueueState>, after?: () => void) => {
    setBusy(true);
    setError(undefined);
    run()
      .then((q) => (setQueue(q), after?.()))
      .catch((e: unknown) => setError(e instanceof Error ? e.message : "That didn't work."))
      .finally(() => setBusy(false));
  };
  const state = queue?.state;
  const on = state === "on" || state === "older";
  const canTurnOn = state === "off" || state === "updated" || state === "old";
  const hours = own.reduce((h, s) => h + s.hours, 0);
  const there = inGame(queue, title);
  // What's in the game already doesn't have to be sent: only to change it.
  const replaces = sent || there === "running" || there === "paused";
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
          {on && !sent && there ? <InGame there={there} doing={queue!.doing!} playing={queue!.playing} /> : null}
          {children}
          {own.length > 0 ? (
            <ThenPicker then={then} options={options.value} error={options.error} fight={fight} onPick={(t) => (setPicked(t), saveThen(t), setSent(false))} />
          ) : null}
          {steps.length > 0 ? (
            <ol className="queue-steps">
              {steps.map((s, i) => (
                <li key={i} className={s.then ? "queue-then" : undefined}>
                  <span>
                    {s.name} <span className="live-sub">{s.until}</span>
                  </span>
                  {s.hours > 0 ? <span className="route-time">{formatHours(s.hours)}</span> : null}
                </li>
              ))}
            </ol>
          ) : null}
          {own.length > 0 && !fight ? <p className="live-sub">About {formatHours(hours)}. If a step runs a little short of materials, it goes back for more.</p> : null}
          {state === "older" ? <p className="live-sub">There's a newer queue for your game. This one works too: update it some time when the game is closed.</p> : null}
          {sent ? (
            <p className="queue-sent" role="status">
              {queue?.playing ? "Sent. It's running in the game now." : "Sent. It starts as soon as you open the game (restart it once if it's open)."}
            </p>
          ) : null}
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
          {state === "older" && !queue?.playing ? (
            <button type="button" className="btn" disabled={busy} onClick={() => act(() => api.gameQueuePower(true))}>
              Update the queue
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
              className={replaces ? "btn" : "btn btn--primary"}
              title={replaces ? "Only needed to change it: sends this list in place of the one in the game" : undefined}
              disabled={busy || steps.length === 0 || (!options.value && !options.error)}
              onClick={() => act(() => api.gameQueueSend({ title, steps, keepGoing: true }), () => setSent(true))}
            >
              {replaces ? "Replace the list" : "Start in game"}
            </button>
          ) : null}
        </footer>
      </div>
    </div>
  );
}

/** What the queue in the game has now: this very plan, going or paused, another one, or nothing that starting this would end. */
type InGameNow = "running" | "paused" | "waiting" | "other";

function inGame(queue: GameQueueState | undefined, title: string): InGameNow | undefined {
  const doing = queue?.doing;
  if (!doing) return undefined;
  // Sent, but the game hasn't been open since: what it says is about the plan before.
  if (!doing.taken) return "waiting";
  if (doing.state !== "running" && doing.state !== "paused") return undefined;
  return doing.title === title && !doing.then ? doing.state : "other";
}

function InGame({ there, doing, playing }: { there: InGameNow; doing: NonNullable<GameQueueState["doing"]>; playing: boolean }) {
  const step = `step ${Math.min(doing.at + 1, doing.count)} of ${doing.count}${doing.share > 0 ? ` (${Math.floor(doing.share * 100)}% of it done)` : ""}`;
  if (there === "waiting") return <p className="live-sub">A list you sent is waiting for the game to open. Starting this one takes its place.</p>;
  if (there === "other")
    return (
      <p className="live-sub">
        Your game is on {doing.then ? `${doing.then}, after ${doing.title}` : `${doing.title}, ${step}`}. Starting this takes its place.
      </p>
    );
  return (
    <div className="queue-there" role="status">
      <p>
        <strong>{there === "paused" ? "Already in your game, paused" : playing ? "Already running in your game" : "Already in your game"}</strong>: {step}.
      </p>
      <p className="live-sub">
        {there === "paused"
          ? `${playing ? "Press" : "Open the game and press"} Start on the box in the game to go on.`
          : playing
            ? "There's nothing you need to press."
            : "It goes on while the game is closed, and by itself when you open it."}{" "}
        Replace the list only to change something, like what comes when it's done.
      </p>
    </div>
  );
}
