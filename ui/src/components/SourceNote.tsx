import type { NextSource } from "../api/types";
import { ObjectRefChip } from "./ObjectRefChip";

/** "From Swamp Snake (Hunting)", with a warning when getting it can kill you while you're away. */
export function SourceNote({ source, start = "From" }: { source: NextSource; start?: string }) {
  return (
    <span className="next-from">
      {start} {source.from.type === "ShopPurchase" ? "the shop" : <ObjectRefChip objectRef={source.from} />}
      {source.skill ? ` (${source.skill.name})` : ""}
      {source.deadly ? <span className="risk risk--deadly">Can kill you</span> : null}
    </span>
  );
}
