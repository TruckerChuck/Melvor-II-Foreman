# BRIDGE.md — the C# ↔ UI bridge

How the React/TypeScript frontend talks to the C# backend. The two sides are deliberately
decoupled: the UI only knows an HTTP/JSON API, never the C# types, and the host only emits JSON
DTOs, never DOM/React.

## Transport

- `Melvor.Host` (`src/Melvor.Host/ToolHost.cs`) runs an ASP.NET Core minimal API bound to
  **`http://127.0.0.1:5177`** (loopback only, never exposed to the network).
- JSON serialization is `System.Text.Json` with **camelCase** property names and **null values
  omitted** (`WhenWritingNull`). Keep DTO property names camelCase-friendly on the C# side
  (`CamelCase` policy handles PascalCase members).
- Two URL namespaces:
  - `/api/*` — JSON endpoints (status, saves, items, enemies, calculators, simulators, combat).
  - `/icons/*` — game icons served from the cache (`webp`), with missing-art fallback to
    `Assets/Icons/missing_artwork.webp`.

## Two run modes

| Mode | UI source | API |
|---|---|---|
| **Development** | Vite dev server (`npm run dev`) in a browser | Vite proxies `/api` and `/icons` to `127.0.0.1:5177` (`ui/vite.config.ts`) |
| **Packaged** | `ui/dist` embedded in `Melvor-II-Foreman.exe` as resources | Host serves the files itself via `ManifestEmbeddedFileProvider` |

The host detects the mode from `ToolHostOptions.UiFiles` (null in dev, an embedded file provider
in the packaged exe). `src/Melvor.App` builds the embedded provider; `Melvor.Cli` runs the same
host headless with no UI files.

## The contract

- **`ui/src/api/types.ts`** is the single source of truth for the wire shapes. Its comment header
  says it mirrors what Core produces; UI code must `import` these types, never redefine shapes.
- **`src/Melvor.Host/ApiModels.cs`** holds the C# DTO records that serialize to those shapes.
- Keeping the two in sync is manual: when you change one side, update the other, and the
  TypeScript build (`tsc -b`) plus `dotnet build` are the check.

## Request flow

```
React component
  → api.* helper (ui/src/api/client.ts)         // typed fetch wrapper, throws ApiError on non-2xx
  → fetch("/api/...")                            // Vite proxy in dev; same-origin in the exe
  → ToolHost route (MapGet/MapPost/MapPut)       // src/Melvor.Host/ToolHost.cs
  → View (ItemView, EnemyView, CalcView, SimView, CombatView, …)
       reads Core (GameData, ReverseIndex, SaveWatcher, Melvor.Calc) and projects to DTOs
  → JSON (camelCase, null omitted)
  → api.* parses into the types.ts shape
```

The **View objects** in `Melvor.Host` are the seam: they own no state except the dependencies
handed to them in `ToolHost.Build` (`Lookups`, `SaveWatcher`, other views), and each method turns
a domain question into a response DTO.

## Save sync & status

- `SaveWatcher` polls the selected `.sav` (mtime-based; WSL drvfs does not fire inotify) and holds
  the last good read.
- The UI polls `GET /api/status` every 3s (`ui/src/api/useHost.ts`) and reports
  `noSave | selectSave | synced | reading | error`.
- If the host is unreachable on the first poll, the UI falls back to **mock mode** (`ui/src/mock/`)
  so `npm run dev` alone still renders.

### Refetch on save re-read — don't blink

`useGameData().version` is `"<saveId>@<saveReadAt>"`, so it changes on **every save re-read**
(roughly every 10 s while the game is running). Fetches keyed on it
(`useFetch(fetcher, \`thing|${id}|${version}\`)`) refetch each time, and `useFetch` reports
`loading: true` until the new response arrives. **`useFetch` keeps the previous `value` while it
refetches.** If a component hides its content whenever `loading` is true
(`const rows = x.loading ? undefined : x.value`), it flashes "Loading…" for a moment on every save
re-read. This bit the mastery eligible-enemies popup and the Astrology rare-things popup.

How to handle it:

- Render from `value` and ignore `loading` on refetches: `const rows = x.value;`. Show "Loading…" only
  when there is no value yet (`!x.value && !x.error`).
- Only discard the old value when it belongs to a *different* question (another skill, enemy,
  constellation…), not to an older save read. Either make the component per-question (mounted per
  id, like the popups) or check the id, as `MasteriesSection` does with `detail.value?.id === skill`.
- To dim stale content instead, add a class on the existing content (e.g. `CombatPanel` dims only
  when the *request* changed, not when the save was re-read). Don't unmount it.
- Host side: a save re-read that changes nothing combat uses returns the cached result
  (`CombatView` signature). If a response depends on new save state, add it to that signature
  (e.g. the found-items count), or the data will stay stale.

## Endpoints (source of truth: `ToolHost.cs`)

| Method + path | Purpose |
|---|---|
| `GET /api/status` | Sync/version/connection status, plus the active skill/action and combat style (top bar cat) |
| `GET /api/saves`, `PUT /api/saves/selected` | List save slots; select the active save |
| `GET /api/items`, `GET /api/items/{id}`, `GET /api/items/{id}/tree` | Item list, detail, acquisition tree |
| `GET /api/item-stats` | Equipment stats (`StatInfo[]`: id, name, category) for the Items tab's advanced search; the list's `facets` carry the values |
| `GET /api/enemies`, `GET /api/enemies/{id}`, `GET /api/areas` | Enemies and combat areas/dungeons. With a save, each drop and dungeon reward says whether it was ever `found`, and each enemy has `lootFound` of `lootTotal` |
| `GET /api/tags`, `GET /api/equipment`, `GET /api/quests` | Tags, gear state, quests |
| `GET /api/calc`, `GET /api/calc/{skill}` | Skilling calculators |
| `GET /api/live`, `GET /api/money` | Live activity (in a dungeon: whole runs, `values.runs` next to `kills`), money-making (`risk: "deadly"`: it can kill you when left running) |
| `GET /api/next` | What next (`WhatNext`): gear to put on or get, levels that open faster training or a useful toolbelt item (`hours`: the route below), the closest Mastery Guild ranks with their quickest tasks in the order to do them (`RankMath`: `trainTo` a level for the tasks it opens, `opensAt`, `along` for what the others already do, `row`, `times` and `left` for one done with the skill's own actions), shop upgrades. A toolbelt item that gets used up has `makeHours` (to make what an hour uses) and `paysOff`. Each gain is the skill's calculator run again with the change (`CalcView.Table`'s `tb:` options and `extra` modifiers). Takes a few seconds; kept until the save is read again; 404 without a save |
| `GET /api/sell` | Sell or keep (`SellOrKeep`): what to sell, how many, the gold and why (`note`: what it sells for cooked), what nothing in the game uses yet (`later`, not in `gold`), and what to keep with every reason (`kind`: quest, make, build, guild, use; `quantity`: how many, left out when there's no set number). `backHours`/`goldHours`: getting the stack again against earning its gold the best way (`bestRow`). Worked out once per save read; 404 without a save |
| `GET /api/away?hours=&skill=` | While you're away (`Away`): the current activity over up to 24 hours, level by level until the bank runs out (a fight: until the food or the worn ammo does, with `outOfHave` and `outOfNeed`), and what to leave running (by the skill's XP, else GP; deadly rows left out) |
| `GET /api/calc/{skill}/route?to=` | The fastest way from the save's XP to a level (`SkillRoute`): stretches of one action each, what to get for them first and from where, nothing that can kill you. `stuck`: as far as the bank goes. `stays`: it goes on with the current action, because changing would save under 5 minutes. 404 for Farming and Ranching, or a level you have |
| `GET /api/calc/{skill}/gear` | Every item for each toolbelt slot of the skill (`GearSlot[]`): effects, owned or worn, the three best sources with your rates |
| `GET /api/mastery`, `GET /api/mastery/{skill}` | Mastery guild: per-skill tasks/progress/ranks |
| `GET /api/mastery-task/enemies?task=` | Enemies a combat mastery task can be done on (`EligibleEnemy[]`), with their never-found loot |
| `GET /api/astrology` | Astrology nodes per constellation: taken, free points, requirements, time to next point |
| `GET /api/astrology/rare?constellation=` | A constellation's rare things (`SimTarget[]`): expected rate, times seen in the save |
| `POST /api/combat/setup` | The fighting setup |
| `POST /api/combat/all`, `GET /api/combat/all/{id}`, `DELETE /api/combat/all/{id}` | All enemies: the player's stats and one fight per enemy as a background job (`CombatRequest` → `JobStatus<CombatResult>`, one at a time; a new start cancels the running one; progress is fights done of all enemies; a save re-read that changes nothing combat uses finishes at once from the last result), cancel |
| `POST /api/combat/optimize`, `GET /api/combat/optimize/{id}`, `DELETE /api/combat/optimize/{id}` | Best loadout: a background job (`OptimizeRequest` → `JobStatus<OptimizeResult>`, one at a time; a new start cancels the running one), poll its progress (screening, then simulating) and result, cancel |
| `POST /api/combat/sim`, `GET /api/combat/sim/{id}`, `DELETE /api/combat/sim/{id}` | Combat simulation: a background job (`SimRequest` → `JobStatus<SimResult>`; progress from the stop condition: hours, XP to the level, events, food eaten, else the compute-time cap), cancel |
| `POST /api/combat/train`, `GET /api/combat/train/{id}`, `DELETE /api/combat/train/{id}` | Training spots: start a background search (`TrainRequest` → `TrainStatus`, one job at a time; a new start cancels the running one), poll its progress and partial results, cancel |
| `POST /api/plan`, `GET /api/plan/{id}`, `DELETE /api/plan/{id}` | Planner: a level goal follows `/api/calc/{skill}/route`'s way from where the plan has got to (method `fastest`). Work out an ordered list of goals as a background job (`{ goals: PlanGoal[], alwaysBestLoadout, whitelist, blacklist, overnight, fightSupplies, farming, mergeShared }` (item ids: free / ignored; a goal's own `overnight` / `fightSupplies` override the plan's; `mergeShared`: items two or more goals make are planned first as `shared:<item>` goals, and the result's `unmergedHours` is the plain plan's total) → `JobStatus<PlanResult>`, one at a time; a new start cancels the running one; progress is goals done), cancel. Steps of several combat goals' shared fights carry `advances` (goal id → amount). DTOs live in `PlannerView.cs`. A step that can't be reached has `unlock`, the level that would open it. A recipe that waits for enough of another (a P2 potion after its P1) gets that made first, as the first sub-step |
| `GET /api/queue` | The queue in the game (`GameQueueState`): whether it starts with the game, whether the game runs with it now, what it is doing, and the list sent last |
| `POST /api/queue/power` | `{ on }`: adds the queue to the game folder or takes it out (`GameQueue/QueueInstaller`); 400 `{ error }` when it can't |
| `POST /api/queue/check` | `[{ kind, id }]` (kind `enemy`, `dungeon` or `slayer`): `QueueFight[]`, whether you live through each with what you wear, without prayers and potions, its rates, and how long food and ammo last |
| `GET /api/queue/sets?master=` | `QueueSets`: a Slayer master's tasks in what you wear, and in the best single set you own by kills an hour with the time to make the food counted in; 404 for an unknown master |
| `GET /api/queue/then?hours=8` | `QueueThen`: what a plan can go on with when it's done: the best gold over those hours (with how many actions an hour, to do one for some hours), the Slayer masters, the dungeons you live through |
| `POST /api/queue/food` | `QueueStep[]`: `QueueFood[]`, the food those steps run out of (what eats it, how much there is and how much it takes, where it's gone, and a food you own that lasts); `GET` the same for what is left of the list in the game |
| `POST /api/queue` | `{ title, steps: QueueStep[], keepGoing }`: checks the fights in it again (400 `{ error }` when one could kill you), then sends a plan to the queue (`queue.json` in the app's own folder; the game takes it within a second or when it next starts) |
| `GET /api/plan/inputs?skills=&combat=` | The current save's state of what a plan depends on (`{ signature }`: levels of those skills, plus the combat setup); equal to the result's `inputSignature` means a save re-read changes nothing the plan used |
| `GET /api/plan/progress` | The current save's XP per skill (`{ xp }`), for the Planner's live progress bars (with the result's `startBank` and each step's `startXp`) |
| `POST /api/plan/progress` | Live progress of a computed plan against the current save (`PlanTrack`: share done per step path and per goal id, plus XP), from the plan's steps (`PlanTrackNode[]`) and the result's `baseline`; no planning |
| `GET /api/plan/lists/defaults` | The Planner's default item lists (`PlanLists`: whitelist = every Farming product, blacklist = the geode pickaxes, damaged and repaired); the UI seeds its stored lists from it once |
| `GET /api/plan/mastery-task?task=` | A Mastery Guild task as plan goals (`PlanTask`: one goal per unfinished requirement, `outputs` when it counts what is made and not the actions, `steps` when it counts steps, `from` when only what that skill gives counts: then `useBank` is about the inputs alone; kills and other conditions become checklist lines) |
| `GET /api/sim`, `GET /api/sim/{skill}`, `GET /api/sim/{skill}/targets`, `POST /api/sim/{skill}/run` | Simulators (thieving, hunting; combat via the combat screen — astrology has none) |
| `GET /api/update[?force=true]`, `POST /api/update/apply` | Update check against GitHub's latest release (`UpdateInfo`; cached 10 minutes, asked every 15 while the app is open, only called while the UI's "Check for updates" setting is on); apply hands the verified plan to the app's updater, which closes and restarts the app (`StartUpdate` in `ToolHostOptions`; absent in the CLI) |
| `GET /api/paths`, `PUT /api/paths`, `POST /api/paths/browse`, `POST /api/restart` | Game & save folders (`GamePaths`): the player's own folders in `settings.json` (`GameDir`, `SaveDir`; blank = automatic), else Steam (registry, `libraryfolders.vdf`, drive roots) and `%APPDATA%`. PUT validates (400 with the reason); a new save folder applies at once, a new game folder after `POST /api/restart` (the app relaunches with `--restart`). `browse` opens the Windows folder picker. All 404/400 in the CLI host (no `Paths`/`Restart`/`PickFolder` in `ToolHostOptions`). When no game folder works, the host starts in **setup mode**: only these routes, `/api/help` and `/api/status` (`state: "setup"`, `message`: why) |
| `GET /api/help/{lang}` | The user's `help.<lang>.json` override for Help mode (`HelpOverride`: path + entries; 404 when none, 400 with the file's problem when it doesn't parse) from the settings folder or the exe's folder |
| `GET /icons/*` | Cached game icons (webp, missing-art fallback) |

Bad requests return `{ "error": "..." }`; the client surfaces it as `ApiError.message`.

## Adding / changing an endpoint

1. Decide the response shape and add/adjust it in **`ui/src/api/types.ts`**.
2. Add/adjust the matching **DTO record(s)** in `src/Melvor.Host/ApiModels.cs`.
3. Add a route in `ToolHost.Build` and a method on the relevant **View** that builds the DTO from
   Core/Calc data.
4. Add the typed helper to **`ui/src/api/client.ts`**.
5. Verify: `dotnet test`, `ui` typecheck/build (`npm run build`), then `tools/publish.sh` (see
   `AGENTS.md`). If symbols changed, reindex with codebase-memory-mcp.

## Updates

The exe's version comes from the release tag (`MELVOR_VERSION` → `tools/publish.sh` → `-p:Version`); other
builds are `0.0.0-dev` and never check. `Melvor.Host/Updates/UpdateChecker` reads
`/repos/TruckerChuck/Melvor-II-Foreman/releases/latest` and only offers an automatic update when the
`Melvor-II-Foreman.exe` asset has GitHub's `sha256:` digest and a download URL under that repo. "Update
automatically" makes the app copy itself to `%TEMP%\MelvorIIForemanUpdater.exe` and start it with
`--self-update` (`src/Melvor.App/Updater.cs`): a console window that waits for (then kills) the app, downloads to
`<exe>.new`, verifies the SHA-256, renames `<exe>` → `<exe>.old` and `<exe>.new` → `<exe>`, and starts the new
version with `--after-update` (which waits for port 51770 so localStorage survives). Once the new process opens
its window (any version does so only after its host is up) the updater deletes `<exe>.old`; if it exits before
that, or any earlier step fails, the updater rolls back and restarts the old version. As a fallback the app also
deletes `<exe>.old` and stale updater copies at startup.

## Gotchas

- Object IDs cross the wire as full form `MelvorBase:Foo`; the host qualifies bare ids with
  `GameData.Qualify("MelvorBase", id)` and the UI encodes them (`encodeURIComponent`) in paths.
- Icons: data stores `res://` paths without the scheme (e.g. `Assets/Items/CopperOre.png`); the
  host serves them with a `.webp` extension — use `iconUrl()` from `ui/src/api/icons.ts`.
- `204 No Content` (`PUT /api/saves/selected`) deserializes to `undefined` on the client.
