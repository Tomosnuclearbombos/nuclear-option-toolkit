// PingMarkers.cs: ENEMY and HELP pings as the game's own objective markers, for players without the Task Board mod (off by default, [Pings] Markers).
// Nothing is spawned or moved here.
//   - The mission that is SENT gets two more objectives per side and a stock of spare names. The server's own mission is put back at once, so its AI,
//     scoring and win conditions never meet them.
//   - A plane or vehicle that spawns during the match gets the next spare name. The game can already put a marker on a unit it knows by name.
//   - Which markers are open goes to one player at a time. The shared list stays empty: the other side's games are told nothing, a pilot sees no HELP
//     on their own plane, and each player can switch the markers off.
//   - Buildings that belong to the map have names too, but they are only there once the map is loaded, after the mission is sent. So they are noted
//     while a map runs and kept in a file for this game version: from its second mission on a map, a server can mark them.
// A marker is only open while the side sees the unit. A bare spot has no unit to sit on: that ping is only told, if Messages is on.
// Seen by players: two more lines in the Objectives tab for the whole mission, and the markers share the mission's three places on the HUD.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Mirage;
using Mirage.Collections;
using Mirage.Serialization;
using NuclearOption.Networking;
using NuclearOption.SavedMission;
using NuclearOption.SavedMission.Objectives;
using UnityEngine;

namespace NukeStats
{
    internal static class PingMarkers
    {
        const int Planes = 600, Others = 2400;                         // most used in one recorded match: 491 players' planes, 2,018 others
        const float HelpLasts = 180f, UnitLasts = 300f, UnseenLasts = 90f;
        const string Card = "Unit ";
        const BindingFlags All = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        sealed class Team { public string Faction, Enemy, Help; public readonly Dictionary<string, int> E = new Dictionary<string, int>(StringComparer.Ordinal), H = new Dictionary<string, int>(StringComparer.Ordinal); }
        sealed class Extra { public Mission Mission; public readonly List<SavedContainer> Cards = new List<SavedContainer>(); public readonly List<SavedObjective> Goals = new List<SavedObjective>(); public readonly List<Team> Teams = new List<Team>(); }
        sealed class Mark { public Unit Unit; public FactionHQ Hq; public bool Help, Seen; public HashSet<string> Mod; public float Ends, Until; public int Index; }
        sealed class Told { public int Round; public Team Team; public string Enemy = "", Help = ""; public bool Hinted; }

        static Extra _extra;
        static int _plane, _other, _round, _warned;
        static bool _planesOut, _othersOut;
        static float _next;
        static readonly Dictionary<string, Mark> _marks = new Dictionary<string, Mark>(StringComparer.Ordinal);   // one of each kind for each pilot
        static readonly ConditionalWeakTable<INetworkPlayer, Told> _told = new ConditionalWeakTable<INetworkPlayer, Told>();
        static readonly FieldInfo CurrentField = typeof(NetworkMission).GetField("current", All);
        static readonly FieldInfo NamesField = typeof(MissionManager).GetField("activeObjectiveNames", All), DataField = typeof(MissionManager).GetField("activeObjectiveData", All);
        static readonly MethodInfo Copy = typeof(object).GetMethod("MemberwiseClone", All);

        static void Info(string s) => NukeStatsPlugin.Log?.LogInfo("[pingmarkers] " + s);
        internal static void Warn(string s) { if (++_warned <= 20 || _warned % 500 == 0) NukeStatsPlugin.Log?.LogWarning($"[pingmarkers] {s} (#{_warned})"); }

        // ------------------------------------------------------------------ into the mission as it is sent, and out again
        internal static object BeforeSend(NetworkMission net, Mission mission)
        {
            if (mission != null && !ReferenceEquals(mission, Mission.NullMission) && ReferenceEquals(((NetworkMission.SyncMission)CurrentField.GetValue(net)).Mission, mission)) return null;   // the game skips it too
            _extra = null; _marks.Clear(); _plane = _other = 0; _planesOut = _othersOut = false; _round++;
            if (mission == null || ReferenceEquals(mission, Mission.NullMission) || !Pings.WantsMarkers) return null;
            var x = Build(mission);
            if (x == null) return null;
            // written once on a copy first: the game takes no part over 64 KB, and a mission that fails while it is sent would not load for anybody
            var trial = (Mission)Copy.Invoke(mission, null);
            trial.containers = mission.containers.Concat(x.Cards).ToList();
            trial.objectives = mission.objectives.Concat(x.Goals).ToList();
            int bytes = NetworkMission.PartSender.Create(new NetworkMission.SyncMission(trial)).TotalBytes;
            mission.containers.AddRange(x.Cards);
            mission.objectives.AddRange(x.Goals);
            _extra = x;
            Info($"'{mission.Name}': {x.Teams.Count} side(s), {x.Cards.Count} spare names, {bytes} bytes to each player");
            return x;
        }

        internal static void AfterSend(object state, Exception failed)
        {
            if (!(state is Extra x)) return;
            var cards = new HashSet<object>(x.Cards); var goals = new HashSet<object>(x.Goals);
            x.Mission.containers.RemoveAll(cards.Contains);
            x.Mission.objectives.RemoveAll(goals.Contains);
            if (failed != null) _extra = null;
        }

        static Extra Build(Mission m)
        {
            var x = new Extra { Mission = m };
            var units = m.aircraft.Cast<SavedUnit>().Concat(m.vehicles).Concat(m.ships).Concat(m.buildings).Where(u => !string.IsNullOrEmpty(u.UniqueName)).ToList();
            var used = new HashSet<string>(units.Select(u => u.UniqueName), StringComparer.Ordinal);
            foreach (var c in m.containers) used.Add(c.UniqueName ?? "");
            foreach (var s in m.scenery) used.Add(s.UniqueName ?? "");
            for (int i = 1; i <= Planes + Others; i++)
            {
                if (used.Contains(Card + i)) { Warn($"'{m.Name}' has a unit called {Card + i}: no markers in it"); return null; }
                x.Cards.Add(new SavedContainer { private_uniqueName = Card + i });
            }
            var map = MapNames(MapOf(m));
            foreach (var f in m.factions)
            {
                if (f.preventJoin || string.IsNullOrEmpty(f.factionName)) continue;
                var t = new Team { Faction = f.factionName, Enemy = "TB_PING_ENEMY_" + f.factionName, Help = "TB_PING_HELP_" + f.factionName };
                var enemy = new DestroyUnitSavedObjective(t.Enemy) { Faction = t.Faction, DisplayName = "ENEMY", completeOrder = CompleteOrder.CompleteAny };
                if (Pings.WantsEnemy)
                {
                    foreach (var u in units) if (!string.IsNullOrEmpty(u.faction) && u.faction != t.Faction && u.faction != "Neutral") Put(t.E, u.UniqueName);
                    foreach (var c in x.Cards) Put(t.E, c.private_uniqueName);
                    foreach (string n in map) if (!used.Contains(n)) Put(t.E, n);   // last: should a player's game miss one, only these would be off
                    enemy.targetUnits.AddRange(t.E.Keys);
                    x.Goals.Add(enemy);
                }
                var help = new ReachUnitsSavedObjective(t.Help) { Faction = t.Faction, DisplayName = "HELP", completeOrder = CompleteOrder.CompleteAny };
                if (Pings.WantsHelp)
                {
                    for (int i = 1; i <= Planes; i++) Put(t.H, Card + i);
                    foreach (string n in t.H.Keys) help.targets.Add(new SavedReachUnitData { TargetUnit = n, Range = 0f });
                    x.Goals.Add(help);
                }
                x.Teams.Add(t);
            }
            return x.Goals.Count == 0 ? null : x;
        }

        // ------------------------------------------------------------------ the map's own buildings
        const string MapUnit = "<MAP_UNIT>++";
        static string MapFile => Path.Combine(BepInEx.Paths.GameRootPath, "plugin_mapunits.txt");      // first line the game version, then a line for each map: map|name|name...
        static Dictionary<string, List<string>> _maps;

        // a mission without a map of its own gets the default one
        static string MapOf(Mission m) => NuclearOption.SceneLoading.MapLoader.i.TryResolveKey(m.MapKey, out var d) ? d.name.Replace("|", "") : "";

        static List<string> MapNames(string path)
        {
            if (_maps == null)
            {
                _maps = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                try
                {
                    var lines = File.Exists(MapFile) ? File.ReadAllLines(MapFile) : new string[0];
                    if (lines.Length > 0 && lines[0] == Application.buildGUID)       // another game version may have other buildings
                        foreach (string l in lines.Skip(1)) { var w = l.Split('|'); if (w.Length > 1) _maps[w[0]] = w.Skip(1).Where(n => n.StartsWith(MapUnit, StringComparison.Ordinal)).ToList(); }
                }
                catch (Exception e) { Warn("map buildings: " + e.Message); }
            }
            return _maps.TryGetValue(path ?? "", out var names) ? names : new List<string>();
        }

        // once a mission, with the map there
        static void NoteMap(string path)
        {
            try
            {
                var names = UnitRegistry.allUnits.Where(u => u is Building && !(u is Scenery) && !string.IsNullOrEmpty(u.MapUniqueName) && u.MapUniqueName.StartsWith(MapUnit, StringComparison.Ordinal) && u.MapUniqueName.IndexOf('|') < 0)
                    .Select(u => u.MapUniqueName).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
                if (names.Count == 0 || names.All(MapNames(path).Contains)) return;      // one destroyed before now is no reason to forget it
                _maps[path ?? ""] = names.Union(MapNames(path)).OrderBy(n => n, StringComparer.Ordinal).ToList();
                File.WriteAllLines(MapFile + ".tmp", new[] { Application.buildGUID }.Concat(_maps.Select(m => m.Key + "|" + string.Join("|", m.Value))));
                if (File.Exists(MapFile)) File.Delete(MapFile);
                File.Move(MapFile + ".tmp", MapFile);
                Info($"{names.Count} buildings of the map noted: their pings show as markers from the next mission on it");
            }
            catch (Exception e) { Warn("map buildings: " + e.Message); }
        }

        static void Put(Dictionary<string, int> names, string n) { if (!names.ContainsKey(n)) names.Add(n, names.Count); }

        // ------------------------------------------------------------------ a unit spawns: the next spare name. Never a building: a late joiner's game expects its own entry for one.
        internal static void OnUnit(Unit u)
        {
            if (_extra == null || !string.IsNullOrEmpty(u.UniqueName) || u.NetworkHQ == null) return;
            if (u is Aircraft a && a.playerRef.Valid()) { if (_plane < Planes) u.NetworkUniqueName = Card + ++_plane; else Out(ref _planesOut, "players' planes"); }
            else if (u is Aircraft || u is GroundVehicle) { if (_other < Others) u.NetworkUniqueName = Card + (Planes + ++_other); else Out(ref _othersOut, "vehicles and AI planes"); }
        }

        static void Out(ref bool said, string what)
        {
            if (said) return;
            said = true;
            Info($"spare names for {what} used up: no markers on new ones until the next mission");
        }

        // ------------------------------------------------------------------ a ping. Without a unit there is nothing to put a marker on.
        internal static void Place(Player p, string sid, bool help, Unit unit)
        {
            if (_extra == null || !(help ? Pings.WantsHelp : Pings.WantsEnemy) || p.HQ == null) return;
            if (help && unit != p.Aircraft) return;              // HELP for a spot on the map
            if (unit == null || unit.disabled || !help && (unit.NetworkHQ == null || unit.NetworkHQ == p.HQ)) return;
            var team = _extra.Teams.Find(t => t.Faction == p.HQ.faction?.factionName);
            if (team == null || !(help ? team.H : team.E).TryGetValue(unit.UniqueName ?? "", out int index)) return;
            float now = Time.realtimeSinceStartup, ends = now + (help ? HelpLasts : UnitLasts);
            bool seen = help || p.HQ.IsTargetBeingTracked(unit);       // known but out of sight: the marker opens if the side finds it again
            _marks[Key(sid, help)] = new Mark { Unit = unit, Hq = p.HQ, Mod = DrawnByMod(p), Help = help, Seen = seen, Ends = ends, Until = seen ? ends : Mathf.Min(ends, now + UnseenLasts), Index = index };
            _next = 0f;
        }

        static string Key(string sid, bool help) => help ? sid + " help" : sid;
        internal static void Forget(string sid, bool help) => _marks.Remove(Key(sid, help));

        // Between players with the mod it draws its own markers, but only for who was on the side when the ping was made: it is sent once.
        static HashSet<string> DrawnByMod(Player p)
        {
            var on = new HashSet<string>(StringComparer.Ordinal);
            if (Pings.HasMod(p)) foreach (var q in NukeStatsPlugin.Humans()) if (q != null && q.HQ == p.HQ && Pings.HasMod(q)) on.Add(NukeStatsPlugin.Sid(q));
            return on;
        }

        // ------------------------------------------------------------------ every frame, works five times a second
        internal static void Tick()
        {
            if (_extra == null) return;
            float now = Time.realtimeSinceStartup;
            if (now < _next) return;
            _next = now + 0.2f;
            try
            {
                if (!MissionManager.IsRunning || !ReferenceEquals(MissionManager.CurrentMission, _extra.Mission)) return;
                Open();
                List<string> over = null;
                foreach (var kv in _marks)
                {
                    var m = kv.Value;
                    bool gone = !(m.Help ? Pings.WantsHelp : Pings.WantsEnemy) || m.Unit == null || m.Unit.disabled || m.Hq == null || !m.Help && (m.Unit.NetworkHQ == null || m.Unit.NetworkHQ == m.Hq);   // or captured
                    if (!gone && !m.Help)
                    {
                        bool seen = m.Hq.IsTargetBeingTracked(m.Unit);
                        if (seen != m.Seen) { m.Seen = seen; m.Until = seen ? m.Ends : Mathf.Min(m.Ends, now + UnseenLasts); }
                    }
                    if (gone || now >= m.Until) (over ?? (over = new List<string>())).Add(kv.Key);
                }
                if (over != null) foreach (string k in over) _marks.Remove(k);
                foreach (var p in NukeStatsPlugin.Humans())
                {
                    var conn = p != null && p.HQ != null ? p.Owner : null;     // with a side the mission is there too, and with it the two lists
                    if (conn == null || conn.IsHost) continue;
                    var team = _extra.Teams.Find(t => t.Faction == p.HQ.faction?.factionName);
                    var told = _told.GetOrCreateValue(conn);
                    if (told.Round != _round) { told.Round = _round; told.Team = null; told.Enemy = told.Help = ""; }
                    if (team == null) continue;
                    if (told.Team != null && told.Team != team)        // changed side: close what is open for the old one
                    {
                        Send(conn, told.Team.Enemy, new List<int>(), ref told.Enemy);
                        Send(conn, told.Team.Help, new List<int>(), ref told.Help);
                    }
                    told.Team = team;
                    string sid = NukeStatsPlugin.Sid(p);
                    List<int> enemy = Of(p, sid, false), help = Of(p, sid, true);
                    Send(conn, team.Enemy, enemy, ref told.Enemy);
                    Send(conn, team.Help, help, ref told.Help);
                    if (told.Hinted || enemy.Count + help.Count == 0 || PlayerMenu.MarkersChoice(sid) >= 0) continue;
                    told.Hinted = true;                                // once per connection, to who never chose
                    NukeStatsPlugin.Instance?.TellPlayer(p, "<color=#CFCFCF>Your team's pings show as markers. Switch them off with</color> <color=#55FF55>/menu markers|off</color>");
                }
            }
            catch (Exception e) { Warn("tick: " + e); }
        }

        static List<int> Of(Player p, string sid, bool help)
        {
            var l = new List<int>();
            foreach (var m in _marks.Values)
                if (m.Help == help && m.Seen && m.Hq == p.HQ && m.Unit != p.Aircraft && !l.Contains(m.Index) && !m.Mod.Contains(sid) && Pings.MarkersOnFor(sid)) l.Add(m.Index);
            l.Sort();
            return l;
        }

        // The names go on at the start and stay: switching the HELP one on later makes every player's game draw all its places once.
        static void Open()
        {
            var mm = NetworkSceneSingleton<MissionManager>.i;
            var names = (SyncList<string>)NamesField.GetValue(mm);
            if (names.Contains(_extra.Goals[0].UniqueName)) return;
            var data = (SyncDictionary<string, List<int>>)DataField.GetValue(mm);
            foreach (var g in _extra.Goals) { names.Add(g.UniqueName); data[g.UniqueName] = new List<int>(); }
            _round++; _marks.Clear();
            if (Pings.WantsEnemy) NoteMap(MapOf(_extra.Mission));
            _next = Time.realtimeSinceStartup + 1f;                    // the lists have to be there before anything is said about them
        }

        // The game's own "this key is now that" of the shared list, to one player.
        static void Send(INetworkPlayer to, string key, List<int> open, ref string told)
        {
            string now = string.Join(",", open);
            if (now == told) return;
            var mm = NetworkSceneSingleton<MissionManager>.i;
            using (var w = NetworkWriterPool.GetWriter())
            {
                w.WriteByte((byte)Array.IndexOf(mm.Identity.NetworkBehaviours, mm));
                w.WritePackedUInt64(2UL);                              // the second of its two lists has changed
                w.WritePackedUInt32(1u);                               // one change
                w.WriteByte(3);                                        // OP_SET
                w.Write(key); w.Write(open);
                w.Write(0UL, 8); w.WriteByte(171);                     // no plain fields; the game's end mark
                to.Send(new UpdateVarsMessage { NetId = mm.Identity.NetId, Payload = w.ToArraySegment() });
            }
            told = now;
        }
    }

    [HarmonyPatch(typeof(NetworkMission), "Set")]
    internal static class PingMarkersMissionPatch
    {
        static void Prefix(NetworkMission __instance, Mission mission, out object __state)
        {
            __state = null;
            try { __state = PingMarkers.BeforeSend(__instance, mission); }
            catch (Exception e) { PingMarkers.Warn("left out of this mission: " + e.Message); }
        }
        static void Finalizer(object __state, Exception __exception)
        {
            try { PingMarkers.AfterSend(__state, __exception); } catch (Exception e) { PingMarkers.Warn("mission not put back: " + e); }
        }
    }

    [HarmonyPatch(typeof(Unit), "OnStartServer")]
    internal static class PingMarkersUnitPatch
    {
        static void Postfix(Unit __instance) { try { PingMarkers.OnUnit(__instance); } catch (Exception e) { PingMarkers.Warn("name: " + e.Message); } }
    }
}
