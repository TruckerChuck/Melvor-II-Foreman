import { useEffect, useMemo, useState, type ReactNode } from "react";
import { api } from "../api/client";
import type { FightKind, GameQueueState, PlanGoal, PlanStep, QueueFight, QueueOutfit, QueueShort, QueueStep, QueueThen } from "../api/types";
import { useGameData } from "../data/GameDataContext";
import { dressing, useFightGear } from "../data/fightGear";
import { COUNTED, fightsIn, fightSteps, firstThen, gameQueue, loadStockHours, rowKey, saveStockHours, saveThen, stocked, thenSteps, type Then } from "../data/gameQueue";
import { addGoalTab, newGoalId } from "../data/planStore";
import { addExtra, newKey } from "../data/queueList";
import { inSet, useMasterSets } from "../data/slayerSets";
import { useFetch } from "../data/useFetch";
import { useFreshPlan } from "../data/useFreshPlan";
import { useTools } from "../data/useTools";
import { formatHours, formatNumber } from "../lib/format";
import { FoodWarning } from "./FoodWarning";
import { ItemIcon } from "./ItemIcon";
import { Select } from "./Select";
import { SetChoice } from "./SetChoice";
import { StockFirst } from "./StockFirst";
import { ToolsFirst } from "./ToolsFirst";

/** What the whole Planner is called in the game. One name, so that it is known again there whatever is in it. */
export const ALL = "Everything in my plan";
/** What a list's fights need first, as one line of it in the game. */
const FIRST = "What the fights need first";
/** How often the open window asks how the queue is doing. */
const POLL_MS = 2000;
/** What makes the most gold is ranked over a night. */
const NIGHT = 8;

const WHY_OFF: Partial<Record<GameQueueState["state"], string>> = {
  updated: "The game was updated, so the queue turned itself off. Turning it on again checks it against the new version first.",
  old: "This version of the app needs a newer queue. Close the game, then update it.",
  other: "Another mod loader is in your game folder. Only one can start the game, so take that one out first.",
  missing: "The game's files aren't where they should be. Check the game folder under Game & save folders.",
  unsupported: "The game folder wasn't found. Set it under Game & save folders.",
};

/** "Run only this in game" for a goal: what the queue will do, and turning the queue on the first time. */
export function RunInGame({ title, roots, goals }: { title: string; roots: PlanStep[]; goals: PlanGoal[] }) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <button type="button" className="btn" data-help="planner.runInGame" disabled={roots.length === 0} onClick={() => setOpen(true)}>
        Run only this in game
      </button>
      {open ? <GoalDialog title={title} roots={roots} goals={goals} onClose={() => setOpen(false)} /> : null}
    </>
  );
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
  const [queue, setQueue] = useState<GameQueueState>();
  const needs = useMemo(() => fightsIn(roots, goals), [roots, goals]);
  const { gear, worn, looking, error } = useFightGear(needs, queue && !!queue.canDress, version);
  const plan = gameQueue(roots, goals, gear);
  return (
    <QueueDialog title={title} steps={looking ? [] : plan.steps.map((s) => ({ ...s, goal: title }))} worn={worn} onQueue={setQueue} onClose={onClose}>
      {looking ? <p className="live-sub">Picking the gear for each fight from your bank…</p> : null}
      {error ? <p className="queue-error">The gear for its fights couldn't be worked out: {error}</p> : null}
      {!looking && plan.byHand.length > 0 ? (
        <p className="queue-hand">
          <strong>Do these yourself first:</strong> {plan.byHand.join(", ")}.
        </p>
      ) : null}
      {!looking && plan.steps.length === 0 ? (
        <p className="empty-inline">{roots.length === 0 ? "This goal is done already." : "Nothing left in this goal is something the queue can do: farming and shopping stay with you."}</p>
      ) : null}
    </QueueDialog>
  );
}

const ABOUT: Record<FightKind, string> = {
  slayer: "It does the tasks as they come.",
  dungeon: "It runs the dungeon again and again.",
  enemy: "It fights the same monster again and again.",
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
  const [queue, setQueue] = useState<GameQueueState>();
  const sets = useMasterSets(kind === "slayer" ? [id] : []);
  const can = { dress: !!queue?.canDress, swap: !!queue?.canSwap };
  const plain = check.value?.[0];
  const dressed = plain && (kind === "slayer" ? inSet(plain.id, plain, sets, can) : { fight: plain });
  const fight = dressed?.fight;
  const [stop, setStop] = useState<"actions" | "level" | "out">("actions");
  const [many, setMany] = useState(kind === "slayer" ? "5" : kind === "dungeon" ? "20" : "100");
  const [level, setLevel] = useState("");
  const what = COUNTED[kind];
  const amount = Math.floor(Number(stop === "level" ? level : many)) || 0;
  const steps = !dressed?.fight.ok || sets.looking || (stop !== "out" && amount <= 0) ? [] : fightSteps(dressed, name, stop, amount);
  const [added, setAdded] = useState(false);
  const add = () => {
    if (kind === "enemy") addGoalTab([{ id: newGoalId(), kind: "kill", enemies: [id], label: name, count: amount }], undefined, true);
    else addExtra({ key: newKey(), kind, id, name, stop, amount: stop === "out" ? 0 : amount });
    setAdded(true);
  };
  return (
    <QueueDialog
      title={kind === "slayer" ? `Slayer: ${name}` : name}
      steps={steps}
      fight
      onQueue={setQueue}
      onClose={onClose}
      foot={
        fight?.ok && !(kind === "enemy" && stop === "out") ? (
          <button type="button" className="btn" data-help="queue.toList" disabled={added || (stop !== "out" && amount <= 0)} onClick={add}>
            {added ? "✓ It's in your list" : "Add it to my list"}
          </button>
        ) : null
      }
    >
      {!fight ? <p className="live-sub">{check.error ?? "Checking it with the gear you're wearing…"}</p> : <FightFacts fight={fight} about={ABOUT[kind]} />}
      {plain && kind === "slayer" ? <SetChoice master={plain.id} name={name} sets={sets} can={can} /> : null}
      {fight?.ok ? (
        <div className="queue-row">
          <span>Do</span>
          {stop === "actions" ? (
            <input className="input sim-number sim-number--small" type="number" min={1} aria-label={`How many ${what.many}`} value={many} onChange={(e) => (setMany(e.target.value), setAdded(false))} />
          ) : null}
          <Select className="select" aria-label="Until when" value={stop} onChange={(v) => (setStop(v as typeof stop), setAdded(false))}>
            <option value="actions">{what.many}</option>
            {kind === "slayer" ? <option value="level">tasks until Slayer level</option> : null}
            <option value="out">as many as food and ammo allow</option>
          </Select>
          {stop === "level" ? (
            <input className="input sim-number sim-number--small" type="number" min={2} aria-label="Slayer level" placeholder="50" value={level} onChange={(e) => (setLevel(e.target.value), setAdded(false))} />
          ) : null}
        </div>
      ) : null}
    </QueueDialog>
  );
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

/** "When it's done": go on with the last thing, make money, or a fight. Remembered for the next time, but for going on with a fight. */
export function ThenPicker({ then, options, error, last, onPick }: { then: Then; options?: QueueThen; error?: string; last?: QueueStep; onPick: (t: Then) => void }) {
  if (!options) return <p className="live-sub">{error ? "What to do when it's done couldn't be worked out, so it keeps doing the last step." : "Working out what makes the most money…"}</p>;
  const best = options.money[0];
  return (
    <label className="queue-row" data-help="queue.then">
      <span>When it's done</span>
      <Select className="select" aria-label="When it's done" value={then} onChange={(v) => onPick(v as Then)}>
        <option value="keep">{last ? `${last.fight ? "Keep fighting" : "Keep going with"} ${last.name}${last.stop === "gain" ? ", past what you asked for" : ""}` : "Keep doing the last step"}</option>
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
export function known(then: Then, options: QueueThen | undefined): Then {
  if (!options || then === "keep" || then === "money") return then;
  const there =
    options.money.slice(1).some((m) => rowKey(m) === then) || options.slayer.some((f) => f.ok && `slayer:${f.id}` === then) || options.dungeons.some((f) => `dungeon:${f.id}` === then);
  return there ? then : options.money.length > 0 ? "money" : "keep";
}

/**
 * The window. title: what the list is called in the game (heading: in the window, when that differs). listed: children show the steps themselves, and what comes
 * when it's done was picked before (given), so here it's only said. foot: another button at the bottom.
 */
export function QueueDialog({ title, heading, steps: own, worn, fight = false, listed = false, given, children, foot, onQueue, onTools, onSent, onClose }: {
  title: string;
  heading?: string;
  steps: QueueStep[];
  /** What you wear, to say what is put on for each fight. */
  worn?: QueueOutfit;
  fight?: boolean;
  listed?: boolean;
  given?: Then;
  children?: ReactNode;
  foot?: ReactNode;
  /** The steps with what goes on the toolbelts for them, in the order they came in. */
  onTools?: (steps: QueueStep[]) => void;
  /** Every time the queue is looked at. */
  onQueue?: (q: GameQueueState) => void;
  /** first: how many steps were put in front of it. */
  onSent?: (first: number) => void;
  onClose: () => void;
}) {
  const { version } = useGameData();
  const [queue, setQueue] = useState<GameQueueState>();
  const [busy, setBusy] = useState(false);
  const [sent, setSent] = useState(false);
  const [error, setError] = useState<string>();
  const options = useFetch(() => api.queueThen(NIGHT), `queue-then|${version}`);
  const [picked, setPicked] = useState<Then>();
  const then = known(picked ?? given ?? firstThen(own, fight), options.value);
  const after = then.startsWith("slayer:") ? then.slice("slayer:".length) : undefined;
  const sets = useMasterSets(after ? [after] : []);
  const can = { dress: !!queue?.canDress, swap: !!queue?.canSwap };
  const next = own.length > 0 && !sets.looking ? thenSteps(then, own, options.value, (f) => (f.kind === "slayer" ? inSet(f.id, f, sets, can) : { fight: f })) : [];
  // Food, arrows and runes that run out are made before anything else, also for a fight it goes on with.
  const [stockHours, setStockHours] = useState(loadStockHours);
  const fights = [...own, ...next].filter((s) => s.fight).map((s) => ({ ...s, then: undefined }));
  const asked = JSON.stringify([...own, ...next].map((s) => [s.row, s.stop, s.amount, s.hours, s.set?.gear.map((g) => g.id), s.sets && Object.values(s.sets).map((x) => x.gear.map((g) => g.id))]));
  const stock = useFetch(fights.length > 0 ? () => api.queueStock(fights, Math.max(0, stockHours)) : null, `queue-stock|${version}|${Math.max(0, stockHours)}|${asked}`);
  const canStock = (s: QueueShort) => !s.worn || can.swap;
  const stocking = fights.length > 0 && stock.loading;
  const { steps: bare, first, byHand } = stocked([...own, ...next], stockHours >= 0 && fights.length > 0 ? stock.value : undefined, canStock, can.swap);
  const whole = bare.map((s, i) => (i < first && listed ? { ...s, goal: FIRST, group: "first:" } : s));
  // The best tools and potions, once it's known what the list is.
  const tools = useTools(whole, !!queue?.canTools, own.length > 0 && !stocking && !sets.looking && (!!options.value || !!options.error), version);
  const steps = tools.steps;
  const todo = steps.filter((s) => !s.then);
  const plainHours = whole.filter((s) => !s.then).reduce((h, s) => h + s.hours, 0);
  const gear = dressing(steps, worn);
  // Whether the food lasts for all of it, said before it's sent.
  const food = useFetch(own.length > 0 && !stocking ? () => api.queueFood(todo) : null, `queue-food|${version}|${asked}|${stocking ? "" : todo.slice(0, first).map((s) => `${s.row}${s.amount}`).join(",")}`);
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
  useEffect(() => {
    if (queue) onQueue?.(queue);
  }, [queue]); // eslint-disable-line react-hooks/exhaustive-deps
  const shown = JSON.stringify(steps.slice(first, first + own.length).map((s) => [s.hours, s.tools?.map((t) => t.id)]));
  useEffect(() => {
    onTools?.(steps.slice(first, first + own.length));
  }, [shown]); // eslint-disable-line react-hooks/exhaustive-deps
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
  const hours = todo.reduce((h, s) => h + s.hours, 0);
  const there = inGame(queue, title);
  // What's in the game already doesn't have to be sent: only to change it.
  const replaces = sent || there === "running" || there === "paused";
  return (
    <div className="modal-backdrop" onMouseDown={onClose}>
      <div className="modal queue-modal" role="dialog" aria-modal="true" aria-labelledby="queue-title" onMouseDown={(e) => e.stopPropagation()}>
        <header className="modal-head">
          <h2 className="panel-title" id="queue-title">
            Run in game: {heading ?? title}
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
          {on && !sent && there ? <InGame title={title} there={there} doing={queue!.doing!} playing={queue!.playing} /> : null}
          {children}
          {own.length > 0 && !listed ? (
            <ThenPicker then={then} options={options.value} error={options.error} last={own[own.length - 1]} onPick={(t) => (setPicked(t), saveThen(t), setSent(false))} />
          ) : null}
          {own.length > 0 && after ? <SetChoice master={after} name={options.value?.slayer.find((f) => f.id === after)?.name ?? "this master"} sets={sets} can={can} /> : null}
          {stocking ? <p className="live-sub">Checking whether your food, arrows and runes last…</p> : own.length > 0 ? <StockFirst stock={stock.value} hours={stockHours} can={canStock} byHand={byHand} onHours={(h) => (setStockHours(h), saveStockHours(h), setSent(false))} /> : null}
          {own.length > 0 ? <ToolsFirst steps={steps} found={tools.found} choice={tools.choice} saves={plainHours - hours} looking={tools.looking} error={tools.error} can={!!queue?.canTools} onPick={(c) => (tools.pick(c), setSent(false))} /> : null}
          {steps.length > 0 ? (
            <ol className={listed ? "queue-steps queue-steps--then" : "queue-steps"}>
              {(listed ? steps.filter((s, i) => s.then || i < first) : steps).map((s, i) => (
                <li key={i} className={s.then ? "queue-then" : undefined}>
                  <span>
                    {s.name} <span className="live-sub">{s.until}</span>
                    {!listed && gear[i] ? <span className="live-sub queue-gear"> ({gear[i]})</span> : null}
                  </span>
                  {s.hours > 0 ? <span className="route-time">{formatHours(s.hours)}</span> : null}
                </li>
              ))}
            </ol>
          ) : null}
          {own.length > 0 && !fight ? <p className="live-sub">About {formatHours(hours)}{own.some((s) => s.fight === "slayer" && s.hours === 0) ? ", and the Slayer tasks" : ""}.{own.some((s) => s.fight) ? " Fights are counted without prayers and potions, so the Planner's own time can be a little off from this." : ""} If a step runs a little short of materials, it goes back for more.</p> : null}
          {own.length > 0 ? <FoodWarning short={food.value} /> : null}
          {state === "older" ? <p className="live-sub">There's a newer queue for your game. It puts your best tools and potions on for every job, and it can move on when something takes too long. Close the game to update it.</p> : null}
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
          {foot}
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
              disabled={busy || stocking || tools.looking || steps.length === 0 || (!options.value && !options.error)}
              onClick={() => act(() => api.gameQueueSend({ title, steps, keepGoing: true }), () => (setSent(true), onSent?.(first)))}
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

function InGame({ title, there, doing, playing }: { title: string; there: InGameNow; doing: NonNullable<GameQueueState["doing"]>; playing: boolean }) {
  const step = `step ${Math.min(doing.at + 1, doing.count)} of ${doing.count}${doing.share > 0 ? ` (${Math.floor(doing.share * 100)}% of it done)` : ""}`;
  if (there === "waiting") return <p className="live-sub">A list you sent is waiting for the game to open. Starting this one takes its place.</p>;
  if (there === "other")
    return (
      <p className="live-sub">
        Your game is on {doing.then ? `${doing.then}, after ${doing.title === ALL ? "your whole plan" : doing.title}` : `${doing.title === ALL ? "your whole plan" : doing.title}, ${step}`}. Starting this takes its place.{title === ALL ? "" : " To do several things one after the other, put them in your list in the Planner."}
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
