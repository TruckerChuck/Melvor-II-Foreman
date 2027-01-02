import type {
  AstroConstellation,
  AcquisitionNode,
  AreaInfo,
  TagInfo,
  EnemyDetail,
  EnemySummary,
  EquipmentState,
  ItemDetail,
  ItemSummary,
  StatInfo,
  SaveList,
  GamePaths,
  GamePathsRequest,
  CalcSkill,
  CalcTable,
  SyncStatus,
  TreeOptions,
  CombatRequest,
  CombatResult,
  SimResult,
  SimRequest,
  SimSetup,
  SimSkill,
  SimTarget,
  CombatSetup,
  HelpOverride,
  JobStatus,
  OptimizeRequest,
  OptimizeResult,
  SlayerMaster,
  SlayerMasterRequest,
  SlayerStatus,
  TrainRequest,
  TrainStatus,
  SellGoal,
  SellOrKeep,
  SkillRoute,
  Quest,
  LiveState,
  Money,
  WhatNext,
  Away,
  GearSlot,
  FoodList,
  FoodRequest,
  MasterySkill,
  EligibleEnemy,
  Mastery,
  UpdateInfo,
  UpdateProgress,
  PlanGoal,
  PlanLists,
  PlanBaseline,
  PlanResult,
  PlanTask,
  PlanTrack,
  PlanTrackNode,
  PlanFarming,
  PlanLoadout,
  PlanPassiveSetup,
  FightNeed,
  GameQueueState,
  QueueFight,
  QueueFood,
  QueueStep,
  QueueStepTools,
  QueueStock,
  QueueGear,
  QueueOutfit,
  QueueSets,
  QueueThen,
  Report,
} from "./types";

/** Error from the local host API (non-2xx). */
export class ApiError extends Error {
  constructor(
    readonly status: number,
    message: string,
  ) {
    super(message);
  }
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const res = await fetch(path, {
    ...init,
    signal: init?.signal,
    headers: { Accept: "application/json", ...(init?.body ? { "Content-Type": "application/json" } : {}) },
  });
  if (!res.ok) {
    // The host explains bad requests as { error }.
    const detail = await res
      .json()
      .then((b: { error?: string }) => b?.error)
      .catch(() => undefined);
    throw new ApiError(res.status, detail ?? `${init?.method ?? "GET"} ${path}: ${res.status}`);
  }
  if (res.status === 204 || res.status === 202) return undefined as T;
  return (await res.json()) as T;
}

export const api = {
  status: () => request<SyncStatus>("/api/status", { signal: AbortSignal.timeout(2500) }),
  items: () => request<ItemSummary[]>("/api/items"),
  itemStats: () => request<StatInfo[]>("/api/item-stats"),
  itemDetail: (id: string, type?: string) =>
    request<ItemDetail>(`/api/items/${encodeURIComponent(id)}${type ? `?type=${encodeURIComponent(type)}` : ""}`),
  tree: (id: string, o: TreeOptions) =>
    request<AcquisitionNode>(
      `/api/items/${encodeURIComponent(id)}/tree?qty=${o.quantity}&alternatives=${o.alternatives}&depth=${o.depth}` +
        `&quests=${o.quests}&automation=${o.automation}&group=${o.group}&available=${o.available}`,
    ),
  enemies: () => request<EnemySummary[]>("/api/enemies"),
  areas: () => request<AreaInfo[]>("/api/areas"),
  tags: () => request<TagInfo[]>("/api/tags"),
  enemy: (id: string) => request<EnemyDetail>(`/api/enemies/${encodeURIComponent(id)}`),
  equipment: () => request<EquipmentState>("/api/equipment"),
  calcSkills: () => request<CalcSkill[]>("/api/calc"),
  quests: () => request<Quest[]>("/api/quests"),
  live: () => request<LiveState>("/api/live"),
  money: () => request<Money>("/api/money"),
  sell: (goals: SellGoal[]) => request<SellOrKeep>("/api/sell", { method: "POST", body: JSON.stringify({ goals }) }),
  next: () => request<WhatNext>("/api/next"),
  away: (hours: number, skill: string) => request<Away>(`/api/away?hours=${hours}${skill ? `&skill=${encodeURIComponent(skill)}` : ""}`),
  calcRoute: (skill: string, to: number) => request<SkillRoute>(`/api/calc/${encodeURIComponent(skill)}/route?to=${to}`),
  gameQueue: () => request<GameQueueState>("/api/queue"),
  gameQueuePower: (on: boolean) => request<GameQueueState>("/api/queue/power", { method: "POST", body: JSON.stringify({ on }) }),
  queueCheck: (fights: { kind: string; id: string }[]) => request<QueueFight[]>("/api/queue/check", { method: "POST", body: JSON.stringify(fights) }),
  queueGear: (fights: FightNeed[]) => request<{ worn: QueueOutfit; fights: QueueGear[] }>("/api/queue/gear", { method: "POST", body: JSON.stringify(fights) }),
  queueSets: (master: string) => request<QueueSets>(`/api/queue/sets?master=${encodeURIComponent(master)}`),
  queueFood: (steps: QueueStep[]) => request<QueueFood[]>("/api/queue/food", { method: "POST", body: JSON.stringify(steps) }),
  queueStock: (steps: QueueStep[], hours: number) => request<QueueStock>("/api/queue/stock", { method: "POST", body: JSON.stringify({ steps, hours }) }),
  queueFoodLeft: () => request<QueueFood[]>("/api/queue/food"),
  queueTools: (steps: QueueStep[], potions: boolean) => request<QueueStepTools[]>("/api/queue/tools", { method: "POST", body: JSON.stringify({ steps, potions }) }),
  queueClear: () => request<GameQueueState>("/api/queue/clear", { method: "POST" }),
  report: () => request<Report | undefined>("/api/report"),
  reportSeen: () => request<void>("/api/report/seen", { method: "POST" }),
  queueThen: (hours: number) => request<QueueThen>(`/api/queue/then?hours=${hours}`),
  gameQueueSend: (body: { title: string; steps: QueueStep[]; keepGoing: boolean }) => request<GameQueueState>("/api/queue", { method: "POST", body: JSON.stringify(body) }),
  calcGear: (skill: string) => request<GearSlot[]>(`/api/calc/${encodeURIComponent(skill)}/gear`),
  food: (body: FoodRequest = {}) => request<FoodList>("/api/food", { method: "POST", body: JSON.stringify(body) }),
  foodSourceDefaults: () => request<Record<string, string>>("/api/food/sources/defaults"),
  masterySkills: () => request<MasterySkill[]>("/api/mastery"),
  astrology: () => request<AstroConstellation[]>("/api/astrology"),
  astrologyRare: (constellation: string) =>
    request<SimTarget[]>(`/api/astrology/rare?constellation=${encodeURIComponent(constellation)}`),
  mastery: (skill: string) => request<Mastery>(`/api/mastery/${encodeURIComponent(skill)}`),
  masteryTaskEnemies: (task: string) => request<EligibleEnemy[]>(`/api/mastery-task/enemies?task=${encodeURIComponent(task)}`),
  combatAllStart: (body: CombatRequest) => request<JobStatus<CombatResult>>("/api/combat/all", { method: "POST", body: JSON.stringify(body) }),
  combatAllStatus: (id: string) => request<JobStatus<CombatResult>>(`/api/combat/all/${encodeURIComponent(id)}`),
  combatAllCancel: (id: string) => request<void>(`/api/combat/all/${encodeURIComponent(id)}`, { method: "DELETE" }),
  combatOptimizeStart: (body: OptimizeRequest) =>
    request<JobStatus<OptimizeResult>>("/api/combat/optimize", { method: "POST", body: JSON.stringify(body) }),
  combatOptimizeStatus: (id: string) => request<JobStatus<OptimizeResult>>(`/api/combat/optimize/${encodeURIComponent(id)}`),
  combatOptimizeCancel: (id: string) => request<void>(`/api/combat/optimize/${encodeURIComponent(id)}`, { method: "DELETE" }),
  combatSimStart: (body: SimRequest) => request<JobStatus<SimResult>>("/api/combat/sim", { method: "POST", body: JSON.stringify(body) }),
  combatSimStatus: (id: string) => request<JobStatus<SimResult>>(`/api/combat/sim/${encodeURIComponent(id)}`),
  combatSimCancel: (id: string) => request<void>(`/api/combat/sim/${encodeURIComponent(id)}`, { method: "DELETE" }),
  combatTrainStart: (body: TrainRequest) =>
    request<TrainStatus>("/api/combat/train", { method: "POST", body: JSON.stringify(body) }),
  combatTrainStatus: (id: string) => request<TrainStatus>(`/api/combat/train/${encodeURIComponent(id)}`),
  combatTrainCancel: (id: string) => request<void>(`/api/combat/train/${encodeURIComponent(id)}`, { method: "DELETE" }),
  combatSlayerMasters: () => request<SlayerMaster[]>("/api/combat/slayer/masters"),
  combatSlayerStart: (body: SlayerMasterRequest) =>
    request<SlayerStatus>("/api/combat/slayer", { method: "POST", body: JSON.stringify(body) }),
  combatSlayerStatus: (id: string) => request<SlayerStatus>(`/api/combat/slayer/${encodeURIComponent(id)}`),
  combatSlayerCancel: (id: string) => request<void>(`/api/combat/slayer/${encodeURIComponent(id)}`, { method: "DELETE" }),
  planStart: (
    goals: PlanGoal[],
    alwaysBestLoadout = false,
    whitelist: string[] = [],
    blacklist: string[] = [],
    overnight = false,
    fightSupplies = true,
    farming: PlanFarming = {},
    mergeShared = false,
    loadout?: PlanLoadout,
  ) =>
    request<JobStatus<PlanResult>>("/api/plan", {
      method: "POST",
      body: JSON.stringify({ goals, alwaysBestLoadout, whitelist, blacklist, overnight, fightSupplies, farming, mergeShared, loadout }),
    }),
  planPassiveSetup: () => request<PlanPassiveSetup>("/api/plan/passive-setup"),
  planListDefaults: () => request<PlanLists>("/api/plan/lists/defaults"),
  planStatus: (id: string) => request<JobStatus<PlanResult>>(`/api/plan/${encodeURIComponent(id)}`),
  planCancel: (id: string) => request<void>(`/api/plan/${encodeURIComponent(id)}`, { method: "DELETE" }),
  planInputs: (skills: string[], combat: boolean) =>
    request<{ signature: string }>(`/api/plan/inputs?skills=${encodeURIComponent(skills.join(","))}&combat=${combat}`),
  planProgress: () => request<{ xp: Record<string, number> }>("/api/plan/progress"),
  planTrack: (nodes: PlanTrackNode[], baseline: PlanBaseline, goals: PlanGoal[]) =>
    request<PlanTrack>("/api/plan/progress", { method: "POST", body: JSON.stringify({ nodes, baseline, goals }) }),
  planMasteryTask: (task: string) => request<PlanTask>(`/api/plan/mastery-task?task=${encodeURIComponent(task)}`),
  combatSetup: (body: CombatRequest) => request<CombatSetup>("/api/combat/setup", { method: "POST", body: JSON.stringify(body) }),
  helpOverride: (lang: string) =>
    request<HelpOverride>(`/api/help/${encodeURIComponent(lang)}`, { signal: AbortSignal.timeout(2500) }),
  simSkills: () => request<SimSkill[]>("/api/sim"),
  simSetup: (skill: string) => request<SimSetup>(`/api/sim/${skill}`),
  simTargets: (skill: string, action: string) => request<SimTarget[]>(`/api/sim/${skill}/targets?action=${encodeURIComponent(action)}`),
  simRun: (skill: string, body: SimRequest) =>
    request<SimResult>(`/api/sim/${skill}/run`, { method: "POST", body: JSON.stringify(body) }),
  calc: (skill: string, options: Record<string, string | undefined>) => {
    const q = Object.entries(options)
      .filter(([, v]) => v)
      .map(([k, v]) => `${encodeURIComponent(k)}=${encodeURIComponent(v as string)}`)
      .join("&");
    return request<CalcTable>(`/api/calc/${skill}${q ? `?${q}` : ""}`);
  },
  update: (force = false) => request<UpdateInfo>(`/api/update${force ? "?force=true" : ""}`),
  updateApply: () => request<void>("/api/update/apply", { method: "POST" }),
  updateProgress: () => request<UpdateProgress>("/api/update/progress"),
  saves: () => request<SaveList>("/api/saves"),
  paths: () => request<GamePaths>("/api/paths"),
  setPaths: (req: GamePathsRequest) =>
    request<GamePaths>("/api/paths", { method: "PUT", body: JSON.stringify(req) }),
  /** The Windows folder picker; path is undefined when cancelled. */
  browseFolder: (kind: "game" | "saves", start?: string) =>
    request<{ path?: string }>("/api/paths/browse", { method: "POST", body: JSON.stringify({ kind, start }) }),
  restart: () => request<void>("/api/restart", { method: "POST" }),
  selectSave: (id: string) =>
    request<void>("/api/saves/selected", { method: "PUT", body: JSON.stringify({ id }) }),
};
