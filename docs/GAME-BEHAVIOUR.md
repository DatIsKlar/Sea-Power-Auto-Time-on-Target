# Game-side behaviour

Sea Power behaviours that change what an ordered salvo does. None come from AutoTOT; the first three
happen with the mod out of the loop too. Line references are to the 2026-09 beta decompile.

| # | Behaviour | Effect | Mod response |
|---|---|---|---|
| 1 | Missile groups are shared between nearby shooters | second ship's rounds never launch | panel warning |
| 2 | Beam-only launchers steer to 3° abeam | salvo fires in bursts between turns | panel warning |
| 3 | Above 10x, hull physics lags sim time | ripple pattern depends on compression | logged, anchoring absorbs it |
| 4 | Float32 rounding changes slow ships' map speed | target 0.87 to 1.16 of its speed | model uses the realised speed |
| 5 | Rounds start at the launcher cell | up to 0.15 s per 40 m | model starts at the cell |
| 6 | Stages switch at the aim point, not the ship | YJ-18A switched 310 to 525 m early | model computes the aim point |
| 7 | Motor clock ticks once per frame | boosters overrun by up to a frame | not modelled (unpredictable) |
| 8 | Kinematic noses move in 0.256° steps | 67 to 74 kn extra drag on RIM-66P | modelled |
| 9 | A hit is recorded a frame late | last sighting 0.2 to 0.3 s early at 10x | traced rounds recast the hit |

## 1. Missile-group capacity is shared between shooters

Groups live on the taskforce, not the ship (`Taskforce.cs:83`). A guided round that joins a group needs
no fire-control channel of its own (`WeaponSystemLauncher.cs:435-450`), which is how one Slava fires all
16 SS-N-12 through one channel.

A second ship within `GroupJoinRange` of the leader (SS-N-12: 20 nm) joins the first ship's group. Once
the group holds `GroupSize` rounds, neither ship can launch more: both wait in `ReadyUpWhileWaiting`
with full magazines. Two Slavas 8 to 13 nm apart put up 16 rounds; 25 to 40 nm apart, all 32.

**Mod:** `Hud.RecomputeGroupSharing` warns when nearby shooters stage more than one group holds. It does
not trim, since moving the ships apart fixes it.

## 2. Beam-only launchers are steered to three degrees, not to their arc

This looks like a game bug. When the engaging mounts cover both beams but not ahead or astern,
`AlignUnitToTarget.CalculateFiringArcs` (`AlignUnitToTarget.cs:1011-1122`) replaces the real arcs with
two 6° windows:

```csharp
list.Add(new Vector2(-93f, -87f));
list.Add(new Vector2(87f, 93f));
```

Firing still uses the full arc (`WeaponSystem.cs:1277`). So the ship keeps turning after it can shoot,
and fires in bursts between turns, sometimes switching beams. Affected: Kynda (SS-N-3), Luda I and
Jianghu I/II (HY-1), Saar 3 (Gabriel).

Repro without the mod: one Kynda, one target, order all eight SS-N-3b, watch at 5x.

**Mod:** `LauncherFactsSource.WillManoeuvreToFire` repeats the test and the panel warns.

## 3. Above 10x compression, hull physics runs slower than sim time

`Time.timeScale` stops at 10 (`GameTime.cs:330-343`) while `missionElapsedTime` keeps the full
compression. Launch timers run on sim time, hull rotation on physics. At 20x a ship turns half as far
between launches as at 5x, so the same order fires in a different pattern.

**Mod:** turns are not modelled; observation anchoring re-predicts from real launches. The `commit` line
marks such orders `PHYSICS APPROXIMATED`.

## 4. A slow ship's map speed depends on where it is

A ship moves by adding `velocity·dt` to a float32 position every tick (`Vessel.cs:438-443`). Each add
rounds to the float spacing at that coordinate, the same way every tick:

| distance from centre tile | 6.6 kn ship moves at |
|---|---|
| 1,024 to 2,048 u | 1.015 of reported speed |
| 2,048 to 4,096 u | 0.870 |
| 4,096 to 8,192 u | 1.160 |
| 16,384 to 32,768 u | 0 (does not move) |

It also depends on heading, the physics step (1/60 or 1/30 s) and recentring. Missiles do the same:
a 900 kn round far from centre crosses the map 0.35% fast.

**Mod:** `FlightTime.TargetMapVelocity` predicts the realised speed at the step held over the last
minute. A ship crossing a power of two in flight is not predicted.

## 5. A ship's round leaves from its launcher cell, not from the ship's centre

Rounds spawn at their container's attachment point (`WeaponContainer.createAmmunitionObjectInstance`):
42 to 44 m from centre on a Type 055, 16 m on a Spruance. 40 m is about 0.15 s at 530 kn.

**Mod:** the estimate starts at the mean cell position of the launcher the game will use (within 2 m).

## 6. A missile changes stage at the point it is aiming for, not at the ship

Stage and waypoint switches measure the distance to `_targetInterceptPosition`, a lead intercept point
(`Missile.cs:374-376`). Rounds without launcher guidance dead-reckon the target at its reported speed,
which drifts from a slow ship (section 4): a YJ-18A's estimate was 156 m ahead after five minutes. The
YJ-18A's terminal switch came 310 to 525 m early, worth 0.7 to 1.3 s.

**Mod:** computes the same intercept point every step from what is known at launch.

## 7. A missile's motor clock advances once per rendered frame

Thrust reads `missionElapsedTime`, which updates once per frame, while physics ticks run several times
per frame. A booster burns to the end of the frame its end falls in. At 10x with an irregular frame
rate, a RIM-66P booster ran 0.12 s long and flew 40 kn faster.

**Mod:** ends motors on time. The overrun cannot be known in advance; the lab can replay it.

## 8. A kinematic missile's nose moves in 0.256° steps

Unity's `Vector3.RotateTowards` returns the current direction when the error is under 0.256°
(`WeaponBase.cs:1731-1733`). The nose holds, then jumps. Drag reads the pitch rate, and held ticks
charge the full stall term: 67 to 74 kn lost on a RIM-66P's descent. Not in the terminal split, against
air targets, or on the legacy mover.

**Mod:** models the hold (`FlightTime.RotateHolds`).

## 9. A missile's recorded flight ends a frame before it hits

The collision destroys the round mid-frame and returns it to the pool, so a per-frame sampler last sees
it 0.2 to 0.3 s before the hit at 10x (0.03 s at 2x).

**Mod:** traced rounds repeat the game's collision cast from the last sighting and log the hit time,
marked `to the hit`.
