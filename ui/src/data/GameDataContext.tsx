import { createContext, useCallback, useContext, useEffect, useMemo, useState } from "react";
import type { ReactNode } from "react";
import { api } from "../api/client";
import type { HostMode } from "../api/useHost";
import type { AcquisitionNode, ItemDetail, ItemSummary, StatInfo, SyncStatus, TreeOptions } from "../api/types";
import { getItemDetail } from "../mock/itemDetail";
import { items as mockItems } from "../mock/items";
import { acquisitionTree as mockTree } from "../mock/tree";
import { NOT_ITEMS } from "./notItems";

export interface GameData {
  items: ItemSummary[];
  categories: string[];
  /** Look up by id; ids repeat across types ("Ash" is a pet and a log), so pass the type. */
  lookup: (id: string, type?: "Item" | "Pet") => ItemSummary | undefined;
  loading: boolean;
  error?: string;
  /** Changes whenever owned/found data may have changed (new save read). */
  version: string;
  getDetail: (id: string, type?: string) => Promise<ItemDetail>;
  /** Mock mode always returns the one mock tree. */
  getTree: (id: string, options: TreeOptions) => Promise<AcquisitionNode>;
  /** Equipment stat names/categories for the advanced item search (empty in mock mode or until loaded). */
  statInfo: StatInfo[];
  /** The host's sync status (save, what the character is doing now). */
  status: SyncStatus;
}

const GameDataContext = createContext<GameData | null>(null);

export function useGameData(): GameData {
  const ctx = useContext(GameDataContext);
  if (!ctx) throw new Error("useGameData outside GameDataProvider");
  return ctx;
}

/**
 * Item list for every screen. Host mode: /api/items, refetched when the synced save changes or
 * is re-read (owned/found counts). Mock mode: the generated mock items.
 */
export function GameDataProvider({ mode, status, children }: { mode: HostMode; status: SyncStatus; children: ReactNode }) {
  const [hostItems, setHostItems] = useState<ItemSummary[] | null>(null);
  const [error, setError] = useState<string | undefined>();
  const version = `${status.saveId ?? "-"}@${status.saveReadAt ?? "-"}`;

  useEffect(() => {
    if (mode !== "host") return;
    let cancelled = false;
    api
      .items()
      .then((list) => {
        if (cancelled) return;
        setHostItems(list);
        setError(undefined);
      })
      .catch((e: unknown) => {
        if (!cancelled) setError(e instanceof Error ? e.message : "Could not load items");
      });
    return () => {
      cancelled = true;
    };
  }, [mode, version]);

  // Stat names depend on game data only: fetched once.
  const [statInfo, setStatInfo] = useState<StatInfo[]>([]);
  useEffect(() => {
    if (mode !== "host") return;
    let cancelled = false;
    api
      .itemStats()
      .then((list) => !cancelled && setStatInfo(list))
      .catch(() => undefined); // names fall back to the humanized id
    return () => {
      cancelled = true;
    };
  }, [mode]);

  const everything = useMemo(
    () => (mode === "host" ? (hostItems ?? []) : mode === "mock" ? mockItems : []),
    [mode, hostItems],
  );
  // Lists leave out what isn't really an item; looked up by id (the weapon of a fight without one), it still has its name.
  const items = useMemo(() => everything.filter((i) => !NOT_ITEMS.has(i.id)), [everything]);
  const byId = useMemo(() => new Map(everything.map((i) => [`${i.type}:${i.id}`, i])), [everything]);
  const categories = useMemo(() => Array.from(new Set(items.map((i) => i.category))).sort(), [items]);
  const lookup = useCallback((id: string, type: "Item" | "Pet" = "Item") => byId.get(`${type}:${id}`), [byId]);

  const getDetail = useCallback(
    async (id: string, type?: string): Promise<ItemDetail> => {
      if (mode === "host") return api.itemDetail(id, type);
      const item = byId.get(id);
      if (!item) throw new Error(`Unknown item ${id}`);
      return getItemDetail(item);
    },
    [mode, byId],
  );

  const getTree = useCallback(
    async (id: string, options: TreeOptions): Promise<AcquisitionNode> =>
      mode === "host" ? api.tree(id, options) : mockTree,
    [mode],
  );

  const value: GameData = {
    items,
    categories,
    lookup,
    loading: mode === "host" && hostItems === null && error === undefined,
    error,
    version,
    getDetail,
    getTree,
    statInfo,
    status,
  };
  return <GameDataContext.Provider value={value}>{children}</GameDataContext.Provider>;
}

/** Item detail for one id; refetched when the item or the save data changes. */
export function useItemDetail(id: string | undefined, type?: string) {
  const { getDetail, version } = useGameData();
  const [state, setState] = useState<{ id?: string; detail?: ItemDetail; error?: string }>({});

  useEffect(() => {
    if (!id) return;
    let cancelled = false;
    getDetail(id, type)
      .then((detail) => !cancelled && setState({ id, detail }))
      .catch((e: unknown) => !cancelled && setState({ id, error: e instanceof Error ? e.message : "Failed to load" }));
    return () => {
      cancelled = true;
    };
  }, [id, type, getDetail, version]);

  // Keep showing the previous detail of the same item while refetching (no flicker on save re-read).
  const current = state.id === id ? state : {};
  return { detail: current.detail, error: current.error, loading: !current.detail && !current.error };
}
