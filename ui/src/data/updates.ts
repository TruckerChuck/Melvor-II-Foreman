import { useEffect, useState } from "react";
import { api } from "../api/client";
import type { UpdateInfo } from "../api/types";

const CHECK_KEY = "melvor-calc.checkUpdates";
/** A release made while the app stays open: the strip at the top offers it. The host answers from its cache for 10 minutes. */
const RECHECK_MS = 15 * 60 * 1000;

/** "Check for updates" setting: on unless turned off. Off means the app never contacts GitHub. */
export function loadCheckUpdates(): boolean {
  try {
    return localStorage.getItem(CHECK_KEY) !== "0";
  } catch {
    return true;
  }
}

export function saveCheckUpdates(on: boolean) {
  try {
    localStorage.setItem(CHECK_KEY, on ? "1" : "0");
  } catch {
    /* storage unavailable: applies for this session */
  }
}

const AUTO_KEY = "melvor-calc.autoUpdate";
/** The version the app last tried to install by itself. */
const TRIED_KEY = "melvor-calc.autoUpdateTried";

function read(key: string): string | null {
  try {
    return localStorage.getItem(key);
  } catch {
    return null;
  }
}

function write(key: string, value: string): boolean {
  try {
    localStorage.setItem(key, value);
    return true;
  } catch {
    return false;
  }
}

/** "Install when the app opens" setting: on unless turned off. */
export const loadAutoUpdate = () => read(AUTO_KEY) !== "0";
export const saveAutoUpdate = (on: boolean) => void write(AUTO_KEY, on ? "1" : "0");

/**
 * Whether to install a newer version without asking, right after the app opened. Each version is tried once: if it didn't
 * take (the app is still the old one), the banner offers it instead of trying again at every start. Without storage that
 * can't be told apart, so it asks.
 */
export function takeAutoUpdate(info: UpdateInfo): boolean {
  if (!info.available || !info.latest || !info.canAutoUpdate || !loadAutoUpdate() || read(TRIED_KEY) === info.latest) return false;
  return write(TRIED_KEY, info.latest);
}

/** The latest update check while `enabled`; undefined when off, not checked yet, or the check failed to load. */
export function useUpdateCheck(enabled: boolean): UpdateInfo | undefined {
  const [info, setInfo] = useState<UpdateInfo>();
  useEffect(() => {
    if (!enabled) return;
    let live = true;
    const check = (force: boolean) =>
      api
        .update(force)
        .then((i) => live && setInfo(i))
        .catch(() => undefined);
    // Turned on (or app start): ask now; the host answers from its cache when it has asked recently.
    void check(false);
    const t = window.setInterval(() => void check(false), RECHECK_MS);
    return () => {
      live = false;
      window.clearInterval(t);
    };
  }, [enabled]);
  return enabled ? info : undefined;
}
