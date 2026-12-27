import { useEffect, useState } from "react";
import { api } from "../api/client";
import type { CombatSetup, EquipmentState, JobStatus, OptimizeCandidate, OptimizeRequest, OptimizeResult, SimRequest, SimResult, SimSlot, SimStopKind } from "../api/types";
import { CandidateGear } from "../components/combat/CandidateGear";
import { JobProgress } from "../components/combat/JobProgress";
import { FightSetup } from "../components/combat/FightSetup";
import { SlayerTaskMark, slayerTaskText } from "../components/combat/SlayerTaskMark";
import { enemyPickerOptions } from "../components/combat/enemyOptions";
import { GearEditor } from "../components/combat/GearEditor";
import type { PinProps } from "../components/combat/PinButton";
import { IconPicker } from "../components/IconPicker";
import { ItemIcon } from "../components/ItemIcon";
import { FightInGame } from "../components/RunInGame";
import { combatRequestOf, getCombatLoadout, setCombatLoadout, useCombatLoadout } from "../data/combatLoadout";
import type { CombatLoadoutState } from "../data/combatLoadout";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { formatNumber } from "../lib/format";
import { useCombatResult } from "../data/useCombatResult";
import { CombatEnemies, CombatStats } from "./CombatEnemies";
import { CombatTraining } from "./CombatTraining";
import { trainingBadge, useTrainingJob } from "../data/useTrainingJob";
import { slayerBadge, useSlayerJobs } from "../data/useSlayerJob";
import { CombatSlayer } from "./CombatSlayer";
import { jobPercent, usePolledJob, type JobEndpoints } from "../data/usePolledJob";
import { foodOption, formatDuration, Results, StopRow, Targets, ToolbeltGrid } from "./SimulatorsScreen";
import { Select } from "../components/Select";

const COMBAT_SKILLS: [string, string][] = [
  ["", "stance's main skill"],
  ["MelvorBase:Attack", "Attack"],
  ["MelvorBase:Strength", "Strength"],
  ["MelvorBase:Defence", "Defence"],
  ["MelvorBase:Hitpoints", "Hitpoints"],
  ["MelvorBase:Ranged", "Ranged"],
  ["MelvorBase:Magic", "Magic"],
  ["MelvorBase:Prayer", "Prayer"],
  ["MelvorBase:Slayer", "Slayer"],
];

const STYLES: [string, string][] = [
  ["", "Any style"],
  ["MelvorBase:Melee", "Melee"],
  ["MelvorBase:Ranged", "Ranged"],
  ["MelvorBase:Magic", "Magic"],
];

/** Enemies grouped by area (lowest level first), dungeons first. */
const SIM_JOB: JobEndpoints<SimRequest, JobStatus<SimResult>> = { start: api.combatSimStart, status: api.combatSimStatus, cancel: api.combatSimCancel };
const BEST_JOB: JobEndpoints<OptimizeRequest, JobStatus<OptimizeResult>> = {
  start: api.combatOptimizeStart,
  status: api.combatOptimizeStatus,
  cancel: api.combatOptimizeCancel,
};

/** A finished job's error: "Cancelled." is shown as a hint, anything else as an error. */
function JobError({ error }: { error?: string }) {
  if (!error) return null;
  return <p className={error === "Cancelled." ? "sim-hint" : "sim-error"}>{error}</p>;
}

function n(v: number): string {
  return v >= 100 ? formatNumber(Math.round(v)) : v >= 10 ? v.toFixed(1) : v.toFixed(2);
}

/**
 * Combat simulator: the editable combat loadout on the left with the stats it gives, an enemy or a full
 * dungeon run on the right, simulated tick by tick until a stop condition or the first death, a loadout
 * finder for the chosen fight, and the loadout's fight against every enemy.
 */
export function CombatSimScreen({ hostConnected }: { hostConnected: boolean }) {
  const { version } = useGameData();
  const equipment = useFetch<EquipmentState>(hostConnected ? api.equipment : null, `equipment@${version}`);
  if (!hostConnected) {
    return (
      <div className="screen">
        <div className="empty-state">
          <div className="empty-state-title">The combat simulator needs the tool running</div>
          <div className="empty-state-text">It starts from your save's levels, gear and food.</div>
        </div>
      </div>
    );
  }
  return (
    <div className="screen loadout-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Combat simulator</h1>
          <p className="screen-subtitle">
            Fights one enemy again and again, or a dungeon wave after wave (its chest on completion), tick by tick with every effect.
            The run ends at the first death, as combat does in game. Click a slot to pick its item (owned gear first); the stats and
            the All enemies table update as you change gear. Changes stay in the tool.
          </p>
        </div>
      </header>
      {equipment.value ? <CombatSimBody equipment={equipment.value} version={version} /> : <p className="empty-inline">{equipment.error ?? "Loading gear…"}</p>}
    </div>
  );
}


type SearchMode = "search" | "none";

/** What the loadout finders keep: the pinned loadout cells with their current values (null: keep empty). */
function pinnedKeep(
  pinned: Record<string, boolean>,
  loadout: CombatLoadoutState,
  equipment: EquipmentState,
  toolbeltSlots: SimSlot[],
  toolbelt: Record<string, string | null>,
  fight: CombatSetup | undefined,
  prayerMode: SearchMode,
  imbMode: SearchMode,
): Record<string, string | null> {
  const worn: Record<string, string> =
    loadout.equipment ?? Object.fromEntries(equipment.equipped.filter((e) => !e.occupied).map((e) => [e.slot, e.item.id]));
  const keep: Record<string, string | null> = {};
  for (const s of equipment.slots) if (pinned[s.id]) keep[s.id] = worn[s.id] ?? null;
  for (const s of toolbeltSlots) if (pinned[`tb:${s.id}`]) keep[`tb:${s.id}`] = (s.id in toolbelt ? toolbelt[s.id] : s.current?.id) ?? null;
  const prayerSlots = fight?.prayerSlots ?? 0;
  if (prayerMode === "search") for (let i = 0; i < prayerSlots; i++) if (pinned[`pr:${i}`]) keep[`pr:${i}`] = fight?.prayers[i] ?? null;
  if (imbMode === "search" && pinned.imb) keep.imb = fight?.imbuement ?? null;
  return keep;
}

function CombatSimBody({ equipment, version }: { equipment: EquipmentState; version: string }) {
  const setupFetch = useFetch(() => api.simSetup("combat"), `combat@${version}`);
  const setup = setupFetch.value;
  const loadout = useCombatLoadout();
  const creq = combatRequestOf(loadout);
  const creqKey = JSON.stringify(creq);
  const fighting = useFetch(() => api.combatSetup(creq), `fight|${creqKey}|${version}`);
  const [actionId, setActionId] = useState<string>();
  const [toolbelt, setToolbelt] = useState<Record<string, string | null>>({});
  const [food, setFood] = useState(""); // "" = the loadout's food, "none", or an item id
  const [foodCount, setFoodCount] = useState("");
  const [unlimited, setUnlimited] = useState(false);
  const [stopKind, setStopKind] = useState<SimStopKind>("hours");
  const [stopValue, setStopValue] = useState<Record<SimStopKind, string>>({ hours: "8", level: "", supplies: "", event: "100" });
  const [levelSkill, setLevelSkill] = useState("");
  const [stopTarget, setStopTarget] = useState<string>();
  const sim = usePolledJob(SIM_JOB);
  const result = sim.status?.result;
  const running = sim.busy;
  // Best-loadout finder: what it keeps (pins on the loadout cells), its prayer/imbuement modes and its result.
  // Your pin choices; a slot the save hasn't unlocked (Ring Slot 2, combat utility slots) is pinned (empty) until you unpin it.
  const [pinChoice, setPinChoice] = useState<Record<string, boolean>>({});
  const [prayerMode, setPrayerMode] = useState<SearchMode>("search");
  const [imbMode, setImbMode] = useState<SearchMode>("search");
  // "Non-consumable toolbelt items only": shared by Best loadout and Where to train.
  const [nonConsumable, setNonConsumable] = useState(false);
  const bestJob = usePolledJob(BEST_JOB);
  const best = bestJob.status?.result;
  const bestBusy = bestJob.busy;
  const [tab, setTab] = useState<"sim" | "best" | "train" | "slayer" | "enemies">("sim");
  const training = useTrainingJob();
  const slayer = useSlayerJobs();
  const combat = useCombatResult(version, tab === "enemies");
  // What the save is fighting right now (its enemy id), for the "Current enemy" shortcut.
  const live = useFetch(api.live, `live@${version}`);
  const liveEnemy = live.value?.kind === "combat" ? live.value.actionId : undefined;
  const currentAction = liveEnemy ? setup?.actions.find((a) => a.id === liveEnemy) : undefined;
  const targets = useFetch(actionId ? () => api.simTargets("combat", actionId) : null, `combat|${actionId}|${version}`);
  useEffect(() => {
    if (setup && !actionId) setActionId(setup.actions.find((a) => !a.group?.startsWith("Dungeons"))?.id ?? setup.actions[0]?.id);
  }, [setup, actionId]);
  useEffect(() => {
    setStopTarget(undefined);
    sim.reset();
    bestJob.reset();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [actionId]);

  const fs = fighting.value;
  const loadoutFood = loadout.setup.food === "none" ? undefined : (loadout.setup.food ?? fs?.food);
  const effectiveFood = food === "none" ? undefined : food || loadoutFood;
  const chosenFood = setup?.foods.find((f) => f.item.id === effectiveFood);
  const action = setup?.actions.find((a) => a.id === actionId);
  const dungeon = !!action?.group?.startsWith("Dungeons");

  const lockedSlots: Record<string, string> = {};
  for (const s of equipment.slots) if (s.locked) lockedSlots[s.id] = s.locked;
  for (const s of setup?.toolbelt ?? []) if (s.locked) lockedSlots[`tb:${s.id}`] = s.locked;
  const pinned: Record<string, boolean> = { ...Object.fromEntries(Object.keys(lockedSlots).map((k) => [k, true])), ...pinChoice };

  const pins: PinProps = {
    pinned: (key) => !!pinned[key],
    toggle: (key) => setPinChoice((p) => ({ ...p, [key]: !(p[key] ?? key in lockedSlots) })),
    locked: (key) => lockedSlots[key],
    disabled: (key) =>
      key.startsWith("pr:") && prayerMode === "none"
        ? "Prayers are set to none in the best-loadout finder"
        : key === "imb" && imbMode === "none"
          ? "Imbuement is set to none in the best-loadout finder"
          : undefined,
  };

  const run = () => {
    if (!actionId) return;
    setTab("sim");
    const req: SimRequest = {
      action: actionId,
      toolbelt: Object.keys(toolbelt).length ? toolbelt : undefined,
      food: effectiveFood ?? "none",
      foodCount: foodCount ? Number(foodCount) : chosenFood && chosenFood.owned === 0 ? 1000 : undefined,
      trapless: false,
      bait: false,
      unlimited,
      stopKind,
      stopValue: Number(stopValue[stopKind]) || 0,
      stopTarget: stopKind === "event" ? (stopTarget ?? targets.value?.[0]?.id) : stopKind === "level" ? levelSkill || undefined : undefined,
      combat: creq,
    };
    void sim.start(req);
  };

  const find = (req: OptimizeRequest) => {
    setTab("best");
    void bestJob.start(req);
  };

  /** Wear a found loadout; `asFound`: its prayers and imbuement too, whatever the finder's modes (Slayer masters). */
  const use = (c: OptimizeCandidate, asFound = false) => {
    setCombatLoadout({
      dirty: true,
      equipment: c.equipment,
      setup: {
        ...getCombatLoadout().setup,
        stance: c.stance.id,
        spell: c.spell?.id,
        prayers: asFound || prayerMode === "search" ? c.prayers.map((p) => p.id) : [],
        imbuement: asFound || imbMode === "search" ? (c.imbuement?.id ?? "none") : "none",
      },
    });
    const tb: Record<string, string | null> = {};
    for (const s of setup?.toolbelt ?? []) {
      const id = c.toolbelt[s.id] ?? null;
      if (id !== (s.current?.id ?? null)) tb[s.id] = id;
    }
    setToolbelt(tb);
  };

  return (
    <div className="combat-layout">
      <aside className="combat-left">
        <GearEditor state={equipment} pins={pins} />
        {fs ? <FightSetup setup={fs} pins={pins} /> : <p className="empty-inline">{fighting.error ?? "Loading…"}</p>}
        {setup ? (
          <section className="loadout-section">
            <h2 className="section-heading" data-help="csim.toolbelt">
              Combat toolbelt{" "}
              {Object.keys(toolbelt).length ? (
                <button type="button" className="btn btn--ghost btn--small" onClick={() => setToolbelt({})}>
                  reset to save
                </button>
              ) : null}
            </h2>
            <ToolbeltGrid slots={setup.toolbelt} overrides={toolbelt} onChange={setToolbelt} pins={pins} />
          </section>
        ) : null}
        {combat.result ? <CombatStats result={combat.result} /> : null}
      </aside>

      <div className="combat-right">
        {!setup ? (
          <p className="empty-inline">{setupFetch.error ?? "Loading…"}</p>
        ) : (
          <>
            <div className="csim-controls">
              <div className="csim-stack">
                <section className="sim-section">
                  <h4 className="skill-title csim-enemy-head" data-help="csim.enemy">
                    Enemy or dungeon
                    {currentAction ? (
                      <button
                        type="button"
                        className="btn btn--ghost btn--small csim-current"
                        data-help="csim.current"
                        disabled={currentAction.id === actionId}
                        onClick={() => setActionId(currentAction.id)}
                        title={`The enemy you're fighting in game: ${currentAction.name}`}
                      >
                        <ItemIcon icon={currentAction.icon} name={currentAction.name} size={16} /> Current enemy
                      </button>
                    ) : null}
                  </h4>
                  <IconPicker
                    value={actionId}
                    options={enemyPickerOptions(setup.actions)}
                    onChange={(id) => id && setActionId(id)}
                    title="Pick an enemy (by area) or a dungeon (shown with its boss)"
                  />
                  {action?.unlocked ? (
                    <div className="csim-in-game">
                      <FightInGame key={action.id} kind={dungeon ? "dungeon" : "enemy"} id={action.id} name={action.name} small />
                    </div>
                  ) : null}
                  {action && !action.unlocked ? (
                    <p className="sim-hint sim-hint--warn">You haven't unlocked this yet; the simulation shows what it would be like.</p>
                  ) : null}
                  {action?.slayerTasks?.length ? (
                    <p className="sim-hint">
                      <SlayerTaskMark tasks={action.slayerTasks} /> Current Slayer task ({slayerTaskText(action.slayerTasks)}): "on a Slayer task" bonuses apply, and kills give Slayer XP
                      and coins, until the task's remaining kills are done (then the bonuses end too). With "Slayer task" ticked the task never
                      ends.
                    </p>
                  ) : null}
                </section>

                <section className="sim-section">
                  <h4 className="skill-title" data-help="csim.food">Food</h4>
                  <IconPicker
                    value={effectiveFood}
                    options={setup.foods.map((f) => foodOption(f, setup.savedFood?.id))}
                    noneLabel="No food"
                    onChange={(id) => setFood(id === undefined ? "none" : id)}
                    changed={food !== ""}
                    title="Auto-eat food"
                  />
                  <div className="csim-food-row">
                    {effectiveFood ? (
                      <label className="field">
                        <span className="field-label">How many</span>
                        <input
                          className="input"
                          type="number"
                          min={0}
                          placeholder={chosenFood ? `${formatNumber(chosenFood.owned || 1000)} ${chosenFood.owned ? "(bank)" : "(assumed)"}` : "bank"}
                          value={foodCount}
                          onChange={(e) => setFoodCount(e.target.value)}
                        />
                      </label>
                    ) : null}
                    <label className="toggle" data-help="csim.unlimited" title="Ignore how much food, runes and ammo you have">
                      <input type="checkbox" checked={unlimited} onChange={(e) => setUnlimited(e.target.checked)} />
                      Unlimited food, runes and ammo
                    </label>
                  </div>
                </section>
              </div>

              <section className="sim-section csim-run">
                <h4 className="skill-title" data-help="csim.stop">Run until</h4>
                <StopRow kind="hours" current={stopKind} onPick={setStopKind}>
                  <input className="input sim-number" type="number" min={0.1} step="any" value={stopValue.hours}
                    onChange={(e) => setStopValue((v) => ({ ...v, hours: e.target.value }))} /> hours
                </StopRow>
                <StopRow kind="level" current={stopKind} onPick={setStopKind}>
                  <Select className="select sim-target" value={levelSkill} onChange={(v) => setLevelSkill(v)}>
                    {COMBAT_SKILLS.map(([id, name]) => (
                      <option key={id} value={id}>
                        {name}
                      </option>
                    ))}
                  </Select>{" "}
                  level <input className="input sim-number sim-number--small" type="number" min={2} max={120} placeholder="80" value={stopValue.level}
                    onChange={(e) => setStopValue((v) => ({ ...v, level: e.target.value }))} />
                </StopRow>
                <StopRow kind="supplies" current={stopKind} onPick={setStopKind}>
                  food runs out (runs end anyway when runes or ammo run out)
                </StopRow>
                <StopRow kind="event" current={stopKind} onPick={setStopKind}>
                  <input className="input sim-number sim-number--small" type="number" min={1} value={stopValue.event}
                    onChange={(e) => setStopValue((v) => ({ ...v, event: e.target.value }))} /> ×
                  <Select className="select sim-target" value={stopTarget ?? targets.value?.[0]?.id ?? ""} onChange={(v) => setStopTarget(v)}>
                    {(targets.value ?? []).map((t) => (
                      <option key={t.id} value={t.id}>
                        {t.name} ({t.kind})
                      </option>
                    ))}
                  </Select>
                </StopRow>
                {running ? (
                  <button type="button" className="btn sim-run" data-help="csim.simulate" onClick={sim.cancel}>
                    Cancel
                  </button>
                ) : (
                  <button type="button" className="btn btn--primary sim-run" data-help="csim.simulate" disabled={!actionId || (stopKind === "level" && !stopValue.level)} onClick={run}>
                    Simulate
                  </button>
                )}
                {sim.error ? <p className="sim-error">{sim.error}</p> : null}
              </section>
            </div>

            {actionId ? (
              <BestLoadout
                target={actionId}
                targetName={action?.name ?? ""}
                dungeon={dungeon}
                equipment={equipment}
                fight={fs}
                toolbeltSlots={setup.toolbelt}
                toolbelt={toolbelt}
                pinned={pinned}
                prayerMode={prayerMode}
                onPrayerMode={setPrayerMode}
                imbMode={imbMode}
                onImbMode={setImbMode}
                nonConsumable={nonConsumable}
                onNonConsumable={setNonConsumable}
                busy={bestBusy}
                error={bestJob.error}
                onFind={find}
                onCancel={bestJob.cancel}
              />
            ) : null}

            <div className="tabs csim-tabs" role="tablist" data-help="csim.tabs">
              <button type="button" role="tab" aria-selected={tab === "sim"} className={tab === "sim" ? "tab tab--active" : "tab"} onClick={() => setTab("sim")}>
                Simulation
                {running ? (
                  <span className="tab-count">{sim.status ? jobPercent(sim.status.fraction) : "…"}</span>
                ) : result ? (
                  <span className="tab-count">{formatDuration(result.hours)}</span>
                ) : null}
              </button>
              <button type="button" role="tab" aria-selected={tab === "best"} className={tab === "best" ? "tab tab--active" : "tab"} onClick={() => setTab("best")}>
                Best loadouts
                {bestBusy ? (
                  <span className="tab-count">{bestJob.status ? jobPercent(bestJob.status.fraction) : "…"}</span>
                ) : best ? (
                  <span className="tab-count">{best.best.length}</span>
                ) : null}
              </button>
              <button type="button" role="tab" aria-selected={tab === "train"} className={tab === "train" ? "tab tab--active" : "tab"} onClick={() => setTab("train")}>
                Training
                {trainingBadge(training) ? <span className="tab-count">{trainingBadge(training)}</span> : null}
              </button>
              <button type="button" role="tab" aria-selected={tab === "slayer"} className={tab === "slayer" ? "tab tab--active" : "tab"} onClick={() => setTab("slayer")}>
                Slayer masters
                {slayerBadge(slayer) ? <span className="tab-count">{slayerBadge(slayer)}</span> : null}
              </button>
              <button type="button" role="tab" aria-selected={tab === "enemies"} className={tab === "enemies" ? "tab tab--active" : "tab"} onClick={() => setTab("enemies")}>
                All enemies
                {combat.loading ? <span className="tab-count">{jobPercent(combat.fraction)}</span> : combat.result ? <span className="tab-count">{combat.result.enemies.length}</span> : null}
              </button>
            </div>

            {tab === "sim" ? (
              <div className="sim-results">
                {sim.status && !sim.status.finished ? (
                  <JobProgress fraction={sim.status.fraction}>
                    {sim.status.phase === "simulating" ? `Simulating · ${formatDuration(sim.status.hours)} of fighting so far` : "Starting…"} ·{" "}
                    {(sim.status.elapsedMs / 1000).toFixed(0)} s
                  </JobProgress>
                ) : null}
                <JobError error={sim.status?.error} />
                {result ? <Results result={result} /> : <p className="empty-inline">{running ? "Simulating…" : "Pick an enemy or a dungeon and press Simulate."}</p>}
                <Targets targets={result?.targets ?? targets.value ?? []} ran={!!result} />
              </div>
            ) : tab === "best" ? (
              <BestLoadoutResults status={bestJob.status} busy={bestBusy} onUse={use} />
            ) : tab === "train" ? (
              <CombatTraining
                job={training}
                levels={fs?.levels}
                request={() => ({
                  combat: creq,
                  pinned: pinnedKeep(pinned, loadout, equipment, setup.toolbelt, toolbelt, fs, prayerMode, imbMode),
                  toolbelt: Object.keys(toolbelt).length ? toolbelt : undefined,
                  prayers: prayerMode,
                  imbuement: imbMode,
                  nonConsumableToolbelt: nonConsumable,
                })}
                onUse={(spot, c) => {
                  use(c);
                  setActionId(spot.enemy.id);
                  setTab("sim");
                }}
              />
            ) : tab === "slayer" ? (
              <CombatSlayer
                jobs={slayer}
                combat={creq}
                onUse={(c) => {
                  use(c, true);
                  setTab("sim");
                }}
              />
            ) : (
              <CombatEnemies state={combat} />
            )}
          </>
        )}
      </div>
    </div>
  );
}

/** "Find the best loadout" for the chosen fight: what to search; what it keeps is pinned on the loadout cells. */
function BestLoadout({
  target,
  targetName,
  dungeon,
  equipment,
  fight,
  toolbeltSlots,
  toolbelt,
  pinned,
  prayerMode,
  onPrayerMode,
  imbMode,
  onImbMode,
  nonConsumable,
  onNonConsumable,
  busy,
  error,
  onFind,
  onCancel,
}: {
  target: string;
  targetName: string;
  dungeon: boolean;
  equipment: EquipmentState;
  fight?: CombatSetup;
  toolbeltSlots: SimSlot[];
  toolbelt: Record<string, string | null>;
  pinned: Record<string, boolean>;
  prayerMode: SearchMode;
  onPrayerMode: (m: SearchMode) => void;
  imbMode: SearchMode;
  onImbMode: (m: SearchMode) => void;
  nonConsumable: boolean;
  onNonConsumable: (v: boolean) => void;
  busy: boolean;
  error?: string;
  onFind: (req: OptimizeRequest) => void;
  onCancel: () => void;
}) {
  const loadout = useCombatLoadout();
  const [scope, setScope] = useState<"owned" | "reachable">("owned");
  const [includeRare, setIncludeRare] = useState(false);
  const [style, setStyle] = useState("");
  const [stance, setStance] = useState("");
  const stances = fight?.allStances ?? [];
  const prayerSlots = fight?.prayerSlots ?? 0;
  const allPrayersPinned = prayerSlots > 0 && Array.from({ length: prayerSlots }, (_, i) => pinned[`pr:${i}`]).every(Boolean);
  const imbPinned = !!pinned.imb;
  const pinCount = Object.values(pinned).filter(Boolean).length;

  const find = () => {
    const keep = pinnedKeep(pinned, loadout, equipment, toolbeltSlots, toolbelt, fight, prayerMode, imbMode);
    onFind({
      target,
      combat: combatRequestOf(loadout),
      scope,
      includeRare,
      pinned: keep,
      style: style || undefined,
      stance: stance || undefined,
      spell: pinned.spell ? (fight?.spell ?? "") : undefined,
      nonConsumableToolbelt: nonConsumable,
      prayers: prayerMode,
      imbuement: imbMode,
      toolbelt: Object.keys(toolbelt).length ? toolbelt : undefined,
    });
  };

  return (
    <section className="sim-section csim-best">
      <div className="csim-best-head">
        <h2 className="section-heading" data-help="csim.best">Best loadout for {targetName}</h2>
        <div className="csim-best-scope" data-help="csim.scope">
          <label className="toggle">
            <input type="radio" checked={scope === "owned"} onChange={() => setScope("owned")} /> Items I have
          </label>
          <label className="toggle" title="Also items your levels let you get: a recipe you can make, a drop in an area or dungeon you can enter, the shop, a chest">
            <input type="radio" checked={scope === "reachable"} onChange={() => setScope("reachable")} /> If I farm a bit
          </label>
          {scope === "reachable" ? (
            <label className="toggle" title="Off: drops rarer than 1 in 1,000 only count when you own them">
              <input type="checkbox" checked={includeRare} onChange={(e) => setIncludeRare(e.target.checked)} /> include very rare items
            </label>
          ) : null}
        </div>
      </div>

      <div className="csim-best-options">
        <label className="field">
          <span className="field-label">Style</span>
          <Select
            className="select"
            value={style}
            onChange={(v) => {
              setStyle(v);
              // A stance of another style can't be kept.
              if (v && stances.find((x) => x.item.id === stance)?.sub !== v) setStance("");
            }}
          >
            {STYLES.map(([id, name]) => (
              <option key={id} value={id}>
                {name}
              </option>
            ))}
          </Select>
        </label>
        <label className="field">
          <span className="field-label">Stance</span>
          <Select className="select" value={stance} onChange={(v) => setStance(v)} title="Only this stance (weapons that have it)">
            <option value="">Any stance</option>
            {stances
              .filter((x) => !style || x.sub === style)
              .map((x) => (
                <option key={x.item.id} value={x.item.id}>
                  {x.item.name}
                </option>
              ))}
          </Select>
        </label>
        <label className="field">
          <span className="field-label">Prayers</span>
          <Select className="select" value={allPrayersPinned ? "search" : prayerMode} disabled={allPrayersPinned}
            onChange={(v) => onPrayerMode(v as SearchMode)}>
            <option value="search">{allPrayersPinned ? "both pinned" : "find the best"}</option>
            <option value="none">none</option>
          </Select>
        </label>
        <label className="field">
          <span className="field-label">Imbuement</span>
          <Select className="select" value={imbPinned ? "search" : imbMode} disabled={imbPinned} onChange={(v) => onImbMode(v as SearchMode)}>
            <option value="search">{imbPinned ? "pinned" : "find the best"}</option>
            <option value="none">none</option>
          </Select>
        </label>
        <label className="toggle csim-best-toggle" title="Only toolbelt items with no use-up trigger (e.g. Bruiser Belt, Tainted Treant Cutting): no potions or charges">
          <input type="checkbox" checked={nonConsumable} onChange={(e) => onNonConsumable(e.target.checked)} /> non-consumable toolbelt items only
        </label>
      </div>

      <div className="csim-best-foot">
        <p className="sim-hint">
          {pinCount ? `${pinCount} pinned · ` : "Pin a loadout cell (its pin icon, on the left) to keep it as it is. "}
          {allPrayersPinned ? "Both prayers are pinned. " : ""}
          Ranked by {dungeon ? "dungeon runs" : "kills"} per hour, then HP lost per hour, then ammo used per hour; loadouts that die come last.
          Food, runes, ammo, potions and prayer points are assumed not to run out. Prayers and imbuements come from the ones you
          unlocked; "If I farm a bit" also counts items you can get whose ingredients you have or can get.
        </p>
        {busy ? (
          <button type="button" className="btn csim-find" data-help="csim.find" onClick={onCancel}>
            Cancel
          </button>
        ) : (
          <button type="button" className="btn btn--primary csim-find" data-help="csim.find" onClick={find}>
            Find the best loadout
          </button>
        )}
      </div>
      {error ? <p className="sim-error">{error}</p> : null}
    </section>
  );
}

/** The finder's ranked loadouts. */
function BestLoadoutResults({ status, busy, onUse }: { status?: JobStatus<OptimizeResult>; busy: boolean; onUse: (c: OptimizeCandidate) => void }) {
  const result = status?.result;
  const progress =
    status && !status.finished ? (
      <JobProgress fraction={status.fraction}>
        {status.phase === "screening"
          ? `Screening weapons and stances ${status.done}/${status.total}`
          : status.phase === "simulating"
            ? `Simulating the best ${status.done}/${status.total}`
            : "Starting…"}{" "}
        · {(status.elapsedMs / 1000).toFixed(0)} s
      </JobProgress>
    ) : null;
  if (!result)
    return (
      <div className="csim-best-results">
        {progress}
        <JobError error={status?.error} />
        {busy ? null : status?.error ? null : <p className="empty-inline">Press “Find the best loadout” to rank loadouts for this fight.</p>}
      </div>
    );
  return (
    <div className="csim-best-results">
      <p className="sim-hint">
        {formatNumber(result.screened)} loadouts screened, {result.simulated} simulated in {(result.ms / 1000).toFixed(1)} s. {result.notes.join(" ")}
      </p>
      {result.best.length === 0 ? <p className="empty-inline">Nothing found for these choices.</p> : null}
      <ol className="csim-candidates">
        {result.best.map((c, i) => (
          <li key={i} className={c.deathsPerHour > 0 ? "csim-candidate csim-candidate--dies" : "csim-candidate"}>
            <div className="csim-candidate-head">
              <strong>
                {c.dungeonsPerHour > 0 ? `${n(c.dungeonsPerHour)} runs/h · ` : ""}
                {n(c.killsPerHour)} kills/h
              </strong>
              <span>{formatNumber(Math.round(c.xpPerHour))} XP/h</span>
              <span>{formatNumber(Math.round(c.damageTakenPerHour))} HP lost/h</span>
              {c.ammoPerHour > 0 ? <span>{n(c.ammoPerHour)} ammo/h</span> : null}
              {c.deathsPerHour > 0 ? <span className="risk-text--deadly">dies {n(c.deathsPerHour)}/h</span> : null}
              <span className="csim-stance">
                {c.stance.name}
                {c.spell ? ` · ${c.spell.name}` : ""}
              </span>
              <button type="button" className="btn btn--small" onClick={() => onUse(c)}>
                Use this
              </button>
            </div>
            <CandidateGear c={c} />
          </li>
        ))}
      </ol>
    </div>
  );
}
