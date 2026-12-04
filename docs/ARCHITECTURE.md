# AutoTOT Architecture

How the mod turns separate missile orders into one simultaneous impact.

## The pipeline

```
 player order (game UI)
      │
      ▼
 InsertEngageTask Harmony prefix ──(not interceptable)──► normal game launch
      │
      ▼
 Coordinator.TryIntercept ── order held in the target's open Batch
      │  debounce (GroupWindowSeconds) or cap (MaxCollectSeconds)
      ▼
 CommitBatch ── PrepareIntent per order, pick ANCHOR = longest enroute,
      │         shared impact = now + that enroute
      │  every frame (Coordinator.Tick)
      ▼
 UpdateAnchorTracking ── anchor's real launches rewrite the shared impact
      ▼
 ReleaseDueLaunches ── release when timeLeft ≤ flight + leads + groupDelay + ½·simStep
      ▼
 Fire ── InsertEngageTask with Bypass=true
      ▼
 LaunchDiagnostics ── sees launches, counts them, feeds the anchor's launch times
```

Three entry paths feed it:

| Path | Key | Behaviour |
|---|---|---|
| Automatic mode | Alt+T | the prefix holds player orders in one batch per target |
| Planner panel | Alt+G | `FireCoordinated` builds the batch from picked shots, no collection window |
| Armed strike | Alt+H | one batch across all targets, committed only on fire; stays armed after firing |

**Interception gates** (`TryIntercept`). An order is held only if all hold: `Enabled` and `Active`,
not `autoAttack`, `unit.IsPlayerObject`, ammo is a missile, `DoesAmmoMatchTarget`. Otherwise the game
handles it unchanged. `Fire` drops an order whose unit or target died while held.

## Commit

- **Collection** runs on `Time.unscaledTime`: a 0.75 s debounce or a 6 s cap. The armed strike has
  neither and commits only on `ExecuteStrike`.
- **Deferred commit** (`Coordinator.Pending.cs`). The firing frame only revalidates, clamps to
  guidance channels, runs `PrepareIntent` and queues one solve per order. Estimates arrive on later
  frames (cache, then a worker, then a budgeted main-thread solve; `PendingDeadlineReal` forces the
  rest). A 522-order strike once froze 1.3 s doing this inline.
- Pending orders already count against channel and magazine budgets, so two commits cannot spend the
  same rounds.
- **Anchor** (`PickAnchor`): the order with the largest
  `flight + ReleaseLead + StartupLead + GroupDelay`. Ties go to the first. Impact =
  `SimNow() + maxEnroute` when the commit completes.

## Time bases

| Base | Source | Used for |
|---|---|---|
| Real time | `Time.unscaledTime` | collection windows, TTL caches, mod-menu deadline |
| Sim time | `GameClock.SimNow()` | everything after commit |
| Frames | `Time.frameCount` | HUD row caches |

Pause stops sim time, so nothing releases. The `½·simStep` look-ahead offsets the launch landing a
fraction of a step after the decision.

## Release

```
release when:  timeLeft <= flightNow + ReleaseLead + StartupLead + groupDelay + lookahead
```

- **`flightNow`**: live estimate, cached 0.5 s real time per shooter, ammo and target.
- **`ReleaseLead`**: half the ripple span for independent salvos (centres arrivals), the full span for
  grouped salvos (they land together at the ripple's end).
- **`StartupLead`**: paid once before round 1 (see [StartupDelay](#startupdelay)), plus the launch
  envelope delay for submarines and aircraft.
- **`groupDelay`**: see below; 0 for independent salvos.
- **`lookahead`**: half a sim step, capped at a couple of frames.

**Orders that cannot be held.** `Holdability = 1 - closingSpeed / weaponSpeed`. Ships read about
0.97. An aircraft closing at its weapon's speed reads about 0, so holding it never helps; below 0.5 it
fires when ready. It never becomes anchor: forcing that put a ship beside it 161 to 277 s late.

### Group-drag correction

A group leader flies at 0.6× speed while the ripple forms, so the group is slower than a solo round.
From the game's own speed profile `P(t)`:

```
tauForm    = time when P(t) reaches 2.5·P(span)
groupDelay = max(0, 0.4·tauForm − span)
```

Validated to about ±2 s on SS-N-19 at mid and long range. At close range the seeker trips before the
group forms, and the salvo lands 10 to 20 s early.

## Launcher facts

`LauncherFacts.Compute` gives cadence, ready rounds, reserve and reload time per ship and ammo.

### ShotInterval

1. `_salvoFireTime` for a salvo launcher, else `60 / _fireRatePerMinute`.
2. Raised to the ship's `SharedLaunchInterval` for the system name (Slava SS-N-12: 5 s).
3. Raised to the hatch animation length for per-tube launchers with no declared cadence (Kirov SS-N-19).
4. Raised to `LauncherCycle / launcherCount`, since every round pays the launcher's whole cycle
   (Spruance RGM-109B: 6.2 s, not 2 s).

Floors 3 and 4 only raise the interval and stop at 60 s.

### StartupDelay

```
StartupDelay = PreLaunchDelay + ½·MaxReactiontime + Acquisition + LauncherCycle + ColdStart
```

| Term | Meaning |
|---|---|
| `PreLaunchDelay` | fixed wait after the hatch opens (INI) |
| `½·MaxReactiontime` | expected value of the per-engage random delay |
| `Acquisition` | `ReactionTime.Acquisition` (beta only; 0 on public) |
| `LauncherCycle` | declared `OnRailWarmup` (per ammo and launcher position) + hatch animation |
| `ColdStart` | one `_magazineReloadTime` when a launcher that has not fired must reload first |

`ColdStart` follows the game's rule for its build (`LauncherProbe.LaunchersNeedColdStart`): from 0.9.3
the `NeedsReloadCycleBeforeFiring` test, charged only when every launcher needs it; before that the
warm-up flags. Not charged: `ChoosingContainer` and `AligningLauncher`, about 4 s on Mk26-type mounts.

### Rounds and channels

- **Ready rounds**: `getLoadedAmmoCount`, summed over the ammo's launchers. **Reserve**:
  `getMagazineAmmoCount`. **ReloadGap**: `_magazineReloadTime`, or 0 for per-container (VLS) reload.
- **Guidance channels**: a radio-command round holds one sensor channel per round in flight unless it
  joins a group (`CheckForMissileGroup` skips the check). Echo II: 4 channels, so SS-N-3 caps at 4 while
  SS-N-12 (`GroupSize=16`) fires 8.
- `EffectiveWeaponChannels` and `CanGuideAmmo` exist only on beta and are read by reflection.

## Observation anchoring

INI cadence is often wrong (Kirov SS-N-19: 3.9 s per round, INI says 1 s), so the anchor's real
launches set the shared impact:

```
interval  = (lastLaunch − firstLaunch) / (k−1)     once k ≥ 2, else the INI interval
lastRound = lastLaunch + interval·(n − k)           while incomplete
impact    = lastRound + liveEstimate − centering + groupDelay
```

Held orders follow this impact every tick until the ripple finalizes: wave 1 complete, or no launch
for `max(4×cadence, 30 s)`, or nothing at all for 120 s. Followers never fire before the anchor's first
round.

- **Lost anchor** (`RetireAnchor`): not yet released, the next longest takes over and the impact stands;
  released with nothing launched, the next longest takes over from now; rounds already away, the
  impact is locked.
- **No-launch hold**: the 120 s stall waits while the launcher is mid cycle or a submarine is still
  rising, up to 300 s. `LauncherTooLow` alone does not count, since a boat that needs periscope depth
  sits in it forever. An expired hold drops the engagement.

## Launch-envelope delay

`LaunchEnvelope.TimeToReady` goes into `StartupLead`: 0 for ships, the ascent to launch depth for
submarines, the descent into the launch band for aircraft. Both models step the game's own vertical
logic (`SubmarineAscent`, `AircraftDescent`); measured error 1.4% and 5.2%. Aircraft climb is not
modelled.

A submarine is blocked below `-_maxDepthUnity` (WeaponSystemLauncher.cs:414-421). With `MaxDepth = 0`
(SS-N-3) the boat must surface; otherwise it fires at a shallow depth. An anchor boat is corrected by
its real launch; a follower boat's error lands on its arrival, so the planner warns whenever the delay
is nonzero.

## Reload waves

An order larger than the ready rounds, with a magazine reserve, fires in waves
`readyRounds·interval + reloadGap` apart. The first wave carries the anchoring.

## Flight-time estimates

The model is [SeaPowerFlightModel](https://github.com/DatIsKlar/SeaPowerFlightModel) (submodule
`FlightModel/`). `FlightTime.Estimate` returns the first valid tier:

| Tier | Estimator | Branch |
|---|---|---|
| 1 | step integrator | beta |
| 2 | game's `MaxRangePrecise` | both (primary on public) |
| 3 | straight line at max speed | both |

`0` means unknown. Results are cached 0.5 s per shooter, ammo and target; `Coordinator.Reset` clears
the caches.

### Threading

- **Setup** (`FlightTime.Integrator.cs`) reads game state on the main thread and builds a 42-value
  `SolveInput`.
- **Solve** (`FlightTime.Solve.cs`) is a pure function of that snapshot. `EstimatorThreads` workers
  run it; `DrainCompleted` publishes results at the top of the tick. Only the main thread writes the
  cache.
- A queue, not a parallel loop: the game already keeps the job workers busy, and a slow machine just
  gets answers a few frames later.
- `VerifySolve` re-solves on the main thread and compares bits; 1,205 sims checked with no mismatch.
- Main thread only: `Time.unscaledTime`, any `transform`, `Bootstrap.Log` (except the worker's
  catch-all). `GameMath`, `GameUnits` and `TelemetryCadence` are worker-safe.

## Launch observation and shortfall detection

`LaunchDiagnostics` polls `_listOfAllWeapons` each tick for friendly missiles with a live target.

- **Crediting**: first sighting credits the oldest open order with the same unit, target and ammo,
  using the game's `_launchTime`. Anchor launches go to `LaunchTimes`.
- **Impact**: when a missile disappears, `flight = LastSeen − LaunchTime`; ARRIVED if within 500 m
  (not a confirmed hit). Traced rounds recast the collision to time the actual hit.
- **Shortfall**: the deadline is `since + max(4·interval, 30 s)` and only moves later. `since` is the
  order's last launch, else the ship's last launch of that ammo, else the order time. Held while the
  shooter is still working. A miss logs `SHORTFALL`.
- **Retargeting**: each sample keeps the assigned and the current target. If they differ at impact,
  the line is tagged `[RETARGETED -> ship]` and `gap` is skipped. Compared with `ReferenceEquals`,
  since Unity's `==` treats a destroyed ship as null.

## Engagement board and HUD

`EngagementBoard` holds one row per target (fired time, impact, spread, waves, strike id).
`CollectSalvos` builds the panel's snapshot each draw and drops destroyed targets at once and idle
fired rows after 8 s.

The HUD (`UI/Hud*.cs`) is an IMGUI panel on the pump's GameObject.

- **Labels** come from the player's plotting table, so unidentified contacts show only a track number.
- **Mouse capture** sets `MouseControlState._isMouseOverUIWindow` by reflection so clicks never reach
  the map. Resize uses raw `Input`.
- **Scaling**: `UIScale` (0 = `Screen.height / 1280`) × `UIScaleMultiplier`, clamped 0.5–4×, applied
  through `GUI.matrix`. Update-path mouse code must divide by the scale.
- **Styles** are set around the panel's own scroll view and restored; the shared `GUI.skin` is never
  changed.

## Bootstrap and lifecycle

1. `AnchorChainEntry` calls `Bootstrap.InitIfEnabled`.
2. The mod-menu gate waits up to 120 s for the Mods menu state; unticked means stand down.
3. `Init`: load config, forward Unity exceptions, `PatchAll`, install the DOTS shield, add `Pump` and
   `Hud` (and `LiveTestRunner` in the live test build).
4. `Pump.Update` ticks the coordinator each frame. Mission exit (0.5 s debounce) or a backwards
   mission clock calls `Coordinator.Reset`.

Each coordinator stage and each held order has its own try/catch, so one fault cannot stop the rest.
A commit that throws is dropped, and the orders it lost are named in an ERROR line.

## File map

| File | Responsibility |
|---|---|
| `Core/AnchorChainEntry.cs` | loader entry point |
| `Core/Bootstrap.cs` | mod-menu gate, config, patching, pump and HUD lifecycle |
| `Core/Patches.cs` | prefix on `ObjectBase.InsertEngageTask` |
| `Core/Coordinator.cs` | intercept, batching, `PrepareIntent`, `Schedule`, `PickAnchor` |
| `Core/Coordinator.Pending.cs` | deferred commit |
| `Core/Coordinator.Anchor.cs` | observation anchoring, anchor exit and re-election |
| `Core/Coordinator.Release.cs` | release gate and fire paths |
| `Core/Coordinator.Channels.cs` | channel reservations, budgets, revalidation, contention |
| `Core/Coordinator.Diagnostics.cs` | coordinator log lines |
| `Support/LauncherFacts.cs`, `LauncherProbe.cs` | launcher cadence, rounds, channels, per-launcher state |
| `Support/LaunchEnvelope.cs`, `SubmarineFacts.cs` | launch-envelope delay, minimum range, submarine state |
| `Support/DotsScanHardening.cs` | multiplayer crash shield |
| `Support/UnitNaming.cs`, `ShipAmmoKey.cs` | display names, (unit, ammo) key |
| `Diagnostics/LaunchDiagnostics*.cs` | flight tracker, launch expectations, tracing |
| `Diagnostics/EngagementBoard.cs` | per-target state for the HUD |
| `Diagnostics/SolveInputDump.cs` | corpus writer (`TraceFlightModel`) |
| `Diagnostics/CoordinatorProfiler.cs` | `Profiling` report |
| `Diagnostics/LiveTestRunner*.cs` | unattended test driver (live test build only) |
| `UI/Hud*.cs` | planner panel |
| `FlightModel/` | flight-time model submodule |

The live test runner only runs when `BepInEx/AutoTOT-livetest/plan.ini` exists. It loads the mission,
fires the plan's shots, writes a result and quits. See `tools/livetest/`.

## Multiplayer crash shield

In multiplayer, `RecreateWorldUsingTemp` re-runs the DOTS bootstrap after mods have loaded. Its
assembly scan calls `Assembly.GetName()`, which throws on a dynamic assembly with a bad culture string
and aborts the mission load. `DotsScanHardening` finds every `TypeManager.IsAssemblyReferencing*`
method (waiting for `Unity.Entities` to load if needed) and adds a finalizer that swallows that one
exception, so the assembly reads as "no entities". Anything else is re-thrown. If the target is not
found, the mod runs unshielded.

## State lifecycle

| State | Lives in | Cleared when |
|---|---|---|
| open batches | `_openBatches` | committed |
| pending commits | `_pending` | estimates in, deadline, mission end |
| armed strike | `_strikeBatch` | `ExecuteStrike` or `CancelStrike` |
| held orders and live anchors | `_scheduled` | released, ripple finalized, unit or target gone |
| engagement rows | `EngagementBoard` | target gone, idle past 8 s, mission end |
| tracker and expectations | `LaunchDiagnostics` | missile gone, expectation closed, mission end |
| flight and launcher caches | `FlightTime`, `LauncherFactsSource` | 0.5 s TTL, eviction, mission end |

`Coordinator.Reset()` clears all of it on mission exit.

## Design rule

The mod uses only the player's sensor track, the weapon's INI values, the game's own simulator, and
observed launch times of the player's own missiles. No runtime learning, no in-flight guidance, no
fitted constants.

## Diagnostic switches

| Switch | Answers |
|---|---|
| `VerboseLogging` | what the coordinator decided: commits, releases, anchor trace, crediting, residuals |
| `TraceFlightModel` | how a flight time was produced; about 90% of a traced log, two extra sims per round |
| `Profiling` | where the frame time goes |
| `VerifySolve` | whether threaded sims match the main thread |

`SHORTFALL`, the `anchored` summary and all warnings always print.
