import { useState } from "react";
import { api } from "../api/client";
import type { GameQueueState, PlanStep, QueueOutfit, QueueStep } from "../api/types";
import { useGameData } from "../data/GameDataContext";
import { dressing, useFightGear } from "../data/fightGear";
import { COUNTED, fightsIn, gameQueues, type QueuePart } from "../data/gameQueue";
import { moveTab, usePlan, type PlanTab } from "../data/planStore";
import { again, arrange, extrasOf, extraStep, leftOf, loadList, loadSent, moved, saveList, saveSent, type Extra, type ListEntry } from "../data/queueList";
import { inSet, useMasterSets } from "../data/slayerSets";
import { useFetch } from "../data/useFetch";
import { useFreshPlan } from "../data/useFreshPlan";
import { formatHours } from "../lib/format";
import { tabRoots } from "../screens/plannerFlat";
import { GoalDot } from "../screens/PlannerTabs";
import { ALL, QueueDialog } from "./RunInGame";
import { Select } from "./Select";
import { SetChoice } from "./SetChoice";

const NIGHT = 8;
/** Goal ids of what several goals need, made before any of them. */
const SHARED = "shared:";

interface Props {
  /** Every tab of the Planner, done ones included. */
  tabs: PlanTab[];
  steps: Map<string, PlanStep>;
  name: (t: PlanTab) => string;
  /** The goals changed and aren't worked out yet. */
  stale: boolean;
}

/** All goals of the Planner in one go, with Slayer tasks, dungeons and money in between. */
export function RunPlanInGame(props: Props) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <button type="button" className="btn btn--primary" data-help="planner.runAll" onClick={() => setOpen(true)}>
        Run it all in game
      </button>
      {open ? <PlanDialog {...props} onClose={() => setOpen(false)} /> : null}
    </>
  );
}

/** A line of the list with what it comes to. */
type Line = { key: string; title: string; steps: QueueStep[]; hours: number } & ({ tab: PlanTab; byHand: string[] } | { extra: Extra; left: Extra; why?: string; note?: string } | { shared: true; byHand: string[] });

function PlanDialog({ tabs, steps: planned, name, stale, onClose }: Props & { onClose: () => void }) {
  const { version } = useGameData();
  const plan = usePlan();
  const { fresh, error } = useFreshPlan();
  const [kept, setKept] = useState<ListEntry[]>(loadList);
  const [sent, setSent] = useState(loadSent);
  /** Counts the times it was sent: the boxes then show what was left. */
  const [times, setTimes] = useState(0);
  const [queue, setQueue] = useState<GameQueueState>();
  const doing = queue?.doing?.title === ALL ? queue.doing : undefined;
  const options = useFetch(() => api.queueThen(NIGHT), `queue-then|${version}`);
  const active = tabs.filter((t) => !t.meta.done);
  const list = arrange(kept, active.map((t) => t.id));
  const keep = (l: ListEntry[]) => (setKept(l), saveList(l));
  const working = active.length > 0 && (!fresh || stale);

  const shared = (plan.result?.steps ?? []).filter((s) => s.goalId.startsWith(SHARED));
  const roots = [...shared, ...active.flatMap((t) => tabRoots(t, planned))];
  const goals = active.flatMap((t) => t.goals);
  const gear = useFightGear(working ? [] : fightsIn(roots, goals), queue && !!queue.canDress, version);
  const sets = useMasterSets(list.flatMap((e) => ("extra" in e && e.extra.kind === "slayer" ? [e.extra.id] : [])));
  const can = { dress: !!queue?.canDress, swap: !!queue?.canSwap };
  const ready = !working && !gear.looking && !!options.value && !!queue;

  const work = (): Line[] => {
    if (!ready) return [];
    const parts: { line: (steps: QueueStep[], byHand: string[]) => Line; part: QueuePart }[] = [];
    const hours = (s: QueueStep[]) => s.reduce((h, x) => h + x.hours, 0);
    if (shared.length > 0) parts.push({ part: { roots: shared, goals: [] }, line: (s, byHand) => ({ key: SHARED, title: "What several goals need", steps: s, hours: hours(s), shared: true, byHand }) });
    for (const e of list) {
      if ("goal" in e) {
        const tab = active.find((t) => t.id === e.goal)!;
        parts.push({ part: { roots: tabRoots(tab, planned), goals: tab.goals }, line: (s, byHand) => ({ key: tab.id, title: name(tab), steps: s, hours: hours(s), tab, byHand }) });
      } else {
        const left = leftOf(e.extra, sent, doing);
        const { steps, why, note } = extraStep(left, options.value!, (f) => (f.kind === "slayer" ? inSet(f.id, f, sets, can) : { fight: f }));
        parts.push({
          part: { steps },
          line: (s) => ({ key: e.extra.key, title: e.extra.kind === "slayer" ? `Slayer: ${e.extra.name}` : e.extra.name, steps: s, hours: hours(s), extra: e.extra, left, why, note }),
        });
      }
    }
    const queues = gameQueues(parts.map((p) => p.part), gear.gear);
    return parts.map((p, i) => {
      const l = p.line(queues[i].steps, queues[i].byHand);
      return "extra" in l ? l : { ...l, steps: l.steps.map((s) => ({ ...s, goal: l.title })) };
    });
  };
  const lines = work();

  const all = lines.flatMap((l) => l.steps);
  const add = extrasOf(options.value ?? { hours: NIGHT, money: [], slayer: [], dungeons: [] });
  const at = (l: Line) => list.findIndex((e) => ("goal" in e ? "tab" in l && e.goal === l.tab.id : "extra" in l && e.extra.key === l.extra.key));
  /** Goals change places in the Planner, which works them out again: each is counted from what the one before leaves. */
  const move = (l: Line, by: -1 | 1) => {
    const i = at(l);
    const next = list[i + by];
    if (!next) return;
    keep(moved(list, i, by));
    if ("tab" in l && "goal" in next) moveTab(tabs.indexOf(l.tab), tabs.findIndex((t) => t.id === next.goal));
  };
  const change = (x: Extra, to: Partial<Extra>) => keep(list.map((e) => ("extra" in e && e.extra.key === x.key ? { extra: { ...x, ...to } } : e)));

  /** What the game did of the extras stays done, and where each is in this list is kept to see that again. */
  const remember = (first: number) => {
    const now: ReturnType<typeof loadSent> = {};
    let step = first;
    for (const l of lines) {
      if ("extra" in l && l.steps.length > 0) now[l.extra.key] = { at: step, amount: l.left.amount, parts: l.steps.length > 1 ? l.steps.map((s) => (s.stop === "actions" ? s.amount : 0)) : undefined };
      step += l.steps.length;
    }
    saveSent(now);
    setSent(now);
    keep(list.map((e) => ("extra" in e ? { extra: leftOf(e.extra, sent, doing) } : e)));
    setQueue((q) => q && { ...q, doing: undefined });
    setTimes((n) => n + 1);
  };

  return (
    <QueueDialog title={ALL} heading="your whole plan" steps={sets.looking ? [] : all} listed onQueue={setQueue} onSent={remember} onClose={onClose}>
      {!ready ? (
        error || gear.error || options.error ? (
          <p className="queue-error">Your plan couldn't be worked out from your save: {error ?? gear.error ?? options.error}</p>
        ) : (
          <p className="live-sub">{working ? "Working your goals out from what you have now…" : gear.looking ? "Picking the gear for each fight from your bank…" : "Looking at what else you could do…"}</p>
        )
      ) : (
        <>
          <p className="live-sub">From the top down, one after the other. Add Slayer tasks, a dungeon or something for money, and move it where you want it.</p>
          {lines.length === 0 ? <p className="empty-inline">Nothing in it yet. Add something below, or a goal in the Planner.</p> : null}
          <ol className="queue-list">
            {lines.map((l) => (
              <li key={l.key} className={l.steps.length === 0 ? "is-off" : undefined}>
                <span className="plan-goal-order">
                  {"shared" in l ? null : (
                    <>
                      <button type="button" disabled={at(l) === 0} aria-label={`Move ${l.title} up`} title="Do this one earlier" onClick={() => move(l, -1)}>
                        ▲
                      </button>
                      <button type="button" disabled={at(l) === list.length - 1} aria-label={`Move ${l.title} down`} title="Do this one later" onClick={() => move(l, 1)}>
                        ▼
                      </button>
                    </>
                  )}
                </span>
                <div className="queue-list-main">
                  <span className="queue-list-name">
                    {"tab" in l ? <GoalDot color={l.tab.meta.color} /> : null} {l.title}
                  </span>
                  {"extra" in l ? (
                    l.left.done ? (
                      <span className="live-sub">
                        Done.{" "}
                        <button type="button" className="btn btn--ghost btn--small" onClick={() => keep(list.map((e) => ("extra" in e && e.extra.key === l.extra.key ? { extra: again(e.extra) } : e)))}>
                          Do it again
                        </button>
                      </span>
                    ) : (
                      <Amount key={times} x={l.extra} onChange={(to) => change(l.extra, to)} />
                    )
                  ) : null}
                  {"extra" in l && l.extra.kind === "slayer" && !l.left.done ? <SetChoice master={l.extra.id} name={l.extra.name} sets={sets} can={can} /> : null}
                  {"extra" in l && !l.left.done && l.left.amount !== l.extra.amount ? <span className="live-sub">Part of it is done: {l.steps[0]?.until} left.</span> : null}
                  {"extra" in l && (l.why ?? l.note) ? <span className={l.why ? "queue-list-why" : "live-sub"}>{l.why ? `Left out: ${l.why.charAt(0).toLowerCase()}${l.why.slice(1)}.` : `${l.note}.`}</span> : null}
                  {"byHand" in l && l.byHand.length > 0 ? <span className="queue-list-why">Do these yourself first: {l.byHand.join(", ")}.</span> : null}
                  {!("extra" in l) ? l.steps.length > 0 ? <Steps steps={l.steps} worn={gear.worn} /> : <span className="live-sub">Nothing left here that the queue can do.</span> : null}
                </div>
                <span className="route-time">{l.hours > 0 ? formatHours(l.hours) : ""}</span>
                {"extra" in l ? (
                  <button type="button" className="btn btn--ghost btn--small" aria-label={`Take ${l.title} out`} title="Take it out of the list" onClick={() => keep(list.filter((e) => !("extra" in e && e.extra.key === l.extra.key)))}>
                    ✕
                  </button>
                ) : (
                  <span />
                )}
              </li>
            ))}
          </ol>
          <div className="queue-row" data-help="queue.add">
            <Select className="select" aria-label="Add to the list" value="" onChange={(v) => { const x = add.find((o) => o.value === v); if (x) keep([...list, { extra: x.make() }]); }}>
              <option value="">+ Add Slayer, a dungeon or money</option>
              {add.map((o) => (
                <option key={o.value} value={o.value}>
                  {o.label}
                </option>
              ))}
            </Select>
          </div>
        </>
      )}
    </QueueDialog>
  );
}

function Steps({ steps, worn }: { steps: QueueStep[]; worn?: QueueOutfit }) {
  const gear = dressing(steps, worn);
  return (
    <details className="queue-list-steps">
      <summary>{steps.length === 1 ? `${steps[0].name} ${steps[0].until ?? ""}` : `${steps.length} steps, first ${steps[0].name}`}</summary>
      <ol>
        {steps.map((s, i) => (
          <li key={i}>
            {s.name} <span className="live-sub">{s.until}{gear[i] ? ` (${gear[i]})` : ""}</span>
          </li>
        ))}
      </ol>
    </details>
  );
}

/** How much of it: tasks, runs, a Slayer level, hours, or as much as food and ammo allow. */
function Amount({ x, onChange }: { x: Extra; onChange: (to: Partial<Extra>) => void }) {
  const [text, setText] = useState(String(x.amount));
  const number = (
    <input
      className="input sim-number sim-number--small"
      type="number"
      min={x.stop === "hours" ? 0.5 : 1}
      step={x.stop === "hours" ? 0.5 : 1}
      aria-label={`${x.name}: ${x.stop === "level" ? "Slayer level" : x.stop === "hours" ? "hours" : "how many"}`}
      value={text}
      onChange={(e) => {
        setText(e.target.value);
        onChange({ amount: Number(e.target.value) || 0 });
      }}
    />
  );
  if (x.kind === "skill")
    return (
      <span className="queue-row">
        for {number} hours
      </span>
    );
  const pick = (stop: Extra["stop"]) => {
    const amount = stop === "level" ? 0 : stop === "actions" && x.stop !== "actions" ? (x.kind === "slayer" ? 5 : 20) : x.amount;
    setText(amount > 0 ? String(amount) : "");
    onChange({ stop, amount });
  };
  return (
    <span className="queue-row">
      {x.stop === "actions" ? number : null}
      <Select className="select" aria-label={`${x.name}: until when`} value={x.stop} onChange={(v) => pick(v as Extra["stop"])}>
        <option value="actions">{COUNTED[x.kind].many}</option>
        {x.kind === "slayer" ? <option value="level">until Slayer level</option> : null}
        <option value="out">as many as food and ammo allow</option>
      </Select>
      {x.stop === "level" ? number : null}
    </span>
  );
}
