import { useState } from "react";
import { api } from "../api/client";
import type { GameQueueState, PlanStep, QueueOutfit, QueueStep } from "../api/types";
import { useGameData } from "../data/GameDataContext";
import { dressing, useFightGear } from "../data/fightGear";
import { COUNTED, fightsIn, gameQueues, type QueuePart, type Then } from "../data/gameQueue";
import { usePlan, type PlanTab } from "../data/planStore";
import { arrange, extraStep, leftOf, lineOf, loadSent, saveLines, saveSent, setList, useKeptList, type Extra } from "../data/queueList";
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
  /** What comes when it's done, picked in the list. */
  then: Then;
  onSent: () => void;
  onClose: () => void;
}

/** A line of the list with what it comes to. */
type Line = { key: string; title: string; steps: QueueStep[]; hours: number; limit?: number } & ({ tab: PlanTab; byHand: string[] } | { extra: Extra; left: Extra; why?: string; note?: string } | { shared: true; byHand: string[] });

/** The last look at the whole list before the game gets it: every step with its gear and tools, what is made first, and what stays with you. */
export function PlanDialog({ tabs, steps: planned, name, stale, then, onSent, onClose }: Props) {
  const { version } = useGameData();
  const plan = usePlan();
  const { fresh, error } = useFreshPlan();
  const kept = useKeptList();
  const [sent, setSent] = useState(loadSent);
  const [queue, setQueue] = useState<GameQueueState>();
  /** The steps with what goes on for them, as the window worked them out. */
  const [tooled, setTooled] = useState<QueueStep[]>([]);
  const doing = queue?.doing?.title === ALL ? queue.doing : undefined;
  const options = useFetch(() => api.queueThen(NIGHT), `queue-then|${version}`);
  const active = tabs.filter((t) => !t.meta.done);
  const list = arrange(kept, active.map((t) => t.id));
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
        parts.push({ part: { roots: tabRoots(tab, planned), goals: tab.goals }, line: (s, byHand) => ({ key: tab.id, title: name(tab), steps: s, hours: hours(s), limit: e.limit, tab, byHand }) });
      } else {
        const left = leftOf(e.extra, sent, doing);
        const { steps, why, note } = extraStep(left, options.value!, (f) => (f.kind === "slayer" ? inSet(f.id, f, sets, can) : { fight: f }));
        parts.push({
          part: { steps },
          line: (s) => ({ key: e.extra.key, title: e.extra.kind === "slayer" ? `Slayer: ${e.extra.name}` : e.extra.name, steps: s, hours: hours(s), limit: e.limit, extra: e.extra, left, why, note }),
        });
      }
    }
    const queues = gameQueues(parts.map((p) => p.part), gear.gear);
    return parts.map((p, i) => {
      const l = p.line(queues[i].steps, queues[i].byHand);
      return { ...l, steps: l.steps.map((s) => ({ ...s, goal: "extra" in l ? undefined : l.title, group: l.key, limit: l.limit })) };
    });
  };
  const lines = work();
  const all = lines.flatMap((l) => l.steps);
  const limited = lines.some((l) => l.limit && l.steps.length > 0);
  let step = 0;
  /** A line's steps as they go to the game. */
  const ready2send = lines.map((l) => {
    const mine = l.steps.map((s, i) => (tooled[step + i]?.row === s.row ? tooled[step + i] : s));
    step += l.steps.length;
    return mine;
  });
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
    const after = list.map((e) => ("extra" in e ? { ...e, extra: leftOf(e.extra, sent, doing) } : e));
    setList(after);
    saveLines({ lines: after.map((e) => lineOf(e, (tab) => active.find((t) => t.id === tab)?.goals ?? [])), then });
    setQueue((q) => q && { ...q, doing: undefined });
    onSent();
  };

  return (
    <QueueDialog title={ALL} heading="your list" steps={sets.looking ? [] : all} listed given={then} onQueue={setQueue} onTools={setTooled} onSent={remember} onClose={onClose}>
      {!ready ? (
        error || gear.error || options.error ? (
          <p className="queue-error">Your plan couldn't be worked out from your save: {error ?? gear.error ?? options.error}</p>
        ) : (
          <p className="live-sub">{working ? "Working your goals out from what you have now…" : gear.looking ? "Picking the gear for each fight from your bank…" : "Looking at what else you could do…"}</p>
        )
      ) : (
        <>
          <p className="live-sub">A last look. To change what's in it or the order, close this and use the list.</p>
          {lines.length === 0 ? <p className="empty-inline">Nothing in it yet.</p> : null}
          {limited && !queue.canLimit ? <p className="queue-list-why">{queue.state === "older" ? "The queue in your game can't keep to a time limit yet. Close the game and press Update the queue below, or take the limits out." : "The time limits need the queue in your game first."}</p> : null}
          <ol className="queue-list">
            {lines.map((l, i) => (
              <li key={l.key} className={l.steps.length === 0 ? "is-off" : undefined}>
                <span className="game-now-mark">{i + 1}</span>
                <div className="queue-list-main">
                  <span className="queue-list-name">
                    {"tab" in l ? <GoalDot color={l.tab.meta.color} /> : null} {l.title}
                  </span>
                  {"extra" in l ? <span className="live-sub">{l.left.done ? "Done already." : (l.steps[l.steps.length - 1]?.until ?? "")}</span> : null}
                  {"extra" in l && l.extra.kind === "slayer" && !l.left.done ? <SetChoice master={l.extra.id} name={l.extra.name} sets={sets} can={can} /> : null}
                  {"extra" in l && !l.left.done && l.left.amount !== l.extra.amount ? <span className="live-sub">Part of it is done: {l.steps[0]?.until} left.</span> : null}
                  {"extra" in l && (l.why ?? l.note) ? <span className={l.why ? "queue-list-why" : "live-sub"}>{l.why ? `Left out: ${l.why.charAt(0).toLowerCase()}${l.why.slice(1)}.` : `${l.note}.`}</span> : null}
                  {"byHand" in l && l.byHand.length > 0 ? <span className="queue-list-why">Do these yourself first: {l.byHand.join(", ")}.</span> : null}
                  {l.limit && l.steps.length > 0 ? <span className="live-sub">Moves on after {formatHours(l.limit)} if it isn't there by then.</span> : null}
                  {!("extra" in l) ? l.steps.length > 0 ? <Steps steps={ready2send[i]} worn={gear.worn} /> : <span className="live-sub">Nothing left here that the queue can do.</span> : null}
                </div>
                <span className="route-time">{l.hours > 0 ? formatHours(ready2send[i].reduce((h, s) => h + s.hours, 0)) : ""}</span>
              </li>
            ))}
          </ol>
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
export function Amount({ x, onChange }: { x: Extra; onChange: (to: Partial<Extra>) => void }) {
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
