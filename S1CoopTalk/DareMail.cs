using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Il2CppFishNet;
using Il2CppScheduleOne.PlayerScripts;

namespace S1CoopTalk
{
    /// <summary>One challenge the way it travels between the players.</summary>
    public sealed class Dare
    {
        public const string MostDeals = "deals", MostCash = "cash", Race = "race";
        public const int Honor = 0, Hat = -1;

        public string Id { get; set; }
        public string Kind { get; set; }

        /// <summary>Dollars, Honor or Hat.</summary>
        public int Stake { get; set; }
        public string From { get; set; }
        public string To { get; set; }

        /// <summary>For a race: what the goal is called and where it is.</summary>
        public string Goal { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }

        public string RivalOf(string player) => player == From ? To : From;
    }

    /// <summary>How a challenge ended. Pairs hold the numbers of the one who asked and the one who was asked.</summary>
    public sealed class Outcome
    {
        public string Id { get; set; }

        /// <summary>Empty when it is a tie.</summary>
        public string Winner { get; set; }
        public string Quitter { get; set; }
        public float[] Scores { get; set; }
        public int[] Wins { get; set; }
    }

    /// <summary>
    /// The messages about challenges. The host decides about them and is often one of the two players, so what goes to
    /// this PC itself is handled right away.
    /// </summary>
    internal static class DareMail
    {
        public const string Ask = "dare.ask", Offer = "dare.offer", Reply = "dare.reply", Start = "dare.start", Off = "dare.off", Quit = "dare.quit",
            Count = "dare.count", Ready = "dare.ready", Go = "dare.go", Arrive = "dare.arrive", End = "dare.end", Short = "dare.short", Wins = "dare.wins",
            HatDue = "dare.hatdue", HatPick = "dare.hatpick", Hats = "dare.hats";

        private static readonly Dictionary<string, Action<string, string>> Handlers = new Dictionary<string, Action<string, string>>();

        public static void On(string type, Action<string, string> handler)
        {
            Handlers[type] = handler;
            Mail.On(type, handler);
        }

        /// <summary>For messages only the host may act on.</summary>
        public static void OnHost(string type, Action<string, string> handler) => On(type, (from, body) =>
        {
            if (InstanceFinder.IsServer)
                handler(from, body);
        });

        public static void Tell(string to, string type, string body)
        {
            if (to != Net.LocalName)
            {
                Mail.Send(to, type, body);
                return;
            }
            try
            {
                Handlers[type](to, body);
            }
            catch (Exception e)
            {
                Mod.Log.Error($"Handling {type} failed: {e}");
            }
        }

        /// <summary>A guest does not know which player hosts, so all of them get it and the host acts on it.</summary>
        public static void TellHost(string type, string body)
        {
            if (InstanceFinder.IsServer)
                Tell(Net.LocalName, type, body);
            else
                TellOthers(type, body);
        }

        public static void TellOthers(string type, string body)
        {
            foreach (Player p in Peers.Others())
                if (Peers.Ready(p.PlayerName))
                    Mail.Send(p.PlayerName, type, body);
        }

        /// <summary>Null when it can't be read.</summary>
        public static T Read<T>(string body) where T : class
        {
            try
            {
                return JsonSerializer.Deserialize<T>(body);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public static string Number(float n) => n.ToString(CultureInfo.InvariantCulture);

        public static bool TryNumber(string text, out float n) =>
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out n) && n >= 0f && n < 1e9f;

        /// <summary>What notes are filed under. A player's name can change, the Steam id behind it stays.</summary>
        public static string CodeOf(string name) => CodeOf(Peers.Find(name)) ?? name;

        public static string CodeOf(Player p) => p == null ? null : string.IsNullOrEmpty(p.PlayerCode) ? p.PlayerName : p.PlayerCode;
    }
}
