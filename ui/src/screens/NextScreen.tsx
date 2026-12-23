import { useMemo, useState, type ReactNode } from "react";
import { api } from "../api/client";
import type { NextLevel, NextRank, NextSource, NextTool, WhatNext } from "../api/types";
import { AddToPlanButton } from "../components/AddToPlanButton";
import { BusyBar } from "../components/BusyBar";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { useGameData } from "../data/GameDataContext";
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
  when: string;
  worth: number;
  hours: number;
  body: ReactNode;
}

export function NextScreen({ hostConnected }: { hostConnected: boolean }) {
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
          <p className="screen-subtitle">Your quickest wins, measured with your own rates. Anything that can kill you while you're away is marked.</p>
        </div>
        <button type="button" className="btn btn--small" data-help="next.refresh" disabled={next.loading} onClick={() => setAsked((a) => a + 1)}>
          {next.loading ? "Working it out…" : "Work it out again"}
        </button>
      </header>
      <div className="next-scroll">
        <section data-help="next.top">
          <h2 className="next-heading">Start with these</h2>
          {top.length === 0 ? <p className="empty-inline">No quick wins right now: you're wearing the best you can get.</p> : null}
          <ol className="next-moves">
            {top.map((m) => (
              <li key={m.key} className="next-move">
                <ItemIcon icon={m.icon} name={m.title} size={30} />
                <div>
                  <div className="next-move-title">
                    {m.title} <span className="live-sub">{m.when}</span>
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
          <Table
            title="A few levels away"
            head={["Level", "Opens", "XP / h", "Now", "Takes about"]}
            rows={n.levels.map((l) => [
              <SkillName key="s" icon={l.skillRef.icon} name={`${l.skillRef.name} ${l.level}`} />,
              l.action,
              formatNumber(Math.round(l.xp)),
              `${formatNumber(Math.round(l.xpNow))} (${l.was})`,
              l.hours !== undefined ? formatHours(l.hours) : "—",
            ])}
          />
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
  if (gpGain >= 0.002) return [xp, `${percent(gpGain)} more GP`].filter(Boolean).join(", ");
  // A potion can cost more than the extra it brings in.
  return gpGain <= -0.005 && xp ? `${xp}, ${percent(-gpGain)} less GP` : xp || "—";
}

/** Every quick win, best first: how much better it makes things for the time it takes. */
function ranked(n: WhatNext): Move[] {
  const worthOf = (t: { xpGain: number; gpGain: number }) => Math.max(t.xpGain, t.gpGain);
  const moves: Move[] = [];
  for (const t of n.wear)
    moves.push({
      key: `wear|${t.item.id}`, icon: t.item.icon, title: `Put on ${t.item.name}`, when: "you own it", worth: worthOf(t) * (t.usedUp ? USED_UP : 1), hours: 0,
      body: <p className="next-line">{gains(t)} in {t.skillRef.name}{t.replaces ? `, in place of ${t.replaces.name}` : ""}.</p>,
    });
  const seen = new Set<string>();
  for (const t of n.get) {
    if (!t.source || t.source.deadly || t.source.hours === undefined || seen.has(t.skill)) continue;
    seen.add(t.skill);
    moves.push({
      key: `get|${t.item.id}`, icon: t.item.icon, title: `Get ${t.item.name}`, when: t.usedUp ? "gets used up" : `about ${formatHours(t.source.hours)}`,
      worth: worthOf(t) * (t.usedUp ? USED_UP : 1), hours: t.source.hours,
      body: <p className="next-line">{gains(t)} in {t.skillRef.name}{t.usedUp ? " while it lasts" : ""}. <From source={t.source} /></p>,
    });
  }
  for (const l of n.levels)
    if (l.hours !== undefined) moves.push(levelMove(l, l.hours));
  for (const r of n.ranks)
    if (r.hours !== undefined && worthOf(r) >= 0.005)
      moves.push({
        key: `rank|${r.skill}`, icon: r.skillRef.icon, title: `${r.skillRef.name} guild: ${r.rank}`, when: `about ${formatHours(r.hours)}`, worth: worthOf(r), hours: r.hours,
        body: <p className="next-line">{gains(r)}. {r.pointsNeeded} {r.pointsNeeded === 1 ? "point" : "points"} to go, with the tasks below.</p>,
      });
  return moves.sort((a, b) => b.worth / (b.hours + SETTLE_HOURS) - a.worth / (a.hours + SETTLE_HOURS));
}

function levelMove(l: NextLevel, hours: number): Move {
  return {
    key: `level|${l.skill}`, icon: l.skillRef.icon, title: `${l.skillRef.name} to ${l.level}`, when: `about ${formatHours(hours)}`, worth: l.xp / l.xpNow - 1, hours,
    body: <p className="next-line">Opens {l.action}: {formatNumber(Math.round(l.xp))} XP an hour, up from {formatNumber(Math.round(l.xpNow))}.</p>,
  };
}

function From({ source }: { source: NextSource }) {
  return (
    <span className="next-from">
      From {source.from.type === "ShopPurchase" ? "the shop" : <ObjectRefChip objectRef={source.from} />}
      {source.skill ? ` (${source.skill.name})` : ""}
      {source.deadly ? <span className="risk risk--deadly">Can kill you</span> : null}
    </span>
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
          {r.tasks.length === 0 ? <p className="empty-inline">Too few of the open tasks can be timed. See them all under Live &amp; Stats, Masteries.</p> : null}
          {r.tasks.map((t) => (
            <div key={t.id} className="next-task">
              <span>
                {t.name}
                {t.how ? <span className="live-sub"> {t.how}</span> : null}
              </span>
              <span className="live-sub">
                {t.max !== undefined && t.max > 1 ? `${formatNumber(Math.floor(t.progress ?? 0))} / ${formatNumber(t.max)}` : ""}
              </span>
              <span>+{t.points}</span>
              <span>{t.hours > 0 ? formatHours(t.hours) : "now"}</span>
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
        `${gains(t)}${t.usedUp ? " while it lasts" : ""}`,
        owned ? (t.replaces?.name ?? "an empty slot") : t.source ? <From key="f" source={t.source} /> : "—",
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
