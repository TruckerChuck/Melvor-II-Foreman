import type { QueueFood } from "../api/types";
import { formatHours, formatNumber } from "../lib/format";

const n = (x: number) => formatNumber(Math.round(x));
const who = (w: QueueFood) => (w.skill === "Fights" ? "fights" : w.skill);

/** Says which food a list runs out of, where, and what to pick instead. Nothing when there's enough. */
export function FoodWarning({ short }: { short?: QueueFood[] }) {
  if (!short?.length) return null;
  return (
    <>
      {short.map((w) => (
        <div key={`${w.skill}|${w.food?.id ?? ""}`} className="queue-hand queue-food" role="alert">
          <strong>{w.have <= 0 ? `No food for ${who(w)}` : w.tight ? `Food could run out in ${who(w)}` : `Not enough food for ${who(w)}`}</strong>
          <p>
            {w.have <= 0 || !w.food
              ? `${w.food ? `You're out of ${w.food.name}` : "You haven't picked a food for it in the game"}, so the queue leaves out ${w.step} and anything else in ${who(w)} that can hurt you.`
              : w.tight
                ? `You have ${n(w.have)} ${w.food.name} and this takes about ${n(w.need)}. That's enough on average, but not if ${w.step} takes longer than usual.`
                : `You have ${n(w.have)} ${w.food.name} and this takes about ${n(w.need)}. It runs out about ${formatHours(w.after)} into ${w.step}, and the queue then leaves out the rest of it.`}
          </p>
          <p>
            {w.other
              ? `Pick ${w.other.food.name} for ${who(w)} in the game instead: you have ${n(w.other.have)}, and that lasts.${w.other.longer >= 0.1 && w.food ? ` It takes about ${formatHours(w.other.longer)} longer, because ${w.food.name} has a bonus for ${w.skill}.` : ""}`
              : "No food in your bank lasts for all of it: make more first, or do less in one go."}
          </p>
        </div>
      ))}
    </>
  );
}
