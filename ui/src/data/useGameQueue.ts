import { useEffect, useState } from "react";
import { api } from "../api/client";
import type { GameQueueState } from "../api/types";

/** How often it asks how the queue is doing. */
const LOOK_MS = 5000;

/** What the queue in the game is doing, looked at every few seconds, and when that was. put: what an answer to something you pressed says. */
export function useGameQueue() {
  const [seen, setSeen] = useState<{ queue?: GameQueueState; now: number }>(() => ({ now: Date.now() }));
  useEffect(() => {
    let gone = false;
    const look = () =>
      api
        .gameQueue()
        .then((queue) => !gone && setSeen({ queue, now: Date.now() }))
        .catch(() => undefined);
    void look();
    const timer = setInterval(look, LOOK_MS);
    return () => {
      gone = true;
      clearInterval(timer);
    };
  }, []);
  return { ...seen, put: (queue: GameQueueState) => setSeen({ queue, now: Date.now() }) };
}
