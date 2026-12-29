import type { PlanGoal, PlanQuantity, PlanStep } from "../api/types";
import type { PlanTab } from "../data/planStore";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { formatHours } from "../lib/format";
import { clamp01 } from "./plannerLogic";

/**
 * A computed goal flattened into rows: each target's step tree walked inputs-first; steps doing the same thing (same
 * calculator rows, same enemy) merged into one row with the totals added up. Rows are then put in the order to do them, in
 * phases (Gather, Prepare, Make, Fight, Buy). Only reads PlanStep data.
 */

export type Ref = PlanQuantity["item"];
export type EnemyRef = Parameters<typeof ObjectRefChip>[0]["objectRef"];
type Segment = PlanStep["segments"][number];
type SkillRef = PlanStep["skills"][number]["skill"];

/** What the save says now (structurally the Planner's LiveInfo). */
export interface FlatLive {
  bank: (itemId: string) => number;
  startBank: Record<string, number>;
  action?: string;
  /** Tracked progress (see LiveInfo.track): when present, a row's share is its steps' tracked shares. */
  track?: {
    nodes: Record<string, number>;
    pathOf: (s: PlanStep) => string | undefined;
  };
}

export interface FlatRow {
  key: string;
  kind: "action" | "fight" | "train" | "missing";
  title: string;
  firstSeg?: Segment;
  /** The calculator stretches this row runs, in plan order (a level goal that switches actions has several). */
  segs: Segment[];
  enemy?: EnemyRef;
  /** The plan steps merged into this row, in plan order. */
  steps: PlanStep[];
  /** A hunt with bait: another job than the same hunt without. */
  bait?: boolean;
  hours: number;
  actions: number;
  kills: number;
  levels: Map<string, { skill: SkillRef; from: number; to: number }>;
  /** Items the merged steps exist to make (step.item). */
  mains: Map<string, Ref>;
  consumed: Map<string, PlanQuantity>;
  produced: Map<string, PlanQuantity>;
  missing: Map<string, PlanQuantity>;
  /** Whitelisted inputs (free). */
  free: Map<string, PlanQuantity>;
  rowNames: Set<string>;
}

function addAll(map: Map<string, PlanQuantity>, list: PlanQuantity[]) {
  for (const q of list)
    map.set(q.item.id, {
      item: q.item,
      quantity: (map.get(q.item.id)?.quantity ?? 0) + q.quantity,
    });
}

/** A hunt that uses the animal's bait. */
const withBait = (s: PlanStep) => s.segments.some((g) => g.skill === "hunting") && !!s.options?.some((o) => o.key === "bait" && o.selected);

/** What a step does itself (not its children); null for steps that only group their children. */
function ownKind(s: PlanStep): {
  key: string;
  kind: FlatRow["kind"];
  title: string;
  enemy?: EnemyRef;
  bait?: boolean;
} | null {
  if (s.segments.length) {
    const bait = withBait(s);
    const ids = [
      ...new Set(s.segments.map((g) => `${g.skill}:${g.row.id}`)),
    ].sort();
    return {
      key: `seg:${ids.join("+")}${bait ? ":bait" : ""}`,
      kind: "action",
      title: [...new Set(s.segments.map((g) => g.row.name))].join(" / ") + (bait ? " (with bait)" : ""),
      bait,
    };
  }
  if (s.enemy)
    return {
      key: `fight:${s.enemy.id}`,
      kind: "fight",
      title: s.enemy.name ?? s.title,
      enemy: s.enemy,
    };
  if (s.combat)
    return {
      key: `train:${s.combat.enemy.id}`,
      kind: "train",
      title: s.combat.enemy.name ?? s.title,
      enemy: s.combat.enemy,
    };
  if (s.missing.length)
    return {
      key: `missing:${s.item?.id ?? s.title}`,
      kind: "missing",
      title: s.title,
    };
  return null;
}

/** One fight for several goals, planned once: each of their steps has it, with what it brings each. */
export function sameFight(a: PlanStep, b: PlanStep): boolean {
  return !!a.advances && !!b.advances && a.enemy?.id === b.enemy?.id && Object.keys(a.advances).length > 1 && JSON.stringify(a.advances) === JSON.stringify(b.advances);
}

/** Hours the step takes itself: its segments, else its total minus its children's. */
function ownHours(s: PlanStep): number {
  if (s.segments.length) return s.segments.reduce((h, g) => h + g.hours, 0);
  return Math.max(
    0,
    s.totalHours - s.children.reduce((h, c) => h + c.totalHours, 0),
  );
}

/** A level/action step that first runs on the bank's inputs, then on inputs its sub-steps get: its bank stretches, else null. */
function bankPart(s: PlanStep): Segment[] | null {
  const bank = s.segments.filter((g) => g.bankInputs === true);
  return bank.length && s.segments.some((g) => g.bankInputs === false)
    ? bank
    : null;
}

/** Inputs-first (post-order) walk; a repeated step merges into its first row, which comes before every later use. */
export function flattenStep(root: PlanStep): FlatRow[] {
  return flattenSteps([root]);
}

/** Several roots (a goal's targets, in order) into one list of rows. */
export function flattenSteps(roots: PlanStep[]): FlatRow[] {
  const rows = new Map<string, FlatRow>();
  const visit = (s: PlanStep) => {
    // The stretch the bank's inputs cover comes first: nothing needs making for it.
    const bank = bankPart(s);
    if (bank) {
      const hours = bank.reduce((h, g) => h + g.hours, 0);
      const skill = s.skills.length === 1 ? s.skills[0].skill : undefined;
      const key = `bank:${s.goalId}:${bank[0].row.id}`;
      rows.set(key, {
        key,
        kind: "action",
        title: `${[...new Set(bank.map((g) => g.row.name))].join(" / ")} — with bank contents (lasts ${formatHours(hours)})`,
        firstSeg: bank[0],
        segs: bank,
        steps: [s],
        bait: withBait(s),
        hours,
        actions: bank.reduce((a, g) => a + g.actions, 0),
        kills: 0,
        levels: skill
          ? new Map([
              [
                skill.id,
                {
                  skill,
                  from: bank[0].fromLevel,
                  to: bank[bank.length - 1].toLevel,
                },
              ],
            ])
          : new Map(),
        mains: new Map(),
        consumed: new Map(),
        produced: new Map(),
        missing: new Map(),
        free: new Map(),
        rowNames: new Set(bank.map((g) => g.row.name)),
      });
    }
    s.children.forEach(visit);
    const k = ownKind(s);
    if (!k) return;
    // A split step: the bank row above has its bank stretches.
    const rest = bank
      ? s.segments.filter((g) => g.bankInputs !== true)
      : s.segments;
    let r = rows.get(k.key);
    if (!r) {
      r = {
        key: k.key,
        kind: k.kind,
        title: k.title,
        firstSeg: rest[0],
        segs: [],
        enemy: k.enemy,
        bait: k.bait,
        steps: [],
        hours: 0,
        actions: 0,
        kills: 0,
        levels: new Map(),
        mains: new Map(),
        consumed: new Map(),
        produced: new Map(),
        missing: new Map(),
        free: new Map(),
        rowNames: new Set(),
      };
      rows.set(k.key, r);
    }
    r.steps.push(s);
    r.hours += bank ? rest.reduce((h, g) => h + g.hours, 0) : ownHours(s);
    r.segs.push(...rest);
    for (const g of rest) {
      r.actions += g.actions;
      r.rowNames.add(g.row.name);
    }
    // A fight that several goals share is listed in each of them, and fought once.
    if (k.kind === "fight" && !r.steps.some((x) => x !== s && sameFight(x, s))) r.kills += s.kills || 0;
    for (const sk of s.skills) {
      const l = r.levels.get(sk.skill.id);
      r.levels.set(
        sk.skill.id,
        l
          ? {
              ...l,
              from: Math.min(l.from, sk.fromLevel),
              to: Math.max(l.to, sk.toLevel),
            }
          : { skill: sk.skill, from: sk.fromLevel, to: sk.toLevel },
      );
    }
    if (s.item) r.mains.set(s.item.id, s.item);
    addAll(r.consumed, s.consumed);
    addAll(r.produced, s.produced);
    addAll(r.missing, s.missing);
    addAll(r.free, s.free ?? []);
  };
  roots.forEach(visit);
  return [...rows.values()];
}

/** Share done by the save: bank gained toward what the row makes (lowest of its main items). */
export function rowFraction(
  row: FlatRow,
  live: FlatLive | undefined,
): number | undefined {
  if (!live) return undefined;
  if (live.track) {
    // Hours-weighted over the merged steps the host could measure.
    let h = 0;
    let done = 0;
    let n = 0;
    let sum = 0;
    for (const s of row.steps) {
      const p = live.track.pathOf(s);
      const f = p === undefined ? undefined : live.track.nodes[p];
      if (f === undefined) continue;
      const w = ownHours(s);
      h += w;
      done += w * f;
      n++;
      sum += f;
    }
    if (n) return h > 1e-12 ? done / h : sum / n;
  }
  let f: number | undefined;
  for (const id of row.mains.keys()) {
    const made = row.produced.get(id)?.quantity ?? 0;
    if (made <= 0) continue;
    const share = clamp01((live.bank(id) - (live.startBank[id] ?? 0)) / made);
    f = f === undefined ? share : Math.min(f, share);
  }
  return f;
}

// ---- phases -------------------------------------------------------------------------------------------------------

export interface Phase {
  key: string;
  label: string;
  kind?: Kind;
  rows: FlatRow[];
}

/** Skills that bring in raw materials: nothing is made there, whatever they take along (nets, bait). */
const GATHERING = new Set(["woodcutting", "fishing", "mining", "thieving", "hunting", "farming", "ranching"]);

type Kind = "gather" | "prepare" | "make" | "fight";

const LABELS: Record<Kind, string> = { gather: "Gather", prepare: "Prepare", make: "Make", fight: "Fight" };

/**
 * Rows in the order to do them, in phases by what they are: "Gather" (raw materials, by a gathering skill or a fight), "Prepare" (made
 * for a later step), "Make" (what the goal is about) and "Fight" (what a goal asks to kill). A row comes after what makes its inputs,
 * after its own sub-steps, and after what gets its skill to the level it needs; so a phase can come back (a net to hunt with is
 * prepared before the hunt). Combat training comes last, then "Buy": a missing item nothing gets. One phase is just "Steps".
 */
export function phases(rows: FlatRow[]): Phase[] {
  const chain = rows.filter((r) => r.kind === "action" || r.kind === "fight");
  const { feeds, before } = dependencies(rows, chain);
  const kindOf = (r: FlatRow): Kind => {
    if (r.segs.some((g) => GATHERING.has(g.skill))) return "gather";
    if (feeds.has(r)) return r.kind === "fight" ? "gather" : "prepare";
    return r.kind === "fight" ? "fight" : "make";
  };
  const kinds = new Map(chain.map((r) => [r, kindOf(r)]));
  const out: Phase[] = [];
  const done = new Set<FlatRow>();
  let left = chain;
  const next = (...of: Kind[]) => left.find((r) => of.includes(kinds.get(r)!) && [...before.get(r)!].every((b) => done.has(b)));
  while (left.length) {
    // The phase it's in first, then what else can be got ready; what the goal is about waits, unless something needs the levels it gives.
    const last = out[out.length - 1]?.kind;
    const r = (last && last !== "make" && last !== "fight" ? next(last) : undefined) ?? next("gather") ?? next("prepare") ?? next("make", "fight") ?? left[0];
    const kind = kinds.get(r)!;
    if (last !== kind) out.push({ key: `${kind}${out.length}`, label: LABELS[kind], kind, rows: [] });
    out[out.length - 1].rows.push(r);
    done.add(r);
    left = left.filter((x) => x !== r);
  }
  if (out.length === 1) out[0].label = "Steps";
  const train = rows.filter((r) => r.kind === "train");
  if (train.length) out.push({ key: "train", label: "Fight", rows: train });
  const buy = rows.filter((r) => r.kind === "missing");
  if (buy.length) out.push({ key: "buy", label: "Buy", rows: buy });
  return out;
}

/** Which rows make something another one uses, and what each row has to come after. No loops: of two rows that need each other, the later one waits. */
function dependencies(rows: FlatRow[], chain: FlatRow[]): { feeds: Set<FlatRow>; before: Map<FlatRow, Set<FlatRow>> } {
  // Makers from every row, not only earlier ones: a level step's input sub-step comes before the step, yet may spend
  // what the step's other stretches make (issue 5: Ironsteel Spikes from the bars Smithing training smelted).
  const makers = new Map<string, FlatRow[]>();
  for (const r of chain) for (const id of r.produced.keys()) makers.set(id, [...(makers.get(id) ?? []), r]);
  const order = new Map(rows.map((r, i) => [r, i]));
  const before = new Map(chain.map((r) => [r, new Set<FlatRow>()]));
  const needs = (r: FlatRow, m: FlatRow, seen = new Set<FlatRow>()): boolean =>
    r === m || (!seen.has(r) && (seen.add(r), [...before.get(r)!].some((x) => needs(x, m, seen))));
  const after = (r: FlatRow, m: FlatRow) => {
    if (r === m || needs(m, r)) return false;
    before.get(r)!.add(m);
    return true;
  };
  const feeds = new Set<FlatRow>();
  for (const r of chain)
    for (const id of r.consumed.keys())
      for (const m of makers.get(id) ?? []) {
        // Two rows that spend each other's output (the spikes and the level step that both makes their bars and uses
        // them): the earlier row in the list, the sub-step, is the input of the later one.
        const mutual = [...r.produced.keys()].some((x) => m.consumed.has(x));
        if (m !== r && (!mutual || order.get(m)! < order.get(r)!) && after(r, m)) feeds.add(m);
      }
  // A step's own sub-steps (a weaker potion that has to be made first isn't an ingredient).
  const rowOf = new Map(chain.flatMap((r) => r.steps.map((s) => [s, r] as const)));
  for (const r of chain) for (const s of r.steps) for (const c of s.children) if (rowOf.has(c)) after(r, rowOf.get(c)!);
  // Levels: what the plan trains before a row that the skill's level at the start doesn't open.
  const start = new Map<string, number>();
  for (const r of chain) for (const g of r.segs) start.set(g.skill, Math.min(start.get(g.skill) ?? Infinity, g.fromLevel));
  for (const [i, r] of chain.entries()) {
    const g = r.firstSeg;
    if (g && (g.levelRequired ?? 0) > start.get(g.skill)!) for (const m of chain.slice(0, i)) if (m.segs.some((x) => x.skill === g.skill)) after(r, m);
  }
  return { feeds, before };
}

// ---- inputs a later step makes ------------------------------------------------------------------------------------

/** Part of a row's inputs that a step shown later makes ("Ironsteel Bar ×447 from 7b"). */
export interface LaterInput {
  item: PlanQuantity["item"];
  quantity: number;
  /** The later step's number, with the stretch letter for a step with several ("7b"). */
  from: string;
}

/** Below this many items a shortfall is rounding, not a later step's output. */
const LATER_MIN = 1;

/**
 * Walks the rows in the order they are shown (numbered from 1), stretch by stretch for a level step that switches
 * actions, with a running stock of each item: what the goal's own bank gives it, plus what earlier rows made. What a
 * row uses beyond that stock comes from a row (or stretch) shown later, which has to run first. That happens when an
 * input sub-step spends what its level step makes on the way (issue 5: Ironsteel Spikes from the bars that Smithing
 * training smelted in stretch 7b).
 */
export function laterInputs(ordered: FlatRow[]): Map<FlatRow, LaterInput[]> {
  type Unit = {
    row: FlatRow;
    label: string;
    uses: PlanQuantity[];
    makes: PlanQuantity[];
  };
  const units: Unit[] = [];
  ordered.forEach((r, i) => {
    const no = String(i + 1);
    const list = r.segs.length ? stretches(r) : [];
    if (list.length > 1)
      list.forEach((g, k) =>
        units.push({
          row: r,
          label: no + String.fromCharCode(97 + (k % 26)),
          uses: g.uses ?? [],
          makes: g.makes ?? [],
        }),
      );
    else if (r.segs.length)
      units.push({
        row: r,
        label: no,
        uses: r.segs.flatMap((g) => g.uses ?? []),
        makes: r.segs.flatMap((g) => g.makes ?? []),
      });
    else
      units.push({
        row: r,
        label: no,
        uses: [...r.consumed.values()],
        makes: [...r.produced.values()],
      });
  });
  // What the goal's steps don't make came from the bank: that is the stock at the start.
  const stock = new Map<string, number>();
  for (const u of units) {
    for (const q of u.uses)
      stock.set(q.item.id, (stock.get(q.item.id) ?? 0) + q.quantity);
    for (const q of u.makes)
      stock.set(q.item.id, (stock.get(q.item.id) ?? 0) - q.quantity);
  }
  for (const [id, q] of stock) stock.set(id, Math.max(0, q));
  // Shortfalls not yet covered, oldest first: the next maker covers them.
  const owed = new Map<
    string,
    { row: FlatRow; item: PlanQuantity["item"]; quantity: number }[]
  >();
  const out = new Map<FlatRow, LaterInput[]>();
  for (const u of units) {
    // A stretch's output is there for what it spends itself (it runs alongside).
    for (const q of u.makes) {
      let left = q.quantity;
      for (const d of owed.get(q.item.id) ?? []) {
        if (left <= 0) break;
        const take = Math.min(left, d.quantity);
        if (take <= 0) continue;
        d.quantity -= take;
        left -= take;
        if (d.row === u.row) continue;
        const list = out.get(d.row) ?? [];
        const same = list.find(
          (x) => x.item.id === q.item.id && x.from === u.label,
        );
        if (same) same.quantity += take;
        else list.push({ item: q.item, quantity: take, from: u.label });
        out.set(d.row, list);
      }
      stock.set(q.item.id, (stock.get(q.item.id) ?? 0) + left);
    }
    for (const q of u.uses) {
      const have = stock.get(q.item.id) ?? 0;
      const take = Math.min(have, q.quantity);
      stock.set(q.item.id, have - take);
      if (q.quantity - take > 1e-9)
        owed.set(q.item.id, [
          ...(owed.get(q.item.id) ?? []),
          { row: u.row, item: q.item, quantity: q.quantity - take },
        ]);
    }
  }
  for (const [r, list] of out) {
    const kept = list.filter((x) => x.quantity >= LATER_MIN);
    if (kept.length) out.set(r, kept);
    else out.delete(r);
  }
  return out;
}

// ---- across goals -------------------------------------------------------------------------------------------------

/** Per tab: its rows, which items its steps are about, and how much of each item it needs. */
export interface TabIndex {
  rows: FlatRow[];
  /** Row keys (merged steps), for "also in <goal>". */
  keys: Set<string>;
  /** Items a step of it gets (step.item). */
  items: Set<string>;
  /** Item → quantity it needs: what its steps spend, plus what its item targets ask for. */
  need: Map<string, number>;
}

/** The roots (computed target steps) of a tab, in order. */
export function tabRoots(t: PlanTab, steps: Map<string, PlanStep>): PlanStep[] {
  return t.goals.map((g) => steps.get(g.id)).filter((s): s is PlanStep => !!s);
}

export function indexTab(t: PlanTab, steps: Map<string, PlanStep>): TabIndex {
  const roots = tabRoots(t, steps);
  const rows = flattenSteps(roots);
  const items = new Set<string>();
  const need = new Map<string, number>();
  const add = (id: string, q: number) => need.set(id, (need.get(id) ?? 0) + q);
  const walk = (s: PlanStep) => {
    if (s.item) items.add(s.item.id);
    for (const q of s.consumed) add(q.item.id, q.quantity);
    s.children.forEach(walk);
  };
  roots.forEach(walk);
  for (const g of t.goals as PlanGoal[])
    if (g.kind === "item" && g.item && g.quantity) add(g.item, g.quantity);
  return {
    rows,
    keys: new Set(
      rows.filter((r) => !r.key.startsWith("bank:")).map((r) => r.key),
    ),
    items,
    need,
  };
}

/** Time for a merged row ("—" for rows with nothing to do but buy). */
/** A row's stretches with the same action back to back joined (the list a reader follows). */
export function stretches(r: FlatRow): Segment[] {
  const out: Segment[] = [];
  for (const g of r.segs) {
    const last = out[out.length - 1];
    if (
      last &&
      last.skill === g.skill &&
      last.row.id === g.row.id &&
      !!last.noPotion === !!g.noPotion &&
      g.fromLevel >= last.fromLevel
    )
      out[out.length - 1] = {
        ...last,
        toLevel: Math.max(last.toLevel, g.toLevel),
        hours: last.hours + g.hours,
        actions: last.actions + g.actions,
        makes: sumQty(last.makes, g.makes),
        uses: sumQty(last.uses, g.uses),
      };
    else out.push(g);
  }
  return out;
}

function sumQty(
  a?: PlanQuantity[],
  b?: PlanQuantity[],
): PlanQuantity[] | undefined {
  if (!a?.length) return b;
  if (!b?.length) return a;
  const map = new Map<string, PlanQuantity>();
  addAll(map, a);
  addAll(map, b);
  return [...map.values()];
}

export function rowTime(r: FlatRow): string {
  // A fight another goal's step counts the time of (concurrent combat goals).
  if (r.hours <= 1e-9 && r.steps.some((s) => s.advances)) return "shared";
  return r.kind === "missing" ? "—" : formatHours(r.hours);
}
