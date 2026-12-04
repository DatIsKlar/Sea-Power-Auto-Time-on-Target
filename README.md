# Auto Time-on-Target for Sea Power

Times your missile launches so the whole salvo hits at once. Works for several ships, several missile
types, and several targets in one strike. Loads as a mod through the in-game **Mods** menu.

- **Planner panel** (Alt+G): pick shooters and missiles, see live ETAs, fire as one coordinated strike.
- **Auto-coordination** (Alt+T, off by default): delays your normal missile orders so orders at the
  same target arrive together.
- **Multi-target strike** (Alt+H, or **+ TARGET**): stage shots at several targets from ships,
  submarines and aircraft, then fire them all on one shared time on target.

All timing comes from the game's own weapon data and physics, so modded missiles work too.

## Requirements

| | |
|---|---|
| Sea Power | 0.8.0 up to 0.10.0, public or `stable` beta (one DLL for both) |
| BepInEx 5.x | in the game folder |
| Mod loader | R.A.T.S. Keel, or Anchor Chain (Workshop `3380210757`). Enable it in the Mods menu too |

On beta, AutoTOT runs its own flight model: non-kinematic missiles land 0.55 s from the estimate on
average ([model docs](https://github.com/DatIsKlar/SeaPowerFlightModel/blob/main/docs/model/00-index.md)).
On public, the game's own simulator sets the timing.

## Install

Subscribe on the Workshop, enable **Auto Time-on-Target** in the Mods menu, and **restart the game**
(Apply alone does not load code mods). The log `<Sea Power>/BepInEx/LogOutput.log` should show
`[AutoTOT] Auto Time-on-Target v... loaded`.

Install only one copy. With a Workshop copy and a local copy, the loader uses whichever it finds first
(log: `Attempted to load a duplicate plugin`).

## Usage

| Key | Action |
|---|---|
| **Alt+G** | show or hide the planner panel |
| **Alt+T** | auto-coordination on or off |
| **Alt+H** | multi-target strike collection on or off |
| **Alt+F** | fire the staged strike |

The modifier is set by `ToggleModifier` (`None` = single key). **?** in the panel lists the keys.

**Planner panel.** Select a friendly ship and an enemy target. Each missile gets a row with ETA,
range, a checkbox and a salvo stepper (Ctrl ±5, Shift ±10). Tick rows, then **FIRE THIS TARGET**
(coordinated) or **FIRE NOW** (no sync). **ENGAGEMENTS** shows each target's queued and in-flight
rounds and a countdown to impact.

**Shooter roster.** **+ UNIT** adds the selected unit, **+ FORMATION** its whole formation. The roster
spans formations and survives selection changes. Only ticked rows fire.

**Multi-target strike.** Pick a target, press **+ TARGET**, repeat for each target, then
**FIRE STRIKE**. Ticks carry over between targets. With **Alt+H** on, orders you give in the game's
own interface also join the strike. Collection stays on after firing; Alt+H, **CLEAR** or a new
mission turns it off.

The slowest shot anchors the strike and everything else is timed to it, including a submarine that
must surface first or an aircraft that must descend.

## Known limitations

- **Kinematic missiles** spread a few seconds on their own: the game rolls a random ±2% motor
  performance per round.
- **YJ-20** arrives about 5 s early on about one round in four. Its vertical climb is decided by float
  rounding and cannot be predicted.
- **Air targets** arrive 5 to 6 s early. The model is built for surface targets.
- **Grouped salvos at close range** (SS-N-12/19) land 10 to 20 s early, but still together.
- **Aircraft closing at their weapon's speed** cannot be delayed usefully. They fire when ready and
  the log says so.
- **Formations:** rounds often hit the first ship their seeker finds, not the one you picked. The log
  marks them `[RETARGETED -> ...]`.
- **Launchers that must turn to unmask** (Kidd Mk26, Kynda) fire in bursts; the rest of the salvo
  waits for the turn. Order only what already bears.
- **Mk26-type magazine launchers** run about 4 s late: their container selection and training time is
  not modelled.
- **One box launcher, many targets:** they fire one after another and cannot sync. Spread shots over
  more shooters. The log warns `launcher contention`.
- **Radio-command missiles** (SS-N-3) are limited by fire-control channels: four per Echo II. The
  picker caps the salvo.
- **Submerged boats** delay the strike while they rise to launch depth, and that delay is an
  estimate. Bring the boat up before the engagement for exact timing. Radio-command missiles also
  need periscope depth, which the game does not order.
- **Batches form per target** within a few seconds. A salvo ordered later gets its own anchor.

## How it works

Each held order is released when its live flight-time estimate equals the time left to impact. The
anchor's real launches update the shared impact time. Ripples are centred on the impact, grouped
salvos get a group-drag correction, and reload waves are predicted.
[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) has the details,
[GAME-BEHAVIOUR.md](docs/GAME-BEHAVIOUR.md) the game quirks that affect salvos.

AutoTOT also shields a base-game crash on the multiplayer mission-load path (`DotsScanHardening.cs`).

## Config

`<Sea Power>/BepInEx/config/com.seapowermods.autotot.cfg`. Changes apply live, except `Enabled`,
`AutoModeOnStart` and `EstimatorThreads` (restart needed).

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `true` | master switch |
| `AutoModeOnStart` | `false` | auto-coordination starts on |
| `ShowIndicator` | `true` | draw the panel |
| `ToggleModifier` | `LeftAlt` | hotkey modifier (`None` = single key) |
| `ToggleKey` / `OpenPanelKey` / `StrikeArmKey` / `FireStrikeKey` | `T` / `G` / `H` / `F` | hotkeys |
| `UIScale` | `0` | panel size; `0` = auto by screen height |
| `UIScaleMultiplier` | `1.0` | trim on top of `UIScale` (also the panel's Scale –/+) |
| `GroupWindowSeconds` | `0.75` | quiet time before a batch locks in |
| `MaxCollectSeconds` | `6.0` | longest a target collects orders |
| `VerboseLogging` | `false` | log every coordinator decision |
| `TraceFlightModel` | `false` | log flight-model internals (large, slower) |
| `Profiling` | `false` | timing report every 60 frames |
| `VerifySolve` | `false` | double-check threaded sims (doubles the work) |
| `EstimatorThreads` | `-1` | worker threads; `-1` = auto, `0` = main thread |

## Troubleshooting

Logs go to `<Sea Power>/BepInEx/LogOutput.log` with the prefix `[AutoTOT]`.

- **Mod does nothing:** restart the game after enabling it, then look for the `loaded` line.
- **`no missiles that can engage this target`:** the selected weapons cannot hit that target type.
- **AI attacks are not coordinated:** by design. Only your own orders are.

| Log line | Meaning |
|---|---|
| `estimator: integrator UNAVAILABLE` | public branch; timing less precise |
| `SHORTFALL` | fewer missiles launched than ordered |
| `no arrival` | a round ended away from a live target (shot down, decoyed) |
| `cannot make the shared impact` | a closing aircraft fires when ready |
| `launcher contention` | one launcher has too many targets |
| `Attempted to load a duplicate plugin` | two copies installed |
| `standing down` | mod unticked in the Mods menu |
| `DOTS scan hardening target NOT found` | multiplayer shield off; the rest works |
| any **ERROR** line | report it with the stack trace |

## Building from source

Clone with `git clone --recurse-submodules` (the flight model is the `FlightModel/` submodule). You
need the .NET SDK, a Sea Power install with BepInEx, and `AnchorChain.dll` from the Workshop folder.
Put both paths in `AutoTOT.local.props` (or pass them with `-p:`, or set `GAME_DIR` and
`ANCHORCHAIN_DLL`):

```xml
<Project>
  <PropertyGroup>
    <GameDir>/path/to/Sea Power</GameDir>
    <AnchorChainDll>/path/to/AnchorChain.dll</AnchorChainDll>
  </PropertyGroup>
</Project>
```

Build and install (close the game first; overwriting a loaded DLL corrupts it):

```
dotnet build -c Release
DEST="<Sea Power>/Sea Power_Data/StreamingAssets/AutoTOT"
mkdir -p "$DEST"
cp dist/AutoTOT/_info.ini bin/Release/AutoTOT.dll "$DEST/"
```

`-p:LiveTest=true` builds the live test runner into `bin/LiveTest/AutoTOT.dll` for `tools/livetest/`.
The file layout is in [ARCHITECTURE.md](docs/ARCHITECTURE.md#file-map).
