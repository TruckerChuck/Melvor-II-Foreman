import { useState } from "react";
import { api } from "../api/client";
import type { KeepReason, SellOrKeep } from "../api/types";
import { BusyBar } from "../components/BusyBar";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { useGameData } from "../data/GameDataContext";
import { goalNeeds } from "../data/goalNeeds";
import { planTabs, usePlan } from "../data/planStore";
import { useFetch } from "../data/useFetch";
import { formatHours, formatNumber } from "../lib/format";
import { tabName } from "./plannerLogic";

const KEEP_SHOWN = 25;
const REASONS_SHOWN = 3;

/** Sell or keep: the bank, sorted into what you're done with and what you still need. */
export function SellScreen({ hostConnected }: { hostConnected: boolean }) {
  const { version, lookup } = useGameData();
  const plan = usePlan();
  const skills = useFetch(hostConnected ? api.calcSkills : null, "sellSkills");
  // Goals that were never worked out take nothing that is known yet: those are told below.
  const tabs = planTabs(plan.goals, plan.meta);
  const goals = goalNeeds(tabs, plan.result?.steps ?? [], (t) => tabName(t, skills.value ?? [], lookup));
  const planned = new Set((plan.result?.steps ?? []).map((x) => x.goalId));
  const waiting = tabs.some((t) => !t.meta.done && t.goals.some((g) => g.kind !== "note" && !planned.has(g.id)));
  // The bank changes with every save while you play: keep the list as it is until asked, so rows don't jump about.
  const [asked, setAsked] = useState(version);
  const data = useFetch(hostConnected && (skills.value || skills.error) ? () => api.sell(goals) : null, `sell@${asked}|${skills.value ? "" : "?"}|${JSON.stringify(goals)}`);
  const s = data.value;

  return (
    <div className="screen next-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Sell or keep</h1>
          <p className="screen-subtitle">Your bank, sorted into what you're done with and what you still need.</p>
        </div>
        {s && version !== asked ? (
          <button type="button" className="btn btn--ghost" onClick={() => setAsked(version)}>
            Work it out again
          </button>
        ) : null}
      </header>
      <div className="next-scroll">
        {!s ? data.error && !data.loading ? <p className="empty-inline">{data.error}</p> : <BusyBar messages={["Going through your bank…"]} /> : <Lists s={s} waiting={waiting} />}
      </div>
    </div>
  );
}

function Lists({ s, waiting }: { s: SellOrKeep; waiting: boolean }) {
  const [find, setFind] = useState("");
  const [all, setAll] = useState(false);
  const q = find.trim().toLowerCase();
  const match = <T extends { item: { name: string } }>(list: T[]) => (q ? list.filter((x) => x.item.name.toLowerCase().includes(q)) : list);
  const sell = match(s.sell);
  const later = match(s.later);
  const keep = match(s.keep);
  const shown = all || q ? keep : keep.slice(0, KEEP_SHOWN);

  return (
    <>
      <p className="sell-total">{s.sell.length > 0 ? `You can sell ${formatNumber(Math.round(s.gold))} gold worth` : "Nothing in your bank is spare right now"}</p>
      {s.bestRow ? (
        <p className="next-line live-sub">
          Gold is counted in time: your best is {s.bestRow}, about {formatNumber(Math.round(s.bestGp))} an hour.
        </p>
      ) : null}
      {waiting ? <p className="next-line live-sub">Some goals in your Planner aren't worked out yet, so what they need isn't held back here. Open the Planner once first.</p> : null}
      <input className="input" type="search" placeholder="Find an item" aria-label="Find an item" value={find} onChange={(e) => setFind(e.target.value)} data-help="sell.find" />

      {sell.length > 0 ? (
        <section data-help="sell.list">
          <h2 className="next-heading">Sell these</h2>
          {sell.map((x) => (
            <div key={x.item.id} className="sell-row">
              <span>
                <ObjectRefChip objectRef={x.item} /> <span className="live-sub">{x.quantity < x.owned ? `${formatNumber(x.quantity)} of ${formatNumber(x.owned)}` : `× ${formatNumber(x.quantity)}`}</span>
              </span>
              <div>
                <p className="next-line">{x.why}</p>
                {x.note ? <p className="next-line live-sub">{x.note}</p> : null}
              </div>
              <span className="sell-gold">{formatNumber(Math.round(x.gold))}</span>
            </div>
          ))}
        </section>
      ) : null}

      {later.length > 0 ? (
        <section data-help="sell.later">
          <h2 className="next-heading">Save for later</h2>
          <p className="next-line live-sub">
            Nothing uses these yet, but the game is still in early access, so they may get a use. If you need the gold, they're the first to go
            {q ? "" : `: ${formatNumber(Math.round(s.later.reduce((t, x) => t + x.gold, 0)))} in all`}.
          </p>
          {later.map((x) => (
            <div key={x.item.id} className="sell-row">
              <span>
                <ObjectRefChip objectRef={x.item} /> <span className="live-sub">× {formatNumber(x.quantity)}</span>
              </span>
              <p className="next-line">No use in the game yet</p>
              <span className="sell-gold">{formatNumber(Math.round(x.gold))}</span>
            </div>
          ))}
        </section>
      ) : null}

      {keep.length > 0 ? (
        <section data-help="sell.keep">
          <h2 className="next-heading">Keep these</h2>
          {shown.map((x) => (
            <div key={x.item.id} className="sell-row">
              <span>
                <ObjectRefChip objectRef={x.item} /> <span className="live-sub">× {formatNumber(x.quantity)}</span>
              </span>
              <div>
                <Reasons why={x.why} />
                {x.backHours !== undefined && x.goldHours !== undefined && x.backHours > x.goldHours ? (
                  <p className="next-line live-sub">
                    The gold is {formatHours(x.goldHours)} of work, getting them back is {formatHours(x.backHours)}.
                  </p>
                ) : null}
              </div>
              <span className="sell-gold">{formatNumber(Math.round(x.gold))}</span>
            </div>
          ))}
          {!q && keep.length > KEEP_SHOWN ? (
            <button type="button" className="btn btn--ghost btn--small" onClick={() => setAll(!all)}>
              {all ? "Show fewer" : `Show all ${keep.length}`}
            </button>
          ) : null}
        </section>
      ) : null}
      {q && sell.length + later.length + keep.length === 0 ? <p className="empty-inline">Nothing in your bank by that name that sells for gold.</p> : null}
    </>
  );
}

function Reasons({ why }: { why: KeepReason[] }) {
  const more = why.length - REASONS_SHOWN;
  return (
    <p className="next-line">
      {why
        .slice(0, REASONS_SHOWN)
        .map((w) => `${w.kind === "goal" ? "Your goal: " : w.kind === "quest" ? "Quest: " : ""}${w.text}${w.quantity !== undefined && w.quantity > 1 ? ` (${formatNumber(w.quantity)})` : ""}`)
        .join(", ")}
      {more > 0 ? <span className="live-sub"> and {more} more</span> : null}
    </p>
  );
}
