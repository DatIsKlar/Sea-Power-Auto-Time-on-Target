# AutoTOT Architecture

How the mod turns several separate missile orders into one simultaneous impact.

## The pipeline

```
 player order (game UI)
      │
      ▼
 InsertEngageTask Harmony prefix ──(not interceptable)──► normal game launch
      │ (player missile order, valid weapon/target match)
      ▼
 Coordinator.TryIntercept ── order held, added to the target's open Batch
      │
      │  real-time debounce (GroupWindowSeconds) or hard cap (MaxCollectSeconds)
      ▼
 CommitBatch
      ├─ PrepareIntent: per order → release lead, grouped flag, reload waves
      ├─ pick ANCHOR = longest (flight time + release lead)
      └─ Schedule: shared impact time = now + that longest need
      │
      │  every frame (Coordinator.Tick)
      ▼
 UpdateAnchorTracking ── anchor's REAL launches observed; shared impact time
      │                   rewritten live (observation anchoring)
      ▼
 ReleaseDueLaunches ── per held shot: release when
      │                 timeLeft ≤ liveFlightTime + releaseLead + startupLead
      │                            + groupDelay + ½·simStep
      ▼
 Fire ── InsertEngageTask with Bypass=true (the mod's own call, not re-intercepted)
      │
      ▼
 LaunchDiagnostics ── observes airborne missiles, tallies launches vs. requested,
                      feeds the anchor's observed launch times
```

Three entry paths feed the same pipeline:

- **Automatic mode** (Alt+T). The Harmony prefix catches normal player orders and holds them in
  batches, one per target.
- **Planner panel** (Alt+G). `Coordinator.FireCoordinated` builds the same Intent and Schedule
  structures straight from the picked shots. It skips the collection window.
- **Armed strike** (Alt+H, or the panel's + TARGET / FIRE STRIKE). One batch that spans any number
  of targets and commits only when the player fires it. Both paths above feed it while it is armed.

Firing a strike does NOT disarm it. `ExecuteStrike` commits the batch and opens a new empty one, so
the next orders go into the next strike. Collection ends only on Alt+H, the panel's CLEAR, or a
mission `Reset`. If firing disarmed it, the next order would go to the game uncoordinated, and that
looks to the player like the mode switched itself off.

### Interceptability gates

The Harmony prefix calls `Coordinator.TryIntercept` (Coordinator.cs) on every `InsertEngageTask`.
It returns `true` (order held) only when all of these hold:

| Gate | Condition | Reason |
|---|---|---|
| 1 | `Enabled` and `Active` | Config switch and runtime toggle both on |
| 2 | Not `autoAttack` | Only player orders are coordinated |
| 3 | `unit.IsPlayerObject` | Friendly units only |
| 4 | Ammo is a missile (`ap._type == Ammunition.Type.Missile`) | Artillery, torpedoes etc. pass through |
| 5 | `DoesAmmoMatchTarget` | The weapon can engage this target class |

If any gate fails, it returns `false` and the original method runs unchanged.

A held order goes into `_openBatches[target]`, keyed by the target object. While a strike is armed
it goes into `_strikeBatch` instead, which has no key and no target of its own.

### Re-validation at fire time

`Fire` (Coordinator.Release.cs) checks that unit and target are still alive before it issues the
held launch. If either is gone, the order is dropped silently. This covers a shooter or target that
dies while the order waits.

## Batch collection and commit

### Collection window

Orders collect in `_openBatches` until one of two conditions commits the batch:

- **Debounce**: `(now - LastRealTime) >= DebounceSeconds` (0.75 s)
- **Hard cap**: `(now - FirstRealTime) >= MaxWindowSeconds` (6.0 s)

Both use `Time.unscaledTime`. The window keeps running during pause and ignores time compression.
The config keys are `GroupWindowSeconds` and `MaxCollectSeconds`.

The armed strike skips both. It is not in `_openBatches`, so the debounce sweep never sees it, and
it commits only on `ExecuteStrike`. That lets the player work through several formations and
targets at their own pace.

### The commit is deferred

A commit is split across two moments (`Core/Coordinator.Pending.cs`).

**On the frame the player fires**, it does everything that needs the main thread and nothing that
needs the flight model:

- `TryPrepareCommit`: revalidation, the guidance clamp, the stock check;
- `PrepareIntent` per order;
- one `FlightTime.RequestRefresh` per order, to queue its solve on the worker pool.

**Then** the orders wait in `_pending` until their estimates arrive. `PumpPendingCommits` runs once
per tick, right after `FlightTime.DrainCompleted`, and completes the commit as soon as they have.

Why: anchor selection needs one flight solve per order, about 2.5 ms each, and a strike can hold
hundreds of orders. Running them on the firing frame froze a 522-order strike for 1.3 s. Nothing
launches at commit, so the wait costs nothing. The shared impact time is taken from the clock when
the commit COMPLETES, and the release gate keeps re-estimating after that.

Each order is resolved by the first of these that works:

1. the estimate cache, where finished worker results land;
2. waiting, while a worker still holds the key (`FlightTime.IsQueued`);
3. a main-thread solve, for an order nothing else will answer (pool off, request declined, or
   result superseded). Capped at `PendingSolveBudgetMs` per frame.

Past `PendingDeadlineReal`, the rest are solved on the spot with a warning, so a commit always
completes.

Pending orders count toward `CommittedUnfired` (guidance channels) and `OutstandingRounds`
(magazine). They are committed for budget purposes. Leaving them out would let a second commit
spend the same channels.

For the same reason, `RevalidateCommit` does NOT re-run at completion. Its magazine pass reads
`OutstandingRounds`, which now includes the orders being completed. Only a liveness filter runs
there.

### Anchor selection

`CompletePending` calls `PickAnchor`. It reads each order's already-resolved
`Intent.CommitFlightEst`, so it does no simulation work. The anchor is the order with the strictly
largest total:

```
enroute = FlightTime.Estimate(unit, ammoId, target)
        + ReleaseLead
        + StartupLead
        + GroupDelay(unit, ammoId, target, ReleaseLead)
```

On a tie, the first order in `b.Items` wins. The base impact time is fixed when the commit
completes: `GameClock.SimNow() + maxEnroute`.

## Time model

The mod uses three time bases. Mixing them up is the most common source of subtle bugs.

| Time base | Source | Used for |
|---|---|---|
| Unscaled real time | `Time.unscaledTime` | Collection windows, TTL caches, mod-menu gate deadline |
| Simulation time | `GameClock.SimNow()` (beta: `GameTime.missionElapsedTime`; fallback: old `GameTime.time`) | Everything after commit: impact times, stalls, releases, LaunchTimes, board grace, expectation deadlines |
| Frame count | `Time.frameCount` | HUD row cache invalidation |

### Pause and time compression

**Pause.** Sim time stops, so `timeLeft` never shrinks and nothing releases. The `½·simStep`
look-ahead is zero because `simStep = 0`. The collection window runs on real time, so a batch can
still lock in during pause. It cannot release until sim time resumes.

**Time compression.** Sim time advances faster than frames. The `½·simStep` look-ahead offsets the
late bias of checking the flight time a fraction of a sim step before the missile launches.
`Mathf.Max(0f, ...)` guards against negative steps.

## Open-loop scheduling

The mod never guides missiles. It only decides WHEN each order goes to the game.

The shared impact time is fixed at commit, then refined by the anchor. Each held shot is released
against it using a fresh flight-time estimate every frame. Because the release test re-evaluates
`liveFlightTime` every tick, shooter and target motion during the wait is absorbed. The `½·simStep`
look-ahead covers motion during the release frame itself.

## Release lead: half-span vs full-span

A launcher ripples N rounds over `(N−1)·interval` seconds. The release lead is how long BEFORE the
coordinated impact that ripple must start (`Coordinator.PrepareIntent`):

| Salvo kind | Arrival shape | Lead |
|---|---|---|
| Independent (no missile group) | arrivals spread across the ripple | **half** the span, centring arrivals on the TOT |
| Grouped (`_maxGroupSize > 1`) | one combined impact at the ripple's **trailing edge** | **full** span |

Grouped salvos land near the trailing edge because `MissileGroup.AdjustMembersVelocities`
(MissileGroup.cs:106-141) clamps speeds by ±40%. The leader slows by up to 40% while stragglers
catch up, and the last trailer speeds up by up to 40%. The group hands off together once formed
(Missile.cs:839-842). The baseline is: **combined impact = last launch + that round's solo flight
time**.

### Group-drag correction: `groupDelay`

That baseline is too short. The leader flies at 0.6× stage speed for a real interval while the
ripple forms, so the GROUP is slower than the solo estimate. `FlightTime.GroupFormingDelay` adds a
range-aware **τ_form** term. It is computed per shot from the game's OWN shot speed profile
(`SimulateShotLinear`) and the observed launch span. There are no per-type constants.

```
P(t)      = cumulative distance from the sim speed profile
tauForm   = time when P(t) reaches 2.5·P(span)     (2.5 = 1/0.4, leader-0.6v vs straggler-1.0v closing)
groupDelay = max(0, 0.4·tauForm − span)            (0.4 = the −40% leader throttle)
```

The range dependence falls out of the profile:

- a flat profile gives `tauForm = 2.5·span`, so the delay is 0;
- at short range, a lofter has already dropped to slow final flight by `2.5·P(span)`, which
  stretches `tauForm` and gives a positive delay;
- at long range it is still in fast loft there, so the delay is about 0.

Validated in game on SS-N-19 to about ±2 s at mid and long range. `groupDelay` is 0 for
non-grouped ammo (`_maxGroupSize ≤ 1`), so independent salvos are never affected.

**Known limitation.** At close range the terminal seeker trips before the group finishes forming,
so the group hands off near the LEADING edge. The trailing-edge assumption then over-predicts, and
the salvo lands about 10 to 20 s early. It still converges. Only close-range ETAs are affected.

## Release formula

`ReleaseDueLaunches` (Coordinator.Release.cs) checks every scheduled item every tick:

```
timeLeft   = s.ImpactAtSim - simNow
flightNow  = FlightTime.Estimate(it.Unit, it.AmmoId, it.Target)
groupDelay = GroupDelay(it, it.ReleaseLead)

release when:
timeLeft <= flightNow + it.ReleaseLead + it.StartupLead + groupDelay + lookahead
```

Terms:

- **`flightNow`**: live flight-time estimate at the current geometry, refreshed every tick
  (cached 0.5 s real time per shooter, ammo and target).
- **`it.ReleaseLead`**: the ripple-centring lead (half span for independent, full span for grouped).
- **`it.StartupLead`**: a fixed offset paid once before round 1. See [StartupDelay](#startupdelay).
  It also includes `it.EnvelopeLead` for a submarine that must rise or an aircraft that must
  descend (`Coordinator.cs`, `PrepareIntent`).
- **`groupDelay`**: the group-drag term above (0 for independent salvos).
- **`lookahead`**: `0.5 * simStep`, where `simStep = simNow - _lastReleaseSimNow`. It is in sim
  time, so pause adds nothing. `Reset()` sets `_lastReleaseSimNow` to `-1f`, so the first tick after
  a reset has no look-ahead.

### Orders that cannot be held

An order marked `FireImmediately` skips the test and fires as soon as it is ready.

The release test assumes `timeLeft` falls faster than `flightNow`: time runs down at one second per
second while the flight estimate holds roughly still. That is true for a ship closing at 20 kn. It
is false for an aircraft flying at its own weapon's cruise speed. There both sides fall together and
the gate never opens.

So each order carries `Holdability = 1 - closingSpeed / effectiveWeaponSpeed`. The weapon speed
comes from the flight estimate over the current range, so loft and terminal phases are included.
Below 0.5 the order is not held.

- Ships measure about 0.97.
- An F/A-18A at 550 kn firing a 547 kn Harpoon measures about zero. When held anyway, its rounds
  arrived 66 s late from 30 nm. From 12 nm they never launched: the aircraft overflew the target,
  and the game refuses a shot at a contact behind it.

The anchor is NOT changed for such an order. The anchor must be the longest enroute, because every
follower is delayed to match it, and no follower can be delayed to an impact sooner than its own
flight. Forcing the closing aircraft to anchor put the ship beside it 161 s late at 30 nm and 277 s
late at 12 nm.

## Launcher facts

`LauncherFacts.Compute` (LauncherFacts.cs) derives cadence, ready rounds, reserve and reload timing
for one ship and ammo pair, from the game's own weapon parameters. It is the source of truth for
`ShotInterval`, `StartupDelay`, `ReloadGap`, `ReadyRounds`, `Reserve` and `PerContainer`.

### ShotInterval

Five stages:

1. **Base interval.** If `_salvoFireAmount > 1`, use `_salvoFireTime` (spacing within a salvo).
   Otherwise `60 / _fireRatePerMinute` if that is positive, else 0.
2. **Shared launch interval.** The game gates each launch on BOTH the fire-rate timer and a shared
   timer per `SystemName` (WeaponSystemLauncher.cs:633-642). If
   `ship._sharedLaunchIntervals[sysName] > interval`, use the shared value. Example: the Slava's
   SS-N-12 declares `SharedLaunchInterval=5`, shared across port and starboard launchers. Without
   this step the interval reads about 5× too fast.
3. **Hatch animation floor.** Only when `_salvoFireAmount <= 1` and the launcher has several
   containers (one hatch per tube). `hatch = MaxHatchOpenSeconds(launchers[0])`. If
   `hatch > interval && hatch < 60`, use `hatch`. Example: the Kirov's SS-N-19 (20 tubes, each its
   own container and hatch) declares no `FireRate`, `SharedLaunchInterval` or `SalvoFireTime`. Its
   real cadence is set by opening each hatch, and that time lives in the animation asset, not in a
   numeric field.
4. **Launcher-cycle floor.** A launcher pays its WHOLE state cycle for every round, `OnRailWarmup`
   included, not just the hatch. With one launcher, that cycle IS the cadence. With several, they
   cycle in parallel and give a round every `LauncherCycle / launcherCount`. Only when
   `_salvoFireAmount <= 1`, with the same 60 s ceiling. Examples:
   - Spruance `usn_rgm-109b`: one launcher, 6.20 s cycle (5.00 warm-up + 1.20 hatch). Without this
     floor it was modelled at 2.0 s against 6.8 s observed, arriving up to 16 s early.
   - Granit `wp_ss-n-19`: 3.00 s, the same as the hatch floor gives.
   - Type 055 `plan_hhq-9b`: unchanged, since 0.50 s over five launchers is below its declared
     1.00 s.
5. **Guard.** NaN, infinity or negative becomes 0.

Stages 3 and 4 only ever **raise** the interval. A launcher that declares real timing keeps it.

`MaxHatchOpenSeconds` walks `WeaponSystem._containers` → `WeaponContainer._openAnimation` →
`ObjectCodeAnimation._sequences` → each sequence's `_sequenceData` → last keyframe's `_time`. It
takes the max over all containers and sequences.

The anchor is chosen at commit, before any launch is seen, so selection relies on this a-priori
interval. The floors keep the right order leading. After the first launches, observation anchoring
(below) replaces the a-priori cadence with the measured one.

### StartupDelay

```
StartupDelay = PreLaunchDelay + ½·MaxReactiontime + Acquisition + LauncherCycle + ColdStart
```

It is paid ONCE before round 1, not between rounds. So it belongs in the release lead as a fixed
offset, not in `ShotInterval`.

- **`PreLaunchDelay`**: a fixed wait after the hatch opens (INI, default 0).
- **`MaxReactiontime`**: a random reaction delay, re-rolled per engage, uniform on
  `[0, MaxReactiontime]`. Only its expected value (half) can be planned for.
- **`Acquisition`**: `ReactionTime.Acquisition(unit, vwp)` where the branch has it. The public
  branch does not, and logs `reaction-gate: UNAVAILABLE`.
- **`LauncherCycle`**: `max(0, DeclaredOnRailWarmup) + HatchCycleSeconds`. The declared warm-up is
  keyed per ammo AND per launcher position, on `AmmunitionParameters._launcherPositions`, not on the
  launcher. The launcher clears `_onRail` after each launch, so this is paid before every round.
- **`ColdStart`**: one `_magazineReloadTime`, when a launcher that has not fired yet will run a
  reload before its first round. The rule depends on the game build
  (`LauncherProbe.LaunchersNeedColdStart`):
  - **0.9.3 and later:** the warm-up is free. A magazine-fed launcher that must load from the
    magazine runs a full reload first, unless one finished since its last load. The game exposes
    this as `NeedsReloadCycleBeforeFiring`, and its own AI takes the minimum over the ship's
    launchers. So the mod charges it only when EVERY launcher needs it.
  - **Before 0.9.3** (`WeaponSystemLauncher.cs:471` in 0.8.6): charged when
    `_hasWarmUp AND ammo._requiresWarmUp AND !IsHot AND !_perContainerReload AND !DM._disableWarmUp`.
    These flags keep the Spruance Sea Sparrow's 900 s and the Type 055 HQ-10's 600 s out: on those
    mounts `_magazineReloadTime` is a normal magazine reload and the warm-up never runs. Measured on
    a Chandler Mk26: 7.00 s predicted, 6.95 s observed `WarmingUp`.

  `IsHot` clears after 1800 s at rest and untasked (`WeaponSystem.cs:565`), so the term comes back.
  Both game members are reached by reflection, because Mono faults the whole calling method at JIT
  time on a missing member.

**Not charged:** `ChoosingContainer` (1.67 to 3.00 s) and `AligningLauncher` (1.33 s in all seven
observations). Both run on warm orders too, and nothing declared backs either. They leave about
4 s of late bias, on warm-up mounts only.

### ReloadGap

`ReloadGap = PerContainer ? 0 : _magazineReloadTime`. Per-container and VLS cells reload in
parallel, so there is no whole-launcher gap.

### Ready rounds and reserve

Summed across ALL launchers serving the ammo:

- **`ReadyRounds`**: `getLoadedAmmoCount(ammoId)`, the game's LOGICAL count of seated rounds. This
  includes SpawnWhenNeeded launchers, which keep spawned missile objects near 0 even when
  loaded, and any surplus over the slot count.
- **`Reserve`**: `getMagazineAmmoCount(ammoId)`, the rounds a reload would pull from.

Both are clamped to ≥ 0. `AvailableRounds = ReadyRounds + Reserve` when valid, else `int.MaxValue`
so callers do not clamp on missing data.

### Guidance channels

A weapon with radio-command mid-course correction (`_requiresGuidance`) holds one of its guiding
sensor's weapon channels for as long as it needs guidance. Rounds that can join a group share one.

The cap is the game's own. `WeaponSystemLauncher.cs:436-452` calls `hasFreeWeaponChannel()` in the
launch path, and `CheckForMissileGroup` skips that check. So grouped ammo is never capped and
ungrouped guided ammo is. Example: the Echo II's `Front_Door` radar declares `WeaponChannels=4`.
SS-N-3 declares no `GroupSize`, so an 8-round order only ever puts 4 up. SS-N-12 (`GroupSize=16`)
fires all 8 through the same radar.

### Game fields read

`LauncherFacts.Compute` uses: `GetWeaponSystemsForAmmunition`, `_vwp`, `_perContainerReload`,
`_salvoFireAmount`, `_salvoFireTime`, `_fireRatePerMinute`, `_systemName`, `_sharedLaunchIntervals`,
`_containers`, `_preLaunchDelay`, `_maxReactiontime`, `_magazineReloadTime`, `getLoadedAmmoCount`,
`getMagazineAmmoCount`, `_openAnimation`, `_sequences`, `_sequenceData`, `_time`.

Guidance and launch state, for submarine handling: `_associatedSensors`, `_weaponChannels`,
`_associatedWeapons`, `_engageState`, `_requiresGuidance`, `_maxGroupSize`, `_maxDepthUnity`,
`_minDepthUnity`, and on `Submarine`: `IsSubmerged`, `IsBelowPeriscopeDepth`, `_divingInProgress`,
`DesiredAltitude`, `SP._periscopeDepth`, `SP._maxDepthChangeUsingTanks`.

`EffectiveWeaponChannels` and `CanGuideAmmo` exist **only on beta**. They are reached by cached
reflection, falling back to `_weaponChannels` and "can guide". Binding them directly compiles but
throws on public. `_engageState` is compared by NAME for the same reason. Everything else is public
on both branches.

## Observation anchoring

Many launchers' real cadence comes from machinery no INI field declares: per-cell hatch animations,
engage-task reassignment. The Kirov's SS-N-19 fires about one round per 3.9 s while its INI fire
rate implies one per second. Once launches are seen, measuring the real cadence is easy. So:

1. **The anchor releases first.** It is the longest enroute including lead, chosen across the whole
   batch, not per target. A multi-target strike has one anchor and one shared impact.
2. **Launches are recorded.** `LaunchDiagnostics` sees each missile leave the rail
   (`WeaponBase._launchTime`) and appends the time to the anchor's `LaunchTimes`.
3. **The impact time is rewritten every tick.** `UpdateAnchorTracking` recomputes the shared impact
   time that every held order syncs to:

   ```
   interval  = (lastLaunch − firstLaunch) / (k−1)      once k ≥ 2 observed launches,
               else the INI interval (a-priori seed)
   lastRound = lastLaunch + interval·(n − k)            while the ripple is incomplete,
               else lastLaunch
   impact    = lastRound + liveKinematicEstimate − centering + groupDelay
               centering = releaseLead (independent) or 0 (grouped)
               groupDelay = the group-drag term above (0 for independent salvos)
   ```

4. **The ripple finalizes** when every round of wave 1 has launched (`k ≥ n`) or launches stall: no launch
   for `max(4×cadence, 30 s)`, or nothing at all for 120 s.

Held orders follow the running prediction. Their `ImpactAtSim` is overwritten every tick until the
ripple finalizes, so the unchanged release formula tracks reality.

### Losing the anchor

All of these go through `RetireAnchor`:

- lost **before releasing anything**: `PromoteAnchor` re-elects the longest-enroute survivor and
  keeps the impact time;
- released but **launched nothing**: the survivor takes over, with the impact retimed from now;
- lost **after launching**: the impact is locked where the ripple last put it.

### The no-launch hold

The 120 s figure is a floor, not a deadline. An order that has launched nothing is not stalled while
the shooter is visibly working:

- the launcher reports an engage state meaning a launch is under way
  (`LauncherFacts.IsPreparingToFire`); or
- a submarine below the weapon's launch depth has come shallower since the last 5 s sample.

`NoLaunchMaxHoldSim` (300 s) bounds both.

`LauncherTooLow` is **left out** of the preparing set on purpose. A submarine holding a
radio-command weapon it cannot guide sits in that state forever. The launcher raises the boat only to
the weapon's depth ceiling (`−_maxDepthUnity + 0.115`, so 75 ft for a 100 ft ceiling), but the
guidance radar is a mast that needs periscope depth, and nothing orders the boat shallower. Counting
that as progress would hang every such order for the full 300 s instead of reporting it.

When the hold expires with nothing launched, the engagement is **dropped** from `EngagementBoard`.
Leaving it would hold a predicted impact no missile will reach, and strand every co-shooter synced
to it.

### Followers wait for the anchor's first round

A held order does not release until the anchor has launched something. The anchor is the
longest-enroute shot, so a follower that goes first can only be early. Normally this changes
nothing. It matters when the anchor is a submarine whose ascent took longer than the estimate in
its `StartupLead`. `RippleDone` bounds the wait: a completed or abandoned anchor frees its
followers on the next tick.

### Prediction cache

`PredictAnchorImpact` is cached per anchor. The cache key is a `(k, interval)` struct, and entries
expire after **0.5 s of sim time** (`PredictCacheTtlSim`). Expiry re-runs the prediction so the live
flight estimate keeps tracking shooter and target motion between launches.

## Launch-envelope delay

`StartupLead` includes the time a shooter needs before it can fire at all
(`LaunchEnvelope.TimeToReady`). Both the enroute ranking and the release gate read it.

- **Surface ships**: 0.
- **Submerged submarines**: the ascent to the weapon's launch depth, plus the launcher's hatch
  cycle.
- **Aircraft**: the descent into the weapon's launch envelope. Aircraft CLIMB is not modelled: it is
  limited by a private `_dragPower`, so that case returns 0 and falls back to the launch-state hold.

Both integrators share one shape: a **limit**, a **proximity taper**, a **sine**, times **speed**.

- A submarine's limit is its ballast/dive-plane interlock; its taper is the shrinking depth error.
- An aircraft's limit is a descent-pitch parameter; its taper is `GetDesiredPitch`'s altitude-error
  term.

`LaunchEnvelope` dispatches on unit type, and the coordinator reads one number either way.

Measured accuracy: submarine ascent **1.4%** over 13 manoeuvres on three hulls. Aircraft descent
**5.2%** over 4 descents on two airframes.

### Submarine ascent

The ascent is **stepped through the game's own model** (`FlightModel/Simulation/SubmarineAscent.cs`),
not divided by an assumed rate. `Submarine.applyDepth` runs two mechanisms that never act together:

```
ballTgt  = clamp(targetDepth − depth, ±_maxDepthChangeUsingTanks)
ballast -> ballTgt at _ballastTankChangeRate per second
tgtPitch = normSpd · clamp(_maxPitchAngle·err, ±_maxPitchAngle·clamp01(2·depth))
pitch   -> tgtPitch at _pitchChangeRate per second
if (normSpd > 0.1 && |pitch| > 5)  ballast = 0                    ← the interlock
depth   += (ballast + vKnots·0.0076554087·sin(pitch))·dt
```

The forward translation applies the pitch term (`Submarine.cs:704`). `applyDepth` reads the
resulting `y` and adds only ballast. The two add up.

- **Below the interlock**, the boat is limited by `BallastTankChangeRate`: 0.00025 Unity units/s²,
  which is **0.055 ft/s²**. It needs 91 s to reach its own 5 ft/s cap.
- **Above it**, the boat climbs on its planes and can beat that cap.

Measured ascents of 1.7 and 4.9 ft/s on hulls with identical parameters are these two regimes, not
noise. The full model is in the flight model docs (§7.6).

**Why accuracy matters more for followers.** If the boat becomes the anchor, its estimate only has
to be big enough to release it first; its measured launch then rewrites the shared impact. If it is
a follower, nothing measures it, and the error lands directly on arrival time. The planner warns
whenever the delay is nonzero, because it is zero and exact only at launch depth. The `asc-sim` /
`asc-track` / `asc-residual` lines score the model, as `sim-track` / `track` / `gap` do for flight.

### Submarine launch-depth gate

A submarine must reach the weapon's launch depth before it can fire, and the game holds the
launcher silently until then:

```
WeaponSystemLauncher.cs:414-421
  if (DesiredAltitude.Value < -ap._maxDepthUnity + 0.1f)
      DesiredAltitude.Value = -ap._maxDepthUnity + 0.115f;   // order the ascent
  _engageState = EngageState.LauncherTooLow;
  if (position.y < -ap._maxDepthUnity && (ap._maxDepthUnity > 0f || isSubmerged()))
      return;                                                // no launch, no message
```

`_maxDepthUnity` is the weapon's launch-depth ceiling (ammo INI `Guidance/MaxDepth`,
`AmmunitionParameters.cs:1860`). The default for a missile is 100 ft, not 0. So the behaviour
depends on the weapon, not the boat:

- `MaxDepth > 0` (SS-N-12, SS-N-19: no INI key, so the 100 ft default): the boat rises to a shallow
  submerged depth and fires.
- `MaxDepth == 0` (SS-N-3, SS-N-3b: set explicitly): the second clause falls through to
  `isSubmerged()`, so the boat must surface completely first.

The same Echo II hull behaves differently with its early SS-N-3 fit than with the late SS-N-12 fit.
That is why this looks like an intermittent per-boat fault.

`SubmarineFacts.cs` reads this gate for diagnostics and changes no behaviour.
`EngageState.LauncherTooLow` is the game's own "not firing because I am too deep" signal.

## Reload waves

An order larger than the launcher's ready rounds fires in waves separated by reloads. This only
happens when a magazine reserve exists; launchers with every tube ready (the Slava) stay one wave.
The first wave carries the anchoring. Later waves arrive `waveGap = readyRounds·interval + reloadGap`
apart, shown separately in the ENGAGEMENTS overview.

## Flight-time estimates

The model is its own repository, [SeaPowerFlightModel](https://github.com/DatIsKlar/SeaPowerFlightModel),
compiled into AutoTOT from the `FlightModel/` submodule. Its documentation is
[`docs/model/`](https://github.com/DatIsKlar/SeaPowerFlightModel/blob/main/docs/model/00-index.md).
This section covers only what the scheduler uses.

`FlightTime.Estimate` runs a chain and returns the first valid result:

| Tier | Estimator | Where it runs |
|---|---|---|
| 1 | Step integrator (`FlightTime.IntegratedEndTime`): forward-Euler sim over the game's own thrust and drag helpers | beta only, primary |
| 2 | Game estimator (`AmmunitionParameters.MaxRangePrecise`, `iterations=0`, reflection) | both; primary on public, last resort on beta |
| 3 | Straight line at max speed | both; last resort |

On beta, the built-in `EstimateShot` is about 30 s off on lofting missiles, so the integrator leads
there. On public, the integrator turns itself off (`_simIsBeta`) and the game's `SimulateShotLinear`
sets the timing.

- A tier returns −1 to decline (missing reflection handle, stalled missile, out of range), and the
  next tier is asked.
- `0` means unknown, not an instant arrival. Callers treat anything at or below `MinValidSeconds`
  (0.01 s) as unavailable.
- Estimates are cached 0.5 s real time per `(UnitId, AmmoFile, TargetId)`, declined results
  included.
- The straight-line fallback has its own cache, so it is never reported as a kinematic result.
- `FlightTime.ClearCache()`, called from `Coordinator.Reset()`, clears all of them.

The **speed profile** behind the group-drag correction uses the same plumbing. `ComputeSpeedProfile`
calls the branch's shot simulator and records `(time, speed)` samples. If neither sim method
resolves, the profile is empty and `groupDelay` does nothing.

### Where the integrator runs

One simulation costs about 1.8 ms over roughly 4,300 steps. A synchronized salvo refreshing many
estimates at once could put 20 ms on one frame. So the integrator is split in two:

- **Setup** (`FlightTime.Integrator.cs`) reads everything from the live game: shooter and target
  transforms, target velocity, launcher rail orientation, and `_finalFlightPhaseAltUnity` (which the
  game rewrites every frame for each missile in flight). Main thread only.
- **Solve** (`FlightTime.Solve.cs`) is the step loop. It takes a `SolveInput` snapshot of 42 values
  and touches no Unity API. It is a pure function: the same input always gives the same float.

`EstimatorThreads` worker threads run Solve. The main thread queues a snapshot and keeps using its
previous estimate. `FlightTime.DrainCompleted`, called at the top of the tick, publishes finished
results into the cache. Only the main thread writes the cache. Commit and release read the same
values as before, just computed at a different time.

Two cases stay synchronous:

- An order with no estimate at all computes immediately, because the anchor releases almost as soon
  as it is scheduled.
- Verbose runs solve inline, since the loop writes `sim-track` lines and concurrent logging would
  interleave them.

`EstimatorThreads = 0` runs everything on the main thread. That is the rollback.

### Why a queue, not a parallel loop

The game already runs Unity `IJobParallelFor` batches and blocks on `Complete()`, so it keeps about
`cores - 1` job workers busy during the tick. A parallel loop would compete for the same cores, and
its speedup is limited by spare cores, which a slow machine does not have.

A queue takes the work off the frame whatever the core count. A slow machine just gets its answers a
few frames later. That delay (50 to 150 ms) is small next to the release staleness the path already
tolerates (0.09 s average). Workers run at below-normal priority so the game wins any contested core.

### Threading contract

Everything runs on the main thread except the step loop. `Pump.Update` calls `Coordinator.Tick` once
per frame.

**Main thread only:**

- `Time.unscaledTime`, which `TtlCache` reads on every `TryGet` and `Set`. That is why the caches
  are only written during `DrainCompleted`.
- Any `transform` access, and any read of game state the game changes per frame. All of it is in
  setup, which is what makes the snapshot a snapshot.
- `Bootstrap.Log`. BepInEx's `ManualLogSource` is not documented as thread-safe. The one exception
  is the worker's catch-all in `FlightTime.Async.cs`, which must report rather than die silently. A
  worker exception during a verbose run can interleave with main-thread lines.

**Safe anywhere:** plain `Mathf` and `Vector3` arithmetic. `GameMath`, `GameUnits` and
`TelemetryCadence` contain nothing else, on purpose, so the loop can share them.

Four rules keep the split to a single estimator:

1. Setup runs on the main thread. Workers run only the pure loop.
2. Only the main thread writes the cache, during `DrainCompleted`.
3. Workers touch no shared mod state.
4. `Solve` is deterministic over its input, so an async value equals the sync value bit for bit.
   The split changes **when** a value is computed, never **what**.

Refactoring passes leave the loop alone even where a shared helper would fit. Its per-step cost
(`us/1k steps` in the profiling line) is the figure tracked across builds.

**Worker lifecycle.** Workers start once from config and never stop. The threads are
`IsBackground`, so process exit is the only shutdown; stopping mid-mission would strand queued work.
A worker that throws logs and continues, since a dead worker would fill the queue and stall every
refresh.

**Harmony prefix.** It runs on whatever thread calls `InsertEngageTask`. Nothing in the codebase
shows that call happening off the main thread. The `[ThreadStatic] Bypass` flag in `Patches.cs` is
defensive: a flag set on one thread cannot leak into a call on another.

### Verification mode

`VerifySolve` solves every queued request again on the main thread and compares the bits. Solve is
deterministic, so the two must match. A difference means the snapshot did not carry some value
correctly, which is the only way the split can be wrong. 1,205 simulations across kinematic,
non-kinematic and waypoint rounds have been checked this way with no mismatch.

Checking inside the mod gives far more samples than comparing flights. A mission's ships run out of
missiles after one salvo, and most rounds are excluded as seeker switches, so a run gives one to
three flight comparisons. Verification gives one per queued simulation, several hundred per mission.
It doubles the sim work, so use it for correctness runs, never timing runs.

## Game-side launch limits

Three game behaviours decide whether an ordered salvo leaves the rails at all, and in what pattern:

- missile-group capacity shared between nearby shooters;
- beam-only launchers that steer to three degrees abeam, not to their declared arc;
- the physics time-scale cap above 10x compression.

Two of them drive planner warnings. All three are the first thing to check when a salvo arrives
short or spread out. They are described in [GAME-BEHAVIOUR.md](GAME-BEHAVIOUR.md), which also covers
why the second looks like an engine bug rather than a design choice.

## Launch observation and shortfall detection

`LaunchDiagnostics` has two subsystems on one tick:

- **Flight tracker.** Records each friendly missile the first time it is seen airborne, follows its
  distance to target, and reports flight time and final range once it is gone. It also forwards each
  anchor's observed launch times to its `Coordinator.Scheduled` entry.
- **Launch expectations.** Per coordinated order, how many missiles were requested and how many
  actually left the rail. This catches a ship that fires short while its sister fires the same order
  in full.

### Airborne missile discovery

`Tick(simNow)` runs every frame from `Coordinator.Tick`. It polls
`Singleton<ObjectsManager>.Instance._listOfAllWeapons`, the game's master weapon list, and keeps an
entry only if:

- it is not null or destroyed;
- `w._type == ObjectBase.ObjectType.Missile` and `w.IsPlayerObject`;
- `w.CurrentIntendedTargetObject` is set and not destroyed.

### Launch crediting

The first sighting of a friendly missile in `_listOfAllWeapons` is the detection event. The launch
time used is the game's own `WeaponBase._launchTime`, not when the mod noticed it.

`CreditLaunch` (LaunchDiagnostics.Expectations.cs) matches the missile to an open expectation: the
first one with `Launched < Requested` and the same `Unit`, `Target` and `AmmoFile` (the resolved
`_ammunitionFileName`). On a match it sets `Launched++` and `LastLaunchSim = w._launchTime`. If the
expectation is linked to a live anchor (`Linked != null && Linked.IsAnchor && !Linked.RippleDone`),
it appends `w._launchTime` to `Linked.LaunchTimes`.

The only other writer of `LaunchTimes` is `TryCreditLate`, which credits a round that left after its
order's window closed.

### Impact reporting

A missile counts as gone when `w == null || w.IsDestroyed || w._type != Missile`. For each:

- `flightTime = LastSeenTime - LaunchTime`. For a traced round (`TraceFlightModel`), if a collision
  cast from the last sighting finds the hit, the flight is measured to the hit instead
  (`flightEndImpact`).
- The outcome is `"ARRIVED"` if `LastDistM <= HitRangeM` (500 m), else `"ended"`. ARRIVED is not a
  confirmed hit: the round vanished while close, and it may have been shot down on final approach.
- On an arrival with `PredictedImpact >= 0f`, the line prints
  `residual = LaunchTime + measured flight - PredictedImpact`.

The predicted impact comes from `EngagementBoard.TryGetPredictedImpact` when the sample is created,
and is refreshed while the round flies. It survives target death, because the board row is pruned on
death.

### Expectation registration

`RegisterExpectation` runs from `Coordinator.Fire` after the order is issued:

```
ripple    = (shots - 1) * interval + Max(0, Waves - 1) * reload
waveTail  = (Waves - 1) * (AnchorShots * interval + reload)   when Waves > 1, else 0
DeadlineSim = GameClock.SimNow() + ripple + waveTail + ExpectationMarginSim (10 s)
```

`Linked` is set to the anchor's `Scheduled` entry, for anchors only.

### Adaptive deadline

A fixed deadline fired mid-ripple and reported false shortfalls, because a launcher's real cadence
(hatch cycles, task reassignment) is often far slower than its INI pace. So the deadline adapts.

`FinalizeExpectations` runs every tick. The measured cadence is `(last − first) / (count − 1)` from
the anchor's `LaunchTimes`, once count ≥ 2. The deadline is
`since + Max(4 * interval, 30 s) + WaveTailSim`, and it only ever moves later.

`since` is the first of these that exists:

1. the order's own `LastLaunchSim`, if it has launched anything;
2. the **ship's** last observed launch of that ammunition (`_shipLastLaunchSim`), updated on every
   sighting, including rounds that match no open order;
3. `RegisteredSim`, when the order was issued.

A shortfall answers "has the **ship** stopped launching", not "has this order started". A ship can
hold many engage tasks at once, and the game serves them through whatever launcher is free. An order
can sit queued for minutes while rounds still leave the rails. Keying the deadline to the order's own
first launch gave a one-shot order only 10 s, and reported the tail of a queue as short while it was
still being worked through.

`_shipLastLaunchSim` is keyed by instance id and ammo file, not by `ObjectBase`, so a destroyed
shooter cannot keep the entry alive.

**Shooter still working.** A shooter that has not started may be mid launch cycle or, for a
submarine, still rising. Both often outlast the window. An Oscar ordered up from 350 ft needed about
70 s of ascent, then over a minute opening 24 hatches, and was reported 0/24 short while doing
exactly what it was told. So the deadline is held while `ShooterStillWorking` returns true. The hold
is bounded from the order time, so a boat parked at a depth it will not leave still reports.

### Shortfall detection

At close-out, `done = Launched >= Requested`. If not done and `simNow < DeadlineSim`, keep waiting.
Otherwise:

- `Launched >= Requested`: log "order complete" (verbose only).
- target or shooter gone: log "order ended early" (verbose only).
- otherwise: always log the `SHORTFALL` warning, with ready, reserve and inventory counts.

The SHORTFALL detail line also says how long ago the ship last fired that ammunition. That tells a
stalled launcher from one still working through a queue.

`SHORTFALL`, `no arrival` and `launch tracking fault` always print. `launch-uncredited` is verbose
only.

### Seeker re-targeting

These missiles have their own active seeker and, unlike grouped rounds, do not split up. A round
sent at a ship deep in a formation locks onto whatever it sees first and hits a ship in front of the
one it was ordered at. `w.CurrentIntendedTargetObject` follows that switch. The order's assignment
does not.

So each `FlightSample` keeps both: `Target`, set at first sighting, and `CurrentTarget`, refreshed
every tick. When they differ at impact:

- the `impact` line is tagged `[RETARGETED -> <ship>]`. Otherwise "final range 4192 m" reads as a
  miss when the round actually killed something else.
- the `gap` line is **replaced** by `SKIPPED, seeker switched`. The flight time is to the ship the
  seeker chose, while `simEst` was for the assigned ship. The difference measures formation
  geometry, not the estimator, and is worth tens of seconds.

Both comparisons use `ReferenceEquals`. `UnityEngine.Object` overloads `==` so a destroyed object
equals null, and a sinking ship is exactly the case being detected.

## Engagement board and HUD

### Engagement board

`EngagementBoard` (EngagementBoard.cs) keeps one row per target, with a single prune path.

#### Row model

`Engagement` fields:

| Field | Type | Meaning |
|---|---|---|
| `FiredAtSim` | float, init −1 | sim time of the last release at this target (`GameClock.SimNow()`); −1 = held only |
| `ImpactSim` | float, init −1 | scheduled or anchor-tracked impact time; −1 = none |
| `ImpactSpread` | float | ± arrival spread in seconds; independent salvos only, 0 for grouped |
| `Waves` | int, init 1 | reload-separated waves |
| `WaveGap` | float | sim seconds between wave impacts |
| `StrikeId` | int | rows with the same id were scheduled as one strike; 0 = none |

Storage: `_byTarget`, a `Dictionary<ObjectBase, Engagement>`, filled lazily by `GetOrCreate`.

#### Snapshot model

`SalvoLine` is one HUD row: `Target`, `Queued` (shots still held), `InFlight` (friendly missiles in
flight at the target), `ImpactSim` (−1 if unknown), `ImpactSpread` (± s), `Waves` (1 = single wave),
`WaveGap`, `AnchorLaunched` (launches seen so far), `AnchorTotal` (>0 while an anchor's ripple is
tracked), `StrikeId`.

The scratch buffers `_salvoMap` and `_pruneScratch` are reused every call to avoid per-frame
allocation.

#### Write API

- `RecordScheduled(target, impactSim, impactSpread, waves, waveGap, strikeId)`: creates or
  overwrites the row. Called once per distinct target when a batch is scheduled. Arrival shape is per
  target; impact time and strike id are shared.
- `UpdateImpact(target, impactSim)`: rewrites `ImpactSim` only. Called every tick while an anchor
  ripple is live, once per target in the anchor's `BoardTargets`.
- `MarkFired(target)`: sets `FiredAtSim = GameClock.SimNow()`. Called from `Coordinator.Fire`.
- `Drop(target)`: removes the row only if the target never fired (`!HasFired`). Called from
  `Coordinator.DropImpactDataIfUnscheduled`.

#### Consolidation and prune

`CollectSalvos` builds the snapshot in three passes:

1. **Held and anchor pass** over `Coordinator.ScheduledItems`: add up `Queued` for unfired entries.
   For fired anchors with `!RippleDone`, set `AnchorLaunched` and `AnchorTotal`.
2. **In-flight pass** via `LaunchDiagnostics.ForEachInFlight`: count only coordinated targets
   (`HasFired(t)`). Otherwise any friendly missile at that contact would inflate the overview.
3. **Prune pass**: skip never-fired rows. `active = row in _salvoMap && (Queued > 0 || InFlight > 0)`.
   `inGrace = (now - FiredAtSim) < EngageGrace` (8 sim seconds). Prune if
   `target == null || target.IsDestroyed || (!active && !inGrace)`. Destroyed targets go at once,
   whatever their grace or activity.

### HUD

`Hud` (Hud.cs and partials) is an IMGUI planner panel. It is a `MonoBehaviour` on the same
`DontDestroyOnLoad` GameObject as `Pump`.

#### Data flow

`DrawWindowInner` calls `EngagementBoard.CollectSalvos(_salvos)` at the top, even while collapsed.
The snapshot rebuild and the board's prune run every HUD draw frame.

The panel shows:

- **Header**: chevron, title "TIME-ON-TARGET", engagement summary `"● {tgts} tgt / {rounds} msl"`,
  AUTO status.
- **Selection header**:
  - TARGET row: fogged label, or "click an enemy contact to set target";
  - SELECTED row: anchor name or "click one of your units", with "+ UNIT" and "+ FORMATION". Each
    reads "✓ HELD" when the roster already holds everything it would add
    (`Hud.FormationFullyHeld`);
  - SHOOTERS (n) roster line with CLEAR;
  - one status line with the pending action or the blocker (`Hud.DrawStatusLine`).
- **Missile rows**: per ship, per ammo: checkbox, ammo name, count, ETA, range, salvo stepper (–/+),
  and a reload warning if `WillNeedReload`. `SalvoStep()` reads the `Event.current` modifiers:
  Shift → ±10, Ctrl → ±5, else ±1. The result is clamped to `[1, r.Count]`, the launcher cell
  count. The steppers relabel ("–10" / "+10") while a modifier is held. The full key list is behind
  "? KEYS" in the title bar.
- **ENGAGEMENTS**: per target: fogged label, status (`"{Queued} queued"`, `"{InFlight} in flight"`,
  `"anchoring {AnchorLaunched}/{AnchorTotal}"`), and an arrival countdown (multi-wave, or single wave
  with ± spread).
- **Fire buttons**: one primary button, "FIRE STRIKE" when anything is staged and "FIRE THIS TARGET"
  otherwise. The row below holds "+ TARGET", the demoted "FIRE THIS TARGET", and the outlined
  "FIRE NOW (no sync)" (uncoordinated).

#### Fog-of-war-correct labels

`FoggedLabel` uses the same source the game uses to display contacts:
`Globals._playerTaskforce?.PlottingTable?.VehicleForObject(o)`.

- Not on the player's plot: "Unknown contact" (reveals nothing).
- Classified (`v.Class.HasValue`): the real name.
- Unclassified: `"Contact {v.Id}"`, plus `" — " + v.IncomingSignalInfo()` when `v.HasSignalInfo()`.

#### Mouse capture

`UpdateMouseCapture` (Hud.Mouse.cs) sets `MouseControlState._isMouseOverUIWindow` through reflection.
That avoids the setter's per-frame `FindObjectsByType`. The latch uses the previous frame's hover and
also covers a cursor that arrives with no hover frame.

Resizing uses raw `Input`, not IMGUI drag events. IMGUI stops sending drag events once a fast cursor
leaves the window rect.

#### DPI scaling

IMGUI draws in raw screen pixels and ignores DPI, so the panel was tiny at 4K. `EffectiveScale()`
(Hud.cs) is the single source:

1. `Bootstrap.UiScale` (config `UIScale`); `0` means auto, which is `Screen.height / 1280`;
2. times `Bootstrap.UiScaleMultiplier` (config `UIScaleMultiplier`, which the footer's Scale –/+
   writes through `Bootstrap.SetUiScaleMultiplier`);
3. clamped to 0.5–4×.

`OnGUI` wraps `GUI.Window` in `GUI.matrix = Matrix4x4.TRS(…scale…)`. Its clamps and first-paint
placement work in scaled GUI space (`Screen.width/s`, `Screen.height/s`). On a scale change, the
window's x and y are multiplied by `_lastScale / s` so the top-left corner stays put.

**Gotcha:** the two Update-path handlers in Hud.Mouse.cs read raw `Input.mousePosition` but compare
against `_win`, which is in scaled GUI space. Both must divide the converted point by `s`, or hover
and resize hit-testing is offset.

Alt+G toggles `_visible`. That is a full hide, separate from `_open` (collapse to tab). While hidden,
`OnGUI` returns early and Update releases the over-UI capture (`SetOverUi(false)`).

#### Style policy

Scrollbar styles are set only around the panel's own scroll view and then restored. They are never
written to the global `GUI.skin`, which the BepInEx console and other IMGUI mods share. The palette
is sampled from the game's own panels (Hud.Styles.cs).

## Bootstrap and lifecycle

### AnchorChain entry

`AnchorChainEntry` is the `[ACPlugin]` entry point. The loader finds the class by that attribute and
calls `TriggerEntryPoint` when the mod is enabled. It only calls `Bootstrap.InitIfEnabled()` inside a
try/catch, logging any exception.

### Mod-menu gate

`InitIfEnabled` calls `ModMenuEnabled()`, which has three outcomes:

- `false`: logs "AutoTOT is present but not enabled in the Mods menu, so it is standing down." and
  returns.
- `true`: calls `Init()`.
- `null` (state not readable yet): creates a `DontDestroyOnLoad` `GameObject("AutoTOTModGate")` with
  a `ModMenuGate` component.

`ModMenuGate` polls `ModMenuEnabled()` in `Update`:

- still `null`, before the 120 s deadline (`GateDeadlineSeconds`): wait;
- `false`: log and destroy itself without `Init`;
- `true`: call `Init()`;
- still `null` at the deadline: warn "Mod menu state still unreadable at deadline; loading anyway."
  and call `Init()`.

`ModMenuEnabled` finds the mod's own folder from the assembly location and walks the
`SearchDirectory` entries. It matches full paths with trailing slashes trimmed,
`OrdinalIgnoreCase`, and returns `sd.IsChecked`. If its own folder is not listed (for example, run
from BepInEx/plugins), it returns `true`: it cannot tell where it lives, so it does not block.

### Init ordering

`Init` runs once, guarded by `_initialized`:

1. `LoadConfig()`.
2. Unity exception forwarding: subscribe to `Application.logMessageReceived`. Only
   `LogType.Exception` is relayed, as `Log.LogError`.
3. `Harmony = new Harmony(Guid)`.
4. Patch-target probe: `AccessTools.Method(typeof(ObjectBase), nameof(ObjectBase.InsertEngageTask))`.
   If null, log "patch target ObjectBase.InsertEngageTask NOT found. The game version may be
   incompatible, and patching will likely fail."
5. `Harmony.PatchAll(typeof(Bootstrap).Assembly)` in a try/catch.
6. `DotsScanHardening.Install(Harmony)`. This is an explicit install, not PatchAll, because the
   target differs between Entities versions and `Unity.Entities.dll` may not be loaded yet.
7. `LogAssembliesThatFailGetName()`, a diagnostic sweep.
8. Pump GameObject: `new GameObject("AutoTOTPump")`, `DontDestroyOnLoad`, `AddComponent<Pump>()`,
   `AddComponent<Hud>()`, and in the live test build only `AddComponent<LiveTestRunner>()`.
9. Final log: `"Auto Time-on-Target v{Version} loaded (Enabled=..., Armed=..., Unity=..., flight model {commit})."`

### Config

The file is `Path.Combine(Paths.ConfigPath, Guid + ".cfg")`, which is
`BepInEx/config/com.seapowermods.autotot.cfg`.

| Section | Key | Type | Default | Range | Read |
|---|---|---|---|---|---|
| General | Enabled | bool | true | - | game start |
| General | AutoModeOnStart | bool | false | - | game start |
| Interface | ShowIndicator | bool | true | - | live |
| Interface | ToggleModifier | KeyCode | LeftAlt | - | live |
| Interface | ToggleKey | KeyCode | T | - | live |
| Interface | OpenPanelKey | KeyCode | G | - | live |
| Interface | StrikeArmKey | KeyCode | H | - | live |
| Interface | FireStrikeKey | KeyCode | F | - | live |
| Interface | UIScale | float | 0 | 0–4.0; 0 = auto by screen height | live |
| Interface | UIScaleMultiplier | float | 1.0 | 0.5–2.0, trim on top of UIScale | live |
| Timing | GroupWindowSeconds | float | 0.75 | 0.05–5.0 | live |
| Timing | MaxCollectSeconds | float | 6.0 | 0.25–20.0 | live |
| Debug | VerboseLogging | bool | false | - | live |
| Debug | TraceFlightModel | bool | false | - | live |
| Debug | Profiling | bool | false | - | live |
| Debug | VerifySolve | bool | false | - | live |
| Performance | EstimatorThreads | int | -1 | -1 = auto, 0 = main thread only, else clamped to the core count | game start |

`ApplyConfig` pushes live values into `Coordinator` fields and HUD statics. One `SettingChanged`
subscription on the file re-runs it on any change.

The three game-start keys are read once in `LoadConfig` and never re-applied, on purpose:

- `Enabled` is the master switch and must not change under scheduled work;
- `AutoModeOnStart` only seeds the runtime toggle;
- restarting the estimator pool would strand queued work.

### Pump mechanism

`Pump` is a `MonoBehaviour` that drives the coordinator once per frame. `Update`:

- `inMission = Globals._mainGameViewModel != null`.
- **Mission exit** has a 0.5 s debounce (`ExitDebounceSeconds`). A menu or pause briefly nulls the
  view model while the mission keeps running, and resetting then would discard rounds in flight.
  `Coordinator.Reset()` runs only after the mission has been gone for the debounce. It has its own
  try/catch, so a reset that throws is logged once, not retried every frame.
- **Clock going backwards.** In a mission, if the mission clock jumps back by more than 1 s with no
  reset in between, a new mission started without the exit being seen. The Pump warns and resets the
  coordinator right there.
- With `Enabled` off, the Pump does not tick the coordinator.
- `Coordinator.Tick()` runs in a try/catch. A new exception message is logged in full. A repeat is
  restated every 30 s real time with a count.

Inside the tick, the pending, commit and anchor stages each have their own try/catch, and so does
each order in `ReleaseDueLaunches`. One fault that repeats every tick cannot stop the others from
releasing. A commit that throws part way is dropped, not retried. The orders it leaves neither
scheduled nor pending are named in an ERROR line, since the game will not fire them on its own.

## File map

Sources are in four folders: `Core/` (pipeline and lifecycle), `UI/` (planner panel), `Diagnostics/`
(launch observation and profiling), `Support/` (shared helpers). The flight-time model is the
`FlightModel/` submodule; its rows are paths inside it.

| File | Responsibility |
|---|---|
| `Core/AnchorChainEntry.cs` | AnchorChain entry point (`[ACPlugin]`) |
| `Core/Bootstrap.cs` | Mod-menu gate, config, Harmony patching and DOTS shield install, pump and HUD lifecycle, Unity exception forwarding |
| `Core/Patches.cs` | Harmony prefix on `ObjectBase.InsertEngageTask` (`[ThreadStatic]` `Bypass` flag) |
| `Core/Coordinator.cs` | The pipeline: entry (`TryIntercept`, `Tick`, `Reset`), batching, commit checks, `PrepareIntent`, `Schedule`, `PickAnchor`, nested types |
| `Core/Coordinator.Pending.cs` | The deferred commit: queue the estimates, resolve them off the firing frame, then elect the anchor and schedule |
| `Core/Coordinator.Anchor.cs` | Observation anchoring: impact prediction, launch-state snapshot, shooter-progress sampling, ripple finalize, the one anchor exit (`RetireAnchor`) and re-election |
| `Core/Coordinator.Release.cs` | Release: due-time check, flight-estimate resolution, envelope refresh, fire paths |
| `Core/Coordinator.Channels.cs` | How many rounds a commit may order: guidance-channel reservations, channel and magazine budgets, commit revalidation, contention warning |
| `Core/Coordinator.Diagnostics.cs` | The coordinator's log lines and their text helpers |
| `FlightModel/Simulation/FlightTime.cs` | Flight-time API: tier chain, TTL caches, straight-line fallback, speed profile and group-forming delay |
| `FlightModel/Simulation/FlightTime.Integrator.cs` | Step integrator (tier 1, beta): the setup half that reads game state, plus phase diagnostics |
| `FlightModel/Simulation/FlightTime.Solve.cs` | The integration loop, as a pure function of a snapshot |
| `FlightModel/Simulation/FlightTime.Waypoints.cs` | A non-kinematic round's waypoint route and look-ahead point, as pure functions |
| `FlightModel/Simulation/FlightTime.Lead.cs` | Port of the game's lead intercept point, so the model aims where the round aims |
| `FlightModel/Simulation/FlightTime.Async.cs` | Worker pool, result drain, solve self-check |
| `FlightModel/Simulation/FlightTime.Reflection.cs` | Branch detection, reflection lookup, typed delegates for per-step thrust and drag |
| `FlightModel/Simulation/FlightTime.Stats.cs` | Estimator cost counters: sims, steps, setup vs loop time, which tier answered |
| `FlightModel/Simulation/SubmarineAscent.cs`, `FlightModel/Simulation/AircraftDescent.cs` | Time for a submarine to rise, or an aircraft to descend, into its launch envelope |
| `FlightModel/Support/GameClock.cs` | Sim clock and launch timestamps that work on both branches (float vs double) |
| `FlightModel/Support/GameUnits.cs` | Unit conversions (Unity units ↔ metres, nm, knots, feet) |
| `FlightModel/Support/GameMath.cs` | Flattening and elevation helpers for the setup paths. Worker-safe |
| `FlightModel/Support/ModLog.cs` | The two exception-report shapes (`Warn`, `VerboseWarn`) |
| `Support/UnitNaming.cs` | The display-name helper, safe against destroyed objects |
| `Support/ShipAmmoKey.cs` | The (unit, ammunition) dictionary key for per-frame paths |
| `Support/LauncherFacts.cs` | Launcher cadence, ready rounds, reserve, guidance channels, TTL cache, reload-wave helpers |
| `Support/LauncherProbe.cs` | Live launcher state (engage state, on rail, usable, cold start) |
| `Support/LaunchEnvelope.cs`, `Support/SubmarineFacts.cs` | Launch-envelope delay for submarines and aircraft, and the submarine state it reads |
| `FlightModel/Support/TtlCache.cs` | Small real-time TTL cache used by FlightTime and LauncherFacts |
| `Support/DotsScanHardening.cs` | Multiplayer mission-load crash shield for the DOTS assembly scan |
| `Diagnostics/LaunchDiagnostics.cs` | Flight tracker: per-missile records, weapon-list scan, retirement and impact reports |
| `Diagnostics/LaunchDiagnostics.Expectations.cs` | Launch expectations: crediting, late crediting, shortfall detection; feeds anchor launch times |
| `Diagnostics/LaunchDiagnostics.Tracing.cs` | Per-missile and per-launcher tracing behind the diagnostic switches |
| `Diagnostics/SolveInputDump.cs` | Research corpus writer: solver input and flight result per traced round |
| `Diagnostics/EngagementBoard.cs` | Per-target engagement state for the HUD, one row per target |
| `FlightModel/Diagnostics/TelemetryCadence.cs` | Sampling times shared by the `sim-track` and `track` traces, so the two stay comparable |
| `Diagnostics/CoordinatorProfiler.cs` | Per-frame timing: stage timers, counters, frame share, the 60-frame report |
| `Diagnostics/LiveTestRunner.cs`, `Diagnostics/LiveTestRunner.Plan.cs` | Unattended in-game test driver (live test build only, see below) |
| `UI/Hud.cs` (+ `.Rows` `.Render` `.Actions` `.Labels` `.Mouse` `.Styles`) | IMGUI planner panel: lifecycle and layout, row data, drawing, strike actions, labels, pointer capture, styles |

**Live test runner.** It does nothing unless `BepInEx/AutoTOT-livetest/plan.ini` exists, which it
consumes at startup. It then walks the game from the main menu into a mission, fires the listed shots
through the coordinator, waits for every round to retire, writes a result and quits. Nothing is
clicked: each step calls the method the game's own button calls. Driver and plan format are in
`tools/livetest/`. It is compiled only into the live test build (`-p:LiveTest=true`, defining
`LIVETEST`). The Workshop build leaves it out, along with the panel hooks it calls
(`Hud.StagePanelFor`, `StagePanelForShots`, `PressFireThisTarget`) and
`LaunchDiagnostics.AnyCoordinatedInFlight`.

## Multiplayer crash shield: `DotsScanHardening`

A defensive Harmony shield for a base-game crash, separate from the TOT pipeline.

### The crash

On the multiplayer mission-load path, `PlottingTableSerializer.RecreateWorldUsingTemp` re-runs the
DOTS bootstrap (`DefaultWorldInitialization.Initialize`). That scans every AppDomain assembly through
a `Unity.Entities.TypeManager.IsAssemblyReferencing*` filter, which calls `Assembly.GetName()`. An
assembly with an unreadable name, such as a mod's dynamic assembly with a bad culture string, makes
that throw. The throw aborts the `LoadMission` coroutine.

It only happens in multiplayer, because only `RecreateWorldUsingTemp` re-runs the bootstrap after
mods (and their MonoMod/Harmony dynamic assemblies) have loaded. The boot-time scan is clean.

### The shield

The filter's signature differs between Entities versions, and `Unity.Entities.dll` may not be loaded
when the mod starts. So the target is discovered, not named:

1. Resolve `Unity.Entities.TypeManager` (`AccessTools.TypeByName`). If the assembly is not loaded,
   try `Assembly.Load("Unity.Entities")`. If that fails, register an `AppDomain.AssemblyLoad` hook
   and install the moment it loads.
2. Patch every static `IsAssemblyReferencing*(Assembly, ...)` method. Older builds have
   `IsAssemblyReferencingEntities(Assembly)`. The Unity 6 build also has
   `IsAssemblyReferencingEntitiesOrUnityEngine(Assembly, out bool, out bool)`.
3. Each gets a finalizer that swallows the throw. The result and outputs stay at their defaults
   ("does not reference entities"), so the scan skips that assembly and loading continues. The throw
   is logged once.

Returning "does not reference entities" is correct: an assembly the scan cannot name cannot be one it
needs ECS types from.

The `AssemblyLoad` handler must never throw, since an exception would leak into whatever game code
triggered the load. An assembly whose own name throws cannot be `Unity.Entities`.

A missing target logs a warning and the mod runs unshielded. The TOT pipeline never depends on it.

## State lifecycle

| State | Lives in | Cleared when |
|---|---|---|
| Open batches | `Coordinator._openBatches` | committed (debounce or cap) |
| Commits awaiting estimates | `Coordinator._pending` | every order estimated, the deadline, or mission end |
| Armed strike | `Coordinator._strikeBatch` | committed by `ExecuteStrike`, or discarded by `CancelStrike` |
| Held and fired-anchor entries | `Coordinator._scheduled` | released (non-anchor), ripple finalized (anchor), unit or target destroyed |
| Per-target engagement rows | `EngagementBoard` | target destroyed; fired and idle past the 8 s grace; dropped held target; mission end |
| Flight tracker and expectations | `LaunchDiagnostics` | missile gone or expectation finalized; mission end |
| Flight-time and launcher caches | `FlightTime`, `LauncherFactsSource` | TTL (0.5 s), capacity eviction, mission end |

`Coordinator.Reset()` runs on mission exit (detected by `Bootstrap.Pump`) and clears all of the
above. The HUD's per-frame row caches reset every frame. Its checked rows, salvo sizes and staged
strike drop dead ships every 300 frames, from `Update`, so this runs even with the panel collapsed or
hidden.

### Tunables and constants

| Constant | Value | Location | Meaning |
|---|---|---|---|
| `DebounceSeconds` | 0.75 s | Coordinator.cs | Real-time quiet gap before a batch locks in |
| `MaxWindowSeconds` | 6.0 s | Coordinator.cs | Real-time cap on an open batch |
| `LookaheadFraction` | 0.5 | Coordinator.cs | Release look-ahead as a fraction of one sim step |
| `StallCadenceMultiplier` | 4 | Coordinator.cs | Cadence multiplier for stall detection |
| `StallMinWindowSim` | 30 s | Coordinator.cs | Floor (sim s) for the stall window |
| `NoLaunchStallSim` | 120 s | Coordinator.cs | Stall timeout for a fired order with zero launches (sim s) |
| `PlannerTaskPriority` | 1000 | Coordinator.cs | Task priority for planner orders |
| `EngageGrace` | 8 s | EngagementBoard.cs | Sim seconds a fired target's row stays listed after going idle |
| `ExpectationMarginSim` | 10 s | LaunchDiagnostics.cs | Slack beyond the computed ripple time in the expectation deadline |
| `HitRangeM` | 500 m | LaunchDiagnostics.cs | Vanishing closer than this to the target is reported ARRIVED. This is proximity, not a confirmed hit |
| `CacheTtlSeconds` | 0.5 s | FlightTime.cs, LauncherFacts.cs | Flight estimate and launcher facts cache TTL (real time) |
| `TtlCache` default capacity | 512 | TtlCache.cs | Soft cap; purge expired first, else wipe |
| `GateDeadlineSeconds` | 120 s | Bootstrap.cs | Mod-menu read deadline; load anyway after it |
| `MinValidSeconds` | 0.01 s | FlightTime.cs | Below this an estimate is "unavailable" |
| `FallbackShotInterval` | 1 s | LauncherFacts.cs | Seed cadence when launcher facts are invalid (the game's 60 rds/min default) |

## Grounding principle

A design rule for all pipeline work. The mod uses ONLY:

- the player's sensor track of the target;
- the weapon's declared performance (INI);
- the game's own kinematic simulator;
- observation of the PLAYER'S OWN launch timing.

It does NOT learn per-type speeds at runtime, read its own missiles' in-flight positions for
guidance, use closure-rate feedback, or apply fitted constants. The
[model documentation](https://github.com/DatIsKlar/SeaPowerFlightModel/blob/main/docs/model/00-index.md)
applies the same rule to the flight-time model.

## Diagnostic gates

Four switches in the `Debug` config section, all off by default. `Profiling` is the timing report.
`VerifySolve` checks the threaded solver against the main thread. The other two cover most reports:

**`VerboseLogging`** answers *what did the coordinator decide, and why*: commit and release lines,
dispatch, the anchor trace and its finalization, launch crediting, envelope and launcher state, and
the per-round impact residual. Turn it on for a timing or coordination problem. Its output is small
enough to read.

**`TraceFlightModel`** answers *how was that flight time produced*: the integrator's step trace
(`sim-track`), per-missile telemetry (`track`), launch geometry (`launch-rail`, `sim-launch`), stage
changes (`stage-obs`, `stage-model`, `int-phases`) and the estimate-versus-actual `gap`. Use it when
a flight time looks wrong.

It is separate because it swamps everything else: in a traced session it is about 90% of the log. It
also costs real work, running two extra flight sims per round just to print a comparison.

`SHORTFALL`, the `anchored` summary and the warnings always print, because those are the lines users
send in. `launch-uncredited` is the exception; only `VerboseLogging` prints it.
