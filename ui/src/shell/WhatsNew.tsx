import { useEffect, useState } from "react";
import { WHATS_NEW, saveWhatsNewHidden, shouldShowWhatsNew } from "../whatsnew/notes";

const REPO = "https://github.com/TruckerChuck/Melvor-II-Foreman";
/** The project this one is built from: its author gets the credit in the app itself, not only in the licence. */
const ORIGINAL = "https://github.com/ForestSquirrel/MelvorII-Companion";

/** External link: the app window opens target=_blank links in the default browser. */
const Ext = ({ href, children }: { href: string; children: string }) => (
  <a href={href} target="_blank" rel="noreferrer">
    {children}
  </a>
);

/** The hand-written "What's new" popup (notes in whatsnew/notes.ts). */
export function WhatsNewDialog({ onClose }: { onClose: () => void }) {
  const [hide, setHide] = useState(() => !shouldShowWhatsNew());
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);
  const toggleHide = (on: boolean) => {
    setHide(on);
    saveWhatsNewHidden(on);
  };
  const n = WHATS_NEW;
  return (
    <div className="modal-backdrop" onMouseDown={onClose}>
      <div
        className="modal whatsnew-modal"
        role="dialog"
        aria-modal="true"
        aria-labelledby="whatsnew-title"
        onMouseDown={(e) => e.stopPropagation()}
      >
        <header className="modal-head">
          <div>
            <div className="whatsnew-kicker">What's new · {n.version}</div>
            <h2 className="panel-title" id="whatsnew-title">
              {n.title}
            </h2>
          </div>
          <button type="button" className="btn btn--ghost btn--small modal-close" aria-label="Close" onClick={onClose}>
            ✕
          </button>
        </header>
        <div className="modal-body">
          {n.intro ? <p className="whatsnew-intro">{n.intro}</p> : null}
          {n.sections.map((s, i) => (
            <section key={i} className={s.tone ? `whatsnew-section whatsnew-section--${s.tone}` : "whatsnew-section"}>
              {s.heading ? <h3>{s.heading}</h3> : null}
              <ul>
                {s.items.map((it, j) => (
                  <li key={j}>{it}</li>
                ))}
              </ul>
            </section>
          ))}
        </div>
        <div className="whatsnew-contribute">
          <p>
            Built from <Ext href={ORIGINAL}>MelvorII Companion</Ext> by ForestSquirrel, who wrote the calculators and simulators (MIT licence).
          </p>
          <p>
            Found a bug in this version? Open an <Ext href={`${REPO}/issues`}>issue here</Ext>, not on the original project.
          </p>
        </div>
        <footer className="whatsnew-actions">
          <label className="whatsnew-hide" data-help="shell.whatsNewHide">
            <input type="checkbox" checked={hide} onChange={(e) => toggleHide(e.target.checked)} />
            Don't show again (until the next update)
          </label>
          <button type="button" className="btn btn--primary" onClick={onClose} autoFocus>
            Got it
          </button>
        </footer>
      </div>
    </div>
  );
}
