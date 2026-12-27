// Pings.cs: what a pilot points out, or the task they have set, as one line of text for their side (off by default, [Pings] Enabled).
// The markers themselves are drawn by the Task Board mod (Peregrine) on the screens of the players who have it, from game to game through Steam.
// Here is only the text: nothing is added to the match, no object, no objective, no change to the mission.
//   - The mod sends /mark with the same line it sends to other Task Boards (OnCommand). It looks for that command in the list the game sends every
//     player, and then leaves its own chat line out, so nobody reads the same thing twice.
//   - A pilot without the mod locks a target, unlocks it and locks it again within 3 seconds (OnLocks).
//   - The line goes to the side's players one by one, with or without the mod, only to those who have it on ("/menu pings|off", saved with their other
//     settings; until they choose, [Pings] MessagesDefault). The other side's games are never sent it: the game's own team message goes to everybody and leaves the hiding to each player's game.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using HarmonyLib;
using Mirage;
using NuclearOption.ModdingApi;
using NuclearOption.Networking;
using UnityEngine;

namespace NukeStats
{
    internal static class Pings
    {
        internal static ConfigEntry<bool> Enabled, Messages, TaskMessages, RequestMessages, HelpMessages, PingMessages, Markers, EnemyMarkers, HelpMarkers, MessagesDefault, MarkersDefault, DoubleLock;

        const string Command = "mark";                                 // "/ping" is the game's own command (network ping), it can't be taken
        const float PingEvery = 5f, TaskEvery = 1f, LockWindow = 3f, MapLimit = 1000000f;
        const int AMinute = 6;
        const string FriendHex = "#008FFF";                            // the blue of the game's ally chat

        sealed class Label { public string Key, Text, Hex; }
        static Label L(string key, string text, string hex) => new Label { Key = key, Text = text, Hex = hex };
        // the words as Task Board sends them, as the line shows them, and Task Board's own colours; no dashes in our lines
        static readonly Label[] Tasks =
        {
            L("Strike", "STRIKE", "#FF6654"), L("Sead", "SEAD", "#FF6654"), L("AntiShip", "ANTI SHIP", "#FF6654"), L("Intercept", "INTERCEPT", "#FF9E26"),
            L("Cap", "CAP", "#FF9E26"), L("Recon", "RECON", "#CCB3FF"), L("Transport", "TRANSPORT", "#6699FF"), L("Csar", "CSAR", "#6699FF"),
            L("DroneStrike", "DRONE STRIKE", "#FF6654"), L("DroneCap", "DRONE CAP", "#FF9E26"), L("MissileDefence", "MSL DEF", "#FFEB40"), L("Awacs", "AWACS", "#FFEB40"),
        };
        static readonly Label Ping = L("Ping", "PING", "#66FFCC"), Enemy = L("Enemy", "ENEMY", "#FF4033"), Defend = L("Defend", "DEFEND", "#59CCFF"), Help = L("Help", "HELP", "#FF4DA6");
        static readonly string[] Lines = { "SET", "CLEAR", "JOIN", "ESCORT", "PING", "HELP", "ASK", "WITH" };
        static readonly Label[] Types = { Ping, Enemy, Defend, Help };

        sealed class Pilot { public readonly List<float> Pings = new List<float>(), Tasks = new List<float>(), Helps = new List<float>(); public string Task, Ask, Help; }   // the times of the last minute
        static readonly Dictionary<string, Pilot> _pilots = new Dictionary<string, Pilot>(StringComparer.Ordinal);
        static readonly ConditionalWeakTable<INetworkPlayer, object> _hinted = new ConditionalWeakTable<INetworkPlayer, object>();       // connections told how to switch it off
        static int _warned;

        internal static bool On => Enabled != null && Enabled.Value;
        internal static bool WantsEnemy => On && Markers.Value && EnemyMarkers.Value;
        internal static bool WantsHelp => On && Markers.Value && HelpMarkers.Value;
        internal static bool WantsMarkers => WantsEnemy || WantsHelp;
        internal static bool WantsLines => On && Messages.Value && (TaskMessages.Value || RequestMessages.Value || HelpMessages.Value || PingMessages.Value);
        internal static bool CanPing(string sid, bool enemy = true) => On && Messages.Value && PingMessages.Value && PlayerMenu.PingsChoice(sid) != 0 || enemy && WantsEnemy && PlayerMenu.MarkersChoice(sid) != 0;
        internal static bool MarkersOnFor(string sid) { int c = PlayerMenu.MarkersChoice(sid); return c < 0 ? MarkersDefault.Value : c == 1; }
        // connections whose game has sent a Task Board line; the mod asks for the request list soon after joining
        static readonly ConditionalWeakTable<INetworkPlayer, object> _mod = new ConditionalWeakTable<INetworkPlayer, object>();
        internal static bool HasMod(Player p) => p != null && p.Owner != null && _mod.TryGetValue(p.Owner, out _);
        // the player's own choice, else the server's default; the same with or without Task Board
        internal static bool OnFor(string sid) { int c = PlayerMenu.PingsChoice(sid); return c < 0 ? MessagesDefault.Value : c == 1; }

        internal static void Initialize(ConfigFile c)
        {
            Enabled = c.Bind("Pings", "Enabled", false,
                "The link with the Task Board mod: tasks, requests, calls for help and pings of its players are passed on to those without it, as the switches below say. "
                + "Off: the mod posts its own lines of team chat instead. Live.");
            Messages = c.Bind("Pings", "Messages", false, "Tell the player's side in a server line, in place of the mod's own team chat. Each player can switch the lines off with /menu pings|off; muting a teammate does not cover them. Off: players of the mod can still send their own line of team chat, with its TEAM CHAT button. Live.");
            TaskMessages = c.Bind("Pings", "TaskMessages", true, "With Messages on: a line when somebody sets a task, or joins or escorts a teammate. Live.");
            RequestMessages = c.Bind("Pings", "RequestMessages", true, "With Messages on: a line when somebody asks for a task, wingmen or an escort. Live.");
            HelpMessages = c.Bind("Pings", "HelpMessages", true, "With Messages on: a line when somebody calls for help. Live.");
            PingMessages = c.Bind("Pings", "PingMessages", true, "With Messages on: a line when somebody pings a place or a unit. Live.");
            Markers = c.Bind("Pings", "Markers", false,
                "Show players without the mod the game's own marker on a pinged enemy and on the pilot who calls for help. Each player can switch them off with /menu markers|off. "
                + "The Objectives tab gets a line for each of the two, and joining downloads about 100 KB more. On from the next mission. Off: the marker goes at once, its line in the Objectives tab with the next mission.");
            EnemyMarkers = c.Bind("Pings", "EnemyMarkers", true, "With Markers on: the marker on a pinged enemy. On from the next mission. Off: the marker goes at once, its line in the Objectives tab with the next mission.");
            HelpMarkers = c.Bind("Pings", "HelpMarkers", true, "With Markers on: the marker on the pilot who calls for help. On from the next mission. Off: the marker goes at once, its line in the Objectives tab with the next mission.");
            MessagesDefault = c.Bind("Pings", "MessagesDefault", true,
                "Whether players who never chose get the lines. A player who has used /menu pings|on or pings|off keeps their choice. Live.");
            MarkersDefault = c.Bind("Pings", "MarkersDefault", true, "The same for the markers and /menu markers|on or markers|off. Live.");
            DoubleLock = c.Bind("Pings", "DoubleLock", true,
                "A pilot without the mod pings a target by locking it, unlocking it and locking it again within 3 seconds. Live.");
        }

        static void Info(string s) => NukeStatsPlugin.Log?.LogInfo("[pings] " + s);
        internal static void Warn(string s) { if (++_warned <= 20 || _warned % 500 == 0) NukeStatsPlugin.Log?.LogWarning($"[pings] {s} (#{_warned})"); }

        // ------------------------------------------------------------------ /mark: there while this is on (asked every 5 s with the other live commands)
        static bool _cmdReg, _cmdBad; static string _cmdSays;
        // Task Board looks for "tells your team": then it leaves its own team chat out. Without it that is each player's choice.
        static string Says => "Used by the Task Board mod" + (WantsLines ? ": tells your team about your pings and tasks" : "") + (Requests.On ? "; has tasks to join" : "");   // and for "has tasks to join": then it reads the list
        internal static void Sync()
        {
            bool want = On;
            if (!want) _cmdBad = false;                                // switching it off and on tries again
            if (!want && !_cmdReg) return;
            try
            {
                if (_pilots.Count + _locks.Count > 0) Forget();
                if (want && _cmdReg && _cmdSays != Says) { ChatCommands.UnregisterServerCommand(Command); _cmdReg = false; }     // the words have changed
                if (want == _cmdReg || (want && _cmdBad)) return;
                _cmdSays = Says;
                if (!want) { ChatCommands.UnregisterServerCommand(Command); _cmdReg = false; _pilots.Clear(); _locks.Clear(); Info("/" + Command + " removed"); return; }
                _cmdReg = ChatCommands.RegisterServerCommand(Command, _cmdSays,
                    OnCommand, new[] { new ChatCommandArgument("message", ChatArgumentType.Text, true) });
                _cmdBad = !_cmdReg;
                if (_cmdReg) Info("/" + Command + " registered"); else Warn("/" + Command + " not registered (name taken)");
            }
            catch (Exception e) { _cmdBad = true; Warn("/" + Command + ": " + e); }
        }

        // what is kept about players who have left, and aircraft that are gone
        static void Forget()
        {
            var here = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in NukeStatsPlugin.Humans()) { string s = NukeStatsPlugin.Sid(p); if (!string.IsNullOrEmpty(s)) here.Add(s); }
            List<string> gone = null;
            foreach (string k in _pilots.Keys) if (!here.Contains(k)) (gone ?? (gone = new List<string>())).Add(k);
            if (gone != null) foreach (string k in gone) _pilots.Remove(k);
            gone = null;
            foreach (var kv in _locks) if (kv.Value.Aircraft == null) (gone ?? (gone = new List<string>())).Add(kv.Key);
            if (gone != null) foreach (string k in gone) _locks.Remove(k);
        }

        static Pilot PilotOf(string sid) { if (!_pilots.TryGetValue(sid, out var x)) _pilots[sid] = x = new Pilot(); return x; }

        // Sent by the mod; nothing of it shows in chat, and the answer is empty or a text for that player only:
        //   TB1 SET <Task> <x> <z> <phase|->     TB1 CLEAR     TB1 JOIN|ESCORT <steam id, or an AI aircraft's unit number> <phase|->     TB1 PING <type> <x> <z> <unit|->
        static ChatCommandResult OnCommand(ChatCommandRequest req)
        {
            try
            {
                var p = req.Sender.GetInternalPlayer();
                if (p == null || !On) return ChatCommandResult.Ok(null);
                string line = (req.RawArgs ?? "").Trim();
                if (line.StartsWith("TB1 ", StringComparison.Ordinal) && p.Owner != null) _mod.GetValue(p.Owner, _ => new object());
                string tasks = Requests.Handle(p, line);               // the server's own tasks have their own lines and answers
                if (tasks != null) return ChatCommandResult.Ok(tasks.Length > 0 ? tasks : null);
                string no = Handle(p, line);
                return no == null ? ChatCommandResult.Ok(null) : ChatCommandResult.Error(0, no);
            }
            catch (Exception e) { Warn("/" + Command + ": " + e); return ChatCommandResult.Ok(null); }
        }

        // null = done; else what the player is told
        internal static string Handle(Player p, string line)
        {
            var w = line.Length > 128 ? new string[0] : line.Split(' ');
            if (w.Length < 2 || w[0] != "TB1") return "/" + Command + " is used by the Task Board mod.";
            string sid = NukeStatsPlugin.Sid(p);
            if (string.IsNullOrEmpty(sid)) return "Try again in a moment.";
            if (w[1] == "CLEAR" && w.Length == 2) { PilotOf(sid).Task = null; return null; }
            if (p.HQ == null) return "Pick a side first.";
            if (w[1] == "PING" && w.Length == 3 && w[2] == "-") { PingMarkers.Forget(sid, false); return null; }   // a ping taken back
            if (w[1] == "HELP" || w[1] == "ASK" || w[1] == "WITH") return DoRequest(p, sid, w);
            bool follow = (w[1] == "JOIN" || w[1] == "ESCORT") && w.Length == 4, ping = w[1] == "PING" && w.Length == 6;
            if (follow) return DoFollow(p, sid, w[1] == "ESCORT", w[2]);
            if (Array.IndexOf(Lines, w[1]) < 0) return null;           // a line of a later one
            if (!ping && (w[1] != "SET" || w.Length != 6) || !Metres(w[3], out float x) || !Metres(w[4], out float z)) return "This server did not understand Task Board.";
            const string off = "That spot is off the map.";
            var at = new GlobalPosition(x, 0f, z);
            if (!ping && !OnMap(x, z)) return off;
            if (!ping)
            {
                foreach (var t in Tasks) if (t.Key == w[2]) return DoTask(p, sid, w[2] + " " + w[3] + " " + w[4], $"<color={t.Hex}>{t.Text}</color>{Where(at)}");
                return null;                                           // a word of a later Task Board
            }
            Label label = Ping;                                        // also for a type this server doesn't know yet
            foreach (var t in Types) if (t.Key == w[2]) label = t;
            // a unit is named only while the pilot's own side has a position for it, and then the square is the one the side knows
            Unit unit = null;
            if (w[5] != "-" && uint.TryParse(w[5], NumberStyles.None, CultureInfo.InvariantCulture, out uint id)
                && UnitRegistry.TryGetUnit(new PersistentID { Id = id }, out var u) && u != null && !u.disabled && p.HQ.TryGetKnownPosition(u, out var known))
            { unit = u; at = known; }
            if (unit == null && !OnMap(x, z)) return off;
            return DoPing(p, sid, label, at, unit);
        }

        static bool Metres(string text, out float value)
        {
            bool ok = int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n);
            value = n;
            return ok && value >= -MapLimit && value <= MapLimit;
        }

        // null = go on
        static string TooMany(List<float> times, float every, string what)
        {
            float now = Time.realtimeSinceStartup;
            times.RemoveAll(t => now - t > 60f);
            if (times.Count > 0 && now - times[times.Count - 1] < every) return every > 1f ? $"One {what} every {every:0} seconds." : "Too fast, try again.";
            return times.Count >= AMinute ? $"{AMinute} {what}s a minute at most." : null;
        }

        static string DoPing(Player p, string sid, Label label, GlobalPosition at, Unit unit)
        {
            var x = PilotOf(sid);
            string no = TooMany(x.Pings, PingEvery, "ping");
            if (no != null) return no;
            x.Pings.Add(Time.realtimeSinceStartup);
            string what = unit != null && label != Help ? NukeStatsPlugin.SafeText(NameOf(unit)).Trim() : "";
            if (label != Help) PingMarkers.Forget(sid, false);         // one each: a new ping replaces the last
            if (label == Help || label == Enemy) PingMarkers.Place(p, sid, label == Help, unit);
            if (Messages.Value && (label == Help ? HelpMessages : PingMessages).Value) Tell(p, $"<color={label.Hex}>{label.Text}</color>{(what.Length > 0 ? " " + what : "")}{Where(at)}", true);
            return null;
        }

        // What a pilot asks their side for (Task Board 0.1.4 on), each with a number of its own, or - once it is over:
        //   TB1 HELP <n>     TB1 WITH <n> <Join|Escort>     TB1 ASK <n> <Task> <x> <z>
        static string DoRequest(Player p, string sid, string[] w)
        {
            const string bad = "This server did not understand Task Board.";
            if (w.Length == 3 && w[2] == "-") { if (w[1] == "HELP") { PingMarkers.Forget(sid, true); PilotOf(sid).Help = null; } else PilotOf(sid).Ask = null; return null; }
            if (w.Length < 3 || !int.TryParse(w[2], NumberStyles.None, CultureInfo.InvariantCulture, out _)) return bad;
            var x = PilotOf(sid);
            string text; GlobalPosition at;
            if (w[1] == "ASK")
            {
                if (w.Length != 6 || !Metres(w[4], out float ax) || !Metres(w[5], out float az)) return bad;
                if (!OnMap(ax, az)) return "That spot is off the map.";
                var t = Array.Find(Tasks, q => q.Key == w[3]);
                if (t == null) return null;                            // a word of a later Task Board
                at = new GlobalPosition(ax, 0f, az);
                text = $"asks for <color={t.Hex}>{t.Text}</color>";
            }
            else
            {
                var a = p.Aircraft;
                if (a == null || a.disabled) return null;              // it has just ended
                at = a.GlobalPosition();
                if (w[1] == "HELP")
                {
                    if (w.Length != 3) return bad;
                    if (x.Help == w[2]) return null;               // the same call again
                    string wait = TooMany(x.Helps, TaskEvery, "call");
                    if (wait != null) return wait;
                    x.Help = w[2];
                    x.Helps.Add(Time.realtimeSinceStartup);
                    PingMarkers.Place(p, sid, true, a);
                    if (Messages.Value && HelpMessages.Value) Tell(p, $"<color={Help.Hex}>{Help.Text}</color>{Where(at)}", true);
                    return null;
                }
                if (w.Length != 4 || w[3] != "Join" && w[3] != "Escort") return bad;
                text = w[3] == "Join" ? "looks for <color=#FF80BF>WINGMEN</color>" : "asks for an <color=#FF80BF>ESCORT</color>";
            }
            string key = string.Join(" ", w);
            if (x.Ask == key) return null;
            string no = TooMany(x.Tasks, TaskEvery, "task");
            if (no != null) return no;
            x.Ask = key;
            x.Tasks.Add(Time.realtimeSinceStartup);
            if (Messages.Value && RequestMessages.Value) Tell(p, text + Where(at), false);
            return null;
        }

        // one line per change: the same task again, for a new phase or after a reconnect of the mod, says nothing
        static string DoTask(Player p, string sid, string key, string text)
        {
            var x = PilotOf(sid);
            if (x.Task == key) return null;
            // on a plane the server suggested: the same task at its new place is no news
            if (x.Task != null && key.Split(' ')[0] == "Intercept" && x.Task.StartsWith("Intercept ", StringComparison.Ordinal) && Requests.IsOn(p)) { x.Task = key; return null; }
            string no = TooMany(x.Tasks, TaskEvery, "task");
            if (no != null) return no;
            x.Task = key;
            x.Tasks.Add(Time.realtimeSinceStartup);
            if (Messages.Value && TaskMessages.Value) Tell(p, text, false);
            return null;
        }

        static string DoFollow(Player p, string sid, bool escort, string leaderSid)
        {
            Player leader = null;
            foreach (var q in NukeStatsPlugin.Humans()) if (NukeStatsPlugin.Sid(q) == leaderSid) leader = q;
            if (leader == null && uint.TryParse(leaderSid, NumberStyles.None, CultureInfo.InvariantCulture, out uint id))      // an AI aircraft goes by its unit number (Task Board 0.1.2)
            {
                if (!UnitRegistry.TryGetUnit(new PersistentID { Id = id }, out var u) || !(u is Aircraft ai) || ai.disabled || ai.Player != null || ai.NetworkHQ != p.HQ) return null;   // just lost
                return DoTask(p, sid, (escort ? "ESCORT " : "JOIN ") + leaderSid,
                    (escort ? "<color=#FF80BF>ESCORT</color> for an AI " : "<color=#CFCFCF>JOINED</color> an AI ") + NukeStatsPlugin.SafeText(NameOf(ai)).Trim());
            }
            if (leader == null || leader == p || leader.HQ != p.HQ) return "That pilot is not on your side.";
            return DoTask(p, sid, (escort ? "ESCORT " : "JOIN ") + leaderSid,
                (escort ? "<color=#FF80BF>ESCORT</color> for " : "<color=#CFCFCF>JOINED</color> ") + Named(leader));
        }

        // ------------------------------------------------------------------ the words
        static string Named(Player p) => $"<color={FriendHex}>{NukeStatsPlugin.ChatName(NukeStatsPlugin.RawNameOf(p))}</color>";

        // the name the game's own target screen shows for it
        static string NameOf(Unit u) => u.definition != null ? u.definition.unitName ?? "" : "";

        static MapSettings Map() { try { return NetworkSceneSingleton<LevelInfo>.i.LoadedMapSettings; } catch { return null; } }

        static bool OnMap(float x, float z)
        {
            var s = Map(); if (s == null) return false;
            return x >= -s.OffsetX && z <= s.OffsetY && x < s.GridSizeX * 10000f - s.OffsetX && z > s.OffsetY - s.GridSizeY * 10000f;
        }

        // the same squares as the game's map (GridLabels.GetGridPosition): letter + a-j down, number + 0-9 across, 1 km
        static string Where(GlobalPosition p)
        {
            var s = Map();
            if (s == null || !OnMap(p.x, p.z)) return " off the map";
            int x = Mathf.FloorToInt((s.OffsetX + p.x) / 1000f), y = Mathf.FloorToInt((s.OffsetY - p.z) / 1000f);
            return y < 0 || y / 10 > 25 ? " off the map" : $" at {(char)('A' + y / 10)}{(char)('a' + y % 10)}{x / 10}{x % 10}";
        }

        // ------------------------------------------------------------------ to the side, one by one, to those who have it on
        const string Hint = " <color=#CFCFCF>Switch these off with</color> <color=#55FF55>/menu pings|off</color>";

        // The game's own team message (MissionMessages.RpcShowMessage) with or without its radio sound, sent to one player at a time.
        static void Tell(Player from, string text, bool sound)
        {
            var hq = from.HQ;
            string line = Named(from) + (text.StartsWith("asks ", StringComparison.Ordinal) || text.StartsWith("looks ", StringComparison.Ordinal) ? " " : ": ") + text;
            var mm = NetworkSceneSingleton<MissionMessages>.i;
            int rpc = -1, told = 0, off = 0;
            if (mm != null && WriteHq != null)
                foreach (var c in mm.Identity.RemoteCallCollection.RemoteCalls) if (c != null && c.Name == "MissionMessages.RpcShowMessage") rpc = c.RelativeIndex;
            foreach (var q in NukeStatsPlugin.Humans())
            {
                var conn = q != null && q.HQ == hq ? q.Owner : null;
                if (conn == null || conn.IsHost) continue;
                string qs = NukeStatsPlugin.Sid(q);
                if (!OnFor(qs)) { off++; continue; }
                string t = line;
                if (PlayerMenu.PingsChoice(qs) < 0 && !_hinted.TryGetValue(conn, out _)) { _hinted.Add(conn, null); t += Hint; }   // once per connection, to who never chose
                told++;
                if (rpc < 0) { NukeStatsPlugin.Instance?.TellPlayer(q, t); continue; }                  // another game build: a plain server line, no sound
                using (var w = Mirage.Serialization.NetworkWriterPool.GetWriter())
                {
                    Mirage.Serialization.StringExtensions.WriteString(w, t);
                    Mirage.Serialization.SystemTypesExtensions.WriteBooleanExtension(w, sound);
                    WriteHq(w, hq);
                    Mirage.RemoteCalls.ClientRpcSender.SendTarget(mm, rpc, w, Channel.Reliable, conn);
                }
            }
            Info($"{NukeStatsPlugin.Sid(from)} {hq.faction?.factionName}: {NukeStatsPlugin.LogText(Plain(text))} (told {told}, switched off {off})");
        }

        static string Plain(string s) => System.Text.RegularExpressions.Regex.Replace(s, "<[^>]*>", "");

        // the game's own writer; two of its DLLs have a class of this name, so it is taken from the right one by reflection
        static readonly Action<Mirage.Serialization.NetworkWriter, FactionHQ> WriteHq = FindWriteHq();
        static Action<Mirage.Serialization.NetworkWriter, FactionHQ> FindWriteHq()
        {
            try
            {
                var m = typeof(FactionHQ).Assembly.GetType("Mirage.GeneratedNetworkCode")?.GetMethod("_Write_FactionHQ", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                return m == null ? null : (Action<Mirage.Serialization.NetworkWriter, FactionHQ>)Delegate.CreateDelegate(typeof(Action<Mirage.Serialization.NetworkWriter, FactionHQ>), m);
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ no mod: lock, unlock, lock again = ping that target
        // The server does not keep a pilot's target list (only the players' games do), so it is read as the message goes by. One list per weapon station:
        // an automatic turret keeps one of its own.
        sealed class Locks { public Aircraft Aircraft; public uint[] Ids = new uint[0]; public uint First, Off; public float FirstAt; }
        static readonly Dictionary<string, Locks> _locks = new Dictionary<string, Locks>(StringComparer.Ordinal);

        internal static void OnLocks(Aircraft a, byte station, ReadOnlySpan<PersistentID> ids)
        {
            if (!On || !DoubleLock.Value || a == null) return;
            var p = a.Player;
            string sid = p != null && p.HQ != null ? NukeStatsPlugin.Sid(p) : null;
            if (string.IsNullOrEmpty(sid) || HasMod(p)) return;       // Task Board has a key for it
            foreach (var x in ids) if (x.Id == 0) return;              // a turret with nothing to shoot at says "none": not the pilot's list
            string key = sid + "/" + station;
            if (!_locks.TryGetValue(key, out var k)) _locks[key] = k = new Locks();
            if (!ReferenceEquals(k.Aircraft, a)) { k.Aircraft = a; k.Ids = new uint[0]; k.First = k.Off = 0; }
            float now = Time.realtimeSinceStartup;
            uint added = 0, removed = 0; int nAdded = 0, nRemoved = 0;
            foreach (var x in ids) if (Array.IndexOf(k.Ids, x.Id) < 0) { added = x.Id; nAdded++; }
            foreach (uint x in k.Ids) { bool still = false; foreach (var y in ids) if (y.Id == x) { still = true; break; } if (!still) { removed = x; nRemoved++; } }
            if (nAdded == 0 && nRemoved == 0) return;                  // the same list again
            k.Ids = new uint[ids.Length];
            for (int i = 0; i < ids.Length; i++) k.Ids[i] = ids[i].Id;
            if (nAdded == 1 && (nRemoved == 0 || ids.Length == 1))     // or the first lock since this weapon was last used
            {
                if (added == k.Off && now - k.FirstAt <= LockWindow)   // on, off, on
                {
                    k.First = k.Off = 0;
                    // a pilot who has switched off all that a ping gives makes none by a double lock either
                    if (UnitRegistry.TryGetUnit(new PersistentID { Id = added }, out var u) && u != null && !u.disabled && CanPing(sid, u.NetworkHQ != null && u.NetworkHQ != p.HQ) && p.HQ.TryGetKnownPosition(u, out var at))
                        DoPing(p, sid, u.NetworkHQ != null && u.NetworkHQ != p.HQ ? Enemy : Ping, at, u);
                    return;
                }
                k.First = added; k.FirstAt = now; k.Off = 0;
            }
            else if (nRemoved == 1 && nAdded == 0 && removed == k.First && now - k.FirstAt <= LockWindow) k.Off = removed;
            else k.First = k.Off = 0;                                  // several at once: not this
        }
    }

    // The pilot's own message only (Unit.CmdSetStationTargets): the AI's lists never pass here. Not generic, declared on Unit.
    [HarmonyPatch]
    internal static class PingsLocksPatch
    {
        static MethodBase TargetMethod() => NukeStatsPlugin.ResolveUserCode(typeof(Unit), "UserCode_CmdSetStationTargets_");
        static void Prefix(Unit __instance, byte __0, ReadOnlySpan<PersistentID> __1)
        {
            try { if (Pings.On && __instance is Aircraft a) Pings.OnLocks(a, __0, __1); }
            catch (Exception e) { Pings.Warn("locks: " + e); }
        }
    }
}
