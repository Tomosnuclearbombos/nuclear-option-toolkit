// PlayerMenu.cs: /menu, each player's own switches. Today the two of [Pings]: the lines of text and the markers.
// Listed while [Pings] gives players something to switch. A choice is kept in plugin_prefs.txt in the game folder, one line per player who has made one:
//     <steam id>|pings=0|1,markers=0|1,ts=<unix seconds of the last change>
// A part that is missing was never chosen: [Pings] MessagesDefault and MarkersDefault apply to it. Other parts on a line are kept as they are.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using NuclearOption.ModdingApi;
using NuclearOption.Networking;

namespace NukeStats
{
    internal static class PlayerMenu
    {
        sealed class Choice { public int Pings = -1, Markers = -1; public string Other = ""; public long Ts; }
        static readonly Dictionary<string, Choice> _all = new Dictionary<string, Choice>(StringComparer.Ordinal);
        static bool _saveFailed, _readFailed;
        static string FilePath => Path.Combine(Paths.GameRootPath, "plugin_prefs.txt");

        internal static int PingsChoice(string sid) => sid != null && _all.TryGetValue(sid, out var c) ? c.Pings : -1;       // 1 on, 0 off, -1 never chosen
        internal static int MarkersChoice(string sid) => sid != null && _all.TryGetValue(sid, out var c) ? c.Markers : -1;

        internal static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (string raw in File.ReadAllLines(FilePath))
                {
                    string s = raw.Trim(); int bar = s.IndexOf('|');
                    if (bar <= 0 || s[0] == '#') continue;
                    var c = new Choice();
                    foreach (string part in s.Substring(bar + 1).Split(','))
                    {
                        string[] kv = part.Split(new[] { '=' }, 2); string v = kv.Length == 2 ? kv[1].Trim() : "";
                        switch (kv[0].Trim())
                        {
                            case "pings": c.Pings = v == "1" ? 1 : v == "0" ? 0 : -1; break;
                            case "markers": c.Markers = v == "1" ? 1 : v == "0" ? 0 : -1; break;
                            case "ts": long.TryParse(v, out c.Ts); break;
                            default: if (part.Trim().Length > 0) c.Other += part.Trim() + ","; break;
                        }
                    }
                    _all[s.Substring(0, bar).Trim()] = c;
                }
                NukeStatsPlugin.Log?.LogInfo("[menu] " + _all.Count + " player choice(s) read");
            }
            catch (Exception e) { _readFailed = true; NukeStatsPlugin.Log?.LogError("[menu] plugin_prefs.txt not read, choices are not saved until the next start: " + e.Message); }
        }

        static void Set(string sid, bool markers, bool on)
        {
            if (!_all.TryGetValue(sid, out var c)) _all[sid] = c = new Choice();
            if (markers) c.Markers = on ? 1 : 0; else c.Pings = on ? 1 : 0;
            c.Ts = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), c.Ts + 1);
            if (_readFailed) { _saveFailed = true; return; }           // never write over a file that could not be read
            try
            {
                var sb = new StringBuilder("# NukeStats: what players chose with /menu. Written by the plugin.\n");
                foreach (var kv in _all)
                    sb.Append(kv.Key).Append('|').Append(kv.Value.Other).Append(kv.Value.Pings >= 0 ? "pings=" + kv.Value.Pings + "," : "")
                      .Append(kv.Value.Markers >= 0 ? "markers=" + kv.Value.Markers + "," : "").Append("ts=").Append(kv.Value.Ts).Append('\n');
                string tmp = FilePath + ".tmp";                        // a reader sees the old file or the new one, never half of one
                File.WriteAllText(tmp, sb.ToString());
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
                _saveFailed = false;
            }
            catch (Exception e) { _saveFailed = true; NukeStatsPlugin.Log?.LogError("[menu] not saved: " + e.Message); }
        }

        // ------------------------------------------------------------------ the command follows the settings (asked every 5 s with the other live ones)
        static string _listed = "";
        static bool _warned;
        internal static void Sync(Func<ChatCommandRequest, ChatCommandResult> run)
        {
            bool lines = Pings.WantsLines, markers = Pings.WantsMarkers;
            string want = (lines ? "pings|on pings|off " : "") + (markers ? "markers|on markers|off" : "");
            if (want == _listed) return;
            try
            {
                if (_listed.Length > 0) ChatCommands.UnregisterServerCommand("menu");
                _listed = want;
                if (want.Length == 0) return;
                bool ok = ChatCommands.RegisterServerCommand("menu", "Your menu: " + (lines && markers ? "pings and markers" : lines ? "pings" : "markers"), r => run(r),
                    new[] { ChatCommandArgument.FromChoices("option", want.Trim().Split(' '), true) }, PermissionLevel.Player, new[] { "m", "pref", "prefs" });
                if (ok) NukeStatsPlugin.Log?.LogInfo("[menu] /menu registered: " + want.Trim());
                else NukeStatsPlugin.Log?.LogWarning("[menu] /menu not registered (name taken)");
            }
            catch (Exception e) { if (!_warned) { _warned = true; NukeStatsPlugin.Log?.LogError("[menu] /menu: " + e.Message); } }
        }

        // "/menu pings|off", "!menu pings off", "/menu"
        internal static bool Handle(Player p, string[] parts)
        {
            bool lines = Pings.WantsLines, markers = Pings.WantsMarkers;
            string sid = NukeStatsPlugin.Sid(p);
            if (!lines && !markers || string.IsNullOrEmpty(sid) || sid == "0") return false;
            string[] w = string.Join(" ", parts, 1, parts.Length - 1).ToLowerInvariant().Split(new[] { ' ', '|' }, StringSplitOptions.RemoveEmptyEntries);
            bool aboutLines = w.Length > 0 && (w[0] == "pings" || w[0] == "ping") && lines, aboutMarkers = w.Length > 0 && (w[0] == "markers" || w[0] == "marker") && markers;
            string last = w.Length > 1 ? w[w.Length - 1] : "";
            if ((aboutLines || aboutMarkers) && (last == "on" || last == "off"))
            {
                bool on = last == "on";
                Set(sid, aboutMarkers, on);
                Say(p, "<color=#36FFD0>Your team's " + (aboutMarkers ? "ping markers" : "pings and tasks") + " are now " + (on ? "ON" : "OFF") + "</color> "
                     + (_saveFailed ? "<color=#FFC857>(couldn't save it, it resets when the server restarts)</color>" : "<color=#CFCFCF>(saved, it sticks next time you join)</color>"));
                return true;
            }
            if (lines && !aboutMarkers) Show(p, "Lines about your team's pings and tasks are", "pings", Pings.OnFor(sid));
            if (markers && !aboutLines) Show(p, "Your team's ping markers are", "markers", Pings.MarkersOnFor(sid));
            if (Pings.DoubleLock.Value && !Pings.HasMod(p) && Pings.CanPing(sid))
                Say(p, "<color=#CFCFCF>To ping a target: lock it, unlock it and lock it again within 3 seconds.</color>");
            return true;
        }

        static void Say(Player p, string text) => NukeStatsPlugin.Instance?.TellPlayer(p, text);
        static void Show(Player p, string what, string word, bool on) => Say(p, "<color=#CFCFCF>" + what + "</color> " + (on ? "<color=#36FFD0>ON</color>" : "<color=#FF5555>OFF</color>")
            + "<color=#CFCFCF>. Change with</color> <color=#55FF55>/menu " + word + "|on</color> <color=#CFCFCF>or</color> <color=#55FF55>/menu " + word + "|off</color>");
    }
}
