# Foreman Queue

The queue that runs inside Melvor Idle 2. Melvor II Foreman sends it a plan's steps ("Run in game"), and it does them one after another:
start an action, stop it at its goal, start the next. It only starts and stops actions, the way clicking them does. It goes on while the game
works out time away, and picks up where it was when a save is loaded.

- **No game file is changed.** `override.cfg` (a file the engine looks for) names `ForemanQueue.dll`, which hands over to the game's own start
  and then starts the queue beside it (`Boot.cs`). Turning it off deletes that file and the queue's folder.
- **It never goes online**, and never opens the game's saves. It reads and writes only `%LOCALAPPDATA%\MelvorIIForeman\queue`.
- **After a game update it stays out**: the game starts plain until Foreman has checked that everything the queue uses is still there.
- **Guild tasks end when the game says so**: a step for a guild task goes on until that task is done, not for a number of actions. A step that does
  nothing for its task many times in a row stops.
- **Bait and traps**: a hunt "with bait" gets the bait turned on (and off again after it), and stops or goes back for more when there is none left.
  Hunting is trapless where that is unlocked, unless the plan uses a trap.
- **It keeps you alive**: out of food, it stops a step that hurts before the step kills you. A step that kills you is over, and so are the others
  that can hurt. A fight (`Fights.cs`) ends when the ammo is gone, when you take off gear it was checked with, or when a Slayer task comes up
  that Foreman didn't find safe. It never pays for a new task.
- **It changes your gear only when the list says so**: a fight can carry a set, which goes on from your bank the way you would do it, with its attack
  style. A later fight without one gets back what you had on when the list was made. When you changed
  gear yourself since then, the list's goes back on too: Foreman only checked the fight in that.
- **It only touches the game on the game's own tick.** The game works out time away on another thread than its window: whatever the window wants
  (a new list, Pause, Skip) waits for the next tick. Stopping a fight halfway through one breaks that tick, and the game stays on its loading screen.
- **It has no cheats**: levels, materials, chances and time are the game's own.

It isn't made or approved by Games by Malcs or Jagex.

## Building

It needs the game's own `GamesByMalcs.Melvor2.dll` and `GodotSharp.dll`, which don't belong in this repository, so CI can't build it. The built
DLL is in `src/Melvor.Host/GameQueue/` and goes into the app from there. After a change here:

```
mod/ForemanQueue/build.sh "<game folder>/data_GamesByMalcs.Melvor2_windows_x86_64"
```

That builds it, copies the DLL and writes `ForemanQueue.source.sha256`, the fingerprint of these sources; a test fails when it doesn't match.
Only names the game makes public are used (plus the two listed in `QueueInstaller.ByName`), nothing taken out of its code.

## Credit

`Skills.cs`, how each skill's action is found and started, is adapted from
[Melvor Idle 2: Unofficial Action Queue](https://github.com/andreg1/melvor-2-unofficial-action-queue) by andreg1, MIT License (`LICENSE-andreg1.txt`).
