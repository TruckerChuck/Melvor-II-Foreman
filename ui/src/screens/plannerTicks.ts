/** The steps ticked off by hand, per goal tab, kept on this PC. */
const DONE_KEY = "planner.stepsDone";

export function readTicks(): Record<string, string[]> {
  try {
    const v = localStorage.getItem(DONE_KEY);
    return v ? (JSON.parse(v) as Record<string, string[]>) : {};
  } catch {
    return {};
  }
}

export function saveTicks(tabId: string, ticks: Iterable<string>) {
  const all = readTicks();
  const list = [...ticks];
  if (list.length) all[tabId] = list;
  else delete all[tabId];
  try {
    localStorage.setItem(DONE_KEY, JSON.stringify(all));
  } catch {
    /* storage full or blocked: ticks just won't persist */
  }
}

/** Ticks a step, or takes its tick off. */
export function toggleTick(tabId: string, key: string) {
  const mine = new Set(readTicks()[tabId] ?? []);
  if (!mine.delete(key)) mine.add(key);
  saveTicks(tabId, mine);
}
