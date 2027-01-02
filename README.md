# Melvor II Foreman

> My own version of [MelvorII Companion](https://github.com/ForestSquirrel/MelvorII-Companion) by **ForestSquirrel**,
> who wrote the calculators, simulators and planner. This version changes the name, icon, default theme and where
> updates come from. Report problems with this version here, not on the original project.

A local, offline companion app for **Melvor Idle 2**. It reads the game data straight from your
own install and your save file automatically, and computes skilling and combat rates with the
game's own formulas (ported from the game code).

> Fan-made tool, not affiliated with or endorsed by Games By Malcs. No game data or art ships with
> it: everything is extracted from **your** installed copy on first run.

## Features

- **Items**: search every item; see each item's sources and uses, and an acquisition tree of how to get it.
- **Calculators**: XP, items and GP per hour for every skill and every action, using your levels,
  gear, toolbelt, shop upgrades, pets, astrology, mastery guild ranks and more. Expand any row to see
  exactly which bonuses were counted. Try toolbelt items you don't own without changing anything in game.
- **Simulators**: tick-by-tick Thieving and Hunting runs, including rare drops, deaths and supplies.
- **Combat sim**: enemies and dungeons, gear, prayers, spells, food and potions, Slayer tasks, and a
  best-loadout search.
- **Quests**: steps and requirements, checked against your save.
- **Live & Stats**: what your character is doing right now, rates for that activity, auroras,
  pets, openables, masteries and astrology.
- **Money making**: the best GP per hour you can make right now, without what could kill you.
- **Sell or keep**: your bank, sorted into what you're done with and what you still need for quests, guild tasks, upgrades and things
  you never made.
- **What you still have to find**: every monster's drops and dungeon's reward marked with what you've already had.
- **A Planner that is one list**: type a goal ("herblore 45", "adamant crossbow"), put Slayer tasks, dungeon runs or something for money in between,
  and it works out the steps, follows along as you play, and tells you which level a locked goal needs. It fills a night with the closest guild ranks
  and levels, says how long a drop can take with bad luck, keeps lists under a name, and reports in the morning what got done.
- **What next**: your next goals, quickest first. Gear to put on, levels that open something better (click one for the fastest
  way there), the closest guild ranks with their quickest tasks, and shop upgrades that pay off.
- **Run in game**: that list, sent to the game, which does it from the top down by itself, also while it's
  closed, and goes on with what makes the most gold when it's done. It puts on your best tools and potions for every job and the best safe set from your bank for each fight, moves on when a line has had the hours you gave it, and makes the food, arrows and runes that would run out first. Each Slayer task gets its own set too, and a fight that runs out of food, arrows or runes all the same goes back to make more (with the newest queue in the game: an older one leaves that fight out). Fights that could kill you aren't sent. It needs a small queue in the game ([mod/ForemanQueue](mod/ForemanQueue/README.md)): one click adds it, one click takes it out, and no game file is changed. Not made
  or approved by the Melvor team.
- **Fastest way to a level**, on top of every calculator: what to do from which level, what to get for it first and how long it takes.
- **While you're away** (on Live & Stats): what your character will have done when you're back, and what to leave running.
- **Where to get each piece**: in a skill's toolbelt, the best ways to get every item that fits.
- Themes, including two light ones.

| | |
|---|---|
| ![Calculators: rates per action, with every counted bonus](docs/screenshots/calculators.png) | ![Combat simulator](docs/screenshots/combat-sim.png) |
| **Calculators**: expand a row to see every bonus that was counted | **Combat sim**: gear, food, run conditions, best loadout |
| ![Acquisition tree](docs/screenshots/tree.png) | ![Money making](docs/screenshots/money.png) |
| **Acquisition tree**: the fastest ways to get an item | **Money making**: GP per hour, ranked |
| ![Items database](docs/screenshots/items.png) | ![Live & Stats in the Sakura theme](docs/screenshots/live-sakura.png) |
| **Items**: every item, grouped by source | **Live & Stats** (Sakura theme) |

The save file is only ever **read**. The app never writes to it.

## Download and run (Windows)

1. Get `Melvor-II-Foreman.exe` from the [Releases](../../releases) page. It's a single standalone exe,
   with no install and no .NET needed.
2. Run it. It finds the game through Steam (or asks you for the folder containing `Melvor2.exe`),
   extracts the game data and icons on first run, and opens the newest save it finds.
3. Re-extraction happens automatically when the game updates.

Requirements:
- Windows 10/11 x64.
- The Microsoft Edge **WebView2 Runtime**, which Windows 11 already has; the app tells you if it's missing.
- Melvor Idle 2 installed through Steam.

Extracted data goes to `%LOCALAPPDATA%\MelvorIIForeman\cache`. For a portable setup, put an empty
`portable.txt` next to the exe (or start it with `--portable`); the cache then lives beside the exe.

## Download and run (Linux)

1. Get `MelvorIIForeman-x86_64.AppImage` from the [Releases](../../releases) page.
2. Double-click it. No install, no .NET and no FUSE needed.
3. On first start it adds itself to your app menu (with its icon) and finds the game and saves the
   same way as on Windows. Run it with `--remove-menu-entry` to take the menu entry away again.

If double-clicking does nothing, your file manager may not let downloads run: open the AppImage's
*Properties → Permissions* and tick *Allow executing file as program* (KDE: *Is executable*), or run
`chmod +x MelvorIIForeman-x86_64.AppImage`.

Requirements:
- x86_64 Linux with a desktop (X11 or Wayland) and **WebKitGTK 4.1** (`libwebkit2gtk-4.1`), which
  Ubuntu, Fedora, Bazzite/SteamOS-likes and most desktops already have. Without it the app opens in
  your web browser instead (also: `--browser`).
- Melvor Idle 2 installed through Steam: the native Steam package, the Debian/Ubuntu one, or the
  Flatpak (`com.valvesoftware.Steam`). The Linux build of the game is used; saves are found under
  `~/.local/share/Games By Malcs/Melvor Idle 2` or the Flatpak's sandbox.

Extracted data goes to `~/.local/share/MelvorIIForeman/cache`. `--portable` (or a `portable.txt`
next to the AppImage) works as on Windows and writes no menu entry. The AppImage updates itself like
the Windows exe: a new release that is out as the app opens is downloaded, checked against its SHA-256
and restarted into, keeping the previous version as `.old` until the new one starts. Turn off *Install when
the app opens* (bottom of the menu) to be asked first, or *Check for updates* to never contact GitHub.

## Building from source

Tools you need:
- .NET 10 SDK
- Node.js 20+ and npm
- bash (WSL, Linux or Git Bash), for the publish script; `curl` and `sha256sum` for the AppImage step

```bash
dotnet build                 # all projects; warnings are errors
dotnet test                  # unit tests (see below)
tools/publish.sh             # builds the React UI, then publishes the Windows exe and the Linux AppImage
```

`publish.sh` cross-publishes the Windows exe from Linux/WSL as well as from Windows, and builds
`publish/MelvorIIForeman-x86_64.AppImage` (it downloads pinned, checksum-verified `appimagetool`
and AppImage runtime into `~/.cache/melvor-calc-tools`). `MELVOR_SKIP_LINUX=1` skips the AppImage.

To work on the UI with hot reload:
1. Run the host: `dotnet run --project src/Melvor.Cli -- serve "<game dir>" cache "<save file>"`.
2. In `ui/`, run `npm install && npm run dev`. Vite proxies `/api` and `/icons` to the host on
   `127.0.0.1:5177`.

### Tests

`tests/Melvor.Core.Tests` (xUnit) has three tiers:

| Tier | Needs | Without it |
|---|---|---|
| plain `[Fact]` | nothing | always runs |
| `[GameDataFact]` | extracted game data in `cache/` (or `MELVOR_CACHE`) | skipped |
| `[SaveFact]` | a real save (`MELVOR_SAVE`, or the newest Steam save) | skipped |

To get local game data for the second tier, run
`python3 -I tools/extract_game.py --game "<game dir>"`, which writes to `cache/`.

## Layout

| Path | What |
|---|---|
| `src/Melvor.Core` | Game data extraction, data model, reverse index, save reader, modifiers |
| `src/Melvor.Calc` | Skilling calculators, simulators, combat engine |
| `src/Melvor.Host` | Local HTTP API for the UI (ASP.NET Core minimal API) |
| `src/Melvor.App` | Windows app: WinForms + WebView2 window, single-file exe |
| `src/Melvor.Linux` | Linux app: WebKitGTK window (Photino), browser fallback, menu entry; packed as an AppImage |
| `src/Melvor.Cli` | Command-line tools (`extract`, `item`, `tree`, `save`, `serve`, …) |
| `ui/` | React 19 + TypeScript (Vite) front end |
| `tools/` | Extraction and save-decoding scripts, publish script |

`BRIDGE.md` describes the API between the C# host and the UI. `AGENTS.md` has contributor and
agent notes.

## Releases

GitHub Actions (`.github/workflows/release.yml`) does the following:
- On every push and PR to `main`: runs lint and the tests, then builds the exe and the AppImage.
- On a pushed tag such as `v1.2.3`: also attaches both to a GitHub Release.

## License

[MIT](LICENSE). Melvor Idle 2, its data and its art belong to Games By Malcs; none of it is
included here.

## Declaration of GenAI usage

The changes in this version were made with Claude. The original project's author thanks:
- **Claude Opus 5.5** and **DeepSeek-V4-Pro**, for help with digging through the game data,
  implementation and co-authoring.
- **Terra (GPT-6 / Codex)** and **6.3 Astra**, for their contributions to development and review.
- **Gemini Hydrogen** and **Nano Banana**, for app icon ideas.

## Acknowledgements

- [melvor-idle-2-companion](https://github.com/badoomtch/melvor-idle-2-companion) by **badoomtch** (MIT): the approach to
  picking the cheapest guild tasks for a rank, and to leaving out what can kill you while you're away.
