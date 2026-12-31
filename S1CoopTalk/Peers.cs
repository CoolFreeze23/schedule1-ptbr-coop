using System;
using System.Collections.Generic;
using Il2CppFishNet;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Persistence;
using Il2CppScheduleOne.PlayerScripts;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>Who else is here and whether their copy of the mod understands the newer messages.</summary>
    public static class Peers
    {
        private const string Needed = "2.0.0";

        private static readonly Dictionary<string, string> Versions = new Dictionary<string, string>();
        private static readonly HashSet<string> Arriving = new HashSet<string>(), Present = new HashSet<string>();
        private static bool _hostReady;
        private static float _nextLook;

        /// <summary>
        /// Raised when another player has loaded in with a copy of the mod that knows the newer messages, also after they
        /// rejoined. Both worlds are ready by then.
        /// </summary>
        public static event Action<string> Arrived;

        public static bool HostReady => InstanceFinder.IsServer || _hostReady;

        public static void Reset()
        {
            Versions.Clear();
            Arriving.Clear();
            Present.Clear();
            _hostReady = false;
        }

        /// <param name="fresh">They just loaded in and know nothing yet.</param>
        public static void Note(string who, string tag, bool host, bool fresh)
        {
            bool known = Versions.ContainsKey(who);
            Versions[who] = tag ?? "";
            if (host)
                _hostReady = Repairs.VersionAtLeast(tag ?? "", Needed);
            if ((fresh || !known) && Ready(who))
                Arriving.Add(who);
        }

        // Whoever comes back has forgotten everything, so they have to count as new even if their hello gets lost.
        private static void ForgetLeavers()
        {
            foreach (string who in new List<string>(Versions.Keys))
                if (IsHere(who))
                {
                    Present.Add(who);
                }
                else if (Present.Remove(who))
                {
                    Versions.Remove(who);
                    Arriving.Remove(who);
                }
        }

        // A hello can come in before the world here, or the player in it, is there.
        public static void Tick()
        {
            if (Time.unscaledTime >= _nextLook)
            {
                _nextLook = Time.unscaledTime + 1f;
                ForgetLeavers();
            }
            if (Arriving.Count == 0 || !WorldReady)
                return;
            foreach (string who in new List<string>(Arriving))
                if (SteamId(who) != 0UL)
                {
                    Arriving.Remove(who);
                    Parts.Raise(Arrived, who);
                }
        }

        /// <summary>The saved game is loaded completely, so something missing now is really gone.</summary>
        public static bool WorldReady
        {
            get
            {
                LoadManager loads = PersistentSingleton<LoadManager>.Instance;
                return loads != null && loads.IsGameLoaded && !loads.IsLoading && loads.TimeSinceGameLoaded > 5f;
            }
        }

        public static bool Ready(string who) => Versions.TryGetValue(who, out string tag) && Repairs.VersionAtLeast(tag, Needed);

        /// <summary>Same as Ready, but tells the player what is wrong.</summary>
        public static bool Check(string who)
        {
            if (SameNameTwice(who))
            {
                Feed.System(Text.Pick($"Two players are called {who}, so this can't tell them apart", $"Tem dois jogadores chamados {who}, aí não dá pra saber quem é quem"));
                return false;
            }
            if (Ready(who))
                return true;
            Feed.System(Text.Pick($"{who} needs the newest S1 Co-op Talk for this", $"{who} precisa do S1 Co-op Talk mais novo pra isso"));
            return false;
        }

        public static Player Find(string name)
        {
            if (Player.PlayerList == null)
                return null;
            foreach (Player p in Player.PlayerList)
                if (p != null && p.PlayerName == name)
                    return p;
            return null;
        }

        public static bool IsHere(string name) => Find(name) != null;

        /// <summary>Messages carry player names, so two equal ones would both answer.</summary>
        public static bool SameNameTwice(string name)
        {
            int count = 0;
            if (Player.PlayerList != null)
                foreach (Player p in Player.PlayerList)
                    if (p != null && p.PlayerName == name)
                        count++;
            return count > 1;
        }

        public static ulong SteamId(string name)
        {
            Player p = Find(name);
            return p != null && ulong.TryParse(p.PlayerCode, out ulong id) ? id : 0UL;
        }

        public static List<Player> Others()
        {
            var list = new List<Player>();
            if (Player.PlayerList != null)
                foreach (Player p in Player.PlayerList)
                    if (p != null && !p.IsLocalPlayer)
                        list.Add(p);
            return list;
        }

        public static Player Nearest(float within = float.MaxValue)
        {
            Player best = null;
            if (Player.Local == null)
                return null;
            foreach (Player p in Others())
            {
                float d = DistanceTo(p);
                if (d <= within)
                {
                    within = d;
                    best = p;
                }
            }
            return best;
        }

        public static float DistanceTo(Player p) =>
            p == null || Player.Local == null ? float.MaxValue : Vector3.Distance(p.transform.position, Player.Local.transform.position);
    }
}
