using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;

namespace NukeStats
{
    // In-game score changes (2.1.0). Changes the IN-GAME score for these actions; funds stay exactly as the game pays
    // them (only rewardScore is touched, never rewardAllocation), and the bot banks the score as usual.
    //   downed pilots   +10 per pilot collected (rescue or capture), then +40 per pilot returned: the collecting aircraft
    //                   lands at a friendly airbase or carrier (the game has no "pilots aboard" state, so the plugin counts)
    //   repairs         +25 per completed repair (one ReportRepairAction = one building repaired by a player's truck)
    //   unit deploys    +25 per unit dropped from cargo, only from DeployGateSeconds (120) after that aircraft spawned
    //                   (shown with the game's kill-style popup, which names the unit: "M12 Jackknife +25.0")
    //   supply drops    +25 per naval supply or ammo drop (cargo with rearmShip / rearmGround), same 2 minute gate
    //   spotting        +5 per spotting bonus, jamming +15 per jamming bonus (the game pays them at its own threshold)
    //   base capture    +150 per credited player, replacing the game's share
    // Kills, refuel and the game's own rearm reward keep the game's values. Every amount is a [Points] setting and
    // only applies while Points.Enabled is on. Off by default; setcfg works live.
    internal static class Points
    {
        internal static ConfigEntry<bool>  Enabled;
        internal static ConfigEntry<bool> ReturnPlane, LandedOnly, SlingLoads;
        internal static ConfigEntry<string> AmmoDrop;
        internal static ConfigEntry<float> PilotCollected, PilotReturned, Repair, DeployUnit, SupplyDrop, ReconBonus, JammingBonus, Capture;
        internal static ConfigEntry<int>   DeployGateSeconds;

        // our own RewardPlayer calls already carry our score; the RewardPlayer prefix must leave them alone
        [ThreadStatic] static bool _own;

        // pilots collected and not yet returned, per collecting aircraft (instance id)
        sealed class Load { internal Aircraft ac; internal Player p; internal int rescued, captured; internal readonly List<(PersistentID wreck, UnitDefinition def)> planes = new List<(PersistentID, UnitDefinition)>(); }
        static readonly Dictionary<int, Load> _loads = new Dictionary<int, Load>();
        static readonly HashSet<PersistentID> _planesOwed = new HashSet<PersistentID>();   // one plane per downed aircraft, not per crew seat
        static readonly HashSet<int> _pilotsSeen = new HashSet<int>();      // a pilot is counted once, even if Capture runs twice
        static readonly Dictionary<string, (int acId, float t)> _spawned = new Dictionary<string, (int, float)>(StringComparer.Ordinal);
        static float _nextTick;
        static bool _saidOn;

        internal static void Initialize(ConfigFile config)
        {
            Enabled = config.Bind("Points", "Enabled", false,
                "Change the in-game score for pilots, repairs, deploys, supply drops, spotting/jamming bonuses and base "
                + "captures to the values below. Funds stay as the game pays them. OFF (default) = the game's own points "
                + "(vanilla), and none of the other [Points] values do anything. Live.");
            PilotCollected = config.Bind("Points", "PilotCollected", 10f, "Score per downed pilot collected (rescued or captured), replacing the game's 2 or 3 x (1 + rank). Only used while Points.Enabled is on.");
            PilotReturned  = config.Bind("Points", "PilotReturned", 40f, "Score per collected pilot returned: the collecting aircraft lands at a friendly airbase or carrier. Only used while Points.Enabled is on.");
            Repair         = config.Bind("Points", "Repair", 25f, "Score per completed repair, replacing the game's value. No limit. Only used while Points.Enabled is on.");
            DeployUnit     = config.Bind("Points", "DeployUnit", 25f, "Score per unit deployed from cargo (gated by DeployGateSeconds). Only used while Points.Enabled is on.");
            SupplyDrop     = config.Bind("Points", "SupplyDrop", 25f, "Score per naval supply or ammo drop (gated by DeployGateSeconds). Only used while Points.Enabled is on.");
            AmmoDrop       = config.Bind("Points", "AmmoDrop", "", "Score per ammo drop, if it should differ from SupplyDrop. Blank (default) = the same as SupplyDrop. Only used while Points.Enabled is on. Live.");
            LandedOnly     = config.Bind("Points", "LandedOnly", false, "Deploys and supply drops only score once they are down and still alive. Off (default) = they score as they leave the aircraft. Only used while Points.Enabled is on. Live.");
            SlingLoads     = config.Bind("Points", "SlingLoads", false, "Units and supplies carried on a sling for 500 m or more score like a drop from the cargo bay when they are let go, once per unit and mission. Off by default. Only used while Points.Enabled is on. Live.");
            DeployGateSeconds = config.Bind("Points", "DeployGateSeconds", 120, "Deploys and supply drops only score from this many seconds after the dropping aircraft spawned. Only used while Points.Enabled is on.");
            ReconBonus     = config.Bind("Points", "ReconBonus", 5f, "Score per spotting bonus (the game pays it when the spotting threshold is reached), replacing the game's value. Only used while Points.Enabled is on.");
            JammingBonus   = config.Bind("Points", "JammingBonus", 15f, "Score per jamming bonus, replacing the game's value. Only used while Points.Enabled is on.");
            ReturnPlane    = config.Bind("Points", "ReturnPlane", false, "A downed pilot brought home puts one plane of that pilot's type back in the stock of the side that brought them home (one per downed aircraft). Only used while Points.Enabled is on.");
            Capture        = config.Bind("Points", "Capture", 150f, "Score per player credited with a base capture, replacing the game's share. Only used while Points.Enabled is on.");
        }

        internal static bool On
        {
            get { try { return Enabled != null && Enabled.Value; } catch { return false; } }
        }

        // Every mission change: nothing carries over.
        internal static void Reset()
        {
            _loads.Clear(); _pilotsSeen.Clear(); _spawned.Clear(); _planesOwed.Clear(); _dropPaid.Clear(); _slingFrom.Clear(); _landing.Clear();
        }

        // Player.SetAircraft postfix: the new aircraft's spawn time, for the deploy gate.
        internal static void OnSpawn(Player p)
        {
            try
            {
                if (p == null || p.Aircraft == null) return;
                string sid = NukeStatsPlugin.Sid(p);
                if (string.IsNullOrEmpty(sid) || sid == "0") return;
                _spawned[sid] = (p.Aircraft.GetInstanceID(), Time.time);
            }
            catch (Exception e) { NukeStatsPlugin.Log?.LogError("[points] OnSpawn: " + e); }
        }

        // FactionHQ.RewardPlayer prefix, on the paid path only (after the recon breaker check).
        internal static void Rescore(Player player, Unit target, ref float rewardScore, int mt)
        {
            if (_own || !On) return;
            try
            {
                if (!_saidOn) { _saidOn = true; NukeStatsPlugin.Log?.LogInfo($"[points] in-game score changes on (pilot {PilotCollected.Value:0.#}+{PilotReturned.Value:0.#}, repair {Repair.Value:0.#}, deploy {DeployUnit.Value:0.#}, supply {SupplyDrop.Value:0.#}, gate {DeployGateSeconds.Value}s, spotting {ReconBonus.Value:0.#}, jamming {JammingBonus.Value:0.#}, capture {Capture.Value:0.#})"); }
                switch (mt)
                {
                    case 2: rewardScore = ReconBonus.Value; break;                      // Recon
                    case 3: rewardScore = JammingBonus.Value; break;                    // Jamming
                    case 6: rewardScore = Repair.Value; break;                          // Repair
                    // RescuePilots / CapturePilots: +PilotCollected once per pilot. The winch can run Capture twice for one
                    // pilot in a frame with two physics steps (SlingloadHook.RescuePilotState); the repeat scores nothing.
                    case 7: rewardScore = NotePilot(player, target, false) ? PilotCollected.Value : 0f; break;
                    case 8: rewardScore = NotePilot(player, target, true) ? PilotCollected.Value : 0f; break;
                    case 9: rewardScore = Capture.Value; break;                         // CaptureLocation
                }
            }
            catch (Exception e) { NukeStatsPlugin.Log?.LogError("[points] Rescore: " + e); }
        }

        // false = this pilot was already collected (a repeat Capture)
        static bool NotePilot(Player player, Unit pilot, bool captured)
        {
            if (pilot != null && !_pilotsSeen.Add(pilot.GetInstanceID())) return false;
            if (player == null || pilot == null) return true;
            Aircraft ac = player.Aircraft;
            if (ac == null || ac.disabled) return true;
            int id = ac.GetInstanceID();
            if (!_loads.TryGetValue(id, out var l) || l.ac != ac || l.p != player) _loads[id] = l = new Load { ac = ac, p = player };
            if (captured) l.captured++; else l.rescued++;
            // The type is read now: the wreck is usually gone by the landing, the PersistentUnit record is not. The wreck is
            // only marked as paid when the plane is added, so a lost collector leaves it for another crew member.
            if (ReturnPlane.Value && pilot is PilotDismounted pd && pd.parentUnit.IsValid && !_planesOwed.Contains(pd.parentUnit)
                && UnitRegistry.TryGetPersistentUnit(pd.parentUnit, out var pu) && pu.definition is AircraftDefinition)
                l.planes.Add((pd.parentUnit, pu.definition));
            return true;
        }

        // 1 Hz from PeriodicTick: an aircraft carrying collected pilots that is landed at a friendly airbase or carrier
        // pays PilotReturned per pilot, once. A destroyed or abandoned aircraft (or one its player left) loses them.
        internal static void Tick()
        {
            if (_loads.Count == 0 && _landing.Count == 0) return;
            float now = Time.time;
            if (now < _nextTick) return;
            _nextTick = now + 1f;
            if (_landing.Count > 0) LandingTick();
            if (_loads.Count == 0) return;
            try
            {
                List<int> done = null;
                foreach (var kv in _loads)
                {
                    var l = kv.Value;
                    bool gone = l.ac == null || l.ac.disabled || l.p == null || l.ac.Player != l.p;
                    if (!gone && !AtFriendlyBase(l.ac)) continue;
                    if (!gone) PayReturned(l, "landed at a friendly base");
                    else NukeStatsPlugin.Log?.LogInfo($"[points] {l.rescued + l.captured} collected pilot(s) not returned (aircraft lost or left)");
                    (done ??= new List<int>()).Add(kv.Key);
                }
                if (done != null) foreach (int k in done) _loads.Remove(k);
            }
            catch (Exception e) { NukeStatsPlugin.Log?.LogError("[points] Tick: " + e); }
        }

        // Aircraft.ReturnToInventory prefix: the crew got out at a friendly base before the 1 Hz check saw the landing.
        internal static void OnReturnToInventory(Aircraft ac)
        {
            try
            {
                if (ac == null || _loads.Count == 0) return;
                int id = ac.GetInstanceID();
                if (!_loads.TryGetValue(id, out var l)) return;
                _loads.Remove(id);
                if (l.ac == ac && l.p != null && ac.Player == l.p) PayReturned(l, "recovered at a friendly base");
            }
            catch (Exception e) { NukeStatsPlugin.Log?.LogError("[points] OnReturnToInventory: " + e); }
        }

        // The game's own "landed at a friendly base" test (Aircraft.cs:2155): landed, not on water, inside one of its
        // own HQ's airbase radii (carriers carry an Airbase too).
        static bool AtFriendlyBase(Aircraft ac)
        {
            if (!ac.IsLanded() || NukeStatsPlugin.IsOnWater(ac)) return false;
            FactionHQ hq = ac.NetworkHQ;
            return hq != null && hq.AnyNearAirbase(ac.transform.position, out _);
        }

        static void PayReturned(Load l, string how)
        {
            if (!On) return;
            float each = PilotReturned.Value;
            if (l.rescued > 0) Pay(l.p, null, each * l.rescued, FactionHQ.RewardType.RescuePilots);
            if (l.captured > 0) Pay(l.p, null, each * l.captured, FactionHQ.RewardType.CapturePilots);
            NukeStatsPlugin.Log?.LogInfo($"[points] +{each * (l.rescued + l.captured):0.#} {NukeStatsPlugin.RawNameOf(l.p)}: {l.rescued} rescued + {l.captured} captured pilot(s) returned ({how})");
            FactionHQ hq = l.ac != null ? l.ac.NetworkHQ : null;              // the side that brought them home (a capture adds to the captor)
            if (hq == null || l.planes.Count == 0) return;
            foreach (var (wreck, def) in l.planes)
            {
                if (!_planesOwed.Add(wreck)) continue;                        // another crew member of that aircraft already brought it back
                try { hq.AddSupplyUnit(def, 1); NukeStatsPlugin.Log?.LogInfo($"[points] +1 {def.unitName} to {hq.faction?.factionName} stock (pilot brought home by {NukeStatsPlugin.RawNameOf(l.p)})"); }
                catch (Exception e) { NukeStatsPlugin.Log?.LogError("[points] AddSupplyUnit: " + e); }
            }
        }

        // A unit scores once per mission, whether it came out of a cargo bay or off a sling, and a sling load only after SlingMetres, so
        // lifting parked vehicles and letting go is no farm.
        static readonly HashSet<PersistentID> _dropPaid = new HashSet<PersistentID>();
        static readonly Dictionary<PersistentID, (int acId, GlobalPosition at)> _slingFrom = new Dictionary<PersistentID, (int, GlobalPosition)>();
        const float SlingMetres = 500f;

        // CargoPointsPatch postfix: runs once per item that leaves a cargo aircraft, on the server.
        internal static void OnCargoDeployed(Unit carrier, Unit cargoUnit) => Drop(carrier, cargoUnit, "");

        // SlingPointsPatch, on the server: hooked = the place is noted, let go by a flying plane = a drop.
        internal static void OnSling(Aircraft ac, Unit load, bool wasSlung, bool attached)
        {
            if (!On || !SlingLoads.Value || ac == null || load == null || !ac.IsServer || wasSlung == attached) return;
            try
            {
                var id = load.persistentID;
                if (attached) { _slingFrom[id] = (ac.GetInstanceID(), load.GlobalPosition()); return; }
                if (!_slingFrom.TryGetValue(id, out var from)) return;
                _slingFrom.Remove(id);
                if (from.acId != ac.GetInstanceID() || ac.disabled || load.disabled || _dropPaid.Contains(id)) return;   // a crash is no delivery
                float m = FastMath.Distance(from.at, load.GlobalPosition());
                if (m < SlingMetres)
                {
                    if (ac.Player != null) NukeStatsPlugin.Log?.LogInfo($"[points] no score for {NukeStatsPlugin.RawNameOf(ac.Player)}'s sling load {load.unitName}: carried {m:0} m, scores from {SlingMetres:0} m");
                    return;
                }
                Drop(ac, load, " by sling");
            }
            catch (Exception e) { NukeStatsPlugin.Log?.LogError("[points] OnSling: " + e); }
        }

        static void Drop(Unit carrier, Unit cargoUnit, string how)
        {
            if (!On || carrier == null || cargoUnit == null) return;
            try
            {
                Aircraft ac = carrier as Aircraft;
                Player p = ac != null ? ac.Player : null;
                if (p == null) return;                                   // AI transports use the same path
                // 0.35: one cargo bay weapon carries any mix of units, so its WeaponInfo no longer says what left it. The supply
                // items (munitions container and pallets, naval container and pallet) are the Containers with a Rearmer, Naval on
                // the naval ones. A munitions truck also has a Rearmer but is a vehicle: a unit deploy.
                Rearmer rearmer = null;
                bool supply = cargoUnit is Container && cargoUnit.TryGetComponent(out rearmer);
                bool unit = !supply && cargoUnit is GroundVehicle;
                if (!supply && !unit) return;                            // fuel containers are not on the list
                string what = supply ? (rearmer.Naval ? "naval supply drop" : "ammo drop") : "unit deployed";
                what += how;
                string sid = NukeStatsPlugin.Sid(p);
                float age = -1f;
                if (!string.IsNullOrEmpty(sid) && _spawned.TryGetValue(sid, out var s) && s.acId == ac.GetInstanceID()) age = Time.time - s.t;
                int gate = DeployGateSeconds.Value;
                if (age < gate)
                {
                    NukeStatsPlugin.Log?.LogInfo($"[points] no score for {NukeStatsPlugin.RawNameOf(p)}'s {what}: {(age < 0f ? "spawn time unknown" : $"{age:0}s after spawning")}, scores from {gate}s");
                    return;
                }
                if (!_dropPaid.Add(cargoUnit.persistentID)) return;
                float pts = !supply ? DeployUnit.Value : rearmer.Naval ? SupplyDrop.Value : AmmoScore();
                var l = new Landing { p = p, u = cargoUnit, pts = pts, supply = supply, what = $"{what} ({cargoUnit.unitName}, {age:0}s after spawning)", t = Time.time, y = float.NaN };
                if (LandedOnly.Value) _landing.Add(l); else PayDrop(l);
            }
            catch (Exception e) { NukeStatsPlugin.Log?.LogError("[points] OnCargoDeployed: " + e); }
        }

        // LandedOnly: what leaves the aircraft scores once it is down and alive, not as it goes out.
        sealed class Landing { internal Player p; internal Unit u; internal float pts, t, y; internal bool supply; internal string what; internal int still; }
        static readonly List<Landing> _landing = new List<Landing>();
        const int LandedSeconds = 3; const float LandedMaxWait = 300f;

        static void LandingTick()                                      // 1 Hz
        {
            for (int i = _landing.Count - 1; i >= 0; i--)
            {
                var l = _landing[i];
                try
                {
                    if (l.p == null) { _landing.RemoveAt(i); continue; }                       // left the server
                    if (l.u == null || l.u.disabled)
                    {
                        _landing.RemoveAt(i);
                        NukeStatsPlugin.Log?.LogInfo($"[points] no score for {NukeStatsPlugin.RawNameOf(l.p)}'s {l.what}: destroyed before it was down");
                        continue;
                    }
                    float y = l.u.GlobalPosition().y;
                    l.still = Mathf.Abs(y - l.y) < 1f ? l.still + 1 : 0;                       // NaN on the first look: not still
                    l.y = y;
                    if (l.still < LandedSeconds && Time.time - l.t < LandedMaxWait) continue;
                    _landing.RemoveAt(i);
                    PayDrop(l);
                }
                catch (Exception e) { _landing.RemoveAt(i); NukeStatsPlugin.Log?.LogError("[points] LandingTick: " + e); }
            }
        }

        static void PayDrop(Landing l)
        {
            // The client picks the popup words per reward type and has none for a deploy. Supply drops show the game's
            // "Resupplied units +25.0"; a unit deploy uses the kill style, which names the unit ("M12 Jackknife +25.0")
            // and plays the kill sound. Only the popup: our kill tracking hooks ReportKillAction, which this never calls.
            Pay(l.p, l.u, l.pts, l.supply ? FactionHQ.RewardType.Supply : FactionHQ.RewardType.Kill);
            NukeStatsPlugin.Log?.LogInfo($"[points] +{l.pts:0.#} {NukeStatsPlugin.RawNameOf(l.p)}: {l.what}");
        }

        // blank or not a number = the same as a naval supply drop
        static float AmmoScore() => float.TryParse((AmmoDrop.Value ?? "").Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) && v >= 0f && v <= 500f ? v : SupplyDrop.Value;

        // Score only: no funds (allocation 0), through RewardPlayer so the score popup, the sortie score and our own
        // score event to the bot all happen the way they do for the game's rewards.
        static void Pay(Player p, Unit target, float score, FactionHQ.RewardType type)
        {
            FactionHQ hq = p != null ? p.HQ : null;
            if (hq == null || score <= 0f) return;
            _own = true;
            try { hq.RewardPlayer(p, target, 0f, score, type); }
            finally { _own = false; }
        }
    }

    // Unit deploys and supply drops. 0.35 removed MountedCargo: the server branch of CarriedUnit.Deploy spawns each cargo
    // item and then calls exactly one of these four on it, with the carrying aircraft: RpcAirdrop above 5 m, DeployFromRamp
    // on the ground.
    [HarmonyPatch]
    internal static class CargoPointsPatch
    {
        static bool _fired;
        static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            foreach (var t in new[] { typeof(GroundVehicle), typeof(Container) })
                foreach (var name in new[] { "RpcAirdrop", "DeployFromRamp" })
                    yield return AccessTools.Method(t, name, new[] { typeof(Unit) }) ?? throw new System.MissingMethodException(t.Name, name);
        }
        static void Postfix(Unit __instance, Unit __0)
        {
            NukeStatsPlugin.Trace("CargoPointsPatch");
            if (!_fired) { _fired = true; NukeStatsPlugin.Log?.LogInfo("[diag] cargo deploy hooked (deploy and supply drop points)"); }
            Points.OnCargoDeployed(__0, __instance);
        }
    }

    // Sling loads. Unit.AttachOrDetachSlingHook is overridden by the two kinds of load and runs on the server for every hook-up and
    // release (Aircraft.ApplySlingLoadAttachment).
    [HarmonyPatch]
    internal static class SlingPointsPatch
    {
        static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            foreach (var t in new[] { typeof(GroundVehicle), typeof(Container) })
                yield return AccessTools.DeclaredMethod(t, "AttachOrDetachSlingHook", new[] { typeof(Aircraft), typeof(bool) }) ?? throw new System.MissingMethodException(t.Name, "AttachOrDetachSlingHook");
        }
        static void Prefix(Unit __instance, out bool __state) { __state = false; try { __state = __instance.IsSlung(); } catch { } }
        static bool _fired;
        static void Postfix(Unit __instance, Aircraft __0, bool __1, bool __state)
        {
            if (!_fired) { _fired = true; NukeStatsPlugin.Log?.LogInfo("[diag] sling hook-up hooked (sling load points)"); }
            Points.OnSling(__0, __instance, __state, __1);
        }
    }

    // A destroyed plane near its own base still got the landing bonus, from the crew's exit (Aircraft.ReturnToInventory) or from a rearm
    // request that keeps running on the wreck (Unit, Rearmer.ProcessRearmRequest). Both end here.
    [HarmonyPatch(typeof(Aircraft), "SuccessfulSortie")]
    internal static class NoBonusForWrecksPatch
    {
        static bool Prefix(Aircraft __instance)
        {
            try
            {
                if (!__instance.disabled) return true;
                NukeStatsPlugin.Log?.LogInfo("[points] no landing bonus: the plane is destroyed (" + (__instance.Player != null ? NukeStatsPlugin.RawNameOf(__instance.Player) : "no pilot") + ", " + __instance.definition?.unitName + ")");
                return false;
            }
            catch { return true; }
        }
    }
}
