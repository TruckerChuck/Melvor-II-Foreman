import { useMemo, useState, type ReactNode } from "react";
import { api } from "../api/client";
import type { NextLevel, NextRank, NextTool, WhatNext } from "../api/types";
import { AddToPlanButton } from "../components/AddToPlanButton";
import { BusyBar } from "../components/BusyBar";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { SourceNote } from "../components/SourceNote";
import { useGameData } from "../data/GameDataContext";
import { useNavigation } from "../data/Navigation";
import { planRank } from "../data/planRank";
import { useFetch } from "../data/useFetch";
import { formatHours, formatNumber } from "../lib/format";

const START_WITH = 5;
/** Added to every move's time when ranking, so a two-minute one doesn't always beat a much better one that takes ten. */
const SETTLE_HOURS = 0.5;
/** A potion helps only while it lasts, so it counts for less than something you keep. */
const USED_UP = 0.6;

const BUSY = ["Trying on everything you own...", "Reading the guild's to-do lists...", "Asking the shopkeeper for a discount...", "Counting how far off the next good thing is..."] as const;

interface Move {
  key: string;
  icon?: string;
  title: string;
  /** A level to get to: the title opens the fastest way there. */
  level?: NextLevel;
  when: string;
  worth: number;
  hours: number;
  body: ReactNode;
}

interface NextScreenProps {
  hostConnected: boolean;
  /** Opens the skill's calculator (its key) on the fastest way to a level. */
  onOpenLevel: (skill: string, level: number) => void;
}

export function NextScreen({ hostConnected, onOpenLevel }: NextScreenProps) {
  const { version } = useGameData();
  // The game writes the save every few seconds and this takes a while: worked out for the save, then again when asked.
  const save = version.split("@")[0];
  const [asked, setAsked] = useState(0);
  const next = useFetch(hostConnected ? api.next : null, `next@${save}@${asked}`);
  const quests = useFetch(hostConnected ? api.quests : null, `quests@${save}@${asked}`);
  const moves = useMemo(() => (next.value ? ranked(next.value) : []), [next.value]);

  if (!hostConnected)
    return (
      <div className="screen">
        <div className="empty-state">
          <div className="empty-state-title">What next needs the tool running</div>
          <div className="empty-state-text">It works out your best moves from your save.</div>
        </div>
      </div>
    );
  const n = next.value;
  if (!n)
    return (
      <div className="screen">
        {next.error ? (
          <p className="empty-inline">{next.error}</p>
        ) : (
          <div className="busy-state">
            <BusyBar messages={BUSY} />
          </div>
        )}
      </div>
    );
  const quest = quests.value?.find((q) => q.state === "InProgress") ?? quests.value?.find((q) => q.state === "Unstarted" && q.completable);
  const top = moves.slice(0, START_WITH);

  return (
    <div className="screen next-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">What next</h1>
          <p className="screen-subtitle">Your next goals, quickest first, timed with your own rates. Anything that can kill you while you're away is marked.</p>
        </div>
        <button type="button" className="btn btn--small" data-help="next.refresh" disabled={next.loading} onClick={() => setAsked((a) => a + 1)}>
          {next.loading ? "Working it out…" : "Work it out again"}
        </button>
      </header>
      <div className="next-scroll">
        <section data-help="next.top">
          <h2 className="next-heading">Start with these</h2>
          {top.length === 0 ? <p className="empty-inline">No goals close by right now, and you're wearing the best you can get.</p> : null}
          <ol className="next-moves">
            {top.map((m) => (
              <li key={m.key} className="next-move">
                <ItemIcon icon={m.icon} name={m.title} size={30} />
                <div>
                  <div className="next-move-title">
                    {m.level ? <LevelLink l={m.level} onOpen={onOpenLevel} text={m.title} /> : m.title} <span className="live-sub">{m.when}</span>
                  </div>
                  {m.body}
                </div>
              </li>
            ))}
          </ol>
        </section>

        {quest ? (
          <section>
            <h2 className="next-heading">Your quest</h2>
            <p className="next-line">
              <strong>{quest.name}</strong>
              {quest.blocker ? <span className="live-sub"> {quest.blocker}</span> : null}
            </p>
          </section>
        ) : null}

        <section data-help="next.ranks">
          <h2 className="next-heading">Closest guild ranks</h2>
          {n.ranks.length === 0 ? <p className="empty-inline">No ranks left to reach.</p> : null}
          {n.ranks.map((r) => (
            <RankRow key={r.skill} r={r} />
          ))}
        </section>

        {n.levels.length > 0 ? (
          <section data-help="next.levels">
            <h2 className="next-heading">A few levels away</h2>
            <p className="next-line live-sub">Click one for the fastest way there.</p>
            {n.levels.map((l) => (
              <div key={`${l.skill}${l.level}`} className="next-level">
                <span className="next-skill">
                  <ItemIcon icon={l.skillRef.icon} name={l.skillRef.name} size={16} /> <LevelLink l={l} onOpen={onOpenLevel} text={`${l.skillRef.name} to ${l.level}`} />
                </span>
                <LevelGain l={l} />
                <span className="route-time">{formatHours(l.hours)}</span>
              </div>
            ))}
          </section>
        ) : null}

        {n.wear.length > 0 ? <Tools title="Put these on: you own them" tools={n.wear} owned /> : null}
        {n.get.length > 0 ? <Tools title="Toolbelt items worth getting" tools={n.get} /> : null}

        {n.shop.length > 0 ? (
          <Table
            title="Shop upgrades worth it"
            head={["Upgrade", "Skill", "Better by", "Price", "Pays for itself in"]}
            rows={n.shop.map((p) => [
              <ObjectRefChip key="p" objectRef={p.purchase} />,
              <SkillName key="s" icon={p.skillRef.icon} name={p.skillRef.name} />,
              gains(p),
              `${formatNumber(Math.round(p.cost))} GP`,
              p.paybackHours !== undefined ? formatHours(p.paybackHours) : "—",
            ])}
          />
        ) : null}
      </div>
    </div>
  );
}

const percent = (x: number) => `${x >= 0.0995 ? Math.round(x * 100) : Number((x * 100).toFixed(1))}%`;

function gains({ xpGain, gpGain }: { xpGain: number; gpGain: number }): string {
  const xp = xpGain >= 0.002 ? `${percent(xpGain)} more XP` : "";
  if (gpGain >= 0.002) return [xp, `${percent(gpGain)} more GP`, xpGain <= -0.005 ? `${percent(-xpGain)} less XP` : ""].filter(Boolean).join(", ");
  // A potion can cost more than the extra it brings in.
  return gpGain <= -0.005 && xp ? `${xp}, ${percent(-gpGain)} less GP` : xp || "—";
}

/** More gold for less XP: right for a gold run, not something to do next. */
const goldOnly = (t: NextTool) => t.xpGain <= -0.005;

/** Every goal, best first: how much better it makes things for the time it takes. */
function ranked(n: WhatNext): Move[] {
  const worthOf = (t: { xpGain: number; gpGain: number }) => Math.max(t.xpGain, t.gpGain);
  const moves: Move[] = [];
  for (const t of n.wear) {
    if (goldOnly(t)) continue;
    moves.push({
      key: `wear|${t.item.id}`, icon: t.item.icon, title: `Put on ${t.item.name}`, when: "you own it", worth: worthOf(t) * (t.usedUp ? USED_UP : 1), hours: 0,
      body: <p className="next-line">{gains(t)} in {t.skillRef.name}{t.replaces ? `, in place of ${t.replaces.name}` : ""}.</p>,
    });
  }
  const seen = new Set<string>();
  for (const t of n.get) {
    if (!t.source || t.source.deadly || t.source.hours === undefined || seen.has(t.skill) || goldOnly(t) || !t.paysOff) continue;
    seen.add(t.skill);
    moves.push({
      key: `get|${t.item.id}`, icon: t.item.icon, title: `Get ${t.item.name}`, when: t.usedUp ? "gets used up" : `about ${formatHours(t.source.hours)}`,
      worth: worthOf(t) * (t.usedUp ? USED_UP : 1), hours: t.source.hours,
      body: <p className="next-line">{gains(t)} in {t.skillRef.name}{t.usedUp ? " while it lasts" : ""}. <SourceNote source={t.source} /></p>,
    });
  }
  for (const l of n.levels) moves.push(levelMove(l));
  for (const r of n.ranks)
    if (r.hours !== undefined && worthOf(r) >= 0.005)
      moves.push({
        key: `rank|${r.skill}`, icon: r.skillRef.icon, title: `${r.skillRef.name} guild: ${r.rank}`, when: `about ${formatHours(r.hours)}`, worth: worthOf(r), hours: r.hours,
        body: <p className="next-line">{gains(r)}. {r.pointsNeeded} {r.pointsNeeded === 1 ? "point" : "points"} to go, with the tasks below.</p>,
      });
  return moves.sort((a, b) => b.worth / (b.hours + SETTLE_HOURS) - a.worth / (a.hours + SETTLE_HOURS));
}

function levelMove(l: NextLevel): Move {
  return {
    key: `level|${l.skill}|${l.level}`, icon: l.skillRef.icon, title: `Get ${l.skillRef.name} to ${l.level}`, level: l, when: `about ${formatHours(l.hours)}`, hours: l.hours,
    worth: Math.max(l.train ? l.train.xp / l.train.xpNow - 1 : 0, ...l.items.map((t) => Math.max(t.xpGain, t.gpGain) * (t.usedUp ? USED_UP : 1))),
    body: <LevelGain l={l} />,
  };
}

/** What a level is good for: the faster training it opens and the items it lets you get. */
function LevelGain({ l }: { l: NextLevel }) {
  return (
    <div>
      {l.train ? (
        <p className="next-line">
          Opens {l.train.action}: {formatNumber(Math.round(l.train.xp))} XP an hour, up from {formatNumber(Math.round(l.train.xpNow))}.
        </p>
      ) : null}
      {l.items.length > 0 ? (
        <p className="next-line">
          Lets you get{" "}
          {l.items.slice(0, 5).map((t, i) => (
            <span key={t.item.id}>
              {i > 0 ? ", " : ""}
              <ObjectRefChip objectRef={t.item} /> ({gains(t)} in {t.skillRef.name}{t.usedUp ? " while it lasts" : ""})
            </span>
          ))}
          .
        </p>
      ) : null}
    </div>
  );
}

function LevelLink({ l, text, onOpen }: { l: NextLevel; text: string; onOpen: (skill: string, level: number) => void }) {
  return (
    <button type="button" className="next-link" title="See the fastest way there" onClick={() => onOpen(l.skill, l.level)}>
      {text}
    </button>
  );
}

function SkillName({ icon, name }: { icon?: string; name: string }) {
  return (
    <span className="next-skill">
      <ItemIcon icon={icon} name={name} size={16} /> {name}
    </span>
  );
}

function RankRow({ r }: { r: NextRank }) {
  const [open, setOpen] = useState(false);
  const nav = useNavigation();
  const [state, setState] = useState<"idle" | "busy" | "failed">("idle");
  const plan = () => {
    setState("busy");
    planRank(r)
      .then(() => nav.openPlanner())
      .catch(() => setState("failed"));
  };
  return (
    <div className="next-rank">
      <button type="button" className="next-rank-head" aria-expanded={open} onClick={() => setOpen(!open)}>
        <span className="calc-caret">{open ? "▾" : "▸"}</span>
        <SkillName icon={r.skillRef.icon} name={`${r.skillRef.name}: ${r.rank}`} />
        <span className="live-sub">
          {r.pointsNeeded} {r.pointsNeeded === 1 ? "point" : "points"}
          {r.hours !== undefined ? `, about ${formatHours(r.hours)}${r.skill === "MelvorBase:Farming" ? " to grow" : ""}` : ", can't be timed"}
        </span>
      </button>
      {open ? (
        <div className="next-rank-body">
          {r.rewards.length > 0 ? <p className="next-line">Gives you {r.rewards.join(", ")}.</p> : null}
          {r.tasks.length > 0 ? (
            <p className="next-line">
              <button type="button" className="btn btn--small" data-help="next.planRank" disabled={state === "busy"} onClick={plan}>
                {state === "busy" ? "Adding…" : "Plan this rank"}
              </button>
              {state === "failed" ? <span className="live-sub"> These tasks can't be planned.</span> : null}
            </p>
          ) : null}
          {r.tasks.length === 0 ? <p className="empty-inline">Too few of the open tasks can be timed. See them all under Live &amp; Stats, Masteries.</p> : null}
          {r.trainTo ? (
            <p className="next-line">
              {r.tasks.some((t) => !t.along && !t.opensAt) ? "Do the ones you can do now, then train to" : "First train to"} {r.skillRef.name} {r.trainTo}, about{" "}
              {formatHours(r.trainHours)}.
            </p>
          ) : null}
          {r.tasks.filter((t) => !t.along).length > 1 ? <p className="live-sub">In this order. Each time is what the task adds after the ones above it.</p> : null}
          {r.tasks.map((t) => (
            <div key={t.id} className="next-task">
              <span>
                {t.name}
                {t.how ? <span className="live-sub"> {t.how}</span> : null}
                {t.opensAt ? (
                  <span className="chip next-from" title={`You'll be ${r.skillRef.name} ${t.opensAt} by then`}>
                    from level {t.opensAt}
                  </span>
                ) : null}
              </span>
              <span className="live-sub">
                {t.max !== undefined && t.max > 1 ? `${formatNumber(Math.floor(t.progress ?? 0))} / ${formatNumber(t.max)}` : ""}
              </span>
              <span>+{t.points}</span>
              <span>{t.along ? "included" : t.hours > 0 ? formatHours(t.hours) : "now"}</span>
              <AddToPlanButton title="Add what's left of this task to the Planner" goals={async () => (await api.planMasteryTask(t.id)).goals} />
            </div>
          ))}
        </div>
      ) : null}
    </div>
  );
}

function Tools({ title, tools, owned = false }: { title: string; tools: NextTool[]; owned?: boolean }) {
  return (
    <Table
      title={title}
      head={["Item", "Skill", "Better by", owned ? "In place of" : "Where"]}
      rows={tools.map((t) => [
        <ObjectRefChip key="i" objectRef={t.item} />,
        <SkillName key="s" icon={t.skillRef.icon} name={t.skillRef.name} />,
        <div key="g" className="next-gain">
          {gains(t)}{t.usedUp ? " while it lasts" : ""}{t.ranOut ? ". You've used all of yours" : ""}
          {goldOnly(t) ? <div className="live-sub">Only when you're after gold</div> : null}
          {!t.paysOff ? (
            <div className="live-sub">
              Making it takes longer than it saves{t.makeHours ? `: ${formatHours(t.makeHours)} for an hour's worth` : ""}. Good if you train {t.source?.skill?.name ?? "that skill"} anyway
            </div>
          ) : null}
        </div>,
        owned ? (t.replaces?.name ?? "an empty slot") : t.source ? <SourceNote key="f" source={t.source} /> : "—",
      ])}
    />
  );
}

function Table({ title, head, rows }: { title: string; head: string[]; rows: ReactNode[][] }) {
  return (
    <section>
      <h2 className="next-heading">{title}</h2>
      <table className="calc-table next-table">
        <thead>
          <tr>
            {head.map((h) => (
              <th key={h}>{h}</th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map((cells, i) => (
            <tr key={i}>
              {cells.map((c, k) => (
                <td key={k}>{c}</td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
    </section>
  );
}
