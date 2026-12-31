using System;
using System.Collections.Generic;
using System.Text.Json;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// Who said they will take care of something. The host keeps the only list that counts, so two people pressing at the
    /// same moment end up with one answer, and everyone sees the same names.
    /// </summary>
    public static class Claims
    {
        private const string Ask = "ca", Owner = "co", Table = "claims", StoreKey = "claims";
        private const float PruneSeconds = 10f, RepeatAfter = 2f;

        private static readonly Dictionary<string, string> Owners = new Dictionary<string, string>();
        private static readonly Dictionary<string, Func<string, bool>> StillThere = new Dictionary<string, Func<string, bool>>();
        private static float _nextPrune, _repeatAt = float.MaxValue;
        private static bool _loaded;

        /// <summary>Raised with the key after an owner changed: (key, new owner, who changed it).</summary>
        public static event Action<string, string, string> Changed;

        public static void Install()
        {
            Net.On(Ask, (who, key, wanted, body) =>
            {
                if (Il2CppFishNet.InstanceFinder.IsServer)
                    Decide(key, wanted, body, who);
            });
            Net.On(Owner, (who, key, owner, by) => Apply(key, owner, by));
            Peers.Arrived += SendAll;
            Mail.On(Table, (from, body) =>
            {
                Dictionary<string, string> all = JsonSerializer.Deserialize<Dictionary<string, string>>(body);
                foreach (string key in new List<string>(Owners.Keys))
                    if (!all.ContainsKey(key))
                        Apply(key, "", from);
                foreach (KeyValuePair<string, string> c in all)
                    Apply(c.Key, c.Value, from);
            });
        }

        /// <summary>
        /// Keys start with a prefix. The check tells the host whether the deal or job behind a key still exists, so old
        /// names do not pile up.
        /// </summary>
        public static void KeepWhile(string prefix, Func<string, bool> stillThere) => StillThere[prefix] = stillThere;

        public static string OwnerOf(string key) => Owners.TryGetValue(key, out string o) ? o : "";

        /// <summary>Takes something, gives it to someone or lets it go (empty owner).</summary>
        public static void Set(string key, string owner)
        {
            if (Il2CppFishNet.InstanceFinder.IsServer)
                Decide(key, owner, OwnerOf(key), Net.LocalName);
            else if (Peers.HostReady)
                Net.Send(Ask, Net.LocalName, key, owner, OwnerOf(key));
            else
                Feed.System(Text.Pick("The host needs the newest S1 Co-op Talk for this", "O host precisa do S1 Co-op Talk mais novo pra isso"));
        }

        // The asker says what they saw. If somebody else was faster, the newer state wins and is sent again, also when the
        // asker only wanted to let go of it.
        private static void Decide(string key, string owner, string seen, string by)
        {
            if (OwnerOf(key) != seen)
                owner = OwnerOf(key);
            Net.Send(Owner, Net.LocalName, key, owner, by);
            Apply(key, owner, by);
        }

        private static void Apply(string key, string owner, string by)
        {
            if (OwnerOf(key) == owner)
                return;
            if (owner.Length == 0)
                Owners.Remove(key);
            else
                Owners[key] = owner;
            if (Il2CppFishNet.InstanceFinder.IsServer)
                Store.Set(StoreKey, Owners.Count > 0 ? JsonSerializer.Serialize(Owners) : "");
            _repeatAt = Time.unscaledTime + RepeatAfter;
            Parts.Raise(Changed, key, owner, by);
        }

        // The host tells someone who just joined about everything at once.
        private static void SendAll(string to)
        {
            if (Il2CppFishNet.InstanceFinder.IsServer)
                Mail.Send(to, Table, JsonSerializer.Serialize(Owners));
        }

        public static void Tick()
        {
            if (!Il2CppFishNet.InstanceFinder.IsServer || !Peers.WorldReady || !Store.Ready)
                return;
            // Once things are quiet everybody gets the whole list again, in case one change got lost.
            if (Time.unscaledTime > _repeatAt)
            {
                _repeatAt = float.MaxValue;
                foreach (Il2CppScheduleOne.PlayerScripts.Player p in Peers.Others())
                    if (Peers.Ready(p.PlayerName))
                        SendAll(p.PlayerName);
            }
            if (Time.unscaledTime < _nextPrune)
                return;
            _nextPrune = Time.unscaledTime + PruneSeconds;
            if (!_loaded)
            {
                _loaded = true;
                string saved = Store.Get(StoreKey);
                if (saved.Length > 0)
                    foreach (KeyValuePair<string, string> c in JsonSerializer.Deserialize<Dictionary<string, string>>(saved))
                        Apply(c.Key, c.Value, c.Value);
            }
            foreach (string key in new List<string>(Owners.Keys))
                foreach (KeyValuePair<string, Func<string, bool>> check in StillThere)
                    if (key.StartsWith(check.Key) && !check.Value(key))
                    {
                        Net.Send(Owner, Net.LocalName, key, "", "");
                        Apply(key, "", "");
                        break;
                    }
        }

        public static void Reset()
        {
            Owners.Clear();
            _loaded = false;
            _nextPrune = Time.unscaledTime + PruneSeconds;
        }
    }
}
