import { useState } from "react";
import { api } from "../api/client";
import type { Away } from "../api/types";
import { useFetch } from "../data/useFetch";
import { formatHours, formatNumber } from "../lib/format";
import { ItemIcon } from "./ItemIcon";
import { ObjectRefChip } from "./ObjectRefChip";
import { Select } from "./Select";

const PRESETS = [4, 8, 10, 24] as const;
const HOURS_KEY = "live.awayHours";
const MAX_HOURS = 24;

function loadHours(): number {
  try {
    const h = Number(localStorage.getItem(HOURS_KEY));
    return h > 0 && h <= MAX_HOURS ? h : 8;
  } catch {
    return 8;
  }
}

/** Hours from now until a clock time, today or tomorrow. */
function hoursUntil(time: string): number {
  const [h, m] = time.split(":").map(Number);
  const at = new Date();
  at.setHours(h, m, 0, 0);
  if (at.getTime() <= Date.now()) at.setDate(at.getDate() + 1);
  return (at.getTime() - Date.now()) / 3_600_000;
}

/** Live & Stats: what your character will have done when you're back, and what would do most in that time. */
export function AwayCard({ version }: { version: string }) {
  const [hours, setHours] = useState(loadHours);
  const [back, setBack] = useState("");
  const [skill, setSkill] = useState("");
  const [skills, setSkills] = useState<Map<string, string>>(new Map());
  const skillList = useFetch(api.calcSkills, "awaySkills");
  const away = useFetch(() => api.away(hours, skill), `away@${version}@${hours.toFixed(2)}@${skill}`);
  if (skillList.value && skills.size === 0)
    setSkills(new Map(skillList.value.filter((s) => s.key !== "farming" && s.key !== "ranching").map((s) => [s.key, s.name])));

  const pick = (h: number) => {
    setBack("");
    setHours(h);
    try {
      localStorage.setItem(HOURS_KEY, String(h));
    } catch {
      /* storage unavailable: the choice lasts for this session */
    }
  };
  const a = away.value;
  return (
    <div className="live-panel away-card" data-help="live.away">
      <div className="live-line">
        <span className="live-kv">
          <strong>While you're away</strong>
        </span>
        <div className="segmented" role="radiogroup" aria-label="Hours away">
          {PRESETS.map((h) => (
            <button key={h} type="button" role="radio" aria-checked={!back && hours === h} className={!back && hours === h ? "segmented-btn segmented-btn--active" : "segmented-btn"} onClick={() => pick(h)}>
              {h} h
            </button>
          ))}
        </div>
        <label className="field field--inline">
          <span className="field-label">or back at</span>
          <input
            type="time"
            className="input"
            value={back}
            onChange={(e) => {
              setBack(e.target.value);
              if (e.target.value) setHours(Math.min(MAX_HOURS, hoursUntil(e.target.value)));
            }}
          />
        </label>
      </div>
      {!a ? <p className="empty-inline">{away.error ?? "Working it out…"}</p> : <Now a={a} />}
      {a ? (
        <>
          <div className="live-line">
            <span className="live-kv">What to leave running for {formatHours(a.hours)}</span>
            <Select className="select" value={skill} onChange={setSkill}>
              <option value="">Most GP</option>
              {[...skills].map(([key, name]) => (
                <option key={key} value={key}>
                  Most {name} XP
                </option>
              ))}
            </Select>
          </div>
          {a.best.length === 0 ? <p className="empty-inline">Nothing you can do has the materials for it.</p> : null}
          <table className="calc-table away-table">
            <tbody>
              {a.best.map((r) => (
                <tr key={`${r.skillKey}|${r.id}`}>
                  <td>
                    <span className="calc-name">
                      <ItemIcon icon={r.icon} name={r.name} size={20} />
                      <span>
                        {r.name}
                        <span className="calc-group">{r.skill.name}</span>
                      </span>
                    </span>
                  </td>
                  <td>{skill ? `${formatNumber(Math.round(r.xp))} XP` : `${formatNumber(Math.round(r.gp))} GP`}</td>
                  <td className="live-sub">{r.runsOut ? `materials last ${formatHours(r.hours)}` : "runs the whole time"}</td>
                </tr>
              ))}
            </tbody>
          </table>
          <p className="live-sub">
            Actions that can kill you are left out. The game catches up on at most 24 hours when you open it again.
          </p>
        </>
      ) : null}
    </div>
  );
}

/** How many in the whole time, and how many that is an hour, so one isn't taken for the other. */
function Total({ count, what, hours }: { count: number; what: string; hours: number }) {
  return (
    <>
      <strong> {formatNumber(Math.round(count))} {what} in all</strong>
      {hours > 0 ? <span className="live-sub">{formatNumber(Math.round(count / hours))} an hour</span> : null}
    </>
  );
}

function Now({ a }: { a: Away }) {
  const n = a.now;
  if (!n) return <p className="empty-inline">Your character is idle, so nothing would happen.</p>;
  if (n.note) return <p className="empty-inline">{n.note}</p>;
  return (
    <>
      {n.deadly ? (
        <p className="next-line">
          <span className="risk risk--deadly">Can kill you</span> {n.name} hits past your auto-eat. If you leave it running you can die, and that stops it.
        </p>
      ) : null}
      <div className="live-line">
        <span className="live-kv">
          {n.name} for {formatHours(n.hours)}
          {n.runs != null ? <Total count={n.runs} what="runs" hours={n.hours} /> : n.kills ? <Total count={n.kills} what="kills" hours={n.hours} /> : null}
        </span>
        {n.skills.map((s) => (
          <span key={s.skill.id} className="live-kv">
            <ItemIcon icon={s.skill.icon} name={s.skill.name} size={16} />
            {s.skill.name}{" "}
            <strong>{s.toLevel > s.fromLevel ? `${s.fromLevel} to ${s.toLevel}` : s.fromLevel}</strong>
            <span className="live-sub">+{formatNumber(Math.round(s.xp))} XP</span>
          </span>
        ))}
      </div>
      {n.outOf ? (
        <p className="next-line">
          <strong>You run out of</strong> <ObjectRefChip objectRef={n.outOf} /> <strong>after {formatHours(n.hours)}</strong>
          {n.outOfNeed != null ? (
            <>
              . You have {formatNumber(Math.floor(n.outOfHave ?? 0))}
              {n.worn ? " equipped" : ""}, and {formatHours(a.hours)} takes about <strong>{formatNumber(Math.ceil(n.outOfNeed))}</strong>.
            </>
          ) : (
            ", going by your bank."
          )}
        </p>
      ) : null}
      {n.prayerHours != null ? (
        <p className="next-line live-sub">Your prayer points last {formatHours(n.prayerHours)}. The fight goes on without them, so expect a bit less.</p>
      ) : null}
      {n.items.length > 0 ? (
        <div className="live-line">
          {n.items.map((i) => (
            <ObjectRefChip key={i.item.id} objectRef={i.item} quantity={Math.round(i.quantity)} />
          ))}
        </div>
      ) : null}
    </>
  );
}
