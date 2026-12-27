// Requests.cs: tasks the server suggests to each side, for the Task Board mod's TASKS page (off by default).
// What players ask of each other goes from game to game and is not kept here, so nothing is listed twice.
//
// Only a list: nothing is put into the match, no objects, no objectives, nothing about it goes to the other side. The mod reads it with /mark
// (Handle). Who has joined a task the mods tell each other; the server is told as well, so that it keeps a task that somebody is on.
//
// The tasks come only from what the side's players can already see on their maps:
//   - the side's open, visible objectives, at the place the game draws their marker;
//   - enemy units in the side's tracking list, at the place the side knows (TrackingInfo.GetPosition: the live place while someone sees the
//     unit, else the last known one), never older than a few minutes; planes only while they are seen;
//   - its own bases that are damaged and its own vehicles waiting for ammunition.
// Units close together are one task. A task keeps its number while its group is there, is moved and reworded in place, and goes when nothing
// is left of it for Grace seconds. At most MaxServer at once, taken in turns from each kind, so one kind never fills the list.
// Cost: one pass over one side's tracking list every ScanSeconds, and only for a side with players on it.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BepInEx.Configuration;
using NuclearOption.Networking;
using NuclearOption.SavedMission;
using NuclearOption.SavedMission.Objectives;
using UnityEngine;

namespace NukeStats
{
    internal static class Requests
    {
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<int> MaxServer, ScanSeconds, NearBaseKm;

        const float Grace = 25f, MinLife = 90f, MovedBy = 600f;
        const int MaxText = 40;
        const int MaxAnswer = 1250;                                    // bytes: the game refuses a text of 1300 or more (Mirage StringExtensions.MaxStringLength)
        const float ShipAge = 900f, GunAge = 600f, VehicleAge = 420f, PlaneAge = 4f;   // planes: as long as the game itself shows them live

        enum Kind { Objective, Air, Sead, Strike, Ship, Transport }    // also the order in which they take turns
        static readonly int[] KindMax = { 3, 2, 2, 2, 2, 2 };

        sealed class Req
        {
            public int Id; public string Task, Text, Key; public float X, Z, Made, Seen, Score; public uint Unit; public Kind Kind;
            public readonly List<string> On = new List<string>();
        }
        sealed class Side { public FactionHQ Hq; public readonly List<Req> List = new List<Req>(); public int Rev, Id; public float NextScan; public Dictionary<uint, float> Waiting = new Dictionary<uint, float>(); }
        // what a scan finds; Key = something with a name of its own, null = a group of units, known again by its place
        sealed class Found { public Kind Kind; public string Task, Text, Key; public float X, Z, Score, Radius; public uint Unit; }
        struct Contact { public Unit Unit; public float X, Z, Value; public bool Seed; }
        struct Base { public Airbase Ab; public float X, Z; public string Name; }

        static readonly Dictionary<FactionHQ, Side> _sides = new Dictionary<FactionHQ, Side>();
        static object _mission;
        static int _warned;
        static readonly System.Random _dice = new System.Random();     // each side counts for itself from its own start: the numbers tell nothing about the other side, and old ones are never right again
        static float _next;
        static readonly System.Diagnostics.Stopwatch _watch = new System.Diagnostics.Stopwatch();
        static int _scans; static double _scanMs, _scanMax; static float _logAt; static bool _first;

        internal static void Initialize(ConfigFile c)
        {
            Enabled = c.Bind("Requests", "Enabled", false,
                "Tasks the server suggests to each side, from its objectives and from what it can see of the enemy. Players with the Task Board mod find them on its TASKS page, and any number can join the same one. Needs [Pings] Enabled as well. Live.");
            MaxServer = c.Bind("Requests", "MaxServer", 8,
                "How many of them a side has at once (0 = none, at most 12). Live.");
            ScanSeconds = c.Bind("Requests", "ScanSeconds", 10, "How often the server looks for something to suggest (5 to 60). Live.");
            NearBaseKm = c.Bind("Requests", "NearBaseKm", 40, "Enemy vehicles and planes count from this near one of the side's bases. Live.");
        }

        internal static bool On => Enabled != null && Enabled.Value && Pings.On;   // the mod's lines come in by the command that [Pings] registers
        static void Warn(string s) { if (++_warned <= 10 || _warned % 500 == 0) NukeStatsPlugin.Log?.LogWarning($"[requests] {s} (#{_warned})"); }
        static float Now => Time.realtimeSinceStartup;                 // the game's own clock stands still on an empty server

        internal static void OnMissionStart()
        {
            if (_scans > 0) LogCost();
            _sides.Clear(); _mission = null;
        }

        static void LogCost()
        {
            NukeStatsPlugin.Log?.LogInfo($"[requests] {_scans} looks, {(_scanMs / _scans).ToString("0.000", CultureInfo.InvariantCulture)} ms each on average, {_scanMax.ToString("0.000", CultureInfo.InvariantCulture)} ms at most");
            _scans = 0; _scanMs = _scanMax = 0;
        }

        // ------------------------------------------------------------------ every frame, works once a second
        internal static void Tick()
        {
            if (!On && _sides.Count == 0) return;
            float now = Now;
            if (now < _next) return;
            _next = now + 1f;
            try
            {
                if (!On || !MissionManager.IsRunning) { _sides.Clear(); return; }
                if (!ReferenceEquals(MissionManager.CurrentMission, _mission)) { OnMissionStart(); _mission = MissionManager.CurrentMission; }
                if (now >= _logAt) { _logAt = now + 1800f; if (_scans > 0) LogCost(); }

                var here = new Dictionary<string, FactionHQ>(StringComparer.Ordinal);
                foreach (var p in NukeStatsPlugin.Humans()) { if (p == null || p.HQ == null) continue; here[NukeStatsPlugin.Sid(p)] = p.HQ; SideOf(p.HQ); }
                Side due = null;
                foreach (var s in _sides.Values)
                {
                    if (s.Hq == null) continue;
                    Tidy(s, here);
                    bool anyone = false; foreach (var hq in here.Values) if (hq == s.Hq) { anyone = true; break; }
                    if (anyone && now >= s.NextScan && (due == null || s.NextScan < due.NextScan)) due = s;   // one side a second at most
                }
                if (due == null) return;
                due.NextScan = now + Mathf.Clamp(ScanSeconds.Value, 5, 60);
                _watch.Restart();
                Scan(due, now);
                double ms = _watch.Elapsed.TotalMilliseconds;
                if (!_first) { _first = true; NukeStatsPlugin.Log?.LogInfo($"[requests] first look {ms.ToString("0.0", CultureInfo.InvariantCulture)} ms (the code is made ready once), {due.Hq.trackingDatabase.Count} contacts, {due.List.Count} requests"); return; }
                _scans++; _scanMs += ms; if (ms > _scanMax) _scanMax = ms;
            }
            catch (Exception e) { Warn("tick: " + e); }
        }

        static Side SideOf(FactionHQ hq)
        {
            if (hq == null) return null;
            if (!_sides.TryGetValue(hq, out var s)) _sides[hq] = s = new Side { Hq = hq, Rev = _dice.Next(1000, 100000000), Id = _dice.Next(1000, 900000) };
            return s;
        }

        static void Changed(Side s) => s.Rev++;

        // pilots who left or changed side come off
        static void Tidy(Side s, Dictionary<string, FactionHQ> here)
        {
            foreach (var r in s.List) r.On.RemoveAll(sid => !here.TryGetValue(sid, out var hq) || hq != s.Hq);
        }

        static bool Far(float x, float z, float x2, float z2, float d) { x -= x2; z -= z2; return x * x + z * z > d * d; }
        static float Dist(float x, float z, float x2, float z2) { x -= x2; z -= z2; return Mathf.Sqrt(x * x + z * z); }

        // ------------------------------------------------------------------ what the server suggests
        static readonly List<Found> _found = new List<Found>();
        static readonly List<Base> _bases = new List<Base>();
        static readonly List<Vector2> _goals = new List<Vector2>();
        static readonly List<Contact> _guns = new List<Contact>(), _ships = new List<Contact>(), _vehicles = new List<Contact>(), _planes = new List<Contact>(), _empty = new List<Contact>();

        static void Scan(Side s, float now)
        {
            _found.Clear(); _bases.Clear(); _goals.Clear(); _guns.Clear(); _ships.Clear(); _vehicles.Clear(); _planes.Clear(); _empty.Clear();
            int max = Mathf.Clamp(MaxServer.Value, 0, 12);
            if (max > 0)
            {
                foreach (var ab in s.Hq.GetAirbases())
                {
                    if (ab == null || ab.disabled || ab.center == null) continue;
                    var at = ab.center.GlobalPosition();
                    _bases.Add(new Base { Ab = ab, X = at.x, Z = at.z, Name = BaseName(ab) });
                }
                Objectives(s.Hq);
                Contacts(s.Hq);
                Groups(s, _guns, Kind.Sead, "Sead", 6000f, 0f);
                Groups(s, _ships, Kind.Ship, "AntiShip", 8000f, 0f);
                Groups(s, _vehicles, Kind.Strike, "Strike", 4000f, 12f);  // a tank, a launcher or a few lighter ones: not one truck
                Planes(s);
                Supplies(s, now);
            }
            Merge(s, max, now);
        }

        // near one of the side's bases counts more; a side without a base goes by its objectives
        static float Near(float x, float z, out float km)
        {
            km = float.MaxValue;
            foreach (var b in _bases) km = Mathf.Min(km, Dist(x, z, b.X, b.Z) / 1000f);
            if (_bases.Count == 0) foreach (var g in _goals) km = Mathf.Min(km, Dist(x, z, g.x, g.y) / 1000f);
            return km == float.MaxValue ? 0.2f : 1f / (1f + km / 30f);
        }

        static void Objectives(FactionHQ hq)
        {
            if (!MissionPosition.TryGetActiveObjectives(hq, out var list) || list == null) return;
            foreach (var o in list)
            {
                if (o == null || o.SavedObjective.Hidden || !(o is IObjectiveWithPosition placed) || placed.Positions.Count == 0) continue;
                string own = Clean(o.SavedObjective.DisplayName);
                if (o is CaptureAirbaseObjective)
                {
                    foreach (var q in placed.Positions)                // one objective can be several bases, each a request of its own
                        Goal(q.Position, "Transport", Capture(own, q.Position), "goal " + o.SavedObjective.UniqueName + " " + Mathf.RoundToInt(q.Position.x / 1000f) + " " + Mathf.RoundToInt(q.Position.z / 1000f));
                    continue;
                }
                float best = float.MaxValue; GlobalPosition at = default;
                foreach (var q in placed.Positions)
                {
                    Near(q.Position.x, q.Position.z, out float km);
                    if (km < best || best == float.MaxValue) { best = km; at = q.Position; }
                }
                if (!(o.SavedObjective is DestroyUnitSavedObjective d)) continue;   // a waypoint or a clock: not one of Task Board's tasks
                bool capture = own.StartsWith("Capture", StringComparison.OrdinalIgnoreCase);
                Goal(at, capture ? "Transport" : TargetsShips(d) ? "AntiShip" : "Strike", capture ? Capture(own, at) : own, "goal " + o.SavedObjective.UniqueName);
            }
        }

        static void Goal(GlobalPosition at, string task, string text, string key)
        {
            _goals.Add(new Vector2(at.x, at.z));
            _found.Add(new Found { Kind = Kind.Objective, Task = task, Text = Cut(text), Key = key, X = at.x, Z = at.z, Score = Near(at.x, at.z, out _) });
        }

        // A base is taken by the troops and vehicles that are brought there, so it is a TRANSPORT. "Capture Airbase" alone doesn't say which one.
        static string Capture(string own, GlobalPosition at)
        {
            string where = own.Length < 26 ? BaseAt(at) : null;
            return where != null ? "Capture " + where : own;
        }

        static bool TargetsShips(DestroyUnitSavedObjective d)
        {
            foreach (string n in d.targetUnits) if (UnitRegistry.TryGetUnit(n, out var u) && u != null && !u.disabled) return u is Ship;
            return false;
        }

        static string BaseName(Airbase ab)
        {
            if (ab.TryGetAttachedUnit(out var on) && on != null) return Clean(on.definition != null ? on.definition.unitName : "carrier");
            string n = ab.SavedAirbase != null ? Clean(ab.SavedAirbase.DisplayName) : "";
            return n.Length > 0 ? n : "airbase";
        }

        // the nearest airbase of either side, by the name on the map
        static string BaseAt(GlobalPosition at, float within = 2500f)
        {
            string name = null;
            foreach (var ab in FactionRegistry.airbaseLookup.Values)
            {
                if (ab == null || ab.center == null || ab.AttachedAirbase) continue;
                var c = ab.center.GlobalPosition();
                float d = Dist(at.x, at.z, c.x, c.z);
                if (d < within) { within = d; name = BaseName(ab); }
            }
            return name;
        }

        // the one pass over what the side knows of the enemy
        static void Contacts(FactionHQ hq)
        {
            float t = Time.timeSinceLevelLoad;
            foreach (var info in hq.trackingDatabase.Values)
            {
                if (info == null || !info.TryGetUnit(out var u) || u == null || u.disabled || u.definition == null) continue;
                if (u.NetworkHQ == null || u.NetworkHQ == hq) continue;
                float age = t - info.lastSpottedTime;
                if (u is GroundVehicle)
                {
                    if (!(u.definition is VehicleDefinition v)) continue;
                    var k = v.vehicleType;
                    bool radar = k == VehicleType.R_SAM || k == VehicleType.RDR || v.typeIdentity.radar > 0f;
                    if (radar || k == VehicleType.AAA || k == VehicleType.IR_SAM) { if (age < GunAge) _guns.Add(Of(info, u, radar)); }
                    else if (age < VehicleAge) _vehicles.Add(Of(info, u, true));
                }
                else if (u is Ship) { if (age < ShipAge) _ships.Add(Of(info, u, true)); }
                else if (u is Aircraft) { if (age < PlaneAge && u.radarAlt > 30f) _planes.Add(Of(info, u, true)); }
                else if (u is Building && u.definition.typeIdentity.radar > 0f) _guns.Add(Of(info, u, true));
            }
        }

        static Contact Of(TrackingInfo info, Unit u, bool seed)
        {
            var at = info.GetPosition();
            return new Contact { Unit = u, X = at.x, Z = at.z, Value = u.definition.value, Seed = seed };
        }

        // Contacts within radius of each other are one group. The side's open requests of that kind come first as centres, so a group that moves or
        // grows stays the same request; then the most valuable contact that is left starts a new one.
        static void Groups(Side s, List<Contact> from, Kind kind, string task, float radius, float least)
        {
            if (from.Count == 0) return;
            foreach (var r in s.List)
                if (r.Kind == kind && r.Key == null) Group(from, r.X, r.Z, kind, task, radius, least);
            for (int guard = 0; guard < 40; guard++)
            {
                int best = -1;
                for (int i = 0; i < from.Count; i++) if (from[i].Seed && (best < 0 || from[i].Value > from[best].Value)) best = i;
                if (best < 0) return;
                Group(from, from[best].X, from[best].Z, kind, task, radius, least);
            }
        }

        static void Group(List<Contact> from, float x, float z, Kind kind, string task, float radius, float least)
        {
            float sx = 0f, sz = 0f, w = 0f, top = -1f; int n = 0, seeds = 0; Unit lead = null;
            for (int i = from.Count - 1; i >= 0; i--)
            {
                var c = from[i];
                if (Far(c.X, c.Z, x, z, radius)) continue;
                float v = Mathf.Max(0.1f, c.Value);
                sx += c.X * v; sz += c.Z * v; w += v; n++;
                if (c.Seed) { seeds++; if (c.Value > top) { top = c.Value; lead = c.Unit; } }
                from[i] = from[from.Count - 1]; from.RemoveAt(from.Count - 1);
            }
            if (seeds == 0) return;                                    // guns without a radar are left alone here
            float cx = sx / w, cz = sz / w, near = Near(cx, cz, out float km);
            if (kind == Kind.Strike)
            {
                bool gun = lead.definition is VehicleDefinition v && v.vehicleType == VehicleType.ART;
                bool atGoal = false; foreach (var g in _goals) if (!Far(cx, cz, g.x, g.y, 10000f)) { atGoal = true; break; }
                if (w < least || !gun && !atGoal && km > Mathf.Clamp(NearBaseKm.Value, 5, 200)) return;
            }
            _found.Add(new Found { Kind = kind, Task = task, Text = Cut(EnemyName(lead) + (n > 1 ? " +" + (n - 1) : "")), X = cx, Z = cz, Score = w * near, Radius = radius });
        }

        // The name the game's own target screen shows for it.
        static string EnemyName(Unit u) => Clean(u.definition != null ? u.definition.unitName : "");

        // Three or more planes seen near a base and coming closer: CAP over that base. One or two: intercept the nearest.
        // What pilots are already flying stays as long as its plane is seen, however the others move.
        static void Planes(Side s)
        {
            if (_planes.Count == 0) return;
            float range = Mathf.Clamp(NearBaseKm.Value, 5, 200) * 1000f;
            foreach (var r in s.List)
            {
                if (r.Kind != Kind.Air || r.On.Count == 0) continue;
                int at = r.Unit != 0 ? _planes.FindIndex(c => c.Unit.persistentID.Id == r.Unit) : _planes.FindIndex(c => !Far(c.X, c.Z, r.X, r.Z, range));
                if (at < 0) continue;
                bool one = r.Unit != 0; var c2 = _planes[at];
                _found.Add(new Found { Kind = Kind.Air, Task = r.Task, Text = r.Text, Key = r.Key, X = one ? c2.X : r.X, Z = one ? c2.Z : r.Z, Unit = r.Unit, Score = r.Score });
            }
            foreach (var b in _bases)
            {
                int n = 0; float best = float.MaxValue, sum = 0f; Contact near = default;
                foreach (var c in _planes)
                {
                    float d = Dist(c.X, c.Z, b.X, b.Z);
                    if (d > range || d > range * 0.4f && !Closing(c, b)) continue;
                    n++; sum += c.Value; if (d < best) { best = d; near = c; }
                }
                string cap = "cap " + b.Ab.GetHashCode();
                if (n >= 3 && !_found.Exists(f => f.Key == cap)) _found.Add(new Found { Kind = Kind.Air, Task = "Cap", Text = Cut("Enemy planes near " + b.Name), Key = cap, X = b.X, Z = b.Z, Score = sum / (1f + best / 30000f) });
                else if (n > 0 && n < 3)
                {
                    uint id = near.Unit.persistentID.Id; string key = "plane " + id;
                    if (_found.Exists(f => f.Key == key)) continue;    // it is near two bases, or somebody is on it
                    _found.Add(new Found { Kind = Kind.Air, Task = "Intercept", Text = Cut(EnemyName(near.Unit) + " near " + b.Name), Key = key, X = near.X, Z = near.Z, Unit = id, Score = near.Value / (1f + best / 30000f) * 0.5f });
                }
            }
        }

        static bool Closing(Contact c, Base b)
        {
            var rb = c.Unit.rb; if (rb == null) return false;          // only planes in sight get here, so its course is seen too
            var v = rb.linearVelocity;
            float dx = b.X - c.X, dz = b.Z - c.Z, d = Mathf.Sqrt(dx * dx + dz * dz);
            return d > 1f && (v.x * dx + v.z * dz) / d > 50f;
        }

        // The side's own needs: vehicles that have waited a minute for ammunition with nobody on the way, and bases with buildings down.
        static void Supplies(Side s, float now)
        {
            var rearm = s.Hq.RearmMissionController;
            if (rearm != null)
            {
                var still = new Dictionary<uint, float>();
                foreach (var m in rearm.Missions)
                {
                    var u = m?.Requester;
                    if (u == null || u.disabled || !(u is GroundVehicle) || m.Rearmer != null) continue;
                    uint id = u.persistentID.Id;
                    if (!s.Waiting.TryGetValue(id, out float since)) since = now;
                    still[id] = since;
                    if (now - since > 60f) { var at = u.GlobalPosition(); _empty.Add(new Contact { Unit = u, X = at.x, Z = at.z, Value = u.definition != null ? u.definition.value : 1f, Seed = true }); }
                }
                s.Waiting = still;
                int before = _found.Count;
                Groups(s, _empty, Kind.Transport, "Transport", 5000f, 0f);
                for (int i = before; i < _found.Count; i++) _found[i].Text = "Ammunition for vehicles";
            }
            foreach (var b in _bases)
            {
                if (b.Ab.AttachedAirbase || b.Ab.buildings.Count < 3) continue;
                float ok = b.Ab.GetStatus(); string key = "repair " + b.Ab.GetHashCode();
                if (ok >= (s.List.Exists(r => r.Key == key) ? 0.85f : 0.7f)) continue;
                _found.Add(new Found { Kind = Kind.Transport, Task = "Transport", Text = Cut("Repairs at " + b.Name), Key = key, X = b.X, Z = b.Z, Score = (1f - ok) * 20f });
            }
        }

        // ------------------------------------------------------------------ into the list
        static readonly List<Found>[] _byKind = { new List<Found>(), new List<Found>(), new List<Found>(), new List<Found>(), new List<Found>(), new List<Found>() };

        static void Merge(Side s, int max, float now)
        {
            // 1. the open ones that are still true: updated where they stand
            foreach (var r in s.List)
            {
                int hit = -1; float best = float.MaxValue;
                for (int i = 0; i < _found.Count; i++)
                {
                    var f = _found[i];
                    if (f.Kind != r.Kind || f.Task != r.Task) continue;
                    if (r.Key != null || f.Key != null) { if (r.Key == f.Key) { hit = i; break; } continue; }
                    float d = Dist(f.X, f.Z, r.X, r.Z);
                    if (d < f.Radius * 1.5f && d < best) { best = d; hit = i; }
                }
                if (hit < 0) continue;
                var g = _found[hit]; _found.RemoveAt(hit);
                r.Seen = now; r.Score = g.Score;
                if (Far(r.X, r.Z, g.X, g.Z, MovedBy)) { r.X = g.X; r.Z = g.Z; Changed(s); }
                if (r.Text != g.Text) { r.Text = g.Text; Changed(s); }
            }
            // 2. those with nothing left of them go
            for (int i = s.List.Count - 1; i >= 0; i--)
                if (now - s.List[i].Seen > Grace || max == 0) { s.List.RemoveAt(i); Changed(s); }
            // 3. new ones: each kind in turn, its best first
            var have = new int[KindMax.Length]; int open = 0;
            foreach (var r in s.List) { have[(int)r.Kind]++; open++; }
            for (int k = 0; k < _byKind.Length; k++) _byKind[k].Clear();
            foreach (var f in _found) _byKind[(int)f.Kind].Add(f);
            foreach (var l in _byKind) l.Sort((a, b) => b.Score.CompareTo(a.Score));
            for (int round = 0; round < 3; round++)
                for (int k = 0; k < _byKind.Length; k++)
                {
                    if (have[k] != round || round >= KindMax[k] || _byKind[k].Count == 0) continue;
                    if (open >= max && !MakeRoom(s, k, have, round)) continue;
                    var f = _byKind[k][0]; _byKind[k].RemoveAt(0);
                    s.List.Add(new Req { Id = ++s.Id, Kind = f.Kind, Task = f.Task, Text = f.Text, Key = f.Key, X = f.X, Z = f.Z, Unit = f.Unit, Score = f.Score, Made = now, Seen = now });
                    have[k]++; open = s.List.Count;
                    Changed(s);
                }
            // 4. within a full kind a clearly better one takes the place of the weakest that nobody is on
            for (int k = 0; k < _byKind.Length; k++)
            {
                if (_byKind[k].Count == 0 || have[k] < KindMax[k]) continue;
                Req worst = null;
                foreach (var r in s.List) if ((int)r.Kind == k && r.On.Count == 0 && now - r.Made > MinLife && (worst == null || r.Score < worst.Score)) worst = r;
                var f = _byKind[k][0];
                if (worst == null || f.Score < worst.Score * 1.5f) continue;
                s.List.Remove(worst);
                s.List.Add(new Req { Id = ++s.Id, Kind = f.Kind, Task = f.Task, Text = f.Text, Key = f.Key, X = f.X, Z = f.Z, Unit = f.Unit, Score = f.Score, Made = now, Seen = now });
                Changed(s);
            }
        }

        // The list is full and a kind with fewer requests has something: the kind with the most gives up one nobody is on.
        static bool MakeRoom(Side s, int forKind, int[] have, int round)
        {
            int most = -1; for (int k = 0; k < have.Length; k++) if (k != forKind && have[k] > round + 1 && (most < 0 || have[k] > have[most])) most = k;
            if (most < 0) return false;
            Req worst = null;
            foreach (var r in s.List) if ((int)r.Kind == most && r.On.Count == 0 && Now - r.Made > MinLife && (worst == null || r.Score < worst.Score)) worst = r;
            if (worst == null) return false;
            s.List.Remove(worst); have[most]--; Changed(s);
            return true;
        }

        // ------------------------------------------------------------------ the mod's lines (without the command's name)
        //   TB1 LIST <the revision it has>     the list, or TB1 SAME; asked every few seconds, so never an error text
        //   TB1 ON 1 <n>     TB1 ON -          the pilot has joined task n of the server (1 stands for the server where a player's Steam id would be), or none
        // null = not one of these lines
        internal static string Handle(Player p, string line)
        {
            var w = (line ?? "").Length > 128 ? new string[0] : (line ?? "").Trim().Split(' ');
            if (w.Length < 3 || w[0] != "TB1" || w[1] != "LIST" && w[1] != "ON") return null;
            string sid = p != null ? NukeStatsPlugin.Sid(p) : null;
            var s = On && _mission != null && !string.IsNullOrEmpty(sid) && sid != "0" ? SideOf(p.HQ) : null;
            if (w[1] == "LIST") return s == null ? "TB1 LIST 0" : w[2] == s.Rev.ToString(CultureInfo.InvariantCulture) ? "TB1 SAME" : Answer(s, sid);
            if (s == null) return "";
            var r = w.Length == 4 && w[2] == "1" && int.TryParse(w[3], NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? s.List.Find(q => q.Id == n) : null;
            foreach (var q in s.List) if (q != r) q.On.Remove(sid);
            if (r != null && !r.On.Contains(sid)) r.On.Add(sid);
            return "";
        }

        internal static bool IsOn(Player p)
        {
            if (!On || p == null || p.HQ == null || !_sides.TryGetValue(p.HQ, out var s)) return false;
            string sid = NukeStatsPlugin.Sid(p);
            return s.List.Exists(r => r.On.Contains(sid));
        }

        //   TB1 LIST <revision>, then a line for each: <n>|<Task>|<x>|<z>|<unit, if it is about one that moves, or ->|<text>
        // If it doesn't all fit in one answer: first what this pilot is on, then what others are on.
        static readonly StringBuilder _line = new StringBuilder(200), _all = new StringBuilder(1400);
        static string Answer(Side s, string sid)
        {
            _all.Clear().Append("TB1 LIST ").Append(s.Rev);
            int bytes = _all.Length;
            for (int pass = 0; pass < 3; pass++)
                foreach (var r in s.List)
                {
                    if ((r.On.Contains(sid) ? 0 : r.On.Count > 0 ? 1 : 2) != pass) continue;
                    _line.Clear().Append('\n').Append(r.Id).Append('|').Append(r.Task).Append('|').Append(Ten(r.X)).Append('|').Append(Ten(r.Z)).Append('|');
                    if (r.Unit == 0) _line.Append('-'); else _line.Append(r.Unit);
                    _line.Append('|').Append(r.Text);
                    string text = _line.ToString();
                    int n = Encoding.UTF8.GetByteCount(text);
                    if (bytes + n > MaxAnswer) continue;
                    _all.Append(text); bytes += n;
                }
            return _all.ToString();
        }

        static int Ten(float v) => Mathf.RoundToInt(v / 10f) * 10;

        // no markup, no field or line breaks
        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length); bool tag = false, gap = false;
            foreach (char c in s)
            {
                if (c == '<') { tag = true; continue; }
                if (tag) { if (c == '>') tag = false; continue; }
                if (c == '|' || c == '>' || char.IsControl(c) || char.IsWhiteSpace(c)) { gap = sb.Length > 0; continue; }
                if (gap) { sb.Append(' '); gap = false; }
                sb.Append(c);
            }
            return sb.ToString();
        }

        static string Cut(string s)
        {
            if (s.Length <= MaxText) return s;
            int at = s.LastIndexOf(' ', MaxText - 3);                  // between words if that doesn't lose much
            if (at <= MaxText / 2) at = char.IsHighSurrogate(s[MaxText - 4]) ? MaxText - 4 : MaxText - 3;   // never half a character: the game cannot send that
            return s.Substring(0, at) + "...";
        }
    }
}
