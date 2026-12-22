import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import type { CSSProperties } from "react";
import type { SyncStatus } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { SIT, SLEEP, WALK, workForSkill, type Move, type Pick } from "./cat/moves";
import { Frames, Sprite, UNIT } from "./cat/render";
import { useCatSheet } from "./cat/sheet";
import {
  WORK_BEFORE_BREAK,
  between,
  holdFor,
  pickBreak,
  pickIdle,
  type PickerMemory,
} from "./cat/picker";

/**
 * Top bar scene: the orange app-icon cat on a strip of terrain. With no active action it picks idle moves (roam,
 * sit, groom, stretch, yawn, look, pounce; sleep when idle long or the save isn't synced). With one it walks to the
 * action's game icon and loops that skill's work move, taking a short break every 20–40 s before the icon moves on.
 * The art is ./cat/cat.png and the moves ./cat/cat.json (see ./cat/README.md); 2 px per sheet pixel. Frames are
 * cycled by CSS steps(), so nothing re-renders per frame; the picker only swaps which strip is mounted.
 */

/** Width of the cat itself, px (roaming bounds). Facing left mirrors around its middle (`.cat-flip`, 18px). */
const CAT_PX = 36;

// ---------- Scene ----------

/** Walking speed, px per second. */
const WALK_PX_PER_S = 60;

/**
 * The scene deliberately ignores prefers-reduced-motion: Windows reports "reduce" whenever its
 * "Animation effects" setting is off, which would freeze the cat for many users. Clicking the
 * scene pauses it instead, remembered here.
 */
const PAUSE_KEY = "melvorCalc.topbarScenePaused";

function readPaused(): boolean {
  try {
    return localStorage.getItem(PAUSE_KEY) === "1";
  } catch {
    return false;
  }
}

/** Prop spots snap to this grid (px). */
const GRID = 16;
const PROP_SIZE = 28;
/** Cat's left edge relative to the prop when working it from the left / from the right (mirrored). */
const CAT_OFFSET = { left: -48, right: PROP_SIZE + 8 } as const;
type Side = keyof typeof CAT_OFFSET;

/** A random grid spot for the prop with room for the cat on either side, away from `current`. */
function pickProp(sceneWidth: number, current: number | null): number {
  const min = Math.ceil(-CAT_OFFSET.left / GRID) * GRID;
  const tiles = Math.floor((sceneWidth - min - CAT_OFFSET.right - CAT_PX - 4) / GRID);
  if (tiles <= 0) return min;
  const far = tiles > 8 ? GRID * 4 : GRID;
  for (let tries = 0; tries < 20; tries += 1) {
    const x = min + Math.floor(Math.random() * (tiles + 1)) * GRID;
    if (current === null || Math.abs(x - current) >= far) return x;
  }
  return min;
}

/** A roaming target at least a few steps away (or anywhere, on a narrow bar). */
function pickRoam(from: number, max: number): number {
  for (let tries = 0; tries < 10; tries += 1) {
    const x = Math.round(Math.random() * max);
    if (Math.abs(x - from) >= 48) return x;
  }
  return Math.round(Math.random() * max);
}

type Activity =
  | { kind: "walk"; from: number; to: number; then: "work" | "idle" }
  | { kind: "work" }
  | { kind: "break"; pick: Pick }
  | { kind: "idle"; pick: Pick };

const isIdle = (a: Activity) => a.kind === "idle" || (a.kind === "walk" && a.then === "idle");
const clamp = (x: number, max: number) => Math.min(Math.max(x, 0), Math.max(max, 0));

export function TopbarScene({ status }: { status: SyncStatus }) {
  const sheet = useCatSheet();
  const work = workForSkill(status.activeSkill, status.combatStyle);
  const syncLost = status.state !== "synced" && status.state !== "reading";
  const memory = useRef<PickerMemory>({ usedAt: {} });
  const idleSince = useRef(Date.now());
  const [act, setAct] = useState<Activity>(() => ({ kind: "idle", pick: syncLost ? SLEEP : SIT }));
  /** Bumped per activity so the strip remounts and its CSS animation starts over. */
  const [seq, setSeq] = useState(0);
  /** Cat's left (px) when not walking, and which way it faces. */
  const [pos, setPos] = useState(0);
  const [facing, setFacing] = useState<1 | -1>(1);
  /** The prop's left; which side the cat works it from. */
  const [prop, setProp] = useState(0);
  const [side, setSide] = useState<Side>("left");
  /** Bumped per spot so the prop remounts and pops in at its new place. */
  const [spotId, setSpotId] = useState(0);
  const [paused, setPaused] = useState(readPaused);
  const sceneRef = useRef<HTMLDivElement>(null);
  const moverRef = useRef<HTMLDivElement>(null);

  const go = useCallback((a: Activity) => {
    setAct(a);
    setSeq((s) => s + 1);
  }, []);

  /** Where the cat is right now, mid-walk included. */
  const currentLeft = useCallback(() => {
    const el = moverRef.current;
    const x = el ? parseFloat(getComputedStyle(el).left) : NaN;
    return Number.isFinite(x) ? x : pos;
  }, [pos]);

  /** Next idle move from `from`: roaming becomes a walk; a pounce turns round first if there's no room ahead. */
  const goIdle = useCallback(
    (from: number, dir: 1 | -1) => {
      const max = (sceneRef.current?.clientWidth ?? 0) - CAT_PX;
      const x = clamp(from, max);
      setPos(x);
      const pick = pickIdle(memory.current, {
        now: Date.now(),
        idleSince: idleSince.current,
        syncLost,
      });
      const { move } = pick;
      if (pick.roam) {
        const to = pickRoam(x, max);
        setFacing(to < x ? -1 : 1);
        go({ kind: "walk", from: x, to, then: "idle" });
        return;
      }
      if (move.advance) {
        const ahead = x + dir * move.advance * UNIT;
        if (ahead < 0 || ahead > max) dir = dir > 0 ? -1 : 1;
      }
      setFacing(dir);
      go({ kind: "idle", pick });
    },
    [go, syncLost],
  );

  /** Move the prop to a new spot and send the cat there from `from`, to the near side. */
  const goWork = useCallback(
    (from: number, current: number | null) => {
      const next = pickProp(sceneRef.current?.clientWidth ?? 0, current);
      const nextSide: Side = from + CAT_PX / 2 > next + PROP_SIZE / 2 ? "right" : "left";
      const target = next + CAT_OFFSET[nextSide];
      setProp(next);
      setSide(nextSide);
      setSpotId((id) => id + 1);
      if (paused || Math.abs(from - target) < 2) {
        setPos(target);
        setFacing(nextSide === "right" ? -1 : 1);
        go({ kind: "work" });
        return;
      }
      setFacing(target < from ? -1 : 1);
      go({ kind: "walk", from, to: target, then: "work" });
    },
    [paused, go],
  );

  // An action appears → walk to it from wherever the cat is; it ends → back to idle moves where the cat stands.
  useLayoutEffect(() => {
    if (work && isIdle(act)) {
      goWork(act.kind === "walk" ? currentLeft() : pos, null);
    } else if (!work && !isIdle(act)) {
      idleSince.current = Date.now();
      goIdle(act.kind === "walk" ? currentLeft() : pos, facing);
    }
  }, [work, act, pos, facing, goWork, goIdle, currentLeft]);

  // The save stops syncing → fall asleep; it syncs again → wake up.
  const wasLost = useRef(syncLost);
  useEffect(() => {
    if (wasLost.current === syncLost) return;
    wasLost.current = syncLost;
    if (act.kind !== "idle") return;
    const asleep = act.pick.move.id === SLEEP.move.id;
    if (syncLost && !asleep) goIdle(pos, facing);
    if (!syncLost && asleep) {
      idleSince.current = Date.now();
      memory.current.justWoke = true;
      goIdle(pos, facing);
    }
  }, [syncLost, act, pos, facing, goIdle]);

  // Timers per activity (none while paused): walking, working until a break, the break, idle moves.
  useEffect(() => {
    if (paused) return;
    if (act.kind === "walk") {
      const el = moverRef.current;
      if (!el) return;
      const seconds = Math.abs(act.to - act.from) / WALK_PX_PER_S;
      const raf = requestAnimationFrame(() => {
        el.style.transition = `left ${seconds}s linear`;
        el.style.left = `${act.to}px`;
      });
      const done = window.setTimeout(() => {
        setPos(act.to);
        if (act.then === "work") {
          setFacing(side === "right" ? -1 : 1);
          go({ kind: "work" });
        } else {
          goIdle(act.to, act.to < act.from ? -1 : 1);
        }
      }, seconds * 1000 + 50);
      return () => {
        cancelAnimationFrame(raf);
        window.clearTimeout(done);
        el.style.transition = "";
      };
    }
    let ms: number;
    let next: () => void;
    if (act.kind === "work") {
      ms = between(WORK_BEFORE_BREAK);
      next = () => go({ kind: "break", pick: pickBreak(memory.current) });
    } else if (act.kind === "break") {
      // After the break the prop moves on and the cat follows.
      ms = holdFor(act.pick);
      next = () => goWork(pos, prop);
    } else {
      const move = act.pick.move;
      ms = holdFor(act.pick);
      next = () => {
        const x = move.advance ? pos + facing * move.advance * UNIT : pos;
        if (move.id === SLEEP.move.id) {
          idleSince.current = Date.now();
          memory.current.justWoke = true;
        }
        goIdle(x, facing);
      };
    }
    const t = window.setTimeout(next, ms);
    return () => window.clearTimeout(t);
    // seq: a new activity restarts its timer even when it equals the last one.
  }, [act, seq, paused, pos, prop, side, facing, go, goIdle, goWork]);

  const togglePause = () => {
    const next = !paused;
    // Pausing mid-walk freezes the cat where it is; resuming walks on from there.
    if (next && act.kind === "walk") setAct({ ...act, from: currentLeft() });
    setPaused(next);
    try {
      localStorage.setItem(PAUSE_KEY, next ? "1" : "0");
    } catch {
      // Storage unavailable: pause just isn't remembered.
    }
  };

  const label = work
    ? [status.activeSkill, status.activeAction].filter(Boolean).join(" · ")
    : status.activeSkill
      ? status.activeSkill
      : "Melvor II Foreman";

  let move: Move;
  let left = pos;
  if (act.kind === "walk") {
    move = WALK;
    left = act.from;
  } else if (act.kind === "work") {
    move = work ?? WALK;
  } else {
    move = act.pick.move;
  }
  const flipped = facing < 0;
  const working = act.kind === "work";

  return (
    <div
      ref={sceneRef}
      className={paused ? "topbar-scene topbar-scene--paused" : "topbar-scene"}
      role="button"
      tabIndex={0}
      aria-pressed={paused}
      aria-label={`Melvor II Foreman: ${label}. ${paused ? "Resume" : "Pause"} animation`}
      title={`${label} (click to ${paused ? "resume" : "pause"})`}
      onClick={togglePause}
      onKeyDown={(e) => {
        if (e.key === "Enter" || e.key === " ") {
          e.preventDefault();
          togglePause();
        }
      }}
    >
      <div className="topbar-terrain" aria-hidden="true" />
      {work && status.activeAction && !isIdle(act) ? (
        <div key={spotId} className="topbar-prop" style={{ left: prop }}>
          {/* --hit-dir flips the hit direction, so hits push the prop away from the cat. */}
          <div style={{ "--hit-dir": side === "right" ? -1 : 1 } as CSSProperties}>
            <div
              className={`topbar-prop-art${working ? " topbar-prop--active" : ""}${working && work.prop ? ` topbar-prop--${work.prop}` : ""}`}
              style={{ animationDuration: `${work.ms}ms` }}
            >
              <ItemIcon icon={status.activeActionIcon} name={status.activeAction} size={PROP_SIZE} />
            </div>
          </div>
        </div>
      ) : null}
      <div ref={moverRef} className="cat-mover" style={{ left }}>
        <div className={flipped ? "cat-flip cat-flip--left" : "cat-flip"}>
          <Sprite>{sheet ? <Frames key={seq} sheet={sheet} move={move} flipped={flipped} /> : null}</Sprite>
        </div>
      </div>
      <span className="topbar-scene-label">{label}</span>
    </div>
  );
}
