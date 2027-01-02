import { useEffect, useRef, useState } from "react";
import { api } from "../api/client";
import type { GameQueueState, PlanStep, QueueStep } from "../api/types";
import { ClearGame, GameWarnings, GOING, goingNote } from "../components/InGameNow";
import { Amount, PlanDialog } from "../components/RunPlanInGame";
import { ALL, known, ThenPicker } from "../components/RunInGame";
import { Select } from "../components/Select";
import { fillNight } from "../data/fillNight";
import { useGameData } from "../data/GameDataContext";
import { firstThen, loadThen, saveThen, type Then } from "../data/gameQueue";
import { inGameOf, type Row } from "../data/inGame";
import { unlucky } from "../data/luck";
import { planRank } from "../data/planRank";
import { addGoalTab, moveTab, newGoalId, removeTab, selectTab, setGoalMeta, type PlanTab } from "../data/planStore";
import { again, arrange, changedSince, extrasOf, extraStep, keyOf, leftOf, lineOf, loadLines, loadSent, moved, setList, timeUp, useKeptList, type ListEntry } from "../data/queueList";
import { forget, openSaved, putList, saveAs, savedLists, wholeList, type WholeList } from "../data/savedLists";
import { useFetch } from "../data/useFetch";
import { clock } from "../lib/clock";
import { formatHours } from "../lib/format";
import { tabRoots } from "./plannerFlat";
import { goalDone, planHours, type TabStats } from "./plannerLogic";
import { DoneGoals, GoalDot, Popover } from "./PlannerTabs";
import { StopNote, stopOf } from "./StopNote";

const NIGHT = 8;
const HOUR = 3_600_000;
const NIGHT_KEY = "melvor-calc.nightHours";

interface Props {
  tabs: PlanTab[];
  stats: Map<string, TabStats>;
  steps: Map<string, PlanStep>;
  name: (t: PlanTab) => string;
  stale: boolean;
  queue?: GameQueueState;
  now: number;
  onQueue: (q: GameQueueState) => void;
  /** The window with the last look before it's sent is open, and opening and closing it. */
  sending: boolean;
  onSending: (open: boolean) => void;
}

/**
 * The one list: goals, and Slayer, dungeons or money between them, in the order they're done. It is changed here, sent from here, and shows here how the
 * game is getting on with it.
 */
export function PlanList({ tabs, stats, steps, name, stale, queue, now, onQueue, sending, onSending }: Props) {
  const { version } = useGameData();
  const kept = useKeptList();
  const active = tabs.filter((t) => !t.meta.done);
  const list = arrange(kept, active.map((t) => t.id));
  const mine = queue?.list?.title === ALL || queue?.clearing ? queue : undefined;
  const there = inGameOf(mine, now);
  const doing = queue?.doing?.title === ALL ? queue.doing : undefined;
  // Looked up once: what there is to add, and what it comes to. The window looks again before anything is sent.
  const [at] = useState(version);
  const options = useFetch(() => api.queueThen(NIGHT), `queue-then|${at}`);
  const [undo, setUndo] = useState<{ what: string; list: WholeList }>();
  const [sent, setSent] = useState(() => ({ extras: loadSent(), lines: loadLines() }));
  const [picked, setPicked] = useState<Then | undefined>(loadThen);

  const act = (what: string, run: () => void) => {
    setUndo({ what, list: wholeList() });
    run();
  };
  // Going on with the same thing is for training, so what the last line with something left to do is for decides what comes first here.
  const last = [...list].reverse().find((e) => ("goal" in e ? !stats.get(e.goal)?.planned || stats.get(e.goal)!.hours > 1e-9 : !leftOf(e.extra, sent.extras, doing).done));
  const trains = !!last && "goal" in last && active.find((t) => t.id === last.goal)?.goals.at(-1)?.kind === "level";
  const then = known(firstThen(last ? [{ stop: trains ? "xp" : "gain" } as QueueStep] : [], false, picked), options.value);
  const row = (key: string, title: string): Row | undefined => there?.rows.find((r) => !r.then && (r.group ? r.group === key : r.name === title));
  const over = (key: string) => {
    const s = stats.get(key);
    const r = there?.rows.find((x) => x.group === key);
    return r?.state === "done" || (!!s && s.planned && goalDone(s)) || tabs.some((t) => t.id === key && !!t.meta.done);
  };
  const lines = { lines: list.map((e) => lineOf(e, (tab) => active.find((t) => t.id === tab)?.goals ?? [])), then };
  const changed = !!there && there.rows.length > 0 && changedSince(sent.lines, lines, over) && (!queue?.list || queue.list.title === ALL);
  const finished = !!there && doing?.state === "done" && doing.taken;
  const going = !!there && !finished;

  /** Goals change places in the Planner, which works them out again: each is counted from what the one before leaves. */
  const move = (i: number, by: -1 | 1) => {
    const [e, next] = [list[i], list[i + by]];
    if (!next) return;
    setList(moved(list, i, by));
    if ("goal" in e && "goal" in next) moveTab(tabs.findIndex((t) => t.id === e.goal), tabs.findIndex((t) => t.id === next.goal));
  };
  const change = (e: ListEntry, to: (e: ListEntry) => ListEntry) => setList(list.map((x) => (keyOf(x) === keyOf(e) ? to(x) : x)));

  const shown = list.map((e) => {
    if ("goal" in e) {
      const tab = active.find((t) => t.id === e.goal)!;
      const s = stats.get(tab.id);
      const roots = tabRoots(tab, steps);
      const part = 1 - Math.min(1, s?.fraction ?? 0);
      const title = name(tab);
      return { e, key: tab.id, title, tab, s, stop: stopOf(roots), hours: (s?.planned ? s.hours : 0) * part, late: s?.planned ? (unlucky(roots, s.hours) ?? 0) * part : 0, row: row(tab.id, title) };
    }
    const left = leftOf(e.extra, sent.extras, doing);
    const what = options.value && extraStep(left, options.value, (fight) => ({ fight }));
    const title = e.extra.kind === "slayer" ? `Slayer: ${e.extra.name}` : e.extra.name;
    return { e, key: e.extra.key, title, left, why: e.extra.kind === "slayer" ? undefined : what?.why, note: what?.note, hours: what?.steps.reduce((h, s) => h + s.hours, 0) ?? 0, late: 0, row: row(e.extra.key, title) };
  });
  // What the game is through with isn't still to come, whether it got there or not.
  const ahead = shown.filter((l) => !(going && !changed && (l.row?.state === "done" || l.row?.state === "short")));
  const capped = (hours: number, e: ListEntry) => Math.min(hours, e.limit ?? Infinity);
  const firstRow = there?.rows.find((r) => r.group === "first:");
  const total = ahead.reduce((h, l) => h + capped(l.hours, l.e), firstRow?.state === "now" || firstRow?.state === "later" ? firstRow.hours : 0);
  const late = Math.sqrt(ahead.reduce((h, l) => h + Math.max(0, capped(l.hours + l.late, l.e) - capped(l.hours, l.e)) ** 2, 0));
  // Slayer tasks differ in length, and "as many as food allows" can't be said before the window works it out.
  const untimed = ahead.filter((l) => "left" in l && !l.left?.done && l.hours <= 0).map((l) => l.title);
  const when = (time: number) => clock((time - now) / HOUR, now);
  const thenRow = there?.rows.find((r) => r.then && r.state === "now");
  const add = extrasOf(options.value ?? { hours: NIGHT, money: [], slayer: [], dungeons: [] });
  const empty = list.length === 0;

  return (
    <section className="planner-card plan-list" data-help="planner.goals">
      <div className="planner-card-head">
        <h3>{going ? GOING[there.going] : finished ? "✓ The game is through with your list" : "Your list"}</h3>
        <span className="planner-hint">
          {queue?.clearing
            ? "Cleared. Your game forgets its list as soon as you open it."
            : going
              ? goingNote(there.going, there.began, when) || "Done from the top down."
              : empty
                ? "Add a goal above, or something below. Then the game does it from the top down."
                : "Done from the top down. Each one can use what the ones above it make."}
        </span>
        <span className="plan-list-acts">
          {there ? <ClearGame onDone={onQueue} /> : null}
          {empty ? null : (
            <button type="button" className={going && !changed ? "btn btn--small" : "btn btn--primary"} data-help="planner.runAll" onClick={() => onSending(true)}>
              {going ? (changed ? "Send the changes" : "Send it again") : finished ? "Start it again" : "Start in game"}
            </button>
          )}
        </span>
      </div>
      {changed && going ? <p className="plan-list-changed">You changed the list since you sent it. Your game still does the old one.</p> : null}
      {mine && !queue?.clearing ? <GameWarnings queue={mine} /> : null}
      {(doing?.taken && doing.notes?.length ? doing.notes : []).map((n) => (
        <p key={n} className="queue-list-why">
          {n}
        </p>
      ))}
      {undo ? (
        <div className="plan-undo" role="status">
          {undo.what}
          <button
            type="button"
            className="btn btn--ghost btn--small"
            onClick={() => {
              putList(undo.list);
              setPicked(loadThen());
              setUndo(undefined);
            }}
          >
            Undo
          </button>
        </div>
      ) : null}
      <ol className="plan-goals">
        {firstRow && firstRow.state !== "done" ? <GameRow row={firstRow} when={when} /> : null}
        {shown.map((l, i) => {
          const r = l.row;
          const ended = r && (r.state === "done" || r.state === "short");
          return (
            <li key={l.key} className={`plan-goal${"stop" in l && l.stop ? " is-stuck" : ""}${r ? ` is-${r.state}` : ""}`}>
              <span className="plan-goal-order">
                <button type="button" disabled={i === 0} title="Do this one earlier" aria-label={`Move ${l.title} up`} onClick={() => move(i, -1)}>
                  ▲
                </button>
                <button type="button" disabled={i === list.length - 1} title="Do this one later" aria-label={`Move ${l.title} down`} onClick={() => move(i, 1)}>
                  ▼
                </button>
              </span>
              <span className="plan-goal-body">
                {"tab" in l && l.tab ? (
                  <button type="button" className="plan-goal-main" title="Open this goal" onClick={() => selectTab(l.tab.id)}>
                    <span className="plan-goal-name">
                      <GoalDot color={l.tab.meta.color} /> {l.title}
                      {l.s?.now && !r ? <span className="planner-tab-now"> ▶ now</span> : null}
                    </span>
                  </button>
                ) : (
                  <span className="plan-goal-main is-plain">
                    <span className="plan-goal-name">{l.title}</span>
                  </span>
                )}
                {"extra" in l.e ? (
                  l.left?.done ? (
                    <span className="planner-hint">
                      Done.{" "}
                      <button type="button" className="btn btn--ghost btn--small" onClick={() => change(l.e, (x) => ("extra" in x ? { ...x, extra: again(x.extra) } : x))}>
                        Do it again
                      </button>
                    </span>
                  ) : (
                    <Amount key={`${l.key}|${JSON.stringify(sent.extras[l.key] ?? 0)}`} x={l.e.extra} onChange={(to) => change(l.e, (x) => ("extra" in x ? { ...x, extra: { ...x.extra, ...to } } : x))} />
                  )
                ) : null}
                {"why" in l && l.why && !l.left?.done ? <span className="queue-list-why">{l.why}.</span> : null}
                {r && r.state !== "done" && r.sub ? <span className={r.state === "short" ? "queue-list-why" : "planner-hint"}>{r.state === "short" ? (timeUp(r.sub) ? `Not there in time: ${r.sub}.` : `The game left it: ${r.sub}.`) : r.sub}</span> : null}
                {"tab" in l && l.s?.fraction !== undefined && l.s.fraction > 0.001 && l.s.fraction < 0.999 ? (
                  <span className="planner-tab-track" aria-hidden="true">
                    <span style={{ width: `${(l.s.fraction * 100).toFixed(1)}%`, background: l.tab!.meta.color }} />
                  </span>
                ) : null}
              </span>
              <span className="plan-goal-state">
                {"stop" in l && l.stop ? (
                  <StopNote stop={l.stop} tab={l.tab!} />
                ) : (
                  <>
                    <span className="plan-goal-time">
                      {"tab" in l && !l.s?.planned ? "working it out…" : "tab" in l && l.s && goalDone(l.s) ? "done" : l.hours > 1e-9 ? planHours(l.hours) : "left" in l ? "" : "ready, nothing left to do"}
                    </span>
                    {l.late > 0 && !ended ? (
                      <span className="planner-hint" data-help="planner.luck">
                        could be {formatHours(l.hours + l.late)}
                      </span>
                    ) : null}
                  </>
                )}
                <span className="planner-hint">
                  {r?.state === "done" || r?.state === "short" ? `${r.state === "done" ? "✓ done" : "left"}${r.at !== undefined ? ` at ${when(r.at)}` : " in your game"}` : r?.state === "now" ? "▶ now" : r?.from !== undefined ? `from about ${when(r.from)}` : ""}
                </span>
              </span>
              {"extra" in l.e && l.e.extra.stop === "hours" ? <span /> : <Limit key={`${l.key}|${l.e.limit ?? ""}`} title={l.title} value={l.e.limit} onChange={(limit) => change(l.e, (x) => ({ ...x, limit }))} />}
              <span className="plan-goal-acts">
                {"tab" in l && l.tab ? (
                  <button type="button" className="btn btn--ghost btn--small" title="Mark it done and take it out of the plan" onClick={() => act(`${l.title} marked done.`, () => setGoalMeta(l.tab!.id, { done: true }))}>
                    ✓
                  </button>
                ) : null}
                <button
                  type="button"
                  className="btn btn--ghost btn--small"
                  title={"tab" in l ? "Remove this goal" : "Take it out of the list"}
                  aria-label={`Remove ${l.title}`}
                  onClick={() => act(`Removed ${l.title}.`, () => ("tab" in l && l.tab ? removeTab(l.tab.id) : setList(list.filter((e) => keyOf(e) !== l.key))))}
                >
                  ✕
                </button>
              </span>
            </li>
          );
        })}
      </ol>
      {empty ? null : (
        <div className={`plan-list-then${thenRow ? " is-now" : ""}`}>
          <ThenPicker then={then} options={options.value} error={options.error} onPick={(t) => (saveThen(t), setPicked(t))} />
          {thenRow ? <span className="planner-hint">▶ now: {thenRow.name}</span> : null}
        </div>
      )}
      {total > 0.02 && !finished ? (
        <p className="planner-hint" data-help="planner.total">
          About {formatHours(total)} {going && !changed ? "to go" : "in all"}{untimed.length ? `, plus ${untimed.join(" and ")}` : ""}{going && !changed ? "" : `: done about ${clock(total, now)} if it starts now`}.
          {late > Math.max(0.25, total * 0.1) ? ` With bad luck on the drops it can be ${formatHours(total + late)}.` : ""}
        </p>
      ) : null}
      <div className="plan-list-foot">
        <span data-help="queue.add">
          <Select className="select" aria-label="Add to the list" value="" onChange={(v) => { const x = add.find((o) => o.value === v); if (x) setList([...list, { extra: x.make() }]); }}>
            <option value="">{options.value || options.error ? "+ Add Slayer, a dungeon or money" : "+ Add Slayer, a dungeon or money (looking…)"}</option>
            {add.map((o) => (
              <option key={o.value} value={o.value}>
                {o.label}
              </option>
            ))}
          </Select>
        </span>
        <FillNight have={total} taken={active} onFill={(what, before) => setUndo({ what, list: before })} />
        <SavedLists empty={empty} onLoad={(what, run) => act(what, () => (run(), setPicked(loadThen())))} />
        <DoneGoals tabs={tabs} name={name} />
      </div>
      {sending ? (
        <PlanDialog
          tabs={tabs}
          steps={steps}
          name={name}
          stale={stale}
          then={then}
          onSent={() => {
            setSent({ extras: loadSent(), lines: loadLines() });
            void api.gameQueue().then(onQueue);
          }}
          onClose={() => onSending(false)}
        />
      ) : null}
    </section>
  );
}

/** What the game does for the list before the first line of it. */
function GameRow({ row, when }: { row: Row; when: (time: number) => string }) {
  return (
    <li className={`plan-goal is-${row.state}`}>
      <span />
      <span className="plan-goal-body">
        <span className="plan-goal-name">{row.name}</span>
        {row.sub ? <span className="planner-hint">{row.sub}</span> : null}
      </span>
      <span className="plan-goal-state">
        <span className="plan-goal-time">{row.hours > 0 ? formatHours(row.hours) : ""}</span>
        <span className="planner-hint">{row.state === "now" ? "▶ now" : row.from !== undefined ? `from about ${when(row.from)}` : ""}</span>
      </span>
    </li>
  );
}

/** The hours a line gets at most. Empty: as long as it takes. */
function Limit({ title, value, onChange }: { title: string; value?: number; onChange: (hours: number | undefined) => void }) {
  const [text, setText] = useState(value ? String(value) : "");
  const put = () => {
    const hours = Number(text.replace(",", "."));
    const limit = Number.isFinite(hours) && hours > 0 ? Math.min(500, hours) : undefined;
    setText(limit ? String(limit) : "");
    if (limit !== value) onChange(limit);
  };
  return (
    <label className={`plan-limit${value ? " is-set" : ""}`} data-help="planner.limit" title="Move on to the next one after this many hours, done or not">
      <span>at most</span>
      <input className="input sim-number sim-number--small" inputMode="decimal" aria-label={`${title}: hours at most`} placeholder="–" value={text} onChange={(e) => setText(e.target.value)} onBlur={put} onKeyDown={(e) => e.key === "Enter" && put()} />
      <span>h</span>
    </label>
  );
}

/** "Fill my night": the closest guild ranks and levels for the hours that are left, as goals. */
function FillNight({ have, taken, onFill }: { have: number; taken: PlanTab[]; onFill: (what: string, before: WholeList) => void }) {
  const [hours, setHours] = useState(() => localStorage.getItem(NIGHT_KEY) ?? "8");
  const [busy, setBusy] = useState(false);
  const [note, setNote] = useState<string>();
  const fill = async () => {
    const night = Number(hours) || 0;
    const left = night - have;
    setNote(undefined);
    if (night <= 0) return setNote("Say how many hours.");
    if (left < 0.25) return setNote(`Your list is about ${formatHours(have)} already.`);
    setBusy(true);
    const before = wholeList();
    try {
      // The skills the list trains already, or works on for a rank.
      const skills = new Set(taken.flatMap((t) => t.goals.flatMap((g) => [g.skill, /^(?:mt|rank):MelvorBase:([A-Za-z]+)/.exec(g.group ?? "")?.[1], ...(g.skills ?? [])]).flatMap((s) => (s ? [s.slice(s.indexOf(":") + 1).toLowerCase()] : []))));
      let added = 0;
      let time = 0;
      for (const p of fillNight(await api.next(), left, skills)) {
        try {
          if ("rank" in p) await planRank(p.rank, true);
          else addGoalTab([{ id: newGoalId(), kind: "level", skill: p.level.skill, target: p.level.level, method: "fastest" }], undefined, true);
          added++;
          time += p.hours;
        } catch {
          // None of this rank's tasks can be planned: the others still can.
        }
      }
      if (added === 0) setNote("Nothing short enough for it: every rank and level you're close to takes longer.");
      else onFill(`Added ${added} ${added === 1 ? "goal" : "goals"}, about ${formatHours(time)}. Take out what you don't want.`, before);
    } catch (e) {
      setNote(e instanceof Error ? e.message : "That didn't work.");
    } finally {
      setBusy(false);
    }
  };
  return (
    <span className="queue-row" data-help="planner.night">
      <button type="button" className="btn" disabled={busy} onClick={() => void fill()}>
        {busy ? "Looking…" : "Fill my night"}
      </button>
      <input
        className="input sim-number sim-number--small"
        type="number"
        min={1}
        max={48}
        aria-label="Hours to fill"
        value={hours}
        onChange={(e) => {
          setHours(e.target.value);
          try {
            localStorage.setItem(NIGHT_KEY, e.target.value);
          } catch {
            /* storage unavailable: only for this time */
          }
        }}
      />
      <span className="planner-hint">hours</span>
      {note ? <span className="planner-hint" role="status">{note}</span> : null}
    </span>
  );
}

/** Lists kept under a name: save this one, and do an old one again. */
function SavedLists({ empty, onLoad }: { empty: boolean; onLoad: (what: string, run: () => void) => void }) {
  const [lists, setLists] = useState(savedLists);
  const [name, setName] = useState("");
  const [error, setError] = useState<string>();
  const input = useRef<HTMLInputElement>(null);
  useEffect(() => setError(undefined), [name]);
  if (empty && lists.length === 0) return null;
  const save = () => {
    const as = name.trim();
    if (!as) return input.current?.focus();
    if (!saveAs(as)) return setError("There's no room left to save it.");
    setLists(savedLists());
    setName("");
  };
  return (
    <Popover label={`Saved lists${lists.length ? ` (${lists.length})` : ""} ▾`} className="btn" align="left" data-help="planner.saved" panelClass="plan-saved">
      {(close) => (
        <>
          {empty ? null : (
            <div className="queue-row">
              <input ref={input} className="input" aria-label="Name for this list" placeholder="Name this list, like “Slayer, then fish”" value={name} onChange={(e) => setName(e.target.value)} onKeyDown={(e) => e.key === "Enter" && save()} />
              <button type="button" className="btn btn--small" disabled={!name.trim()} onClick={save}>
                {lists.some((l) => l.name === name.trim()) ? "Save over it" : "Save"}
              </button>
            </div>
          )}
          {error ? <p className="queue-error">{error}</p> : null}
          {lists.length === 0 ? <p className="planner-pop-hint">Nothing saved yet. Save this list to do it again with one press.</p> : null}
          {lists.map((l) => (
            <div key={l.name} className="planner-pop-row">
              <button type="button" className="planner-pop-item" title="Put it in place of the list there is now" onClick={() => (close(), onLoad(`Opened “${l.name}” in place of your list.`, () => openSaved(l)))}>
                {l.name}
                <span className="planner-hint">{l.list.length + l.goals.filter((g, i, all) => all.findIndex((x) => (x.group ?? x.id) === (g.group ?? g.id)) === i && !l.list.some((e) => "goal" in e && e.goal === (g.group ?? g.id))).length} things</span>
              </button>
              <button type="button" className="btn btn--ghost btn--small" aria-label={`Delete ${l.name}`} title="Delete this saved list" onClick={() => window.confirm(`Delete the saved list “${l.name}”?`) && (forget(l.name), setLists(savedLists()))}>
                ✕
              </button>
            </div>
          ))}
        </>
      )}
    </Popover>
  );
}
