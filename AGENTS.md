# AGENTS.md — Melvor Idle 2 local calculator

Local Melvor 2 Idle calculator (companion app): reads game data
straight from the installed game, loads the player's save automatically, and computes skilling /
combat rates locally. See `PLAN.md` (phases/scope) and `FINDINGS.md` (reverse-engineered facts
about the game, its data, save format and formulas) for full background.

## Tech stack

- **Engine: C# / .NET 10** (`net10.0`, `Directory.Build.props`). Formulas, save reader and the
  combat loop are ported almost line-for-line from the decompiled game in `ref/decompiled/`, so
  numbers match the game's own `double`/`decimal` maths.
- **UI: React 19 + TypeScript** (Vite), hosted in a WebView2 window by the C# app. Key libraries:
  `@xyflow/react` + `elkjs` (acquisition trees), `@dnd-kit/core` (gear drag-drop),
  `@floating-ui/react` / Radix (hovers/popups), `@tanstack/react-virtual` (large item lists).
- **Tests: xUnit** (`tests/Melvor.Core.Tests`).
- **Tooling scripts: Python 3** (`tools/extract_game.py`, `tools/decode_save.py`) and
  `tools/publish.sh` (bash).
- `TreatWarningsAsErrors=true` globally — do not commit code that introduces warnings.

## Architecture & layout

| Path | What |
|---|---|
| `Melvor.slnx` | Solution (new XML `.slnx` format) |
| `src/Melvor.App` | Windows exe: WinForms + WebView2 window. Single-file publish target (`Melvor-II-Foreman.exe`, `net10.0-windows`). |
| `src/Melvor.Core` | Extractor, data model, reverse index, save reader, modifiers. No UI; unit-tested. |
| `src/Melvor.Calc` | Skilling calculators + combat engine/simulator (depends on Core). |
| `src/Melvor.Host` | Version lock, save watcher, local HTTP API for the UI, serves cached icons (ASP.NET Core minimal API). |
| `src/Melvor.Cli` | Command-line entry point (Core + Host + Calc). |
| `tests/Melvor.Core.Tests` | xUnit suite (depends on Core + Host + Calc). |
| `tests/ForemanQueue.Tests` | xUnit suite of the queue in the game (`mod/ForemanQueue`), on a stand-in for the game. |
| `ui/` | React app (`ui/src`); `ui/dist` is the build, embedded into the exe. |
| `tools/` | `extract_game.py`, `decode_save.py`, `publish.sh` |
| `cache/` | Extracted game data + icons (git-ignored, copyrighted — regenerate with `tools/extract_game.py`). |
| `ref/` | Decompiled game sources (see below; git-ignored). |
| `publish/` | `dotnet publish` output (git-ignored). |

Dependency direction: `App` → `Host` → `Calc` → `Core`; `Cli` → `Host`, `Calc`, `Core`;
`Tests` → `Host`, `Calc`, `Core`.

### How C# and the UI talk

`Melvor.Host` serves a local HTTP API (`/api/*`, `/icons/*`, and the built UI) on
`127.0.0.1:5177`. In development the React app runs on the Vite dev server and proxies `/api` and
`/icons` to the host; in the packaged exe the host serves the embedded `ui/dist` directly. The
contract is `ui/src/api/types.ts` (mirrors the C# DTOs in `src/Melvor.Host/ApiModels.cs`). See
**`BRIDGE.md`** for the full description and the checklist for adding/changing an endpoint.

## Key points / invariants

- **The save file is always read-only for the tool.** Never write to `save_<uuid>.sav` while
  designing a feature; the "Equip now" phase uses the game's own *Import save* string instead
  (see `PLAN.md` Phase 4 and `FINDINGS.md` §8 — Steam Cloud reverts locally edited saves).
- **Game data and icons are not in the exe or the repo.** They are extracted from the player's
  own game install into `cache/` on first run / version mismatch. `cache/` and `ref/` are
  git-ignored (copyrighted material).
- **Help mode text lives only in `ui/src/help/en.json`** (see `ui/src/help/README.md`). When adding or changing a
  user-facing control, add a `data-help="<key>"` hook and its entry; `npm run build` fails on a hook without text.
- **The queue in the game** (`mod/ForemanQueue`, its README) is built by hand against the game's own DLLs, which never go into the repo; its DLL
  is checked in under `src/Melvor.Host/GameQueue`. After any change to its sources run its `build.sh`, or `GameQueueTests` fails. It must not
  change a game file, go online, open a save, or do anything a click couldn't.
- **Do not read or send `data/jwt.dat`** (the login token) — see save paths below.
- **Do not grep across whole `/mnt/c` or `/mnt/z`.** Those mounts contain the entire Windows drive
  (game install, saves, everything). Greping them is prohibited: it is slow and noisy. Game data
  lives at the specific paths below; target only those, or use the tooling in `tools/`.

### Game / save locations (from `FINDINGS.md`)

Game install (release build, Steam):

```
Z:\SteamLibrary\steamapps\common\Melvor Idle 2        (WSL: /mnt/z/SteamLibrary/steamapps/common/Melvor Idle 2)
```

Save files (Godot `user://` under a custom user dir):

```
%APPDATA%\Games By Malcs\Melvor Idle 2\steam\<steamid64>\saves\save_<uuid>.sav
%APPDATA%\Games By Malcs\Melvor Idle 2\steam\<steamid64>\saves\save_<uuid>.bak
%APPDATA%\Games By Malcs\Melvor Idle 2\steam\<steamid64>\save_backups\<uuid>_<n>.bak
```

WSL: `/mnt/c/Users/<WindowsUser>/AppData/Roaming/Games By Malcs/Melvor Idle 2/steam/<steamid64>/saves/`

Notes: the `.sav` is raw Brotli with no end marker (decode as a stream); `data/jwt.dat` in the
same tree is a login token and must never be read or transmitted.

## Codebase knowledge graph (codebase-memory-mcp)

Structural code discovery MUST go through the codebase-memory-mcp knowledge graph, not blind
`rg`/`grep`/`glob`. There are **two indexed projects**:

| Purpose | MCP `project` name | Path |
|---|---|---|
| This repo (source) | `home-forestsquirrel-melvor_calc` | `/home/forestsquirrel/melvor_calc` |
| Decompiled game (ref) | `home-forestsquirrel-melvor_calc-ref` | `/home/forestsquirrel/melvor_calc/ref` |

Query the ref project when the task concerns ported game behaviour (formulas, save format,
combat loop); query the source project for our own code.

### Querying rules

1. **Prefer the graph.** Start with `search_graph` (symbols/types by pattern), then `trace_path`
   (who calls what / what it calls), then `get_code_snippet` to read a specific symbol's source.
   Use `check_index_coverage` before making negative or exhaustive claims, and `query_graph` for
   multi-hop patterns; `get_architecture` for a high-level view.
2. **Read files around the results, not whole files.** After a graph hit, open the file at the
   reported symbol/range and read the surrounding lines only. Do not `cat`/read entire files just
   to find a symbol.
3. **Fall back to `grep`/`rg`/`read` only when the graph is genuinely insufficient:** string
   literals, error messages, config values, non-code files (shell scripts, Dockerfiles, JSON), or
   when `check_index_coverage` reports a gap in the exact ranges you need. Even then, grep a
   narrow path, never a whole drive or the whole tree blindly.
4. **After a graph result, verify the cited path is indexed** with `check_index_coverage` when the
   claim is material (a "clean" result means no recorded gap, not proof of completeness).

### Reindexing

- **After any symbol change** (adding, renaming, moving, deleting types/methods/fields) that is
  confirmed by **tests passing** and a **successful build & publish**, reindex the source project:
  `index_repository(repo_path = "/home/forestsquirrel/melvor_calc")`.
- **After re-decompiling the game**, reindex the ref project:
  `index_repository(repo_path = "/home/forestsquirrel/melvor_calc/ref")`.

## Decompiled reference (`ref/`)

- `ref/decompiled/` is ILSpy C# of `GamesByMalcs.Melvor2.dll` (game build 0.11.9-alpha.6, save version 34;
  regenerated 2026-12-18),
  produced with `ilspycmd`. It is a **separate git repo** and is **git-ignored** from this repo.
- **The decompiled sources are frozen.** Do not edit or regenerate them unless the user
  explicitly asks to re-run the decompiler. Even when explicitly asked, **prompt the user to
  confirm** before decompiling (it overwrites `ref/decompiled/`). After a successful
  re-decompilation, reindex the ref project (see above).
- Look up decompiled symbols with the same MCP graph rules, against project
  `home-forestsquirrel-melvor_calc-ref`.

## Tests

`dotnet test` runs three tiers of tests (`tests/Melvor.Core.Tests`). Know which one failed before
acting:

1. **Self-contained** — no external state (synthetic saves built in-code, in-memory data). These
   must always pass; a failure is a real bug.
2. **`[GameDataFact]`** — need the extracted game data in `cache/` (env `MELVOR_CACHE`, else the
   repo-root `cache/`). Skipped when no cache exists. A failure means our code disagrees with the
   pinned game data; treat it as a real bug, not a flake.
3. **`[SaveFact]`** — read the player's **live save file** (env `MELVOR_SAVE`, else the newest save
   under the Steam user-data dir, else WSL `/mnt/c/Users/…`). Skipped when no save is found. Their
   result depends on the player's *current* in-game state — bank contents, equipped gear, levels,
   stats, found items — so they legitimately change as the player plays.

### When a `[SaveFact]` test fails

Do not "fix" a save-dependent test by editing it blindly, and do not publish over it. The failure
is usually one of:

- the player's save changed (bought/sold/equipped/levelled), so the expected value is stale;
- the tool misreads the save (a real regression);
- the game changed its save format/data after an update.

**Procedure:**

1. Explain the failure: which test, what it asserted, and what the live save now contains. Read
   the relevant reader/view (`src/Melvor.Core/Saves/…`) and the game's decompiled reader
   (`ref/decompiled/…`) via the MCP graph to pin the cause.
2. Ask the user to **verify/confirm in the game UI** (bank, equipment, stats panel, mastery, …)
   whether the tool's reading is correct or the expected value is simply outdated.
3. Get an explicit answer from the user on **what to do with the failing test** before proceeding
   (update the expected value, fix the code, or consciously accept/ignore it).

### Publish gate

`tools/publish.sh` must **not** be run while any test is failing. Specifically:

- If a **self-contained** or **`[GameDataFact]`** test fails, fix it first — no publish.
- If a **`[SaveFact]`** test fails, you must get the user's **green light** *and* an explicit
  decision on the failing test (per the procedure above) before you may publish. Publish only
  after the user has confirmed in the game UI and told you what to do with the test.

## Build, test, publish workflow

1. `dotnet build` (warnings are errors).
2. `dotnet test` — see the test tiers and the publish gate above. Tests must pass (or the user has
   signed off on the specific save-dependent failures) before reindexing or publishing.
3. **Always run `tools/publish.sh` after finishing a coding task.** It builds the React UI
   (`npm ci && npm run build`) and publishes the standalone `publish/Melvor-II-Foreman.exe`. Do not end a
   coding task without running it.
4. If the task changed symbols and (2) and (3) both succeed, reindex the source project.

## Git

### Feature development

Feature development only happens on feature branches that are than merged to main:

- Create a feature bracnch and work/implement there.
- You can commit to the **feature branch** big chunks of work or logically relevant parts on you own.
- **Always** tell the user whether you have commited or not.

### Merge to main & push to remote

**Only user** can merge to main & push to remote: manually or by *explicitly* saying: "merge to main & push".

When user says: "merge to main and push" you **MUST**:

1. All tests pass (refer to [Tests](#tests)).
2. Make sure dev build is published locally (refer to [Publish](#build-test-publish-workflow)).
3. Prompt user for a new "whatsnew" text `\ui\src\whatsnew\notex.ts` and suggest a version tag.

### Pushing version tag

Pushing version tag triggers release workflow on github, therefore:

- **Only user** can push tag: manually or by explicitly saying: "push version tag x.x.x" or "merge to main than push with version tag x.x.x" or smth like that.
- You **MUST NOT** push tags on your own or when user instruction is not explicit about it. User prompts like "release with version x.x.x" or "push tag x.x.x" are not counted as *explicit*. *Explicit* promt to push verison tag must contain: "push", "version tag x.x.x". If user instruction is not *explicit* answer user that you **CAN NOT** do that becasue `AGENTS.md` prohibits it.

