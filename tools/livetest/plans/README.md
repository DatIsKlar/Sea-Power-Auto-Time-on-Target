# Live test plans

Run with `tools/livetest/run.sh plans/<file>.ini`. Each `[section]` is one game launch. Install the live
test build first (`dotnet build -c Release -p:LiveTest=true`, then `bin/LiveTest/AutoTOT.dll`) and the
normal build again afterwards.

## Plan keys

| Key | Meaning |
|---|---|
| `Mission` | mission file name |
| `Compression` | time compression; 10 is the physics cap (higher rounds are not scored) |
| `WaitForContactSec`, `TimeoutSec` | wait for a target track; give up after this much sim time |
| `ShotN` | `Shooter > Target \| ammo \| salvo`, with mission section names (`Taskforce1Vessel2`); ammo `*` = first usable missile |
| `HoldUntilSec` | fire after this much sim time |
| `HoldUntilRangeNm` | `Shooter:nm`, fire once that shooter is this close (tests a closing aircraft as anchor or follower) |
| `PanelFire` | fire through the planner panel's FIRE THIS TARGET instead of the coordinator |
| `PanelHoldSec` | stage the panel and hold it on screen instead of firing, for a screenshot |
| `FireNow` | send direct uncoordinated orders |
| `AllowInsideMinRange` | accept shots inside minimum range (with `FireNow`) |
| `ManualAtInbound<N>` | `Shooter \| ammo \| salvo`, issued as a player order once a missile threatens that ship |
| `TraceFlightModel` (on), `Profiling`, `VerifySolve` | diagnostic switches; turn tracing off for performance runs |

A shot that cannot be resolved rejects the whole run. `VerboseLogging` is always on (the runner needs
it). Startup-only settings go through the driver: `CFG_OVERRIDE="EstimatorThreads=0" run.sh ...`.

## Standing scenarios

| Plan | Covers |
|---|---|
| `slava-ssn.ini` | SS-N family, grouped missiles, long range |
| `mixed-kinematic-hypersonic.ini` | a kinematic and a hypersonic weapon together |
| `multi-domain.ini` | multi-target strike from ships and a submarine |
| `big-strike-fps.ini` | many shooters, performance under a large commit |
| `mixed-strike-follower-release.ini` | Kirov anchor plus Slava follower through the panel. Fly after every game update; pass = 22 launches, no `coordinator tick error` |
| `yj20-steady-step.ini` | one weapon at three ranges; repeats draw the same motor rolls, so two runs are an exact A/B |

## Output

`tools/livetest/runs/<timestamp>-<section>/` gets the BepInEx log, a `.result` summary with one
`round=` line per round, the `solve/` captures, and `driver.txt`. Captures are imported into
`SeaPowerFlightModel/tools/lab/corpus/` (set `FLIGHT_MODEL_DIR` for another checkout, `IMPORT=0` to
skip). Score them with `autotot-lab score -`.

## Building missions

`tools/livetest/mkmission.py <base.ini> <new-name> [edits...]` copies a mission and applies edits
(`move`, `nudge`, `alt`, `heading`, `course`, `type`, `date`, `unformed`, `loadout`, `radar`, `copy`,
`drop`, ...). It never overwrites a file.

Traps:

- **Formations place their members.** Run `unformed <Section>` before `move`.
- **Loadouts hide weapons.** Pick one with `loadout <Section> <Name>`; `date` alone does not.
- **Radars are off** for taskforce units. Use `radar Taskforce1 True`.
- **Targets must be further apart than the widest seeker** (SS-N-19: 35 nm), or rounds switch targets.
- **The ini is not the authority** on what can engage what; `DoesAmmoMatchTarget` is. Probe in game.
