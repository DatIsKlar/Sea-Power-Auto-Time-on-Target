# Game-side behaviour

These behaviours belong to Sea Power itself, not to AutoTOT. They decide whether an ordered salvo
leaves the rails, in what pattern, and where the target and the rounds actually go.

The first three reproduce with the mod out of the loop, by ordering fire manually. The rest follow
from the game's movement and timing code and show in any recorded track. They are listed here
because:

- the mod warns about two of them in the planner panel;
- they are the first thing to check when a salvo arrives spread out, short, or off time;
- section 2 looks like an engine bug worth reporting upstream.

All line references are to the decompiled 2026-09 beta branch.

## 1. Missile-group capacity is shared between shooters

`GroupSize` in an ammunition ini is the member limit of one `MissileGroup`. In the base game only
two weapons group: SS-N-12 (16) and SS-N-19 (24).

Groups live on `Taskforce._missileGroups` (`Taskforce.cs:83`), not on the firing ship.
`WeaponSystem.CheckForMissileGroup` (`WeaponSystem.cs:1783`) lets a round join a group when:

- the `_ammunitionFileName` matches;
- `Count != _maxMembers`;
- the leader's aim point is near the new target;
- the group **leader** is within `GroupJoinRange` of the firing mount.

Joining a group lets a guided round launch without its own fire-control channel
(`WeaponSystemLauncher.OnUpdate`, `WeaponSystemLauncher.cs:435-450`):

```csharp
if (_ammoForEngage._ap._requiresGuidance) {
    CheckExternalRadarGuidance();
    flag = CheckForMissileGroup(_ammoForEngage._ap);
    if (!flag) {
        ...
        if (!hasFreeWeaponChannel()) { TryHandOverToBearingLauncher(); ReadyUpWhileWaiting(); return; }
    }
}
```

The first round forms a group and holds one channel. Every later round joins and skips the channel
test. That is why a lone Slava can fire all 16 SS-N-12 through one channel.

**The trap is a second shooter inside the join range.** Its rounds join the first ship's group
instead of forming their own, so it never uses its own channels. Once the shared group is full,
nothing more can join, neither ship has a spare channel, and both launchers wait in
`ReadyUpWhileWaiting` with loaded tubes and full magazines.

`GroupJoinRange` is read in nautical miles (`AmmunitionParameters.cs:1756`):

```csharp
_groupJoinRangeUnity = ini.readValue("Guidance", "GroupJoinRange", 20f) * 27.559496f;
```

SS-N-12 declares 20 nm. Two Slavas 8 nm or 13 nm apart put up 16 rounds between them. The same pair
25 nm or 40 nm apart put up all 32. Formation and taskforce membership do not matter. Different
ammunition types never interact, since the match is on `_ammunitionFileName`: an SS-N-19 shooter
next to SS-N-12 shooters is unaffected.

**What the mod does.** `LauncherFactsSource` exposes `MaxGroupSize` and `GroupJoinRangeU`.
`Hud.RecomputeGroupSharing` warns when ticked shooters within the join range have staged more rounds
than one group holds. The salvo is not trimmed: the player can fix it by moving the ships apart, and
trimming would drop rounds that fly fine once the ships are spread out. `PrepareIntent` does cap
wave 1 at `MaxGroupSize` for the release lead, because timing the ripple on rounds that cannot fly
would push the ones that do out of the window.

## 2. Beam-only launchers are steered to three degrees, not to their arc

This is the one that looks like a bug. See [Reporting notes](#reporting-notes).

`AlignUnitToTarget.CalculateFiringArcs` (`AlignUnitToTarget.cs:1011-1122`) does not steer to the
launcher's declared arcs. When more than one weapon system takes the engage task, it first
classifies the combined arcs:

| Flag | Meaning | Test (non-wrapping arc) |
| --- | --- | --- |
| `flag3` | covers the port beam | `x < -93 && y > -87` |
| `flag4` | covers the starboard beam | `x < 87 && y > 93` |
| `flag` | covers dead ahead | `x < -3 && y > 3` |
| `flag2` | covers dead astern | wrapping arcs only |

If both beams are covered and neither ahead nor astern is, it throws the real arcs away:

```csharp
_fullFiringArcs = Utils.CopyList(list);
list.Clear();
list.Add(new Vector2(-93f, -87f));
list.Add(new Vector2(87f, 93f));
```

The ship then steers until the target is within three degrees of exactly abeam. Meanwhile
`WeaponSystem.targetIsInFiringArc` (`WeaponSystem.cs:1277`) still uses the full declared arc. The two
disagree, so the ship keeps manoeuvring long after it can shoot.

Example: a Kynda firing SS-N-3b. Both mounts declare `FiringArcs=-105,-75|75,105`. The ship turns,
fires a linked fore-and-aft pair, drifts out of the six-degree band, turns again, and fires the
other six. Both beam windows qualify, so the second turn can settle on the opposite beam. The
turn-direction hysteresis (`AlignUnitToTarget.cs:794-816`) commits to a direction for only two
seconds before allowing a reversal, which permits that flip.

Every affected system in the base game (the classification applied to all vessel, land-unit and
aircraft inis):

| Ship | System | Declared arcs |
| --- | --- | --- |
| Kynda | SS-N-3 | `-105,-75 \| 75,105` |
| Luda I | HY-1 | `-110,-75 \| 75,110` |
| Jianghu I, Jianghu II | HY-1 | `-110,-75 \| 75,110` |
| Saar 3 | Gabriel | `-160,-65 \| 65,160` |

Arc width plays no part. The Saar 3's windows are 95° wide and still become six-degree windows.

**What the mod does.** `LauncherFactsSource.WillManoeuvreToFire` repeats the classification on the
declared arcs, and the panel warns that the salvo may split across turns. It gives no number, because
the split is not predictable (section 3). The check needs two or more mounts, matching the game's
`weaponSystemsToUse.Count > 1` guard. It also requires identical arcs on all mounts, instead of
reimplementing `IntersectFiringArcs`.

### Reporting notes

Why this looks unintended:

1. The declared arcs are saved to `_fullFiringArcs` and then not used for steering. A launcher with
   a 95° window is aimed as if it had a 6° one.
2. Steering and firing use different arcs, so a ship manoeuvres while already able to fire. A
   multi-round salvo splits into bursts separated by turns.
3. Both beam windows satisfy the goal, so a ship can reverse its turn and show the other beam
   mid-salvo.
4. The pattern changes with time compression (section 3), so the same order fires differently
   depending on a player setting.

Minimal reproduction: one Kynda, one surface target, order all eight SS-N-3b at it, watch at 5x
compression. Ordering through the game UI is enough. No mod is needed.

## 3. Above 10x compression, hull physics runs slower than sim time

`GameTime.OnUpdateUnpaused` (`GameTime.cs:330-343`):

```csharp
float num = TimeCompression / Time.timeScale;   // becomes TimeDilation
deltaTime = TimeCompression * Time.deltaTime / Time.timeScale;
missionElapsedTime += deltaTime;
```

`_physicsTimeScaleCap` is 10.

- **At or below 10x**, `Time.timeScale` equals the compression. Sim time tracks physics exactly, and
  `TimeDilation` is 1.
- **Above 10x**, `Time.timeScale` is pinned at 10 while `TimeCompression` keeps rising. So
  `missionElapsedTime` runs faster than Unity's physics, and `TimeDilation` goes above 1.

Hull rotation is Unity rigidbody physics. Launcher intervals such as `SharedLaunchInterval` run on
`missionElapsedTime`. So at high compression, a ship turns less per simulated second.

Example: eight SS-N-3b at a 5 s shared interval take about 35 simulated seconds either way. At 20x
the ship has physically turned only half as far in that time. It never leaves the three-degree band
from section 2 and fires the whole salvo at once. At 5x it turns at full rate, leaves the band, and
has to re-align. The low-compression behaviour is the physically intended one.

So a manoeuvring ship's ripple span does not depend on simulated time alone. AutoTOT does not model
these turns. It relies on observation anchoring, which re-predicts the impact from launches actually
seen. The `commit` log line records `compression`, and when dilation exceeds 1 it marks the order
`PHYSICS APPROXIMATED`. That separates a spread-out arrival from a flight-time estimator error.

## 4. A slow ship's map speed depends on where it is

`Vessel.applyMainThrust` (`Vessel.cs:438-443`) moves a surface ship once per physics tick:

```csharp
_velocityInUnity = _velocityInKnots * 0.0076554087f;
Vector3 direction = Vector3.forward * _velocityInUnity;
Vector3 vector = base.transform.TransformDirection(direction);
vector.y = 0f;
_velocityVecInUnity = vector;
base.transform.Translate(vector * GameTime.fixedDeltaTime, Space.World);
```

A transform position is float32, measured from the current centre tile. Each tick adds the same small
step, and each sum rounds to the nearest float. Within one power of two, floats are evenly spaced.
Per component:

```
ulp(p)          = 2^(floor(log2 |p|) - 23)
moved per tick  = round(v * dt / ulp(p)) * ulp(p)
realised speed  = moved per tick / dt
```

The rounding is the same every tick, so it is a steady bias, not noise. At 6.6 kn and a 1/60 s step,
one tick is 8.42e-4 u. For a ship heading along one axis:

| distance from the centre tile | spacing | spacings per tick | realised speed |
|---|---|---|---|
| 1,024 to 2,048 u | 1.22e-4 u | 6.90, rounds to 7 | 1.015 of reported |
| 2,048 to 4,096 u | 2.44e-4 u | 3.45, rounds to 3 | 0.870 of reported |
| 4,096 to 8,192 u | 4.88e-4 u | 1.72, rounds to 2 | 1.160 of reported |
| 16,384 to 32,768 u | 1.95e-3 u | 0.43, rounds to 0 | the ship does not move |

The factor also changes with:

- **heading**: a diagonal course rounds x and z separately;
- **physics step**: `GameTime.SetAdaptiveFixedDeltaTime` switches between 1/60 and 1/30 s with frame
  rate;
- **centre tile**: a tile change re-derives every position from geographic coordinates
  (`ObjectBase.cs:2224-2228`).

Every speed the game reports, including `_velocityInKnots` and `_velocityVecInUnity`, is the
commanded value. Only the transform shows the realised one.

**Missiles move the same way.** `Missile.PerformMoveForward` adds
`speed * 0.0076554087 * fixedDeltaTime * forward` to a float32 position (`Missile.cs:2103`). Near the
centre tile a tick is hundreds of spacings and the bias is negligible. Far out it is not: at 16,384
to 32,768 u, a 900 kn tick at 1/60 s is 0.1148 u, or 58.79 spacings, rounded to 59. The round crosses
the map 0.35% faster than its speed. Recorded SS-N-3 flights at x = 27,800 to 29,100 u confirm it:
realised minus nominal +0.355%, realised minus predicted +0.003%, over eleven cruise stretches of
20 s or more. That is about 0.7 s over a 200 s cruise. The flight model works in the same
coordinates, so at the game's own step it reproduces this. At its 0.1 s production step it rounds a
different increment and does not.

**What the mod does.** AutoTOT predicts a surface target with its realised velocity
(`FlightTime.TargetMapVelocity`). It uses the solve's position and the base step the game has held
over the last minute of sim time, so a short 1/30 s stretch (a mission load, a frame-rate dip) does
not set the rate for a whole flight. Still not predicted: a ship that crosses a power of two during
the flight, and a lasting step change or recentre after launch.

## 5. A ship's round leaves from its launcher cell, not from the ship's centre

`WeaponContainer.createAmmunitionObjectInstance` creates each round as a child of its container's gun
object, with that container's attachment offset:

```csharp
GameObject gameObject = instance.getWeapon(ammo._ap._ammunitionFileName, ammo._ap._type, _gunObject.transform);
WeaponBase component = gameObject.GetComponent<WeaponBase>();
component.init(_baseObject, _attachmentPositions[attachmentId], ammo._ap);
```

`WeaponBase.init` makes that offset the round's local position. The round starts at
`_gunObject.transform.TransformPoint(_attachmentPositions[attachmentId])`.

On a warship the cells sit well away from the ship's origin. A Type 055's YJ-18A cells are 42 to 44 m
from it. A Spruance's Harpoon canisters are 16 m from it and 15 m above the waterline. In every
recorded launch, the round's first position matched a cell computed this way. An aircraft round
leaves its hardpoint about 3.5 m from the airframe's origin.

The start point adds or removes distance along the line to the target. 40 m is about 0.15 s at
530 kn, early or late depending on where the target is relative to the launcher.

**What the mod does.** The flight estimate starts at the mean position of the cells of the launcher
the engage task will use (the same firing-arc pick the game makes). That point is within about 2 m
of the cell that fires. A unit whose launcher has no cells uses its own position. The fallback
estimators on the public branch also start at the unit's position.

## 6. A missile changes stage at the point it is aiming for, not at the ship

`MaintainHeight.takeAction` decides the terminal approach, the final-flight altitude and the
sea-skimming leg from one distance:

```csharp
Vector3 position = missile.transform.position;
Vector3 vector2 = missile._targetInterceptPosition.ToUnity();
vector2.y = position.y;
float magnitude = (position - vector2).magnitude;
```

`CalculateInterceptAimPoint` sets `_targetInterceptPosition` every tick to a lead intercept. That is
the target position the missile believes in, advanced by the target velocity it believes in, over
the time the missile needs to get there. `CalculateLeadInterceptPoint` solves that time as a
quadratic twice, the second time at a drag-corrected average speed. The waypoint route completes its
legs against the same point, and the seeker switches on against the same distance.

The believed position is not always where the ship is:

- A missile guided by its launcher (`RadioCommand`, `Datalink`) gets the true position while
  guidance holds.
- Any other missile takes the ship's position when it leaves ToBearing, then advances it at the
  ship's reported velocity until its own seeker locks.

For a slow ship whose map speed differs from its reported speed (section 4), that estimate drifts
from the real hull. Example: a YJ-18A fired at a merchant reporting 6.60 kn that actually moves at
5.74 kn carries an estimate 156 m ahead of it five minutes into the flight.

Lead plus drift put a YJ-18A's terminal switch 310 to 525 m outside its declared terminal distance,
measured to the ship. The YJ-18A accelerates from 530 to 1900 kn at that switch. So measuring to the
ship made its modelled flight 0.7 to 1.3 s too long. Once a missile enters TerminalApproach it stays
there, even if a seeker lock moves its known target back outside the threshold.

**What the mod does.** AutoTOT computes the same intercept point at every integration step, from what
is known when the shot is planned: the target's position and reported velocity, the ammunition's
drag parameters, and the modelled flight. INS drift, aim error and the seeker's own estimate are
random per missile and are left out. A `ForceDirectPoint` weapon never updates its intercept point
after launch, and semi-active homers against aircraft measure to the target itself, so both keep
measuring to the target.

## 7. A missile's motor clock advances once per rendered frame

`Missile.PerformMoveForward` (`Missile.cs:3133`) asks for this tick's thrust with the time since the
booster started:

```csharp
num = MissileSimulator.CalculateThrustOverTime(_ap, _airLaunched,
    (float)(GameTime.missionElapsedTime - _boosterEffectStartTime), GameTime.fixedDeltaTime) * _motorPerformance;
```

`missionElapsedTime` advances in `GameTime.OnUpdateUnpaused` (section 3), once per rendered frame.
`PerformMoveForward` runs every physics tick. So every tick in a frame reads the time the frame
began.

`CalculateThrustOverTime` returns full booster thrust while at least one tick of booster time
remains. So the booster burns to the end of the frame its nominal end falls in. The sustainer's end,
`WeaponBase._dt`, and every other `missionElapsedTime -` timer in `Missile.cs` are quantised the same
way.

How late the booster ends depends on frame pacing, not just frame length. The clock starts on a frame
(`ScheduleFlightEffects` stamps `_boosterEffectStartTime` from `missionElapsedTime`).

- **Steady frames**: at 60 fps and 10x, frames are exactly 1/6 s. A booster that ends on a whole
  second ends on time.
- **Irregular frames**: the end can fall anywhere in a frame. At 10x a frame is about ten ticks. A
  RIM-66P booster that ran 0.12 s past its 4 s was recorded 40 kn faster than one that ended on time,
  for the whole flight.
- **1x at 60 fps**: a frame is one tick, and the effect vanishes.

**What the mod does.** AutoTOT ends each motor on time. The overrun cannot be known when the shot is
planned. An expected half-frame lag was tested against recorded flights and made rounds from steady
sessions worse. The offline lab replays a round's measured overrun, as it replays the motor roll.

## 8. A kinematic missile's nose moves in 0.256° steps

`WeaponBase.setCourseTowardsPosition` turns a `Kinematics = Full` missile toward a surface target
with one call (`WeaponBase.cs:1731-1733`):

```csharp
vector2 = Vector3.RotateTowards(base.transform.forward, target, num * (MathF.PI / 180f) * GameTime.fixedDeltaTime, 0f);
base.transform.rotation = Quaternion.FromToRotation(base.transform.forward, vector2) * base.transform.rotation;
```

Unity's `Vector3.RotateTowards` treats two directions with a dot product above `1 - 1e-5` as equal,
and returns the current one. So the nose holds until the steering error passes
`acos(1 - 1e-5)` = 0.2562°, then turns the whole error in one tick.

On a RIM-66P's descent from its loft apex, sampled once per frame:

- pitch rate was exactly zero on 97 to 98% of ticks;
- every nonzero sample was 15.4 to 16.9°/s, one 0.256° step in a 1/60 s tick;
- 18° of descent took 71 steps, about one every 49 ticks.

The same held at 2x and at 10x.

**Why it matters: drag reads the pitch rate.** `Missile.OnFixedUpdate` copies `_currentPitch` into
`_prevPitch` each tick. `PerformMoveForward` passes `(_currentPitch - _prevPitch) / fixedDeltaTime` to
`MissileSimulator.CalculateDrag`. With the motor off, drag adds a stall term scaled by the square of
`clamp01(|cos pitch| - v * max(pitchRate, 0) / g)`. A smooth nose-down rate keeps that factor small
on a ballistic descent. A held tick sets it to `|cos pitch|` and charges the full term. Over a
RIM-66P's motor-off descent, that costs 67 to 74 kn by the terminal phase.

The hold does not apply everywhere:

- In TerminalApproach, when the terminal vertical turn rate differs from the derated turn rate by
  more than 1°/s, pitch and yaw turn separately with `MoveTowards` on angles.
- An air target takes a `Quaternion.AngleAxis` rotation, guarded only by a 1e-12 cross-product test.
- The legacy mover (`Kinematics = None`) uses `Quaternion.RotateTowards`, which snaps to the target
  inside its own threshold instead of holding.

**What the mod does.** AutoTOT models the hold on the kinematic surface-target path, with the same
test and exclusions (`FlightTime.RotateHolds`). On every recorded RIM-66P, HHQ-9B and RIM-174B round
checked, this removes the motor-off speed error.

## 9. A missile's recorded flight ends a frame before it hits

Against a ship, a missile's flight ends in `WeaponBase.CheckCollision`, a raycast along each physics
tick's step. (The proximity fuse returns early for a surface target, `Missile.cs:1633`.) The
collision destroys the round on that tick. `WeaponBase.destroyObject` hands a missile straight to
`PoolManager.freeObject`, so by the next rendered frame the object is back in the pool and its
transform no longer describes the round.

Anything that samples missiles once per rendered frame sees the round alive on one frame and gone on
the next. The collision is somewhere between.

- At 10x a frame is about 1/6 s of game time. The last sighting comes 0.2 to 0.3 s before the hit,
  40 to 260 m from the ship's centre.
- At 2x it is within 0.03 s.

The destroyed round's transform cannot give the impact point, because the pool has already reused
it.

**What the mod does.** On a traced round, AutoTOT repeats the game's collision cast from the last
sighting (position, nose direction, speed) against the target's colliders (layer mask -131073). It
casts as far as the round could fly before it was found missing, and takes the hit time from the
distance along the cast. On the 13 rounds where it found a hit, every impact time fell between the
last sighting and the first frame the round was missing. The impact, gap and residual lines report
that time, marked `to the hit`. Otherwise they report the last sighting.
