// AiLaunch.cs: with [AiBuy] on, the AI side launches jets first and buys one before it falls back on helicopters and
// Crickets. It turns a type away inside AiAirportRotation.TrySpawn, so the game moves on to its next type; while no jet or
// plane can launch, everything is allowed as before.
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;

namespace NukeStats
{
    internal static class AiLaunch
    {
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<float> HeliEverySeconds, HeliShare, CricketFreeMinutes;

        static readonly HashSet<string> Jets = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Multirole1", "Fighter1", "SmallFighter1", "Darkreach", "EW1", "FastBomber1" };
        static readonly HashSet<string> Planes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "trainer", "VTOLTrainer1", "CAS1" };
        static readonly HashSet<string> Helis = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "UtilityHelo1", "AttackHelo1", "QuadVTOL1" };
        const string Cricket = "COIN";

        internal static void Initialize(ConfigFile c)
        {
            Enabled = c.Bind("AiLaunch", "Enabled", true,
                "With [AiBuy] on: the AI side launches jets first and buys one with its money when it has none, before falling "
                + "back on helicopters and Crickets. Needs AiAirportRotation. Does nothing while AiBuy is off.");
            HeliEverySeconds = c.Bind("AiLaunch", "HeliEverySeconds", 180f, "While jets can launch, at most one helicopter per this many seconds.");
            HeliShare = c.Bind("AiLaunch", "HeliShare", 0.34f, "While jets can launch, helicopters may hold at most this share of the AI cap.");
            CricketFreeMinutes = c.Bind("AiLaunch", "CricketFreeMinutes", 5f, "Crickets launch freely this long into a match, after that only when no jet or plane can.");
        }

        static FactionHQ _active;
        static bool _vetoHeli, _vetoCricket;
        static readonly Dictionary<FactionHQ, float> _lastHeli = new Dictionary<FactionHQ, float>();
        static readonly System.Reflection.FieldInfo FAirbasesSorted = AccessTools.Field(typeof(FactionHQ), "airbasesSorted");
        static readonly AccessTools.FieldRef<FactionHQ, List<Aircraft>> FActive = AccessTools.FieldRefAccess<FactionHQ, List<Aircraft>>("activeAIAircraft");
        static int _logged;

        static bool Kind(AircraftDefinition d, HashSet<string> set) => d != null && set.Contains(d.jsonKey);

        static List<Airbase> Bases(FactionHQ hq)
        {
            var list = new List<Airbase>();
            try
            {
                if (FAirbasesSorted?.GetValue(hq) is List<(Airbase airbase, float distance)> sorted)
                    foreach (var e in sorted) if (e.airbase != null && !e.airbase.disabled) list.Add(e.airbase);
            }
            catch { }
            return list;
        }

        static bool Launchable(FactionHQ hq, List<Airbase> bases, HashSet<string> set, int floor)
        {
            foreach (var kv in hq.AircraftSupply)
            {
                if (kv.Key == null || !set.Contains(kv.Key.jsonKey) || kv.Value.Count <= floor) continue;
                foreach (var b in bases) if (b.CanSpawnAircraft(kv.Key)) return true;
            }
            return false;
        }

        // FactionHQ.DeployAIAircraft prefix/postfix: decide this check's rules
        internal static void Begin(FactionHQ hq)
        {
            _active = null;
            try
            {
                if (Enabled == null || !Enabled.Value || hq == null || !hq.preventJoin) return;
                if (AiBuy.Enabled == null || !AiBuy.Enabled.Value || !AiBuy.IsListed()) return;
                int enemy = 0; foreach (var other in FactionRegistry.GetAllHQs()) if (other != null && other != hq) enemy += other.GetPlayers(false).Count;
                int friendly = hq.GetPlayers(false).Count;
                float cap = hq.AIAircraftLimit + enemy * hq.addAIPerEnemyPlayer - friendly * hq.reduceAIPerFriendlyPlayer;
                var active = FActive(hq);
                if (active == null || active.Count >= cap) return;                       // the game won't launch anything this check
                var bases = Bases(hq);
                if (bases.Count == 0) return;
                int floor = hq.reserveAirframes + friendly * hq.extraReservesPerPlayer;
                bool jets = Launchable(hq, bases, Jets, floor);
                if (!jets)
                {
                    AiBuy.BuyForLaunch(hq, d => Kind(d, Jets) && bases.Exists(b => b.CanSpawnAircraft(d)), floor);
                    jets = Launchable(hq, bases, Jets, floor);
                }
                bool planes = jets || Launchable(hq, bases, Planes, floor);
                int heliUp = 0; foreach (var a in active) if (a != null && Kind(a.definition as AircraftDefinition, Helis)) heliUp++;
                float now = Time.realtimeSinceStartup;
                bool heliDue = !_lastHeli.TryGetValue(hq, out float last) || now - last >= (HeliEverySeconds != null ? HeliEverySeconds.Value : 180f);
                float mins = 0f; try { mins = NetworkSceneSingleton<MissionManager>.i.MissionTime / 60f; } catch { }
                _vetoHeli = planes && !(heliDue && heliUp < cap * (HeliShare != null ? HeliShare.Value : 0.34f));
                _vetoCricket = planes && mins >= (CricketFreeMinutes != null ? CricketFreeMinutes.Value : 5f);
                _active = hq;
            }
            catch (Exception e) { NukeStatsPlugin.Log?.LogWarning("[ailaunch] " + e.Message); _active = null; }
        }
        internal static void End() { _active = null; }

        // AiAirportRotation.TrySpawn, before the spawn: true = turn this type away so the game tries its next type
        internal static bool Veto(FactionHQ hq, Player player, AircraftDefinition def)
        {
            if (_active == null || player != null || !ReferenceEquals(hq, _active) || def == null) return false;
            bool no = (_vetoHeli && Helis.Contains(def.jsonKey)) || (_vetoCricket && def.jsonKey == Cricket);
            if (no && (++_logged <= 10 || _logged % 200 == 0))
                NukeStatsPlugin.Log?.LogInfo($"[ailaunch] {(hq.faction != null ? hq.faction.factionName : "?")}: {def.jsonKey} turned away, a jet or plane can launch (#{_logged})");
            return no;
        }
        internal static void Launched(FactionHQ hq, Player player, AircraftDefinition def, bool allowed)
        {
            if (allowed && player == null && hq != null && hq.preventJoin && Kind(def, Helis)) _lastHeli[hq] = Time.realtimeSinceStartup;
        }

        [HarmonyPatch(typeof(FactionHQ), "DeployAIAircraft")]
        internal static class DeployPatch
        {
            static void Prefix(FactionHQ __instance) { Begin(__instance); }
            static void Postfix() { End(); }
        }
    }
}
