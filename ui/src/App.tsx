import { useCallback, useState } from "react";
import type { ItemSummary } from "./api/types";
import { AcquisitionTreeScreen } from "./screens/AcquisitionTreeScreen";
import { ItemDetailScreen } from "./screens/ItemDetailScreen";
import { ItemsScreen } from "./screens/ItemsScreen";
import { CalculatorsScreen, type CalcTarget } from "./screens/CalculatorsScreen";
import { EnemiesScreen } from "./screens/EnemiesScreen";
import { SimulatorsScreen } from "./screens/SimulatorsScreen";
import { CombatSimScreen } from "./screens/CombatSimScreen";
import { QuestsScreen } from "./screens/QuestsScreen";
import { SellScreen } from "./screens/SellScreen";
import { LiveScreen } from "./screens/LiveScreen";
import { MoneyScreen } from "./screens/MoneyScreen";
import { NextScreen } from "./screens/NextScreen";
import { FoodScreen } from "./screens/FoodScreen";
import { PickItem } from "./screens/PickItem";
import { PlannerScreen } from "./screens/PlannerScreen";
import { useHost } from "./api/useHost";
import { GameDataProvider, useGameData } from "./data/GameDataContext";
import { NavigationContext } from "./data/Navigation";
import { SaveSelectScreen } from "./screens/SaveSelectScreen";
import { GamePathsScreen } from "./screens/GamePathsScreen";
import { AppShell } from "./shell/AppShell";
import type { ScreenId } from "./shell/AppShell";

export default function App() {
  const host = useHost();
  if (host.mode === "connecting") {
    return <div className="boot">Connecting to the tool…</div>;
  }
  // The game wasn't found (or its data can't be read): only the folder settings until the tool restarts.
  if (host.mode === "host" && host.status.state === "setup") {
    return <GamePathsScreen problem={host.status.message ?? "The game data could not be loaded."} />;
  }
  return (
    <GameDataProvider mode={host.mode} status={host.status}>
      <Main host={host} />
    </GameDataProvider>
  );
}

function Main({ host }: { host: ReturnType<typeof useHost> }) {
  const { lookup } = useGameData();
  const [screen, setScreen] = useState<ScreenId>("items");
  const [selected, setSelected] = useState<{ id: string; type: "Item" | "Pet" } | undefined>();
  const [pickingSave, setPickingSave] = useState(false);
  const [pickingFolders, setPickingFolders] = useState(false);
  const [enemyFocus, setEnemyFocus] = useState<{ kind: "enemy" | "area"; id: string; seq: number } | undefined>();
  const [calcTarget, setCalcTarget] = useState<CalcTarget | undefined>();
  // Stable: the tree re-lays out when its callbacks change.
  const openCalc = useCallback((skill: string, row: string) => {
    setCalcTarget({ skill, row, seq: Date.now() });
    setScreen("calc");
  }, []);
  // A level tip on What next: the skill's calculator, with the fastest way to that level on top.
  const openRoute = useCallback((skill: string, to: number) => {
    setCalcTarget({ skill, to, seq: Date.now() });
    setScreen("calc");
  }, []);

  const selectedItem = selected ? lookup(selected.id, selected.type) : undefined;

  const handleSelect = (item: ItemSummary) => {
    setSelected({ id: item.id, type: item.type });
    setScreen("detail");
  };

  const selectSave = async (id: string) => {
    await host.selectSave(id);
    setPickingSave(false);
  };

  // Startup: several saves and none chosen yet. A choice is required before anything else.
  if (host.status.state === "selectSave") {
    return pickingFolders ? (
      <GamePathsScreen onClose={() => setPickingFolders(false)} />
    ) : (
      <SaveSelectScreen
        loadSaves={host.loadSaves}
        onSelect={selectSave}
        onOpenFolders={host.mode === "host" ? () => setPickingFolders(true) : undefined}
      />
    );
  }

  const openItem = (id: string) => {
    setSelected({ id, type: "Item" });
    setScreen("detail");
    setPickingSave(false);
    setPickingFolders(false);
  };
  const openEnemies = (kind: "enemy" | "area", id: string) => {
    setEnemyFocus({ kind, id, seq: Date.now() });
    setScreen("enemies");
    setPickingSave(false);
    setPickingFolders(false);
  };

  return (
    <NavigationContext.Provider
      value={{
        openItem,
        openEnemy: (id) => openEnemies("enemy", id),
        openArea: (id) => openEnemies("area", id),
        openPlanner: () => {
          setScreen("planner");
          setPickingSave(false);
          setPickingFolders(false);
        },
      }}
    >
    <AppShell
      screen={screen}
      onNavigate={(id) => {
        setScreen(id);
        setPickingFolders(false);
      }}
      status={host.status}
      mock={host.mode === "mock"}
      onStatusClick={() => {
        setPickingSave(true);
        setPickingFolders(false);
      }}
      onOpenFolders={() => {
        setPickingFolders(true);
        setPickingSave(false);
      }}
    >
      {pickingFolders ? <GamePathsScreen onClose={() => setPickingFolders(false)} /> : null}
      {pickingSave && !pickingFolders ? (
        <SaveSelectScreen
          loadSaves={host.loadSaves}
          onSelect={selectSave}
          onCancel={() => setPickingSave(false)}
          onOpenFolders={host.mode === "host" ? () => {
            setPickingFolders(true);
            setPickingSave(false);
          } : undefined}
        />
      ) : null}
      {!pickingSave && !pickingFolders && screen === "items" ? (
        <ItemsScreen selectedId={selected?.id} onSelect={handleSelect} />
      ) : null}
      {!pickingSave && !pickingFolders && (screen === "detail" || screen === "tree") && !selectedItem ? (
        <PickItem title={screen === "detail" ? "Item detail" : "Acquisition tree"} onItems={() => setScreen("items")} />
      ) : null}
      {!pickingSave && !pickingFolders && screen === "detail" && selectedItem ? (
        <ItemDetailScreen
          item={selectedItem}
          onShowTree={() => setScreen("tree")}
          onBack={() => setScreen("items")}
        />
      ) : null}
      {!pickingSave && !pickingFolders && screen === "tree" && selectedItem ? (
        <AcquisitionTreeScreen
          item={selectedItem}
          onBack={() => setScreen("detail")}
          onSelectItem={(id) => setSelected({ id, type: "Item" })}
          onOpenCalc={openCalc}
        />
      ) : null}
      {!pickingSave && !pickingFolders && screen === "enemies" ? (
        <EnemiesScreen
          hostConnected={host.mode === "host"}
          focus={enemyFocus}
          onOpenItem={(id) => {
            setSelected({ id, type: "Item" });
            setScreen("detail");
          }}
        />
      ) : null}
      {!pickingSave && !pickingFolders && screen === "calc" ? <CalculatorsScreen hostConnected={host.mode === "host"} target={calcTarget} /> : null}
      {!pickingSave && !pickingFolders && screen === "sim" ? <SimulatorsScreen hostConnected={host.mode === "host"} /> : null}
      {!pickingSave && !pickingFolders && screen === "combatsim" ? <CombatSimScreen hostConnected={host.mode === "host"} /> : null}
      {!pickingSave && !pickingFolders && screen === "quests" ? <QuestsScreen hostConnected={host.mode === "host"} /> : null}
      {!pickingSave && !pickingFolders && screen === "live" ? <LiveScreen hostConnected={host.mode === "host"} /> : null}
      {!pickingSave && !pickingFolders && screen === "next" ? <NextScreen hostConnected={host.mode === "host"} onOpenLevel={openRoute} /> : null}
      {!pickingSave && !pickingFolders && screen === "money" ? <MoneyScreen hostConnected={host.mode === "host"} /> : null}
      {!pickingSave && !pickingFolders && screen === "sell" ? <SellScreen hostConnected={host.mode === "host"} /> : null}
      {!pickingSave && !pickingFolders && screen === "food" ? <FoodScreen hostConnected={host.mode === "host"} /> : null}
      {!pickingSave && !pickingFolders && screen === "planner" ? <PlannerScreen hostConnected={host.mode === "host"} onOpenCalc={openCalc} /> : null}
    </AppShell>
    </NavigationContext.Provider>
  );
}
