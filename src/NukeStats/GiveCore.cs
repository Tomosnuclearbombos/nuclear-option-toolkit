// GiveCore.cs: "/give <player> <amount>" moves in-game funds (Player.Allocation) from one player to a teammate.
// Off by default: the [Give] Enabled switch.
//
// This file holds the whole decision and the player texts, with no game types in it. The game side (who is who,
// Allocation, private messages, the name lookup) comes in through IGiveParty and the resolve callback
// (NukeStatsPlugin.cs HandleGive). Amounts are in the game's AddAllocation units: millions of display funds.
using System;
using System.Globalization;

namespace NukeStats
{
    internal interface IGiveParty
    {
        string Name { get; }      // as shown to players (markup safe)
        string LogName { get; }   // raw, for the log
        string Sid { get; }
        object Team { get; }      // the player's FactionHQ; null = spectator / no team
        float Balance { get; }    // Player.Allocation, millions
        void Add(float amount);   // Player.AddAllocation (server side; clients see the change)
        void Tell(string msg);    // private message
    }

    internal static class GiveCore
    {
        // Result codes (logged and checked by the tests).
        internal const string Ok = "ok", Usage = "usage", NoTeam = "giver-no-team", BadAmount = "bad-amount",
            NotFound = "not-found", Self = "self", TargetNoTeam = "target-no-team", OtherTeam = "other-team",
            NoFunds = "no-funds", TooMuch = "too-much";

        internal const string UsageText = "<color=#FFC857>Usage: <color=#55FF55>/give <player> <amount></color>, in millions. /give Alex 50 gives $50M to a teammate.</color>";

        internal static bool TryParseAmount(string s, out float amount)
        {
            amount = 0f;
            if (s == null) return false;
            s = s.Trim();
            if (s.StartsWith("$")) s = s.Substring(1);
            if (s.EndsWith("m") || s.EndsWith("M")) s = s.Substring(0, s.Length - 1);
            s = s.Trim();
            if (s.Length == 0) return false;
            foreach (char c in s) if (!(char.IsDigit(c) || c == '.')) return false;   // digits and one point only: no sign, exponent, NaN or Infinity
            if (!float.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out float v)) return false;
            if (float.IsNaN(v) || float.IsInfinity(v) || v <= 0f) return false;
            amount = v;
            return true;
        }

        // $50M, $12.5M, $0.25M
        internal static string Money(float m) => "$" + m.ToString("0.##", CultureInfo.InvariantCulture) + "M";
        internal static string Balance(float m) => Money((float)(Math.Floor(Math.Max(0f, m) * 100.0) / 100.0));

        internal static string Run(IGiveParty giver, string[] parts, Func<string, IGiveParty> resolve, Action<string> log)
        {
            if (giver == null) return Usage;
            if (parts == null || parts.Length < 3) { giver.Tell(UsageText); return Usage; }
            if (giver.Team == null)
            {
                giver.Tell("<color=#FFC857>Join a team first, then you can give funds to a teammate.</color>");
                return Refused(log, giver, NoTeam, "");
            }
            if (!TryParseAmount(parts[parts.Length - 1], out float amount))
            {
                giver.Tell("<color=#FF5555>The amount must be a number above 0, in millions: 50 gives $50M.</color>");
                return Refused(log, giver, BadAmount, parts[parts.Length - 1]);
            }
            string name = string.Join(" ", parts, 1, parts.Length - 2);
            var to = resolve != null ? resolve(name) : null;
            if (to == null) return Refused(log, giver, NotFound, name);   // resolve already told the giver
            if (to.Sid == giver.Sid)
            {
                giver.Tell("<color=#FFC857>You can't give funds to yourself.</color>");
                return Refused(log, giver, Self, "");
            }
            if (to.Team == null)
            {
                giver.Tell($"<color=#FFC857>{to.Name} isn't on a team, so they can't take funds.</color>");
                return Refused(log, giver, TargetNoTeam, to.LogName);
            }
            if (!ReferenceEquals(to.Team, giver.Team) && !to.Team.Equals(giver.Team))
            {
                giver.Tell($"<color=#FF5555>{to.Name} is on the other team. You can only give funds to your own team.</color>");
                return Refused(log, giver, OtherTeam, to.LogName);
            }
            float have = giver.Balance;
            if (float.IsNaN(have) || have <= 0f)
            {
                giver.Tell("<color=#FFC857>You have no funds to give.</color>");
                return Refused(log, giver, NoFunds, Money(have));
            }
            if (amount > have + 0.0005f)   // the shown balance is rounded down, so asking for exactly it always passes
            {
                giver.Tell($"<color=#FF5555>You only have {Balance(have)}, so you can't give {Money(amount)}.</color>");
                return Refused(log, giver, TooMuch, $"{Money(amount)} > {Money(have)}");
            }
            float amt = Math.Min(amount, have);   // never more than the giver has, so the giver never goes below 0
            giver.Add(-amt);
            to.Add(amt);
            float gNow = giver.Balance, rNow = to.Balance;   // re-read both after
            log?.Invoke($"[give] {giver.LogName} ({giver.Sid}) -> {to.LogName} ({to.Sid}) {Money(amt)}, giver now {Money(gNow)}, receiver now {Money(rNow)}");
            giver.Tell($"<color=#36FFD0>You gave {to.Name} {Money(amt)}.</color>");
            to.Tell($"<color=#36FFD0>{giver.Name} gave you {Money(amt)}.</color>");
            return Ok;
        }

        static string Refused(Action<string> log, IGiveParty g, string why, string detail)
        {
            log?.Invoke($"[give] refused {why}: {g.LogName} ({g.Sid}){(detail.Length > 0 ? " " + detail : "")}");
            return why;
        }
    }
}
