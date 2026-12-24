import { useState } from "react";
import { api } from "../api/client";
import { AuroraBadge, AurorasCard } from "../components/Auroras";
import { AwayCard } from "../components/AwayCard";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { RateList } from "./CalculatorsScreen";
import { OpenableTooltipCard } from "../components/OpenableTooltipCard";
import { PetTooltipCard } from "../components/PetTooltipCard";
import { RichTooltip } from "../components/RichTooltip";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import type { LiveOpenable, LivePet } from "../api/types";
import { formatHours, formatNumber, formatProbability } from "../lib/format";
import { AstrologySection } from "./AstrologySection";
import { MasteriesSection } from "./MasteriesSection";

type Collection = "pets" | "openables" | "masteries" | "astrology" | "auroras";
const COLLECTION_KEY = "live.collection";

function loadCollection(): Collection {
  try {
    const v = localStorage.getItem(COLLECTION_KEY);
    return v === "openables" || v === "masteries" || v === "astrology" || v === "auroras" ? v : "pets";
  } catch {
    return "pets";
  }
}

export function LiveScreen({ hostConnected }: { hostConnected: boolean }) {
  const { version } = useGameData();
  const live = useFetch(hostConnected ? api.live : null, `live@${version}`);
  const mastery = useFetch(hostConnected ? api.masterySkills : null, `mastery@${version}`);
  const masterySkills = mastery.value ?? [];
  const masteryReady = masterySkills.reduce((n, m) => n + m.tasksReady, 0);
  const astro = useFetch(hostConnected ? api.astrology : null, `astrology@${version}`);
  const constellations = astro.value ?? [];
  const astroReady = constellations.filter((c) => c.ready).length;
  const astroBlocked = constellations.filter((c) => c.blocked).length;
  const astroPoints = constellations.reduce((n, c) => n + c.minorPoints + c.majorPoints, 0);
  const [collection, setCollectionState] = useState<Collection>(loadCollection);
  const setCollection = (c: Collection) => {
    setCollectionState(c);
    try {
      localStorage.setItem(COLLECTION_KEY, c);
    } catch {
      // per-viewer convenience only
    }
  };

  if (!hostConnected) {
    return (
      <div className="screen">
        <div className="empty-state">
          <div className="empty-state-title">Live &amp; Stats needs the tool running</div>
          <div className="empty-state-text">It reads what your character is doing right now.</div>
        </div>
      </div>
    );
  }
  const s = live.value;
  if (!s) return <p className="empty-inline">{live.error ?? "Reading your save…"}</p>;
  const liveAurora = s.auroras?.find((a) => a.training);

  return (
    <div className="screen live-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Live &amp; Stats</h1>
          <p className="screen-subtitle">What your character is doing right now, from the save.</p>
        </div>
      </header>

      <div className="live-scroll">
        {s.kind === "idle" ? (
          <IdleCard />
        ) : (
          <>
            <div className="live-now">
              <ItemIcon icon={s.actionIcon ?? s.entityIcon} name={s.actionName ?? s.entityName} size={48} />
              <div>
                <div className="live-stat">
                  {s.actionName ?? s.entityName}
                  <span className="live-sub"> · {s.entityName}</span>
                </div>
                <div className="live-sub">
                  {s.kind === "combat"
                    ? [
                        s.activity?.group,
                        s.activity?.values.runs != null ? `${formatNumber(Math.round(s.activity.values.runs))} runs / h` : null,
                        s.activity?.values.kills != null ? `${formatNumber(Math.round(s.activity.values.kills))} kills / h` : null,
                      ]
                        .filter(Boolean)
                        .join(" · ") || "Combat"
                    : `Level ${s.level}`}
                </div>
              </div>
              {liveAurora ? <AuroraBadge aurora={liveAurora} savedAt={s.savedAt} /> : null}
            </div>

            <div className="live-panel">
              <div className="live-line">
                <span className="live-kv">
                  XP / h <strong>{s.xpPerHour != null ? formatNumber(Math.round(s.xpPerHour)) : "—"}</strong>
                </span>
                {s.skillXp && s.skillXp.length > 0 ? (
                  s.skillXp.map((k) => (
                    <span className="live-kv" key={k.entity} title={`Level ${k.level} · ${formatNumber(Math.round(k.xp))} XP`}>
                      <ItemIcon icon={k.icon} name={k.name} size={16} />
                      {k.name} {k.level} <strong>{formatNumber(Math.round(k.xpPerHour))} / h</strong>
                      <span className="live-sub">next {k.hoursToNextLevel != null ? formatHours(k.hoursToNextLevel) : "—"}</span>
                    </span>
                  ))
                ) : (
                  <span className="live-kv">
                    Next level <strong>{s.hoursToNextLevel != null ? formatHours(s.hoursToNextLevel) : "—"}</strong>
                  </span>
                )}
                {s.activityNote ? (
                  <span className="live-kv">
                    {s.kind === "combat" ? "" : "Next unlock "}
                    <strong>{s.activityNote}</strong>
                  </span>
                ) : null}
              </div>
              <div className="live-line">
                <span className="live-kv">Loadout</span>
                {s.loadout.length === 0 ? <span className="live-sub">nothing equipped</span> : s.loadout.map((o) => <ObjectRefChip key={o.id} objectRef={o} />)}
              </div>
              {s.activity ? (
                <div className="live-rates">
                  <RateList title="Gives per hour" rates={s.activity.items} />
                  {s.activity.costs.length > 0 ? <RateList title="Spends per hour" rates={s.activity.costs} /> : null}
                </div>
              ) : null}
            </div>
          </>
        )}

        <AwayCard version={version} />

        <div className="tabs tabs--inline live-collection-tabs" role="tablist" aria-label="Collection" data-help="live.collections">
          <button
            type="button"
            role="tab"
            aria-selected={collection === "pets"}
            className={collection === "pets" ? "tab tab--active" : "tab"}
            onClick={() => setCollection("pets")}
          >
            Pets
            <span className="tab-count">
              {s.pets.filter((p) => p.obtained).length} / {s.pets.length}
            </span>
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={collection === "openables"}
            className={collection === "openables" ? "tab tab--active" : "tab"}
            onClick={() => setCollection("openables")}
          >
            Openables
            <span className="tab-count">
              {s.openables.filter((o) => o.opened > 0).length} / {s.openables.length}
            </span>
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={collection === "masteries"}
            className={[collection === "masteries" ? "tab tab--active" : "tab", masteryReady > 0 ? "tab--ready" : ""].filter(Boolean).join(" ")}
            onClick={() => setCollection("masteries")}
            title={masteryReady > 0 ? `${masteryReady} mastery tasks can be completed right now` : undefined}
          >
            Masteries
            <span className="tab-count">
              {formatNumber(masterySkills.reduce((n, m) => n + m.tasksDone, 0))} /{" "}
              {formatNumber(masterySkills.reduce((n, m) => n + m.tasksTotal, 0))}
            </span>
            {masteryReady > 0 ? <span className="mastery-skill-bang">!</span> : null}
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={collection === "astrology"}
            className={[collection === "astrology" ? "tab tab--active" : "tab", astroReady > 0 ? "tab--ready" : ""].filter(Boolean).join(" ")}
            onClick={() => setCollection("astrology")}
            title={
              astroReady > 0
                ? `A node can be taken now in ${astroReady} constellation${astroReady === 1 ? "" : "s"}`
                : astroBlocked > 0
                  ? `${astroPoints} node point${astroPoints === 1 ? "" : "s"} free, but the nodes they could buy need higher levels`
                  : undefined
            }
          >
            Astrology
            <span className="tab-count">
              {constellations.reduce((n, c) => n + c.minorTaken + c.majorTaken, 0)} /{" "}
              {constellations.reduce((n, c) => n + c.minorTotal + c.majorTotal, 0)}
            </span>
            {astroReady > 0 ? (
              <span className="mastery-skill-bang">!</span>
            ) : astroBlocked > 0 ? (
              <span className="mastery-skill-bang mastery-skill-bang--dim">!</span>
            ) : null}
          </button>
          {s.auroras && s.auroras.length > 0 ? (
            <button
              type="button"
              role="tab"
              aria-selected={collection === "auroras"}
              className={collection === "auroras" ? "tab tab--active" : "tab"}
              onClick={() => setCollection("auroras")}
              title="Auroras rolled (active or ready to activate)"
            >
              Auroras
              <span className="tab-count">
                {s.auroras.filter((a) => a.status !== "none").length} / {s.auroras.length}
              </span>
            </button>
          ) : null}
        </div>

        {collection === "auroras" && s.auroras && s.auroras.length > 0 ? (
          <AurorasCard auroras={s.auroras} savedAt={s.savedAt} />
        ) : collection === "pets" || collection === "auroras" ? (
          <PetsSection pets={s.pets} />
        ) : collection === "openables" ? (
          <OpenablesSection openables={s.openables} />
        ) : collection === "astrology" ? (
          astro.value ? (
            <AstrologySection constellations={constellations} />
          ) : (
            <p className="empty-inline">{astro.error ?? "Loading astrology…"}</p>
          )
        ) : mastery.value ? (
          <MasteriesSection skills={masterySkills} />
        ) : (
          <p className="empty-inline">{mastery.error ?? "Loading masteries…"}</p>
        )}
      </div>
    </div>
  );
}

const IDLE_LINES = [
  "WOW. You just managed to idle in the idler.",
  "Your character is staring at the bank. The bank stares back.",
  "Zero XP per hour. A bold strategy.",
  "Even the Melvor mascot is doing more than you right now.",
  "Taking a well-deserved break from doing nothing automatically.",
  "Somewhere, a pet is waiting for you to start a skill.",
];

function IdleCard() {
  const [line] = useState(() => IDLE_LINES[Math.floor(Math.random() * IDLE_LINES.length)]);
  return (
    <div className="live-idle">
      <div className="live-idle-zz" aria-hidden="true">
        z<span>z</span>
        <span>z</span>
      </div>
      <div>
        <div className="live-stat">{line}</div>
        <div className="live-sub">Your save has no active action. Pick something in game to see rates here.</div>
      </div>
    </div>
  );
}

function PetsSection({ pets }: { pets: LivePet[] }) {
  const got = pets.filter((p) => p.obtained);
  // The pet for the current activity first, then the most "overdue" ones.
  const missing = pets
    .filter((p) => !p.obtained)
    .sort((a, b) => Number(b.chancePerHour != null) - Number(a.chancePerHour != null) || (b.chanceHave ?? -1) - (a.chanceHave ?? -1));
  const pct = pets.length > 0 ? (got.length / pets.length) * 100 : 0;

  return (
    <section className="live-pets">
      <div className="pets-head">
        <h2 className="section-heading">Pets</h2>
        <div className="pets-progress" title={`${got.length} of ${pets.length} pets obtained`}>
          <div className="pets-progress-bar">
            <div className="pets-progress-fill" style={{ width: `${pct}%` }} />
          </div>
          <span className="pets-progress-label">
            <strong>{got.length}</strong> / {pets.length}
          </span>
        </div>
      </div>

      {missing.length > 0 ? (
        <>
          <h3 className="pets-group-title">
            Still hunting <span className="pets-group-count">{missing.length}</span>
          </h3>
          <div className="pets-grid">
            {missing.map((p) => (
              <PetTile key={p.id} pet={p} />
            ))}
          </div>
        </>
      ) : null}

      {got.length > 0 ? (
        <>
          <h3 className="pets-group-title">
            Collected <span className="pets-group-count">{got.length}</span>
          </h3>
          <div className="pets-grid">
            {got.map((p) => (
              <PetTile key={p.id} pet={p} />
            ))}
          </div>
        </>
      ) : null}
    </section>
  );
}

function PetTile({ pet: p }: { pet: LivePet }) {
  const live = p.chancePerHour != null;
  const cls = ["pet-tile", p.obtained ? "pet-tile--got" : "pet-tile--missing", live ? "pet-tile--live" : ""].filter(Boolean).join(" ");
  return (
    <RichTooltip className="pet-tile-trigger" content={<PetTooltipCard pet={p} />} hoverDelay={80}>
      <div className={cls}>
        <div className="pet-tile-icon">
          <ItemIcon icon={p.icon} name={p.name} size={36} />
          {p.obtained ? (
            <span className="pet-tile-check" aria-label="Obtained">
              ✓
            </span>
          ) : null}
        </div>
        <div className="pet-tile-body">
          <div className="pet-tile-name">{p.name}</div>
          {live ? (
            <span className="pet-tile-live" title="Drop chance per hour at your current rate">
              <span className="pet-tile-dot" />
              {(p.chancePerHour! * 100).toPrecision(2)}% / h now
            </span>
          ) : null}
          {!p.obtained && p.chanceHave != null ? (
            <div className="pet-tile-luck" title="Odds you'd have it by now at your total XP in this skill">
              <div className="pet-tile-luck-bar">
                <div className="pet-tile-luck-fill" style={{ width: `${Math.min(100, p.chanceHave * 100)}%` }} />
              </div>
              <span className="pet-tile-luck-label">{formatProbability(p.chanceHave)} by now</span>
            </div>
          ) : null}
          {p.obtained ? <span className="pet-tile-status">Obtained</span> : null}
          {!p.obtained && p.chanceHave == null && !live ? <span className="pet-tile-status">Not found yet</span> : null}
        </div>
      </div>
    </RichTooltip>
  );
}

function OpenablesSection({ openables }: { openables: LiveOpenable[] }) {
  const opened = openables.filter((o) => o.opened > 0);
  const unopened = openables.filter((o) => o.opened <= 0).sort((a, b) => b.owned - a.owned || a.name.localeCompare(b.name));
  const total = opened.reduce((n, o) => n + o.opened, 0);
  const pct = openables.length > 0 ? (opened.length / openables.length) * 100 : 0;

  return (
    <section className="live-pets">
      <div className="pets-head">
        <h2 className="section-heading">Openables</h2>
        <div className="pets-progress" title={`${opened.length} of ${openables.length} openables opened at least once`}>
          <div className="pets-progress-bar">
            <div className="pets-progress-fill" style={{ width: `${pct}%` }} />
          </div>
          <span className="pets-progress-label">
            <strong>{opened.length}</strong> / {openables.length}
          </span>
        </div>
        <span className="pets-progress-label">{formatNumber(total)} opened in total</span>
      </div>

      {opened.length > 0 ? (
        <>
          <h3 className="pets-group-title">
            Opened <span className="pets-group-count">{opened.length}</span>
          </h3>
          <div className="pets-grid">
            {opened.map((o) => (
              <OpenableTile key={o.id} openable={o} />
            ))}
          </div>
        </>
      ) : null}

      {unopened.length > 0 ? (
        <>
          <h3 className="pets-group-title">
            Not opened yet <span className="pets-group-count">{unopened.length}</span>
          </h3>
          <div className="pets-grid">
            {unopened.map((o) => (
              <OpenableTile key={o.id} openable={o} />
            ))}
          </div>
        </>
      ) : null}
    </section>
  );
}

function OpenableTile({ openable: o }: { openable: LiveOpenable }) {
  const items = o.drops.filter((d) => d.found !== undefined);
  const found = items.filter((d) => d.found).length;
  const complete = items.length > 0 && found === items.length;
  const cls = ["pet-tile", o.opened > 0 ? "" : "pet-tile--missing", complete ? "pet-tile--got" : ""].filter(Boolean).join(" ");
  return (
    <RichTooltip className="pet-tile-trigger" content={<OpenableTooltipCard openable={o} />} hoverDelay={80}>
      <div className={cls}>
        <div className="pet-tile-icon">
          <ItemIcon icon={o.icon} name={o.name} size={36} />
          {complete ? (
            <span className="pet-tile-check" aria-label="Every drop found">
              ✓
            </span>
          ) : null}
        </div>
        <div className="pet-tile-body">
          <div className="pet-tile-name">{o.name}</div>
          <span className="pet-tile-status openable-tile-count">
            {o.opened > 0 ? `Opened ×${formatNumber(o.opened)}` : "Never opened"}
            {o.owned > 0 ? ` · ${formatNumber(o.owned)} in bank` : ""}
          </span>
          {items.length > 0 ? (
            <div className="pet-tile-luck" title="Drops from this item you have found">
              <div className="pet-tile-luck-bar">
                <div className="pet-tile-luck-fill openable-found-fill" style={{ width: `${(found / items.length) * 100}%` }} />
              </div>
              <span className="pet-tile-luck-label">
                {found} / {items.length} found
              </span>
            </div>
          ) : null}
        </div>
      </div>
    </RichTooltip>
  );
}
