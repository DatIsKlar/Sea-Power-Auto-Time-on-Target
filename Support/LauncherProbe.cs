using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using SeaPower;

namespace AutoTOT
{
    /// <summary>
    /// Per-launcher-object reads. Elsewhere, "this ship's launchers for this ammo" is treated as one thing
    /// (<see cref="LauncherFactsSource"/> lets <c>launchers[0]</c> stand for all; <c>SubmarineFacts.EngageStates</c>
    /// joins their states). That works for cadence and reload style, but not for the launch cycle, where each
    /// value belongs to one launcher object:
    ///
    ///   - one engage task at a time: <c>WeaponSystem._takenEngageTask</c> is a single field;
    ///   - the on-rail warm-up clock, <c>WeaponSystemLauncher._onRail</c>, is per object;
    ///   - a busy launcher is filtered out of the candidates, not queued behind (WeaponSelector.isWeaponSystemUsable,
    ///     ignoreExecuting = false), so a second order's wait depends on how many other launchers are free.
    ///
    /// Mostly diagnostics. The declared warm-up, the cold-start test and the shared launch clock also feed timing.
    /// </summary>
    internal static class LauncherProbe
    {
        /// <summary>One launcher object's state at one instant.</summary>
        internal struct LauncherView
        {
            public int Id;              // reference identity, stable for the object's lifetime
            public string SystemName;
            public string State;        // _engageState
            public bool Executing;      // _executingEngageTask
            public bool HasTask;        // _takenEngageTask != null
            public bool OnRail;         // private _onRail: the warm-up clock is running or spent
            public float WarmupElapsed; // seconds since the warm-up clock started; -1 when not on rail
            public bool Usable;         // passes the game's own candidate filter for this target
        }

        // Cached reflection, resolved once: both fields are private on WeaponSystemLauncher, the method's optional
        // parameters must be passed explicitly, and this sits on the per-order diagnostic path.
        private static bool _reflectionResolved;
        private static FieldInfo _onRailField, _onRailStartField;
        private static MethodInfo _usableMethod;

        private static void ResolveReflection()
        {
            if (_reflectionResolved) return;
            _reflectionResolved = true;
            try
            {
                Type launcher = typeof(ObjectBase).Assembly.GetType("SeaPower.WeaponSystemLauncher");
                const BindingFlags Inst = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                _onRailField = launcher?.GetField("_onRail", Inst);
                _onRailStartField = launcher?.GetField("_onRailWarmupStartTime", Inst);

                // isWeaponSystemUsable(WeaponSystem, string, ObjectBase, bool, bool, bool), taken by
                // signature: an Ammunition overload exists, and the wrong one would report every launcher unusable.
                Type sel = typeof(ObjectBase).Assembly.GetType("SeaPower.WeaponSelector");
                _usableMethod = sel?.GetMethod("isWeaponSystemUsable",
                    BindingFlags.Public | BindingFlags.Static, null,
                    new[]
                    {
                        typeof(WeaponSystem), typeof(string), typeof(ObjectBase),
                        typeof(bool), typeof(bool), typeof(bool),
                    }, null);
            }
            catch (Exception e)
            {
                Bootstrap.Log.LogWarning($"[AutoTOT] launcher-probe: reflection unavailable, " +
                                         $"per-launcher fields will read as unknown.\n{e}");
            }
        }


        private static readonly object[] _usableArgs = new object[6];

        /// <summary>
        /// Snapshot every launcher object serving <paramref name="ammoId"/> into the caller's reused list
        /// (cleared first); returns the count.
        /// </summary>
        internal static int Collect(ObjectBase ship, string ammoId, ObjectBase target,
                                    List<LauncherView> into)
        {
            into.Clear();
            if (ship == null || ammoId == null) return 0;
            ResolveReflection();

            List<WeaponSystem> launchers;
            try { launchers = ship.GetWeaponSystemsForAmmunition(ammoId); }
            catch { return 0; }
            if (launchers == null) return 0;

            float now = GameClock.SimNow();
            for (int i = 0; i < launchers.Count; i++)
            {
                WeaponSystem ws = launchers[i];
                if (ws == null) continue;

                var v = new LauncherView
                {
                    Id = RuntimeHelpers.GetHashCode(ws),
                    SystemName = SafeSystemName(ws),
                    State = SafeState(ws),
                    WarmupElapsed = -1f,
                };
                try { v.Executing = ws._executingEngageTask; } catch { }
                try { v.HasTask = ws._takenEngageTask != null; } catch { }

                if (_onRailField != null)
                {
                    try
                    {
                        v.OnRail = _onRailField.GetValue(ws) is bool b && b;
                        // The warm-up clock is a double on beta and a float on public; read either.
                        object started = v.OnRail && _onRailStartField != null ? _onRailStartField.GetValue(ws) : null;
                        if (started is double || started is float)
                            v.WarmupElapsed = (float)(now - System.Convert.ToDouble(started));
                    }
                    catch { }
                }

                v.Usable = IsUsable(ws, ammoId, target);
                into.Add(v);
            }
            return into.Count;
        }

        /// <summary>
        /// The game's candidate filter: can a second order take another launcher, or must it wait for this one?
        /// Called with every ignore flag false, as ObjectBase does.
        /// </summary>
        private static bool IsUsable(WeaponSystem ws, string ammoId, ObjectBase target)
        {
            if (_usableMethod == null) return false;
            try
            {
                _usableArgs[0] = ws; _usableArgs[1] = ammoId; _usableArgs[2] = target;
                _usableArgs[3] = false; _usableArgs[4] = false; _usableArgs[5] = false;
                return _usableMethod.Invoke(null, _usableArgs) is bool b && b;
            }
            catch { return false; }
        }

        private static string SafeState(WeaponSystem ws)
        {
            try { return ws._engageState.ToString(); } catch { return "?"; }
        }

        private static string SafeSystemName(WeaponSystem ws)
        {
            try { return ws._vwp?._systemName ?? "?"; } catch { return "?"; }
        }

        /// <summary>
        /// Declared on-rail warm-up for this ship and ammo, in seconds. An INI value on the ammo
        /// (AmmunitionParameters "OnRailWarmup"), keyed by launcher position name, guarded with ContainsKey as the
        /// game does. -1 when the ammo has no entry for this position (the game skips the gate); 0 means no
        /// warm-up declared.
        /// </summary>
        internal static float DeclaredOnRailWarmup(ObjectBase ship, string ammoId)
        {
            try
            {
                List<WeaponSystem> launchers = ship?.GetWeaponSystemsForAmmunition(ammoId);
                if (launchers == null || launchers.Count == 0) return -1f;
                string sysName = launchers[0]._vwp?._systemName;
                if (string.IsNullOrEmpty(sysName)) return -1f;

                AmmunitionParameters ap = ship.getAmmunitionByName(ammoId)?._ap;
                if (ap?._launcherPositions == null) return -1f;
                return ap._launcherPositions.ContainsKey(sysName)
                    ? ap._launcherPositions[sysName]._onRailWarmup
                    : -1f;
            }
            catch { return -1f; }
        }

        /// <summary>
        /// The ship's declared shared launch interval for this ammo's system name, or -1 if none. Timer and
        /// interval live on ObjectBase, keyed by system name, so it spaces out launches across all launchers
        /// sharing that name.
        /// </summary>
        internal static float DeclaredSharedInterval(ObjectBase ship, string ammoId)
        {
            string clock = SharedClockName(ship, ammoId);
            return clock != null && ship._sharedLaunchIntervals.TryGetValue(clock, out float v) ? v : -1f;
        }

        /// <summary>
        /// The ship-level launch clock this ammo fires on: its launcher's system name, if the ship declares a
        /// shared launch interval for it; else null. Every launch under that name resets one timer on the ship
        /// (WeaponSystemLauncher.cs:748, ObjectBaseLoader.cs:2423), so two orders on one clock share one cadence
        /// even from different launchers.
        /// </summary>
        internal static string SharedClockName(ObjectBase ship, string ammoId)
        {
            try
            {
                List<WeaponSystem> launchers = ship?.GetWeaponSystemsForAmmunition(ammoId);
                if (launchers == null || launchers.Count == 0) return null;
                string sysName = launchers[0]._vwp?._systemName;
                if (string.IsNullOrEmpty(sysName) || ship._sharedLaunchIntervals == null) return null;
                return ship._sharedLaunchIntervals.ContainsKey(sysName) ? sysName : null;
            }
            catch { return null; }
        }

        // Both game members below are version-dependent, so neither may be referenced at compile time: Mono faults
        // the whole calling method at JIT time on a missing member, not the read (0.9.3 deleted DM._disableWarmUp
        // and that took every LauncherFactsSource.Get down with it).
        private static readonly FieldInfo DisableWarmUpField =
            typeof(DM).GetField("_disableWarmUp", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);

        private static readonly Func<WeaponSystemLauncher, Ammunition, bool> NeedsReloadCycle = BindNeedsReloadCycle();

        private static Func<WeaponSystemLauncher, Ammunition, bool> BindNeedsReloadCycle()
        {
            try
            {
                MethodInfo mi = typeof(WeaponSystemLauncher).GetMethod("NeedsReloadCycleBeforeFiring",
                    BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(Ammunition) }, null);
                return mi == null || mi.ReturnType != typeof(bool)
                    ? null
                    : (Func<WeaponSystemLauncher, Ammunition, bool>)Delegate.CreateDelegate(
                        typeof(Func<WeaponSystemLauncher, Ammunition, bool>), mi);
            }
            catch { return null; }
        }

        /// <summary>Which cold-start rule the running game uses, for the log.</summary>
        internal static string ColdStartRule => NeedsReloadCycle != null ? "reloadCycle" : "warmUp";

        /// <summary>
        /// True when the order's first round waits one <c>_magazineReloadTime</c> before the launcher can load.
        /// Ship-level, because the launcher that will take the order is unknown at commit. The rule depends on the
        /// game build:
        ///
        /// 0.9.3 on: the warm-up is free (<c>GoHotFor</c> only sets IsHot). Instead, a magazine-fed launcher that
        /// must load from the magazine first runs a full reload, unless one finished since its last load
        /// (<c>WaitForReloadCycle</c>). The game exposes this as <c>NeedsReloadCycleBeforeFiring</c>, and its AI
        /// takes the minimum over the ship's launchers. So this only charges when EVERY launcher needs it.
        ///
        /// Before 0.9.3 (WeaponSystemLauncher.cs:471 in 0.8.6):
        /// <code>
        /// if (_vwp._hasWarmUp &amp;&amp; _ammoForEngage._ap._requiresWarmUp &amp;&amp; !base.IsHot)
        /// {
        ///     base.IsHot = true;
        ///     if (!DM._disableWarmUp &amp;&amp; !_vwp._perContainerReload) { StartReload(); return; }
        /// }
        /// </code>
        /// Paid by any cold launcher that declares a warm-up, firing ammo that requires one. <c>IsHot</c> clears
        /// after 1800 s at rest and untasked.
        /// </summary>
        /// <param name="needing">Launchers that need the cycle (new rule) or the warm-up (old rule).</param>
        /// <param name="counted">Launchers considered.</param>
        internal static bool LaunchersNeedColdStart(ObjectBase ship, string ammoId, out int needing, out int counted)
        {
            needing = 0;
            counted = 0;
            if (ship == null || ammoId == null) return false;

            Ammunition ammo;
            List<WeaponSystem> launchers;
            try
            {
                ammo = ship.getAmmunitionByName(ammoId);
                launchers = ship.GetWeaponSystemsForAmmunition(ammoId);
            }
            catch { return false; }
            if (ammo?._ap == null || launchers == null) return false;

            if (NeedsReloadCycle != null)
            {
                for (int i = 0; i < launchers.Count; i++)
                {
                    if (!(launchers[i] is WeaponSystemLauncher wsl) || wsl.Inoperable.Value) continue;
                    counted++;
                    try { if (NeedsReloadCycle(wsl, ammo)) needing++; }
                    catch { }
                }
                return counted > 0 && needing == counted;
            }

            if (!ammo._ap._requiresWarmUp || DebugWarmUpDisabled()) return false;
            for (int i = 0; i < launchers.Count; i++)
            {
                WeaponSystem ws = launchers[i];
                WeaponParameters vwp = ws?._vwp;
                if (vwp == null) continue;
                counted++;
                if (vwp._hasWarmUp && !vwp._perContainerReload && !ws.IsHot) needing++;
            }
            return needing > 0;
        }

        private static bool DebugWarmUpDisabled()
        {
            if (DisableWarmUpField == null) return false;
            try { return DisableWarmUpField.GetValue(null) is bool b && b; }
            catch { return false; }
        }

        /// <summary>
        /// Compact one-line rendering of a snapshot, e.g.
        /// <c>2 launcher(s), 1 usable | #4471[Mk41] OnRailWarmup exec onRail+2.3s | #9182[Mk41] Idle free</c>.
        /// </summary>
        internal static string Describe(List<LauncherView> views)
        {
            int usable = 0;
            for (int i = 0; i < views.Count; i++) if (views[i].Usable) usable++;

            var sb = new System.Text.StringBuilder();
            sb.Append(views.Count).Append(" launcher(s), ").Append(usable).Append(" usable");
            for (int i = 0; i < views.Count; i++)
            {
                LauncherView v = views[i];
                sb.Append(" | #").Append(v.Id).Append('[').Append(v.SystemName).Append("] ")
                  .Append(v.State)
                  .Append(v.Executing ? " exec" : " free");
                if (v.HasTask) sb.Append(" tasked");
                if (v.OnRail)
                    sb.Append(v.WarmupElapsed >= 0f
                        ? $" onRail+{v.WarmupElapsed:0.0}s"
                        : " onRail");
                if (!v.Usable) sb.Append(" (filtered)");
            }
            return sb.ToString();
        }
    }
}
