# Live test plans

One `[section]` per game launch. The driver splits a multi-section file and runs the sections back
to back, one process each.

The runner only exists in the live test build. Build it with `dotnet build -c Release -p:LiveTest=true`
and install `bin/LiveTest/AutoTOT.dll` first (the driver refuses to start on a Workshop build).
Install the normal build again afterwards.

Keys: `Mission`, `Compression`, `WaitForContactSec`, `TimeoutSec`, and `ShotN` lines of the form
`Shooter > Target | ammo | salvo`. Shooter and target are mission-ini section keys such as
`Taskforce1Vessel2`. Ammo `*` picks the first missile aboard that matches the target and is inside
the launch band. If any shot cannot be resolved, the whole run is rejected at once. That is on
purpose: a plan is a deterministic test, not an exploration.

`Compression=10` is the physics cap. Above it the game enlarges the integration step, and the
offline lab excludes those rounds from scoring. The game caps compression at 20x with missiles in
flight, and the physics tick is 60 Hz, or 30 Hz under load. The result file records each round's
observed compression and flown step.

The four standing scenarios:

| Plan | Mission | What it covers |
|---|---|---|
| `slava-ssn.ini` | test tot slava | Soviet SS-N family, grouped missiles, long range |
| `mixed-kinematic-hypersonic.ini` | teest | two shooters, one kinematic and one hypersonic weapon |
| `multi-domain.ini` | test aa | multi-target strike from ships and a submarine |
| `big-strike-fps.ini` | test sandro fps | many shooters at once, performance under a large commit |
| `mixed-strike-follower-release.ini` | test tot slava 4 merchants | a Kirov SS-N-19 anchor and a Slava SS-N-12 follower at one target, through the planner panel. Fly it after every game update (a removed game field once stopped launch crediting, and the follower never released). Pass: 22 launches and no `coordinator tick error` |
| `yj20-steady-step.ini` | autotot yj20 loft / 65nm / 200nm | one weapon at three ranges from one launcher, six rounds each. The only same-geometry repeat test: a repeat run draws the same motor rolls, so two runs of a section are an exact A/B |

## Instrumentation, per section

`VerboseLogging` is always on, because the runner detects "done" from launch expectations that only
that gate registers. The rest are plan keys, so each scenario turns on what it needs.

| Key | Default | What it adds |
|---|---|---|
| `PanelHoldSec` | 0 | Stage the planner from the first shot line and hold it on screen this many seconds INSTEAD of firing, so a screenshot can check a label the runner cannot read. Nothing fires and nothing is captured. The shot still passes the arm checks, so the row is real. Capture with `spectacle -b -n -f -o <file>`. Truncate `BepInEx/LogOutput.log` before launching, or a waiter matches the previous run's marker. |
| `PanelFire` | false | Fire through the planner instead of the coordinator. Stages every shot line with the first shooter's whole formation rostered (as + FORMATION does), keeps the panel on screen from contact on, then presses FIRE THIS TARGET through the button's own enable test and `FireSelected`. If the button would be disabled, the run fails with the reason. All shot lines must name one target. `PanelHoldSec` wins if both are set. |
| `FireNow` | false | Send each shot line as a direct order through `Coordinator.FireNow` (the panel's FIRE NOW path, without its range filter). Nothing is coordinated or held. Direct orders register no launch expectation, so Watch becomes an observation window that ends as DONE after `TimeoutSec` of sim time. Read the game's event log for the result. |
| `AllowInsideMinRange` | false | Accept shot lines inside the weapon's minimum launch range, so a plan can create the order the game turns to unmask and then never launches. Use with `FireNow`, since the coordinator refuses such orders. |
| `ManualAtInbound<N>` | none | `Shooter | ammo | salvo`. Once a missile threatens that ship (`ObjectBase.ThreateningMissile`) and is inside the SAM's range, issue the order the way the game's attack order does: `InsertEngageTask` with `autoAttack` false and `GetEngagePriority`, without the coordinator's bypass. The mod's Harmony prefix then sees a player order. Each line fires once and is noted in the result. With `CFG_OVERRIDE="AutoModeOnStart=true"` it shows whether AUTO collects manual orders. |
| `TraceFlightModel` | true | Flight-model internals: gap line, per-missile track, stage changes, launch geometry, guard frames. About ten times the log volume, plus extra sims per round. Turn it OFF for performance runs. |
| `Profiling` | false | Per-frame timing every 60 frames. |
| `VerifySolve` | false | Re-runs every threaded simulation on the main thread and warns if the answers differ. Doubles simulation work. |

Three settings are read once at mod startup and cannot change inside a run: `Enabled`,
`AutoModeOnStart` and `EstimatorThreads`. The driver can edit the config file for those, and always
restores the original afterwards:

```
CFG_OVERRIDE="EstimatorThreads=0" tools/livetest/run.sh plans/big-strike-fps.ini
```

## What each run collects

`tools/livetest/runs/<timestamp>-<section>/` holds:

- `LogOutput.log`: the whole BepInEx log, carriage returns stripped. The game overwrites it on
  every launch, so do not start the game by hand before reading the run folder.
- `<section>.result`: the runner's summary. Status, gates, compression, and one `round=` line per
  round with outcome, final range, flight, predicted impact, residual, estimator gap, retarget flag,
  observed compression, flown physics step and corpus key.
- `solve/`: the `.solveinput` and `.result` pair for each dumped round.
  - The input is the complete solver state: every ammunition parameter, derived model state, launch
    attitude, waypoint legs, altitude nodes, target position and velocity. It replays offline in the
    flight model repo's `tools/lab`.
  - The result holds the flown outcome; the altitude, flight and guard time series; timestamped stage
    changes; and the game build the round flew on.
- `driver.txt`: section name, status, process id and wall time.

## The corpus

Every automated run imports its captures into the flight model repository's checked-in corpus,
`tools/lab/corpus/`, and rebuilds `index.csv`. The repository is `../SeaPowerFlightModel` next to
AutoTOT; set `FLIGHT_MODEL_DIR` for another checkout. A round flown today can then score a model
change tomorrow without launching the game. Import is keyed on the round id and skips duplicates, so
re-running a plan is safe. `IMPORT=0` skips it.

Rounds that never landed are imported too, with `Arrived=false` and the final range. The index
carries `arrived`, `retargeted`, `minCompression`, `maxCompression` and `flownStep`, so scoring can
filter them instead of losing them.

```
# from SeaPowerFlightModel/
tools/lab/bin/Release/net8.0/autotot-lab score tools/lab/corpus   # replay and score every round
tools/lab/bin/Release/net8.0/autotot-lab parity tools/lab/corpus  # lab against the recorded estimate
tools/lab/bin/Release/net8.0/autotot-lab selftest                 # invariants
```

The lab's apphost needs a .NET root. If `dotnet` is not on PATH, run it as
`dotnet .../autotot-lab.dll`.

## Holding fire until the geometry is right

Two optional keys delay the shot without touching the mission:

| Key | Meaning |
|---|---|
| `HoldUntilSec` | Wait this many seconds of SIM time from mission start. |
| `HoldUntilRangeNm` | `Shooter:nm`. Wait until that shooter is inside that range of its target. |

The range form exists because enroute time picks the anchor, and a closing aircraft crosses over.
A Hornet 70 nm out has a longer Harpoon flight than the ship beside it, so it becomes the anchor.
Let it run in to 30 nm and the same mission tests it as a follower.

## Deriving a mission

`tools/livetest/mkmission.py <base.ini> <new-name> [edits...]` copies a mission and applies edits.
A moved unit's waypoints shift by the same delta, so it keeps its track. Edits: `move`, `nudge`,
`alt`, `heading`, `telegraph`, `course`, `type`, `date`, `unformed`, `loadout`, `radar`, `copy`,
`drop`. Run it with no arguments for the full list. It never overwrites an existing file, so a
hand-made mission is safe.

Example: duplicate a target so a heavy salvo cannot sink it before the measurement ends:

```
tools/livetest/mkmission.py ".../mission 1 ship 1 plane 1 merchant.ini" \
    "autotot aircraft follower.ini" copy Taskforce2Vessel1 Taskforce2Vessel2 0 1.2
```

### Four things that silently undo a mission edit

**A formation places its own members.** `Taskforce2_Formation1=A,B|name|Circle|1.5|...` puts A and B
in a 1.5 nm circle, whatever their sections say. Two merchants moved 48 nm apart came up 0.6 nm
apart, and a seeker crossed between them. Run `unformed <Section>` before `move`. `drop` does it
automatically. Both fix the formation COUNT when a list empties, because the loader reads
Formation1..N by index and stops at the first gap.

**A weapon can hide behind a loadout.** A Sovremenny declares `AvailableLoadouts=Default,Late`, with
`wp_ss-n-22` on one and `wp_ss-n-22b` on the other. Without `LoadoutVariant`, the hull got ss-n-22b
at every mission date tried, so the wanted ammunition was not aboard and the run was REJECTED. Use
`loadout <Section> <Name>`. `date <year>` alone does not decide it.

**Radars default OFF for taskforce units.** A shooter then steers its rounds off a poor track until
their own seekers take over. Use `radar Taskforce1 True`, or an E-2C at 30,000 ft with its radar on.

**Targets must be further apart than the SEEKER reach, not just far apart.** `wp_ss-n-19` has a
35 nm seeker with a 120° total FOV, `wp_ss-n-12` 25 nm at 90°. Both crossed to a neighbour 10 nm
away, even though both declare `TargetMemory=True`. A retargeted round cannot be scored, and killing
a shared target ends every other round's measurement early. Give each family its own merchant,
further apart than the widest seeker in the plan.

## The ammunition file is not the authority

`ObjectBase.DoesAmmoMatchTarget` decides what a shooter may fire at, and it refuses things the
ammunition file seems to allow. `usn_ircps` declares `TargetType=ASuW` with
`LandAttackCapability=All`, which reads like an anti-ship weapon. The game still says "ammunition
does not match target" for a merchant. Settle compatibility questions with an inventory probe, not
by reading the ini.

A `type` swap in `mkmission.py` puts a specific ship into an existing mission. Check the session log
afterwards: a hull swapped into a section written for another one can keep sensor references the new
vessel does not define.
