import { useEffect, useState } from "react";
import { api } from "../api/client";
import type { UpdateInfo, UpdateProgress } from "../api/types";

/**
 * "A new version is available" strip under the top bar: dismiss (this session), open the releases page, or update
 * automatically after a confirmation (the app downloads and verifies the new version, with its progress in the dialog,
 * swaps it in and restarts).
 */
export function UpdateBanner({ info }: { info: UpdateInfo }) {
  const [dismissed, setDismissed] = useState<string>();
  const [confirming, setConfirming] = useState(false);
  if (!info.available || !info.latest || dismissed === info.latest) return null;
  return (
    <div className="update-banner" role="status">
      <span className="update-banner-icon" aria-hidden="true">
        ⬆
      </span>
      <span className="update-banner-text">
        <strong>Melvor II Foreman {info.latest}</strong> is available. You have {info.current}.
      </span>
      <span className="update-banner-actions">
        <button type="button" className="btn btn--ghost btn--small" onClick={() => setDismissed(info.latest)}>
          Dismiss
        </button>
        <a className="btn btn--small" href={info.releaseUrl} target="_blank" rel="noreferrer">
          Open releases page
        </a>
        <button
          type="button"
          className="btn btn--primary btn--small"
          disabled={!info.canAutoUpdate}
          title={
            info.canAutoUpdate
              ? undefined
              : info.installMode
                ? "This release can't be verified for an automatic update: use the releases page."
                : "This copy of the app can't update itself: use the releases page."
          }
          onClick={() => setConfirming(true)}
        >
          Update automatically
        </button>
      </span>
      {confirming ? <ConfirmUpdate info={info} onClose={() => setConfirming(false)} /> : null}
    </div>
  );
}

const PHASES: Record<UpdateProgress["phase"], string> = {
  idle: "Starting…",
  downloading: "Downloading",
  verifying: "Checking its SHA-256…",
  installing: "Installing…",
  restarting: "Done: restarting…",
  failed: "Failed",
};

function ConfirmUpdate({ info, onClose }: { info: UpdateInfo; onClose: () => void }) {
  const [state, setState] = useState<"idle" | "starting" | "started">("idle");
  const [error, setError] = useState<string>();
  const [progress, setProgress] = useState<UpdateProgress>();
  // Follow the update until it restarts the app or fails (then the dialog offers to try again).
  useEffect(() => {
    if (state !== "started") return;
    let stop = false;
    const tick = async () => {
      try {
        const p = await api.updateProgress();
        if (stop) return;
        setProgress(p);
        if (p.phase === "failed") {
          setError(p.error ?? "The update failed.");
          setState("idle");
          return;
        }
      } catch {
        // The app is closing for the restart: keep the last state.
      }
      if (!stop) timer = window.setTimeout(() => void tick(), 300);
    };
    let timer = window.setTimeout(() => void tick(), 100);
    return () => {
      stop = true;
      window.clearTimeout(timer);
    };
  }, [state]);
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && state === "idle" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose, state]);
  const start = async () => {
    setState("starting");
    setError(undefined);
    try {
      await api.updateApply();
      setState("started");
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
      setState("idle");
    }
  };
  return (
    <div className="modal-backdrop" onMouseDown={state === "idle" ? onClose : undefined}>
      <div
        className="modal update-modal"
        role="alertdialog"
        aria-modal="true"
        aria-labelledby="update-modal-title"
        onMouseDown={(e) => e.stopPropagation()}
      >
        <header className="modal-head">
          <h2 className="panel-title" id="update-modal-title">
            Update to {info.latest}?
          </h2>
        </header>
        <div className="modal-body">
          {state === "started" ? (
            <InAppProgress progress={progress} />
          ) : (
            <>
              <p>
                <strong>Melvor II Foreman will download {info.latest} from GitHub</strong>, check its SHA-256, replace this copy of the
                app and restart.
              </p>
              <p className="sim-hint">
                The current copy is kept next to it as <code>.old</code> until the new version starts, and put back if it doesn't. Your
                game save is never touched.
              </p>
              {info.notes ? (
                <details className="update-notes">
                  <summary>What's new</summary>
                  <pre>{info.notes}</pre>
                </details>
              ) : null}
              {error ? <p className="update-error">{error}</p> : null}
            </>
          )}
        </div>
        {state === "started" ? null : (
          <footer className="update-modal-actions">
            <button type="button" className="btn btn--ghost" onClick={onClose} disabled={state !== "idle"}>
              Cancel
            </button>
            <button type="button" className="btn btn--primary" onClick={() => void start()} disabled={state !== "idle"}>
              {state === "starting" ? "Starting…" : "Update and restart"}
            </button>
          </footer>
        )}
      </div>
    </div>
  );
}

/** The in-app update's progress bar and phase (Linux). */
function InAppProgress({ progress }: { progress?: UpdateProgress }) {
  const phase = progress?.phase ?? "idle";
  const total = progress?.total ?? 0;
  const done = progress?.done ?? 0;
  const pct = phase === "downloading" ? (total > 0 ? Math.min(100, (done / total) * 100) : 0) : phase === "idle" ? 0 : 100;
  const mb = (n: number) => (n / 1048576).toFixed(1);
  return (
    <div className="update-progress" role="status">
      <div className="pets-progress-bar">
        <div className="pets-progress-fill" style={{ width: `${pct}%` }} />
      </div>
      <div className="update-progress-label">
        {PHASES[phase]}
        {phase === "downloading" && total > 0 ? ` ${mb(done)} / ${mb(total)} MB` : null}
      </div>
    </div>
  );
}

/** Sidebar footer: the app's version and the "Check for updates" switch. */
export function UpdateSettings({
  version,
  checkUpdates,
  onChange,
  info,
}: {
  version?: string;
  checkUpdates: boolean;
  onChange: (on: boolean) => void;
  info?: UpdateInfo;
}) {
  const dev = !version || version.endsWith("-dev") || version.startsWith("0.0.0");
  return (
    <div className="update-settings">
      <div className="update-settings-version">{version ? `Version ${dev ? "dev build" : version}` : null}</div>
      {dev ? null : (
        <label className="update-settings-check" title="Ask GitHub once in a while whether a newer release exists">
          <input type="checkbox" checked={checkUpdates} onChange={(e) => onChange(e.target.checked)} />
          Check for updates
        </label>
      )}
      {!dev && checkUpdates && info?.error ? <div className="update-settings-error">{info.error}</div> : null}
      {!dev && checkUpdates && info && !info.error && !info.available ? (
        <div className="update-settings-ok">Up to date</div>
      ) : null}
    </div>
  );
}
