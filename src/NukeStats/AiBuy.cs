// AiBuy.cs: the AI side buys planes with its team's money, the way players can. Off by default: [AiBuy] Enabled.
//
// The game's own AI never spends money: it launches whatever airframe is in stock. With this on, when a side is under its
// AI cap and has no spare plane of a TriggerTypes type, one is bought into its stock at the price a player pays, from the
// side's pool, picked by Mix weight among the types it can afford, only types the mission builds for that side and one of
// its bases can launch. The AI side earns what the other side's players earn (MatchIncome), plus IncomePerMinute and
// IncomePerPlayer if set.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using NuclearOption.Networking;
using NuclearOption.SavedMission;
using UnityEngine;

namespace NukeStats
{
    internal static class AiBuy
    {
        internal static ConfigEntry<bool> Enabled, MatchIncome, HumanSide;
        internal static ConfigEntry<string> Missions, Mix, TriggerTypes;
        internal static ConfigEntry<float> CooldownSeconds, HumanKeepFunds, IncomePerMinute, IncomePerPlayer;

        static readonly Dictionary<string, string> Code = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Cricket", "COIN" }, { "Compass", "trainer" }, { "Vagrant", "VTOLTrainer1" }, { "Vortex", "SmallFighter1" },
            { "Revoker", "Fighter1" }, { "Ifrit", "Multirole1" }, { "Brawler", "CAS1" }, { "Medusa", "EW1" },
            { "Tarantula", "QuadVTOL1" }, { "Chicane", "AttackHelo1" }, { "Ibis", "UtilityHelo1" }, { "Alkyon", "FastBomber1" },
            { "Darkreach", "Darkreach" }, { "UFO", "UFO" },
            { "Hammerhead", "UCAV1" }, { "Mercator", "CargoJet1" },   // new in 0.35
        };

        internal static void Initialize(ConfigFile c)
        {
            Enabled = c.Bind("AiBuy", "Enabled", false,
                "The AI side buys planes with its team's money when it is under its AI cap and has no spare plane of a TriggerTypes "
                + "type. Off by default. Live.");
            Missions = c.Bind("AiBuy", "Missions", "Escalation,Terminal Control",
                "Comma-separated mission-name PREFIXES (case-insensitive) it works on. Blank = nowhere. Live.");
            Mix = c.Bind("AiBuy", "Mix", "Ifrit:30,Revoker:30,Vortex:30,Darkreach:15,Medusa:15,Alkyon:6,Compass:6,Vagrant:6,Brawler:2,Cricket:2,Ibis:2,Chicane:2,Tarantula:0.5",
                "Plane:weight the AI buys by (only types the mission has a factory for on that side, and only ones the pool can afford).");
            TriggerTypes = c.Bind("AiBuy", "TriggerTypes", "Ifrit,Revoker,Vortex,Darkreach,Medusa",
                "The AI buys only when it has none of these spare (of the ones its side builds).");
            CooldownSeconds = c.Bind("AiBuy", "CooldownSeconds", 20f, "At most one purchase per AI side every this many seconds.");
            MatchIncome = c.Bind("AiBuy", "MatchIncome", true,
                "Income: whenever a human side pays its players (every 30 s), the AI side's pool gets the same amount.");
            IncomePerMinute = c.Bind("AiBuy", "IncomePerMinute", 0f,
                "Extra income for the AI side: this much ($M) a minute of match time, on top of MatchIncome, paid every 30 s. 0 = none. Live.");
            IncomePerPlayer = c.Bind("AiBuy", "IncomePerPlayer", 0f,
                "Extra income for the AI side: this much ($M) a minute for every player on the other side. 0 = none. Live.");
            HumanSide = c.Bind("AiBuy", "HumanSide", false,
                "The human side's AI also buys planes with its side's money, by the same rules. No income is added to that side. Live.");
            HumanKeepFunds = c.Bind("AiBuy", "HumanKeepFunds", 500f,
                "The human side's AI never spends its side's pool below this ($M). That pool also pays that side's players every 30 s. Live.");
        }

        static bool Listed()
        {
            string raw = Missions != null ? Missions.Value : null, name = null;
            try { name = MissionManager.CurrentMission != null ? MissionManager.CurrentMission.Name : null; } catch { }
            if (string.IsNullOrEmpty(raw) || string.IsNullOrEmpty(name)) return false;
            foreach (var part in raw.Split(','))
            {
                var p = part.Trim();
                if (p.Length > 0 && name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        internal static bool IsListed() => Listed();

        internal static bool BuyForLaunch(FactionHQ hq, Func<AircraftDefinition, bool> want, int floor)
        {
            try
            {
                var mix = MixFor(hq);
                float funds = hq.factionFunds, total = 0f;
                var ok = new List<KeyValuePair<AircraftDefinition, float>>();
                foreach (var m in mix) if (m.Key.value <= funds && want(m.Key)) { ok.Add(m); total += m.Value; }
                if (total <= 0f) return false;
                float pick = (float)_rng.NextDouble() * total;
                AircraftDefinition def = ok[ok.Count - 1].Key;
                foreach (var m in ok) { pick -= m.Value; if (pick <= 0f) { def = m.Key; break; } }
                int need = Math.Max(1, floor + 1 - (hq.AircraftSupply.TryGetValue(def, out var cur) ? cur.Count : 0));
                float price = def.value * need;
                if (price > funds) return false;
                hq.AddSupplyUnit(def, need);
                hq.AddFunds(-price);
                string fac = hq.faction != null ? hq.faction.factionName : "?";
                _spent[fac] = (_spent.TryGetValue(fac, out var sp) ? sp : 0f) + price;
                if (!_bought.TryGetValue(fac, out var bl)) _bought[fac] = bl = new List<string>();
                bl.Add(def.jsonKey);
                NukeStatsPlugin.Log?.LogInfo($"[aibuy] {fac} bought {need} {def.jsonKey} for ${price:0.#}M to launch (pool {funds:0} -> {hq.factionFunds:0}): no jet in stock");
                return true;
            }
            catch (Exception e) { NukeStatsPlugin.Log?.LogWarning("[aibuy] buy for launch: " + e.Message); return false; }
        }

        // ---- the mix for one side: (definition, weight), only types the mission builds for that side
        static object _mixMission; static string _mixRaw;
        static readonly Dictionary<string, List<KeyValuePair<AircraftDefinition, float>>> _mix = new Dictionary<string, List<KeyValuePair<AircraftDefinition, float>>>();
        static List<KeyValuePair<AircraftDefinition, float>> MixFor(FactionHQ hq)
        {
            object mission = null; try { mission = MissionManager.CurrentMission; } catch { }
            string raw = Mix != null ? Mix.Value : "";
            if (!ReferenceEquals(mission, _mixMission) || !ReferenceEquals(raw, _mixRaw)) { _mix.Clear(); _mixMission = mission; _mixRaw = raw; }
            string fac = hq.faction != null ? hq.faction.factionName : "";
            if (_mix.TryGetValue(fac, out var cached)) return cached;
            var built = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var b in ((Mission)mission).buildings)
                    if (b != null && b.factoryOptions != null && string.Equals(b.faction, fac, StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrEmpty(b.factoryOptions.productionType))
                        built.Add(b.factoryOptions.productionType);
            }
            catch { }
            var list = new List<KeyValuePair<AircraftDefinition, float>>();
            foreach (var part in (raw ?? "").Split(','))
            {
                var kv = part.Split(':');
                if (kv.Length != 2 || !Code.TryGetValue(kv[0].Trim(), out var key) || !built.Contains(key)) continue;
                if (!float.TryParse(kv[1].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float w) || w <= 0f) continue;
                AircraftDefinition def = null;
                try { foreach (var d in Encyclopedia.i.aircraft) if (d != null && string.Equals(d.jsonKey, key, StringComparison.OrdinalIgnoreCase)) { def = d; break; } } catch { }
                if (def != null) list.Add(new KeyValuePair<AircraftDefinition, float>(def, w));
            }
            _mix[fac] = list;
            float wsum = 0f; foreach (var x in list) wsum += x.Value;
            NukeStatsPlugin.Log?.LogInfo($"[aibuy] {fac}{(hq.preventJoin ? "" : " (human side)")} can buy: " + (list.Count == 0 ? "nothing (no Mix type has a factory on this side)"
                : string.Join(", ", list.ConvertAll(x => $"{x.Key.jsonKey} {100f * x.Value / wsum:0.#}% (${x.Key.value:0.#}M)"))));
            return list;
        }

        static string _trigRaw; static readonly HashSet<string> _trig = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static bool IsTrigger(AircraftDefinition d)
        {
            string raw = TriggerTypes != null ? TriggerTypes.Value : "";
            if (!ReferenceEquals(raw, _trigRaw))
            {
                _trig.Clear(); _trigRaw = raw;
                foreach (var part in (raw ?? "").Split(',')) if (Code.TryGetValue(part.Trim(), out var key)) _trig.Add(key);
            }
            return d != null && _trig.Contains(d.jsonKey);
        }

        static readonly FieldInfo _activeField = AccessTools.Field(typeof(FactionHQ), "activeAIAircraft");
        static readonly Dictionary<FactionHQ, float> _cool = new Dictionary<FactionHQ, float>();
        static readonly Dictionary<string, float> _income = new Dictionary<string, float>(), _spent = new Dictionary<string, float>();
        static readonly Dictionary<string, List<string>> _bought = new Dictionary<string, List<string>>();
        static readonly System.Random _rng = new System.Random();
        static float _next, _nextSummary;

        static int _warned;
        static void Warn(string what) { if (++_warned <= 10 || _warned % 500 == 0) NukeStatsPlugin.Log?.LogWarning($"[aibuy] {what} (#{_warned})"); }

        // players on the other side(s), the number the game's own AI limit uses
        static int Opponents(FactionHQ hq)
        {
            int n = 0;
            foreach (var other in FactionRegistry.GetAllHQs()) if (other != null && other != hq) n += other.GetPlayers(false).Count;
            return n;
        }

        // the types one of the side's bases can launch: a working hangar that takes the type, busy or not (CanSpawnAircraft also says no
        // while a hangar's doors cycle). null = could not be read, then every type counts as before
        static HashSet<AircraftDefinition> Launchable(FactionHQ hq)
        {
            try
            {
                var set = new HashSet<AircraftDefinition>();
                foreach (var ab in hq.GetAirbases())
                    if (ab != null && !ab.disabled) foreach (var d in ab.GetAvailableAircraft()) if (d != null) set.Add(d);
                return set;
            }
            catch (Exception e) { Warn("hangars: " + e.Message); return null; }
        }

        // IncomePerMinute + IncomePerPlayer, paid every 30 s of match time (the game's clock: nothing for a paused server, and a new match
        // starts its own count)
        static object _payMission; static float _paidAt;
        static readonly Dictionary<string, float> _flat = new Dictionary<string, float>();
        static void PayIncome()
        {
            float perMin = Math.Max(0f, IncomePerMinute != null ? IncomePerMinute.Value : 0f), perPlayer = Math.Max(0f, IncomePerPlayer != null ? IncomePerPlayer.Value : 0f);
            object mission = null; try { mission = MissionManager.CurrentMission; } catch { }
            float t = Time.time;
            if (!ReferenceEquals(mission, _payMission) || t < _paidAt)
            {
                _payMission = mission; _paidAt = t;
                _income.Clear(); _flat.Clear(); _spent.Clear(); _bought.Clear(); _cool.Clear();   // the 5 minute lines count this match only
                _nextSummary = Time.realtimeSinceStartup + 300f;
                if (perMin + perPlayer > 0f)
                    NukeStatsPlugin.Log?.LogInfo($"[aibuy] new match: the AI side gets ${perMin:0.#}M a minute + ${perPlayer:0.#}M a minute per player on the other side, every 30 s");
                return;
            }
            float dt = t - _paidAt;
            if (dt < 30f) return;
            _paidAt = t;
            if (dt > 60f) dt = 60f;   // switched off, or on another mission, in between: that time is not paid afterwards
            if (perMin + perPlayer <= 0f) return;
            foreach (var hq in FactionRegistry.GetAllHQs())
            {
                if (hq == null || !hq.preventJoin) continue;
                float pay = (perMin + perPlayer * Opponents(hq)) * dt / 60f;
                if (pay <= 0f) continue;
                hq.AddFunds(pay);   // never AddBonusFunds: DistributeFunds takes bonus income back out of the pool
                string fac = hq.faction != null ? hq.faction.factionName : "?";
                _flat[fac] = (_flat.TryGetValue(fac, out var v) ? v : 0f) + pay;
            }
        }

        // 1 Hz from PeriodicTick; acts every 2 s
        internal static void Tick()
        {
            try
            {
                if (Enabled == null || !Enabled.Value) return;
                float now = Time.realtimeSinceStartup;
                if (now < _next) return;
                _next = now + 2f;
                bool running = false; try { running = MissionManager.IsRunning; } catch { }
                if (!running || !Listed()) return;
                try { PayIncome(); } catch (Exception e) { Warn("income: " + e.Message); }   // never stops the buying
                bool humanOn = HumanSide != null && HumanSide.Value;
                float keep = Math.Max(0f, HumanKeepFunds != null ? HumanKeepFunds.Value : 0f);
                foreach (var hq in FactionRegistry.GetAllHQs())
                {
                    if (hq == null) continue;
                    bool isHuman = !hq.preventJoin;
                    if (isHuman && !humanOn) continue;
                    try
                    {
                        int enemy = Opponents(hq);
                        int friendly = hq.GetPlayers(false).Count;
                        float cap = hq.AIAircraftLimit + enemy * hq.addAIPerEnemyPlayer - friendly * hq.reduceAIPerFriendlyPlayer;
                        int active = (_activeField?.GetValue(hq) as System.Collections.ICollection)?.Count ?? 0;
                        if (active >= cap) continue;
                        var mix = MixFor(hq);
                        if (mix.Count == 0) continue;
                        int floor = hq.reserveAirframes + friendly * hq.extraReservesPerPlayer;
                        var can = Launchable(hq);
                        if (can != null) { mix = mix.FindAll(m => can.Contains(m.Key)); if (mix.Count == 0) continue; }
                        bool trig = mix.Exists(m => IsTrigger(m.Key)), spare = false;
                        foreach (var m in mix)
                            if ((!trig || IsTrigger(m.Key)) && hq.AircraftSupply.TryGetValue(m.Key, out var rs) && rs.Count > floor) { spare = true; break; }
                        if (spare) continue;
                        if (_cool.TryGetValue(hq, out float until) && now < until) continue;
                        float funds = hq.factionFunds, total = 0f;
                        float spend = isHuman ? funds - keep : funds;   // what this side may spend: the AI side all of it, the human side above HumanKeepFunds
                        foreach (var m in mix) if (m.Key.value <= spend) total += m.Value;
                        if (total <= 0f) continue;
                        float pick = (float)_rng.NextDouble() * total;
                        AircraftDefinition def = null;
                        foreach (var m in mix) { if (m.Key.value > spend) continue; pick -= m.Value; if (pick <= 0f) { def = m.Key; break; } }
                        if (def == null) continue;
                        int need = floor + 1 - (hq.AircraftSupply.TryGetValue(def, out var cur) ? cur.Count : 0);
                        if (need < 1) need = 1;
                        float price = def.value * need;
                        if (price > spend) continue;
                        int toPlayers = 0;
                        if (isHuman)
                        {
                            // one at a time: a player waiting on a reserve of this type would take a whole multi-unit call as one airframe
                            int before = hq.AircraftSupply.TryGetValue(def, out var s0) ? s0.Count : 0;
                            for (int i = 0; i < need; i++) hq.AddSupplyUnit(def, 1);
                            toPlayers = need - ((hq.AircraftSupply.TryGetValue(def, out var s1) ? s1.Count : 0) - before);
                        }
                        else hq.AddSupplyUnit(def, need);
                        hq.AddFunds(-price);
                        _cool[hq] = now + Math.Max(1f, CooldownSeconds != null ? CooldownSeconds.Value : 20f);
                        string fac = hq.faction != null ? hq.faction.factionName : "?";
                        _spent[fac] = (_spent.TryGetValue(fac, out var sp) ? sp : 0f) + price;
                        if (!_bought.TryGetValue(fac, out var bl)) _bought[fac] = bl = new List<string>();
                        bl.Add(def.jsonKey);
                        if (isHuman)
                            NukeStatsPlugin.Log?.LogInfo($"[aibuy] {fac} (human side) bought {need} {def.jsonKey} for ${price:0.#}M (pool {funds:0} -> {hq.factionFunds:0}"
                                + (keep > 0f ? $", keeps {keep:0}" : "") + $"); AI {active}/{cap:0.#} up, no spare Ifrit/Revoker/Vortex/Darkreach/Medusa above the players' reserve of {floor}"
                                + (toPlayers > 0 ? $"; {toPlayers} went to player(s) waiting on a reserve" : ""));
                        else
                            NukeStatsPlugin.Log?.LogInfo($"[aibuy] {fac} bought {need} {def.jsonKey} for ${price:0.#}M (pool {funds:0} -> {hq.factionFunds:0}); AI {active}/{cap:0.#} up, no spare Ifrit/Revoker/Vortex/Darkreach/Medusa");
                    }
                    catch (Exception e) { Warn((isHuman ? "human side: " : "AI side: ") + e.Message); }   // one side never stops the other's turn
                }
                if (now >= _nextSummary)
                {
                    _nextSummary = now + 300f;
                    foreach (var hq in FactionRegistry.GetAllHQs())
                    {
                        if (hq == null) continue;
                        string fac = hq.faction != null ? hq.faction.factionName : "?";
                        if (!hq.preventJoin)
                        {
                            _spent.TryGetValue(fac, out float hsp);
                            int hn = _bought.TryGetValue(fac, out var hbl) ? hbl.Count : 0;
                            if (humanOn || hsp > 0f)
                                NukeStatsPlugin.Log?.LogInfo($"[aibuy] {fac} (human side) last 5 min: spent ${hsp:0}M on {hn} plane(s), pool now ${hq.factionFunds:0}M (keeps ${keep:0}M)");
                            if (hsp != 0f) _spent[fac] = 0f;
                            if (hbl != null) hbl.Clear();
                            continue;
                        }
                        _income.TryGetValue(fac, out float inc); _spent.TryGetValue(fac, out float sp2); _flat.TryGetValue(fac, out float fl);
                        int n = _bought.TryGetValue(fac, out var bl2) ? bl2.Count : 0;
                        NukeStatsPlugin.Log?.LogInfo($"[aibuy] {fac} last 5 min: income ${inc + fl:0}M (${fl:0}M set, ${inc:0}M matched), spent ${sp2:0}M on {n} plane(s), pool now ${hq.factionFunds:0}M");
                        _income[fac] = 0f; _spent[fac] = 0f; _flat[fac] = 0f; if (bl2 != null) bl2.Clear();
                    }
                }
            }
            catch (Exception e) { Warn("tick: " + e.Message); }
        }

        // income: what a human side's pool pays its players, the AI side's pool gets too
        internal static void OnPaid(FactionHQ payer, float paid)
        {
            try
            {
                if (Enabled == null || !Enabled.Value || MatchIncome == null || !MatchIncome.Value || paid <= 0.001f) return;
                if (payer == null || payer.preventJoin || !Listed()) return;
                foreach (var hq in FactionRegistry.GetAllHQs())
                {
                    if (hq == null || hq == payer || !hq.preventJoin) continue;
                    hq.AddFunds(paid);
                    string fac = hq.faction != null ? hq.faction.factionName : "?";
                    _income[fac] = (_income.TryGetValue(fac, out var v) ? v : 0f) + paid;
                }
            }
            catch (Exception e) { NukeStatsPlugin.Log?.LogWarning("[aibuy] income: " + e.Message); }
        }

        internal static void Status()
        {
            try
            {
                var parts = new List<string>();
                foreach (var hq in FactionRegistry.GetAllHQs())
                {
                    if (hq == null) continue;
                    string fac = hq.faction != null ? hq.faction.factionName : "?";
                    string line = $"{fac}{(hq.preventJoin ? " (AI)" : "")} pool ${hq.factionFunds:0}M";
                    if (!hq.preventJoin)
                    {
                        _spent.TryGetValue(fac, out float hsp);
                        int hn = _bought.TryGetValue(fac, out var hbl) ? hbl.Count : 0;
                        if ((HumanSide != null && HumanSide.Value) || hsp > 0f) line += $" (human side spent ${hsp:0}M on {hn} plane(s) since the last summary)";
                    }
                    else
                    {
                        var can = Launchable(hq); int active = (_activeField?.GetValue(hq) as System.Collections.ICollection)?.Count ?? 0;
                        line += $", AI {active}/{hq.AIAircraftLimit + Opponents(hq) * hq.addAIPerEnemyPlayer - hq.GetPlayers(false).Count * hq.reduceAIPerFriendlyPlayer:0.#} up, stock "
                            + string.Join(" ", MixFor(hq).ConvertAll(m => $"{m.Key.jsonKey} {(hq.AircraftSupply.TryGetValue(m.Key, out var c) ? c.Count : 0)}{(can == null || can.Contains(m.Key) ? "" : " (no hangar)")}"));
                    }
                    parts.Add(line);
                }
                NukeStatsPlugin.Log?.LogInfo($"[aibuy] status: enabled {Enabled?.Value} listed {Listed()} income {MatchIncome?.Value} + ${IncomePerMinute?.Value:0.#}M a minute + ${IncomePerPlayer?.Value:0.#}M per player, human side {HumanSide?.Value} keep ${HumanKeepFunds?.Value:0}M; " + string.Join(", ", parts));
            }
            catch (Exception e) { NukeStatsPlugin.Log?.LogWarning("[aibuy] status: " + e.Message); }
        }

        // FactionHQ.DistributeFunds (private, every 30 s): what it took out of the pool went to that side's players
        [HarmonyPatch]
        internal static class DistributeFundsPatch
        {
            static MethodBase TargetMethod()
            {
                var m = AccessTools.Method(typeof(FactionHQ), "DistributeFunds");
                if (m == null) { NukeStatsPlugin.Log?.LogError("[aibuy] FactionHQ.DistributeFunds not found in this game build: no AI income"); return null; }
                if (PatchSafety.IsShared(m)) { NukeStatsPlugin.Log?.LogError("[aibuy] DistributeFunds is a generic type's method here: not hooked"); return null; }
                return m;
            }
            static void Prefix(FactionHQ __instance, out float __state) { __state = __instance != null ? __instance.factionFunds : 0f; }
            static void Postfix(FactionHQ __instance, float __state)
            {
                if (__instance == null) return;
                AiBuy.OnPaid(__instance, __state - __instance.factionFunds);
            }
        }
    }
}
