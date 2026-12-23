import { useEffect } from "react";
import type { SimSlot } from "../api/types";
import { GearSources } from "./GearSources";
import { ItemIcon } from "./ItemIcon";
import { ToolbeltGrid } from "../screens/SimulatorsScreen";

interface ToolbeltPopupProps {
  /** Calculator key ("mining"). */
  skill: string;
  skillName: string;
  skillIcon?: string;
  slots: SimSlot[];
  overrides: Record<string, string | null>;
  onChange: (next: Record<string, string | null>) => void;
  onClose: () => void;
}

/** A skill's toolbelt in the game's grid, to equip or remove items for the calculator (the save is never changed). */
export function ToolbeltPopup({ skill, skillName, skillIcon, slots, overrides, onChange, onClose }: ToolbeltPopupProps) {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);
  const changed = Object.keys(overrides).length;
  return (
    <div className="modal-backdrop" onMouseDown={onClose}>
      <div className="modal toolbelt-modal" role="dialog" aria-modal="true" onMouseDown={(e) => e.stopPropagation()}>
        <header className="modal-head">
          {skillIcon ? <ItemIcon icon={skillIcon} name={skillName} size={28} /> : null}
          <h2 className="panel-title">{skillName} toolbelt</h2>
          {changed ? (
            <button type="button" className="btn btn--ghost btn--small" onClick={() => onChange({})}>
              Reset to save
            </button>
          ) : null}
          <button type="button" className="btn btn--ghost modal-close" onClick={onClose} aria-label="Close">
            ✕
          </button>
        </header>
        <div className="modal-body">
          {slots.length === 0 ? (
            <p className="empty-inline">This skill has no toolbelt.</p>
          ) : (
            <ToolbeltGrid slots={slots} overrides={overrides} onChange={onChange} />
          )}
          <p className="sim-hint">
            Click a slot to equip or remove an item. Changes apply to this calculator only; your save is never written. A newly picked
            consumable counts what your bank holds.
          </p>
          {slots.length > 0 ? <GearSources skill={skill} /> : null}
        </div>
      </div>
    </div>
  );
}
