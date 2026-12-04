# Auto Time-on-Target for Sea Power

Times your missile launches so the whole salvo hits the target at once (Time-on-Target). It works
for **several ships in a formation** and for **one ship firing several missile types** at the same
target. It loads as an **AnchorChain** mod and shows up in the in-game **Mods** menu.

- **TOT planner panel** (Alt+G). A movable, collapsible window. Pick missiles from one ship, or from
  a roster you build across formations, and fire them as one coordinated strike. It shows live
  ETA and range, salvo steppers, reload warnings, and an ENGAGEMENTS overview.
- **Auto-coordination** (Alt+T, off by default). Catches your normal missile orders and delays them
  so orders at the same target arrive together.
- **Multi-target strike** (Alt+H, or **+ TARGET** in the panel). Stage shots at several targets,
  from any mix of ships, submarines and aircraft in any formations, then fire them all on one shared
  time on target.
- Works with stock and modded missiles. All timing comes from the game's own weapon data and
  physics. Nothing is tuned per missile type.

## Requirements

### To run the mod

| Requirement | Notes |
|---|---|
| Sea Power | Any game from 0.8.0 up to 0.10.0 (`dist/AutoTOT/_info.ini`). One DLL runs on both the public branch and the `stable` beta branch. On **beta**, the game's own `EstimateShot` is 3 to 69 s off on measured shots, so AutoTOT runs its own step integrator. Non-kinematic missiles land with a mean error of 0.55 s over flights of 40 s to 16 minutes ([model documentation](https://github.com/DatIsKlar/SeaPowerFlightModel/blob/main/docs/model/00-index.md)). On **public**, the integrator cannot bind and the game's `SimulateShotLinear` sets the timing. |
| BepInEx 5.x | Installed in the game folder (logging, config, Harmony) |
| A mod loader | R.A.T.S. Keel, or Anchor Chain (Steam Workshop item `3380210757`). Anchor Chain installs its preloader into `BepInEx/plugins/`. Enable the loader in the Mods menu too |
| Seapower Multiplayer *(optional)* | Not needed. AutoTOT includes a shield for that mod's world re-init crash (see [How it works](#how-it-works)) |

### To build the mod

| Requirement | Notes |
|---|---|
| .NET SDK | The project targets `netstandard2.1`. Any recent SDK works (developed with SDK 8) |
| A Sea Power install | The build uses the game's own DLLs from `Sea Power_Data/Managed`: `Seapower-Scripts.dll`, `UnityEngine.*`, BCL |
| BepInEx in that install | `BepInEx/core/BepInEx.dll` and `0Harmony.dll` |
| `AnchorChain.dll` | From the Workshop folder: `steamapps/workshop/content/1286220/3380210757/AnchorChain.dll` |

No NuGet packages are restored. Every reference is a direct path, so the build works offline.

## Build

The flight-time model lives in its own repository,
[SeaPowerFlightModel](https://github.com/DatIsKlar/SeaPowerFlightModel). It is the `FlightModel/`
submodule and compiles into `AutoTOT.dll`. Clone with `git clone --recurse-submodules`, or run
`git submodule update --init` in an existing clone. To build against a model checkout somewhere else,
set `FlightModelDir` (command line or `AutoTOT.local.props`).

The build needs two paths from you:

| Property | Points at |
|---|---|
| `GameDir` | Your Sea Power folder (the build uses `Sea Power_Data/Managed` and `BepInEx/core` inside it) |
| `AnchorChainDll` | `<steamapps>/workshop/content/1286220/3380210757/AnchorChain.dll` |

Set them in one of three ways. The first one found wins:

1. On the command line:

   ```
   dotnet build -c Release \
     -p:GameDir="/path/to/Sea Power" \
     -p:AnchorChainDll="/path/to/AnchorChain.dll"
   ```

2. In an `AutoTOT.local.props` file next to the csproj (not tracked):

   ```xml
   <Project>
     <PropertyGroup>
       <GameDir>/path/to/Sea Power</GameDir>
       <AnchorChainDll>/path/to/AnchorChain.dll</AnchorChainDll>
     </PropertyGroup>
   </Project>
   ```

3. As environment variables: `GAME_DIR` and `ANCHORCHAIN_DLL`.

Then:

```
cd AutoTOT
dotnet build -c Release
```

If `dotnet` is not on your PATH (for example, a tarball SDK install), set `DOTNET_ROOT` and `PATH`
first.

Output: `bin/Release/AutoTOT.dll`. Building does not touch the game. Installing is the next step.

The live test runner (`Diagnostics/LiveTestRunner*.cs`) is not in the normal build.
`dotnet build -c Release -p:LiveTest=true` compiles it in and writes `bin/LiveTest/AutoTOT.dll`.
The driver in `tools/livetest/` needs that DLL installed and refuses to start without it. Install the
normal build again afterwards.

## Install & enable

A local mod is any folder under `StreamingAssets/` that holds an `_info.ini` and the DLL. It shows
up in the **Mods** menu, and the loader loads its DLL when enabled.

```
dotnet build -c Release
DEST="<Sea Power>/Sea Power_Data/StreamingAssets/AutoTOT"
mkdir -p "$DEST"
cp dist/AutoTOT/_info.ini "$DEST/_info.ini"
cp bin/Release/AutoTOT.dll "$DEST/AutoTOT.dll"
```

Close the game before copying. Overwriting the DLL of a running game corrupts the loaded copy, and the
errors that follow look like mod bugs.

Then: start the game → **Mods** → enable **Auto Time-on-Target** → **restart the game**. Code mods
only load at process start. Clicking Apply only reloads the scene, so the mod stays listed but
inactive until you restart.

Check `<Sea Power>/BepInEx/LogOutput.log` for:

```
[AutoTOT] Auto Time-on-Target v0.2.3 loaded (Enabled=True, Armed=False, Unity=...)
```

**Install only one copy.** If you also subscribe to the Workshop version, the loader finds two
copies and loads whichever it scans first (log: `Attempted to load a duplicate plugin`). Use either
the local folder or the Workshop item, not both.

`dist/AutoTOT/` is exactly what goes up to the Steam Workshop.

## In-game usage

| Key | Action |
|---|---|
| **Alt+G** | Show or hide the TOT planner panel (hides the tab too) |
| **Alt+T** | Turn auto-coordination on or off |
| **Alt+H** | Start or stop multi-target strike collection |
| **Alt+F** | Fire the staged strike (works with the panel hidden) |

All four use the modifier in `ToggleModifier` (`None` means single key). The **?** in the panel's
title bar lists the keys as configured, plus the salvo-stepper modifiers.

### Planner panel

The panel starts minimized. Expand it with the ▸ chevron, drag it anywhere, and resize from the
edges.

- **Shooter and target.** The panel follows your last-selected friendly ship as shooter and your
  last-selected enemy as target. Labels respect fog of war.
- **Rows.** Each of the ship's missiles gets a row with live ETA and range, a checkbox, and a salvo
  stepper.
- **Salvo steppers.** **–/+** step by 1. Hold **Ctrl** for ±5 or **Shift** for ±10. The count is
  capped at the launcher's cell count.
- **Valid weapons only.** The game's own `DoesAmmoMatchTarget()` decides which missiles can engage
  the target. Others cannot be picked.
- **Reloads.** A salvo larger than the launcher's ready rounds shows ⚠ `needs reload` and arrives in
  waves, shown in the overview.
- **Fire buttons.** **FIRE THIS TARGET** fires the selection coordinated. **FIRE NOW (no sync)**
  fires it without coordination.
- **ENGAGEMENTS.** Lists every coordinated target with queued and in-flight counts, a countdown to
  the shared arrival, and the ± arrival spread.

### Shooter roster

By default the shooter list follows the selected unit. The SELECTED row has two buttons:

- **+ UNIT** adds the selected ship, submarine or aircraft to a persistent **roster**.
- **+ FORMATION** adds every missile-armed unit in its formation.

Each button reads **✓ HELD** when there is nothing left for it to add. That tells you at a glance
whether a unit is already in.

The roster can span formations and survives selection changes. Click a unit anywhere, press
**+ UNIT**, and repeat until you have every shooter. Then pick a target. A **SHOOTERS (n)** line
shows what is held. Each unit has a **remove** button, and **CLEAR** empties the roster. With no
target selected, the rows still list every missile aboard, so you can set salvo sizes in advance.
An empty roster means the panel follows the selected ship.

Missile rows start unticked. **FIRE THIS TARGET** fires only ticked rows. Adding a whole formation
with **+ FORMATION** does not commit every ship in it.

### Multi-target strike

Build a strike one target at a time:

1. Pick a target and its shooters as usual.
2. Press **+ TARGET**.
3. Pick the next target and repeat.

Ticks stay as you set them, so the same shooters can be staged against several targets without
re-ticking. Untick a row to leave it out of the next target.

The staged set appears just above the fire buttons, grouped by target, with a remove button per
group. **FIRE STRIKE** launches everything on one shared impact time. While anything is staged,
**FIRE STRIKE** is the panel's only green commit button. **FIRE THIS TARGET** stays next to it, so you
can still engage a pop-up threat without touching the plan. It skips rows already staged against
that target, so nothing fires twice. A staged strike waits as long as you need.

**Alt+H** also collects orders you give in the game's own interface. Auto-coordination (Alt+T) does
not need to be on. While collection is on, every missile order you give is held and joins the same
strike, whatever its target. **FIRE STRIKE** fires the staged picks and the collected orders
together. **CLEAR** discards both. Rows in a strike are marked ◆ in the ENGAGEMENTS overview.

The strike has one anchor: the shot that takes longest to arrive, whichever target it is aimed at.
Everything else is timed against it. So a submarine that must first rise to launch depth, or an
aircraft that must first descend into its envelope, still lands with the rest.

If one ship is assigned two targets off the same non-parallel launcher, the game fires those orders
one after the other, and the two impacts cannot sync. The panel marks that row and the log says so.

### Panel size

The panel **scales to your screen**, including 4K. The footer's **Scale –/+** adjusts it in 0.1
steps. In the config file under `[Interface]`, `UIScale` sets the base (`0` = auto) and
`UIScaleMultiplier` sets the trim. **Alt+G** hides the panel completely.

### Automatic mode

Alt+T turns it on and off. When on, a Harmony patch catches `ObjectBase.InsertEngageTask` for
**missile attacks you order**. Each launch is held while the coordinator collects all orders at the
same target. Then each is released at the moment that makes the impacts line up. Guns and
single-shot attacks are effectively unaffected. AI auto-attacks are never caught.

### Strike collection stays on until you turn it off

Alt+H toggles it. Firing the strike does **not** turn it off. Your next orders go into a new strike.
Collection ends only when you press Alt+H again, press **CLEAR**, or start another mission. This
matters because an order given while collection is off goes straight to the game, uncoordinated.

## How it works

Short version here. Pipeline detail is in [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md). The flight
model is in [SeaPowerFlightModel's `docs/model/`](https://github.com/DatIsKlar/SeaPowerFlightModel/blob/main/docs/model/00-index.md).

- **Flight times** come from a chain of estimators. On **beta**, a step integrator built on the
  game's own physics is primary, and the game's estimator is the fallback. On **public**, the
  integrator is off and the game's own shot simulator sets the timing. Estimates are cached for 0.5
  real seconds per shooter, ammunition and target. Straight line at max speed is the last resort.
- **Scheduling is open-loop.** The impact time is fixed when you fire. Each held shot is released
  when its live flight-time estimate equals the time left to impact. Every tick re-checks the
  estimate, so shooter and target motion during the wait is absorbed.
- **Multi-round orders stay whole.** Each is one `InsertEngageTask(N)`, the same call the game UI
  makes. The order is led by **half** its ripple span for independent salvos, which centres the
  arrivals. Grouped salvos converge at the ripple's end, so they are led by the **full** span.
- **Orders on one ship's launch clock form one ripple.** The game fires every round of one launch
  system on a ship at a single cadence (`SharedLaunchInterval`), across all its launchers and
  orders. So two orders from one ship interleave instead of firing side by side. Independent orders
  on one clock are led by half the ship's whole ripple, minus the round-weighted mean of how much
  shorter each order's flight is than the longest. Every arrival from that ship then straddles the
  time on target. Orders released far enough apart that the clock went idle, and grouped salvos,
  keep their own leads.
- **Observation anchoring.** The batch's slowest order is released first. Its *actual* launches are
  watched, and each tick they update the shared impact time. The batch locks to the launcher's real
  cadence, not the INI value.
- **Group-drag correction** (`τ_form`). Grouped missiles (such as SS-N-12/19) lose speed while their
  formation forms and arrive later than a solo estimate. A range-aware delay, computed from the
  game's own shot speed profile, makes up for it. No per-type constants.
- **Reload waves.** Orders bigger than a launcher's ready rounds are predicted and shown as separate
  waves, with the reload gap between them.
- **Multiplayer crash shield** (`DotsScanHardening.cs`). The base game can crash on the multiplayer
  mission-load path. The DOTS world re-init scans every loaded assembly and throws on any whose name
  it cannot read, such as a mod's dynamic assembly. The shield patches the scan filters, adapts to
  the installed Unity Entities version, and installs as soon as `Unity.Entities` loads.

## Code organization

Sources are in four folders: `Core/` (pipeline and lifecycle), `UI/` (planner panel), `Diagnostics/`
(launch observation and profiling), `Support/` (shared helpers). The flight-time model is the
`FlightModel/` submodule; its rows below are paths inside it.

| File | Purpose |
|---|---|
| `Core/AnchorChainEntry.cs` | AnchorChain entry point (`[ACPlugin]` + `IAnchorChainMod`) |
| `Core/Bootstrap.cs` | Mods-menu gate, Harmony patching and DOTS shield install, config, pump and HUD lifecycle, Unity exception forwarding |
| `Core/Patches.cs` | Harmony prefix on `ObjectBase.InsertEngageTask` |
| `Core/Coordinator.cs` (+`Coordinator.Pending.cs`, `Coordinator.Anchor.cs`, `Coordinator.Release.cs`, `Coordinator.Channels.cs`, `Coordinator.Diagnostics.cs`) | Core pipeline: batching and anchor choice, deferred commit, observation anchoring, open-loop release and fire, channel and magazine budget, log lines |
| `FlightModel/Simulation/FlightTime.cs` | Flight-time API and caches: estimate entry, tier chain, speed profiles, group forming delay |
| `FlightModel/Simulation/FlightTime.Integrator.cs` | Step integrator (primary tier on beta): setup that reads game state, and phase diagnostics |
| `FlightModel/Simulation/FlightTime.Solve.cs` | The integration loop as a pure function of a snapshot, so it can run off the main thread |
| `FlightModel/Simulation/FlightTime.Async.cs` | Worker pool for the loop, and the check that compares a threaded result with the main thread |
| `FlightModel/Simulation/FlightTime.Reflection.cs` | Reflection lookup of the game's sim internals across branches, and typed delegates for per-step thrust and drag |
| `FlightModel/Simulation/FlightTime.Stats.cs` | Estimator cost counters (sims, steps, which tier answered) for `Profiling` |
| `FlightModel/Simulation/FlightTime.Waypoints.cs` | A non-kinematic round's waypoint route and look-ahead point, as pure functions |
| `FlightModel/Simulation/FlightTime.Lead.cs` | Port of the game's lead intercept point, so the model aims where the round aims |
| `FlightModel/Simulation/SubmarineAscent.cs`, `FlightModel/Simulation/AircraftDescent.cs` | Time for a submarine to rise, or an aircraft to descend, into its launch envelope |
| `UI/Hud.cs` (+`Hud.Rows.cs`, `Hud.Render.cs`, `Hud.Actions.cs`, `Hud.Labels.cs`, `Hud.Mouse.cs`, `Hud.Styles.cs`) | IMGUI planner panel: layout, row data, drawing, strike actions, labels, pointer capture, styles |
| `Diagnostics/LaunchDiagnostics.cs` (+`LaunchDiagnostics.Expectations.cs`, `LaunchDiagnostics.Tracing.cs`) | Impact reports, launch shortfall detection, per-missile tracing. Feeds anchor observations |
| `Diagnostics/EngagementBoard.cs` | Per-target state behind the ENGAGEMENTS list |
| `FlightModel/Diagnostics/TelemetryCadence.cs` | Sampling times shared by the model and live-flight traces |
| `Diagnostics/CoordinatorProfiler.cs` | Per-frame timing report for `Profiling` |
| `Diagnostics/SolveInputDump.cs` | Research corpus writer for `TraceFlightModel`: each traced round's solver input and result |
| `Diagnostics/LiveTestRunner.cs`, `Diagnostics/LiveTestRunner.Plan.cs` | Unattended in-game test driver, only in the live test build (see [Build](#build)) |
| `FlightModel/Support/GameClock.cs` | Sim clock and launch timestamps that work on both branches (float vs double) |
| `FlightModel/Support/GameUnits.cs` | Unit conversions (Unity units ↔ metres, nm, knots) |
| `FlightModel/Support/GameMath.cs` | Flattening, elevation and pitch helpers for the flight-time setup |
| `Support/UnitNaming.cs` | The display-name helper shared by logs and panel |
| `Support/ShipAmmoKey.cs` | The (unit, ammunition) dictionary key for per-frame paths |
| `FlightModel/Support/ModLog.cs` | Shared exception reporting, with and without the verbose gate |
| `Support/LauncherFacts.cs` | Launcher cadence, ready rounds, reserve, cache, and reload-wave helpers |
| `Support/LauncherProbe.cs` | Live launcher state (engage state, on rail, usable) for diagnostics |
| `Support/LaunchEnvelope.cs`, `Support/SubmarineFacts.cs` | Launch-envelope delay for submarines and aircraft, the minimum-range check, and the submarine state they read |
| `FlightModel/Support/IsExternalInit.cs` | Compiler shim so `netstandard2.1` can use `init` properties |
| `FlightModel/Support/TtlCache.cs` | Small real-time TTL cache used by FlightTime and LauncherFacts |
| `Support/DotsScanHardening.cs` | Multiplayer mission-load crash shield for the DOTS assembly scan |

## Config

After the first launch: `<Sea Power>/BepInEx/config/com.seapowermods.autotot.cfg`

Most settings apply live when you edit the file. Three are read once at game start and need a
restart: `Enabled`, `AutoModeOnStart` and `EstimatorThreads`.

| Section | Key | Default | Meaning |
|---|---|---|---|
| General | `Enabled` | `true` | Master switch. When off, the mod does nothing and the panel hides. Read at game start. |
| General | `AutoModeOnStart` | `false` | Whether auto-coordination starts on. Read at game start; after that the hotkey state carries across missions. The panel works either way. |
| Interface | `ShowIndicator` | `true` | Draw the panel and its title bar. When off, nothing is drawn and nothing captures the mouse. Hotkeys still work. |
| Interface | `ToggleModifier` | `LeftAlt` | Modifier held with the hotkeys (`None` for single key). |
| Interface | `ToggleKey` | `T` | Turns auto-coordination on and off. |
| Interface | `OpenPanelKey` | `G` | Opens and closes the panel. |
| Interface | `StrikeArmKey` | `H` | Starts and stops multi-target strike collection. |
| Interface | `FireStrikeKey` | `F` | Fires the staged strike, panel open or not. |
| Interface | `UIScale` | `0` | Panel scale. `0` = auto by screen height (4K gets a larger panel), otherwise a multiplier (0–4). |
| Interface | `UIScaleMultiplier` | `1.0` | Trim on top of `UIScale` (0.5–2.0), so you can shrink the auto scale and keep it auto. |
| Timing | `GroupWindowSeconds` | `0.75` | Quiet time (real seconds) after the last order before the batch locks in. |
| Timing | `MaxCollectSeconds` | `6.0` | Longest time (real seconds) one target collects orders. |
| Debug | `VerboseLogging` | `false` | Log what the coordinator decided and why: every queued, committed and released order, the anchor trace, launch crediting and the impact residual. Flight-model internals are under `TraceFlightModel`. Leave off unless investigating. |
| Debug | `TraceFlightModel` | `false` | Log the flight-model internals behind every estimate: step trace, launch geometry, stage changes, estimate versus actual. About ten times the volume of `VerboseLogging`, and it runs extra sims per round. Use it only when a flight time looks wrong. |
| Debug | `Profiling` | `false` | Log a timing report every 60 frames: the mod's share of the frame, the worst frame, where the time went, and how many flight sims ran. |
| Debug | `VerifySolve` | `false` | Re-run every threaded flight sim on the main thread and warn if the answers differ. Doubles the sim work, so use it to check correctness, not to measure speed. |
| Performance | `EstimatorThreads` | `-1` | Worker threads for flight sims. `-1` uses a quarter of the logical cores (at least 1, at most 4). `0` runs everything on the main thread. Raise it only if the profiling line shows the queue backing up. Read at game start. |

## Compatibility

- **One DLL for public and beta.** The kinematic simulator's result type moved between branches
  (`Missile.KinematicRangeResult` → `MissileSimulator`). The mod calls it only through reflection, so
  the same build runs on both.
- Tested on the Unity 6 game build (`6000.0.67f1`). The supported game versions are in
  `dist/AutoTOT/_info.ini` (`GreaterThanEqualToVersion`, `LessThanVersion`).
- The DOTS crash shield finds its patch targets at runtime and waits until `Unity.Entities` loads.
  Mod load order and Entities version differences do not break it.

## Known limitations

- **Accuracy by missile family** is measured on the beta branch and listed in
  [`docs/model/06-accuracy.md`](https://github.com/DatIsKlar/SeaPowerFlightModel/blob/main/docs/model/06-accuracy.md).
  Most rounds land within about a second of the estimate. The exceptions are kinematic missiles,
  whose random motor performance alone spreads arrivals by a few seconds, and the YJ-20 (below).
- **Grouped salvos at close range land early.** The `τ_form` term corrects group drag (SS-N-19 was
  once ~20 s late), and grouped salvos land within ~±2 s at mid and long range. At **close range**
  the terminal seeker trips before the group forms, so they land ~10 to 20 s early. They still
  converge.
- **An aircraft flying at its target cannot join a shared time on target.** If it closes at about
  its own weapon's cruise speed, waiting gains nothing: each second of delay shortens the missile's
  flight by about a second. So the mod releases such an order as soon as it is ready, and the log
  says it is not on the coordinated time. Holding it put its rounds a minute late. At short range
  the aircraft also overflew its target, and the game refuses a shot at a contact behind it, so the
  weapons never fired. Ships are not affected: a hull closing at 20 kn is easy to hold.
- **A missile that climbs vertically scatters its own arrival by several seconds.** No estimate can
  predict which way. The game steers a round at a point projected ahead by its GROUND speed. At 90°
  pitch there is none, so the steering points collapse onto the missile. The guard that would nose
  it over at loft altitude never fires, and the round climbs past the commanded altitude. Whether a
  round escapes this depends on float rounding in its velocity, so it differs per round.
  Measured on 36 YJ-20 rounds at 65, 93 and 200 nm: about three quarters overshot their 1190 u loft
  ceiling to 1425 u and flew 5 to 6 s longer. The estimator models that common case, so the clean
  rounds arrive about 5 s early. Only the YJ-20 holds exactly vertical flight (44 s at a time). No
  other measured missile reaches 90°.
- **Shots at aircraft arrive a few seconds early.** Anti-air coordination works, but the flight
  model was built and measured against surface targets. Three shots at an airliner (6,000, 20,000
  and 35,000 ft, all at 119 km) arrived 5 to 6 s early, about 6% of an 80 s flight. The error does
  not grow with altitude, and the same family runs about 3% long against a ship. So most of it is a
  per-weapon bias, not the airborne target. Treat air coordination as approximate.
- **A trainable launcher that has to unmask spreads its own salvo.** On a ship with launchers on
  both beams (Kidd/Chandler Mk26, Kynda), rounds that already bear fire at once. The rest wait for
  the ship to turn the other launcher into arc. The ship only starts turning after the order, and the
  mod cannot hold back a round the game has decided to fire. Measured on a Chandler firing three
  SM-2: rounds 1 and 2 left together, round 3 left **25.7 s later** at 60° relative bearing, and
  they arrived 23.8 and 21.8 s apart. The shared impact time follows the **last** round, so the
  earlier ones read early. Order such a ship only what its bearing launchers can fire, or accept the
  spread.
- **Trainable magazine launchers have a warm-up on the first shot.** A cold Mk26 lifts its first
  round from the magazine before firing (7 s on SM-2). The mod models this from the game's own value,
  so you need do nothing. The launcher goes cold again after 30 minutes idle. About 4 s more of
  container selection and launcher training is not modelled and shows as a late bias on those
  mounts. VLS cells are not affected.
- **Batches form by target.** Orders at the same target within the collection window are
  coordinated. Orders spaced further apart form separate batches.
- **One order's own rounds are not squeezed together.** The mod coordinates **across** orders and
  missile types, not **within** one salvo. One order of N missiles launches over the launcher's own
  salvo interval. Grouped salvos converge at the end of it; independent salvos are centred. The same
  applies across orders sharing a ship's launch clock. Two 2-round Harpoon orders from one Spruance
  leave 5 s apart over 15 s, whichever order each round belongs to. The mod centres those 15 s on the
  time on target.
- **The impact time is final once the anchor's ripple completes.** Until then, held orders follow
  the anchor's predicted impact. A salvo ordered after that joins a new batch with its own anchor.
- **Against a formation, rounds often hit a ship you did not pick.** These missiles have their own
  active seeker and do not split up like a grouped salvo. A round sent at a ship deep in a formation
  locks onto whatever it sees first. Ships at the back can take no hits while the rounds meant for
  them kill the escorts in front. This is the game's seeker behaviour. The log marks such rounds
  `[RETARGETED -> ...]` so their flight times are not read as estimator error.
- **One shooter can only engage so many targets at once.** The game queues every engage task but
  serves them through whichever launcher is free. A ship with one box launcher and many targets
  fires them one after another, so time on target across those targets cannot hold. The log warns
  `launcher contention`. Spread the shots across more shooters.
- **Radio-command missiles are limited by fire-control channels.** A missile with
  `MidCourseCorrection=1` that cannot join a group takes one weapon channel on its guiding sensor for
  its whole flight. The Echo II's `Front_Door` radar has four channels, and SS-N-3 declares no
  `GroupSize`, so only four can fly at once. The salvo picker caps the order there. Grouping weapons
  (SS-N-12, `GroupSize=16`) and unguided ones (SS-N-19, `MidCourseCorrection=0`) are not affected.
- **A submerged boat firing a radio-command missile must come to periscope depth.** The game only
  raises it to the weapon's depth ceiling, which can still be below what the guidance radar mast
  needs. The boat then waits there forever with no message. The planner warns. The mod does not
  order a depth change, because surfacing a submarine is the player's decision.
- **A submerged boat moves the whole strike later.** It must rise to launch depth and cycle its
  hatches before the first round leaves. That took an Oscar 133 s from 350 ft, and the rest of the
  wave is timed to it. If the boat leads the strike, its real launch is measured and the wave
  re-syncs. If a longer-ranged surface shot leads, the boat is timed on an **estimate** of the delay,
  and ascent rates vary about threefold between hulls and speeds. Bring the boat to launch depth
  before the engagement and the delay is zero.

## Troubleshooting

Everything goes to `<Sea Power>/BepInEx/LogOutput.log`, prefixed `[AutoTOT]`. Loader messages are
prefixed `AnchorChain`. Turn on `VerboseLogging` for the full picture. Key lines:

| Log line | Meaning |
|---|---|
| `Auto Time-on-Target v... loaded` | The mod started. The version tells you which copy loaded if two are installed |
| `estimator: integrator ACTIVE (beta branch, ...)` | The accurate flight model is running. Printed once, the first time a flight time is needed (usually at first mission load), whatever `VerboseLogging` says |
| `estimator: integrator UNAVAILABLE on the public branch ...` | **WARN**: public branch, where the flight model cannot run. Coordination still works, with less accurate timing |
| `estimator: ASYNC, N solve worker(s) started` / `running SYNCHRONOUSLY` | Whether flight sims run on worker threads or the main thread (see `EstimatorThreads`) |
| `queued A -> B` | An order was caught and is being held |
| `coordinating N missile order(s)` | The batch locked in and an anchor was chosen |
| `launch ... (anchor)` | A held shot was released. Shows estimated flight vs. `impactAt` |
| `anchoring tgt: k/n launched` | The anchor's ripple is being watched (the panel shows `anchoring k/n`) |
| `anchored tgt: k/n launched over Xs` | The ripple finished. The shared impact time is fixed |
| `impact ... (flight Ns, final range m)` | Verbose: where and when a missile ended |
| `... cannot make the shared impact on ...: closing at almost its own weapon's speed` | **WARN**: this shooter flies at its target so fast that delaying the release cannot delay the arrival. The order fires when ready. Its rounds still fly and hit, but not on the coordinated time. Normal for a strike aircraft, never expected from a ship |
| `SHORTFALL ...` | **WARN**: fewer missiles launched than ordered at a live target. Check the ready and reserve numbers in the message |
| `no arrival: a coordinated ... ended ... m from ...` | **WARN**: a timed round ended away from a target that is still afloat: shot down, decoyed, or guidance lost. Reported once per ammunition per mission |
| `DOTS scan hardening active: N scan method(s) shielded` | Multiplayer crash shield installed (OK) |
| `DOTS scan hardening: Unity.Entities not loaded yet ...` | The shield waits for DOTS to load (OK). A `target resolved` line follows |
| `DOTS assembly scan would have crashed on an unnameable assembly` | The shield caught the multiplayer mission-load crash. Loading continues |
| `DOTS scan hardening target NOT found` | **WARN**: shield off (DOTS layout changed). The rest of the mod still works |
| `AnchorChain: Attempted to load a duplicate plugin` | Two copies installed (local + Workshop). Remove one |
| `present but not enabled in the Mods menu, so it is standing down` | The mod is unticked in the Mods menu |
| `launch tracking fault in ...` | **ERROR**: a read in launch tracking failed, usually after a game update changed a field. Launches still count and strikes still release. Report with the stack |
| `InsertEngageTask prefix threw ...` | **ERROR**: the mod failed while catching an order. The line says whether AutoTOT still holds the order or it went to the game uncoordinated. Report with the stack |
| `strike failed to commit ...` | **ERROR**: firing a strike threw part way. Strike mode stays on. Re-order whatever did not launch, and report with the stack |
| `coordinator tick error` / `Unity exception` | Something threw. Report with the stack |
| `coordinator ... fault, contained so the other stages still run` / `release of ... faulted` | **ERROR**: one coordinator stage or one held order threw. Everything else keeps releasing. Report with the stack |
| `... failed part way: N order(s) were dropped and will NOT fire` | **ERROR**: committing a batch or strike threw. The named orders will not fire. Re-issue them, and report with the stack |
| `mission clock went back ... resetting the coordinator now` | **WARN**: a new mission started without the old one's exit being seen, so the coordinator reset then. Expected only when loading a mission straight from another |

If the mod is enabled but does nothing: **restart the game** (code mods load only at process start)
and look for the `loaded` line. The panel shows `(no missiles that can engage this target)` when the
selected weapons cannot hit the selected target type (the game's own `DoesAmmoMatchTarget`). Only
your own orders are caught. AI auto-attacks never are.
