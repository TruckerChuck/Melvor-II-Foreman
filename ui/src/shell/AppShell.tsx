import { useCallback, useEffect, useState, type ReactNode } from "react";
import { HelpOverlay } from "../help/HelpOverlay";
import { HoverHint } from "../help/HoverHint";
import type { SyncStatus } from "../api/types";
import { SyncStatusBadge } from "./SyncStatusBadge";
import { UiScalePicker } from "./UiScalePicker";
import { ThemePicker } from "./ThemePicker";
import { TopbarScene } from "./TopbarScene";
import { loadCheckUpdates, saveCheckUpdates, useUpdateCheck } from "../data/updates";
import { UpdateBanner, UpdateSettings } from "./Updates";
import { WhatsNewDialog } from "./WhatsNew";
import { shouldShowWhatsNew } from "../whatsnew/notes";
import { planTabs, usePlan } from "../data/planStore";
import { jobPercent } from "../data/usePolledJob";

export type ScreenId = "items" | "detail" | "tree" | "enemies" | "calc" | "sim" | "combatsim" | "quests" | "live" | "money" | "food" | "planner" | "next" | "sell";

interface NavItem {
  id: ScreenId;
  label: string;
  icon: string;
  hint: string;
}

const NAV_ITEMS: NavItem[] = [
  { id: "items", label: "Items", icon: "▦", hint: "Database" },
  { id: "detail", label: "Item detail", icon: "◎", hint: "Sources & uses" },
  { id: "tree", label: "Acquisition tree", icon: "⌁", hint: "How to get it" },
  { id: "enemies", label: "Enemies", icon: "☠", hint: "Drops & stats" },
  { id: "calc", label: "Calculators", icon: "∑", hint: "Rates per hour" },
  { id: "sim", label: "Simulators", icon: "⟳", hint: "Tick by tick, rare events" },
  { id: "combatsim", label: "Combat sim", icon: "⚔", hint: "Gear, stats, fights, best loadout" },
  { id: "quests", label: "Quests", icon: "❖", hint: "Steps and requirements" },
  { id: "live", label: "Live & Stats", icon: "◉", hint: "What you're doing now" },
  { id: "next", label: "What next", icon: "➜", hint: "Your next goals" },
  { id: "money", label: "Money making", icon: "◈", hint: "Best GP per hour" },
  { id: "sell", label: "Sell or keep", icon: "⚖", hint: "What your bank still needs" },
  { id: "food", label: "Food", icon: "♨", hint: "Best HP per hour of cooking" },
  { id: "planner", label: "Planner", icon: "☰", hint: "Goals: time & resources" },
];

export interface AppShellProps {
  screen: ScreenId;
  onNavigate: (screen: ScreenId) => void;
  status: SyncStatus;
  /** True when no host is connected and screens show mock data. */
  mock: boolean;
  onStatusClick?: () => void;
  /** Opens Game & save folders. */
  onOpenFolders?: () => void;
  children: ReactNode;
}

const COLLAPSED_KEY = "melvor-calc.sidebarCollapsed";

function loadCollapsed(): boolean {
  try {
    return localStorage.getItem(COLLAPSED_KEY) === "1";
  } catch {
    return false;
  }
}

/** App chrome: top bar with sync badge, left navigation (collapsible to icons, remembered), screen slot. */
const SEEN_KEY = "help.seen.";

/** Whether the first-visit help note for a screen was dismissed (or help was opened there). */
function seenHelp(screen: string): boolean {
  try {
    return localStorage.getItem(SEEN_KEY + screen) === "1";
  } catch {
    return true;
  }
}

function markHelpSeen(screen: string) {
  try {
    localStorage.setItem(SEEN_KEY + screen, "1");
  } catch {
    /* storage unavailable: the note comes back next time */
  }
}

export function AppShell({ screen, onNavigate, status, mock, onStatusClick, onOpenFolders, children }: AppShellProps) {
  const [collapsed, setCollapsed] = useState(loadCollapsed);
  const plan = usePlan();
  const planGoals = planTabs(plan.goals, plan.meta).filter((t) => !t.meta.done).length;
  const planBadge = plan.status && !plan.status.finished ? jobPercent(plan.status.fraction) : planGoals ? String(planGoals) : undefined;
  const toggle = () =>
    setCollapsed((c) => {
      try {
        localStorage.setItem(COLLAPSED_KEY, c ? "0" : "1");
      } catch {
        /* storage unavailable: still toggles for this session */
      }
      return !c;
    });
  const [checkUpdates, setCheckUpdates] = useState(loadCheckUpdates);
  const changeCheckUpdates = (on: boolean) => {
    saveCheckUpdates(on);
    setCheckUpdates(on);
  };
  // Mock mode (no host) and dev builds have nothing to check against.
  const version = mock ? undefined : status.appVersion;
  const releaseBuild = !!version && !version.endsWith("-dev") && !version.startsWith("0.0.0");
  const update = useUpdateCheck(checkUpdates && releaseBuild);
  // Help mode: the app goes inert under the overlay; F1 toggles it too. A string: opened from a help link
  // (data-help-open="<screen>#<tip key | about>"), what to show first.
  const [help, setHelp] = useState<false | true | string>(false);
  const [, rerender] = useState(0);
  const seen = !!help || seenHelp(screen);
  const dismissSeen = () => {
    markHelpSeen(screen);
    rerender((n) => n + 1);
  };
  // Hand-written release notes: at start until "Don't show again" for this version; the sidebar link reopens them.
  const [whatsNew, setWhatsNew] = useState(shouldShowWhatsNew);
  const closeWhatsNew = useCallback(() => setWhatsNew(false), []);
  const closeHelp = useCallback(() => {
    setHelp(false);
    // Back to the Help button once the app is interactive again.
    requestAnimationFrame(() => document.querySelector<HTMLElement>(".help-btn")?.focus({ preventScroll: true }));
  }, []);
  useEffect(() => {
    if (help) markHelpSeen(screen);
  }, [help, screen]);
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== "F1") return;
      e.preventDefault();
      setHelp((h) => !h);
    };
    // A link into the help panel anywhere in the app: <a data-help-open="planner#about">.
    const onClick = (e: MouseEvent) => {
      const link = (e.target as Element).closest?.("[data-help-open]");
      if (!link) return;
      e.preventDefault();
      setHelp(link.getAttribute("data-help-open")!.split("#")[1] || true);
    };
    window.addEventListener("keydown", onKey);
    document.addEventListener("click", onClick);
    return () => {
      window.removeEventListener("keydown", onKey);
      document.removeEventListener("click", onClick);
    };
  }, []);
  const screenLabel = NAV_ITEMS.find((n) => n.id === screen)?.label ?? screen;
  return (
    <>
      <div className="app-shell" inert={!!help}>
        <header className="topbar">
          <TopbarScene status={status} />
          {mock ? <span className="mock-pill">Mock data</span> : null}
          <button type="button" className="help-btn" data-help="shell.help" aria-pressed={!!help} aria-keyshortcuts="F1" onClick={() => setHelp(true)}>
            <span className="help-btn-mark" aria-hidden="true">
              ?
            </span>
            Help
          </button>
          <span className="help-anchor" data-help="shell.sync">
            <SyncStatusBadge status={status} onClick={onStatusClick} />
          </span>
        </header>

        <div className="update-slot">{update ? <UpdateBanner info={update} /> : null}</div>

        <div className={collapsed ? "app-body app-body--collapsed" : "app-body"}>
          <nav className="sidebar" aria-label="Main navigation">
            <div className="sidebar-heading">
              <span className="sidebar-heading-text">Workspace</span>
              <button
                type="button"
                data-help="shell.collapse"
                className="sidebar-toggle"
                onClick={toggle}
                aria-expanded={!collapsed}
                aria-label={collapsed ? "Expand the sidebar" : "Collapse the sidebar to icons"}
              >
                {collapsed ? "»" : "«"}
              </button>
            </div>
            {NAV_ITEMS.map((item) => {
              const active = item.id === screen;
              return (
                <button
                  key={item.id}
                  type="button"
                  data-help={`nav.${item.id}`}
                  className={active ? "nav-btn nav-btn--active" : "nav-btn"}
                  aria-current={active ? "page" : undefined}
                  aria-label={collapsed ? item.label : undefined}
                  data-help-label={collapsed ? item.label : undefined}
                  onClick={() => onNavigate(item.id)}
                >
                  <span className="nav-icon" aria-hidden="true">
                    {item.icon}
                  </span>
                  <span className="nav-text">
                    <span className="nav-label">
                      {item.label}
                      {item.id === "planner" && planBadge ? <span className="nav-badge">{planBadge}</span> : null}
                    </span>
                    <span className="nav-hint">{item.hint}</span>
                  </span>
                </button>
              );
            })}
            <div className="sidebar-footer">
              {collapsed ? null : (
                <span className="help-anchor" data-help="shell.uiScale">
                  <UiScalePicker />
                </span>
              )}
              <span className="help-anchor" data-help="shell.theme">
                <ThemePicker compact={collapsed} />
              </span>
              {collapsed || mock ? null : (
                <UpdateSettings version={version} checkUpdates={checkUpdates} onChange={changeCheckUpdates} info={update} />
              )}
              {collapsed || mock || !onOpenFolders ? null : (
                <button type="button" className="whatsnew-link" data-help="shell.folders" onClick={onOpenFolders}>
                  Game &amp; save folders
                </button>
              )}
              {collapsed ? null : (
                <button type="button" className="whatsnew-link" data-help="shell.whatsNew" onClick={() => setWhatsNew(true)}>
                  What's new
                </button>
              )}
              {collapsed ? null : mock ? (
                <>
                  <div>Static screen templates</div>
                  <div>No host connected · 2,500 mock items</div>
                </>
              ) : (
                <div>Connected to tool host</div>
              )}
            </div>
          </nav>

          <main className="main">
            {seen ? null : (
              <div className="help-first" role="note">
                New here? Press <kbd>F1</kbd> (or <strong>Help</strong> at the top) for help on this screen.
                <button type="button" className="help-first-close" onClick={dismissSeen} aria-label="Dismiss">
                  ×
                </button>
              </div>
            )}
            {children}
          </main>
        </div>
      </div>
      {whatsNew && !help ? <WhatsNewDialog onClose={closeWhatsNew} /> : null}
      {help ? <HelpOverlay screen={screen} screenLabel={screenLabel} initialFocus={typeof help === "string" ? help : undefined} onClose={closeHelp} /> : null}
      <HoverHint paused={!!help} />
    </>
  );
}
