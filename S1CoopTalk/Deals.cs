using System;
using System.Collections.Generic;
using System.Globalization;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Economy;
using Il2CppScheduleOne.GameTime;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.Quests;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// Who takes which customer deal. Whoever accepts one has it, the journal passes it on, and everybody sees the
    /// owner's color on it. The deals of hired dealers stay out of this.
    /// </summary>
    public static class Deals
    {
        /// <summary>A deal that is open right now.</summary>
        public sealed class Deal
        {
            public Contract Contract;
            public string Key, Customer = Unknown;

            /// <summary>Empty while nobody has it.</summary>
            public string Owner = "";

            public bool Warned, Seen;
            public readonly DealBadges Badges = new DealBadges();
        }

        private const string Prefix = "d:", Freed = "d1", HideKey = "deals.hide", Unknown = "?";
        private const float PollSeconds = 0.25f, WarnSeconds = 1f, FarAway = 150f, OnTheSpot = 12f;
        private const int WarnMinutes = 60;

        private static readonly Dictionary<int, Deal> Open = new Dictionary<int, Deal>();
        private static readonly Dictionary<string, string> Owners = new Dictionary<string, string>();
        private static readonly List<int> Gone = new List<int>();
        private static readonly List<Deal> Late = new List<Deal>();
        private static float _nextPoll, _nextWarning;
        private static bool _hide, _hideRead;

        /// <summary>Somebody else is here and the host keeps the list, so owners mean something.</summary>
        public static bool Shared { get; private set; }

        public static void Install()
        {
            Offers.Install();
            Offers.Accepted += (who, customer, contract) => Claims.Set(KeyOf(contract), who);
            Claims.KeepWhile(Prefix, IsOpen);
            Claims.Changed += OnOwnerChanged;
            Lifecycle.Leaving += LetGo;
            Net.On(Freed, (from, who, count, key) => TellFreed(who, count, key));
        }

        public static void Reset()
        {
            Open.Clear();
            Owners.Clear();
            Shared = _hide = _hideRead = false;
            _nextPoll = _nextWarning = 0f;
            DealButtons.Reset();
        }

        public static void Tick()
        {
            if (Time.unscaledTime >= _nextPoll)
            {
                _nextPoll = Time.unscaledTime + PollSeconds;
                bool was = Shared;
                Shared = Peers.HostReady && Peers.Others().Count > 0;
                // One more round after the last one left takes every mark away again.
                if (Shared || was)
                    Refresh();
                if (Shared && Time.unscaledTime >= _nextWarning)
                {
                    _nextWarning = Time.unscaledTime + WarnSeconds;
                    Warn();
                }
            }
            DealButtons.Tick();
        }

        // ---- The list ----

        private static string KeyOf(Contract c) => Prefix + c.GUID.ToString();

        private static bool Counts(Contract c) => c != null && c.State == EQuestState.Active && c.Dealer == null;

        private static bool IsOpen(string key)
        {
            for (int i = 0; i < Contract.Contracts.Count; i++)
                if (Counts(Contract.Contracts[i]) && KeyOf(Contract.Contracts[i]) == key)
                    return true;
            return false;
        }

        private static void Collect()
        {
            foreach (Deal d in Open.Values)
                d.Seen = false;
            for (int i = 0; i < Contract.Contracts.Count; i++)
            {
                Contract c = Contract.Contracts[i];
                if (!Counts(c))
                    continue;
                if (!Open.TryGetValue(c.GetInstanceID(), out Deal d))
                    Open[c.GetInstanceID()] = d = new Deal { Contract = c, Key = KeyOf(c) };
                // Right after joining the customer can still be missing.
                if (d.Customer == Unknown)
                    d.Customer = CustomerOf(c);
                d.Seen = true;
            }
            Gone.Clear();
            foreach (KeyValuePair<int, Deal> d in Open)
                if (!d.Value.Seen)
                    Gone.Add(d.Key);
            foreach (int id in Gone)
            {
                Open[id].Badges.Draw(Open[id].Contract, "", false, false);
                Open.Remove(id);
            }
        }

        private static string CustomerOf(Contract c)
        {
            Customer customer = c.Customer != null ? c.Customer.GetComponent<Customer>() : null;
            return customer != null && customer.NPC != null ? customer.NPC.ShortDisplayName : Unknown;
        }

        private static void Refresh()
        {
            Collect();
            bool hide = Hide;
            foreach (Deal d in Open.Values)
            {
                string owner = Shared ? Claims.OwnerOf(d.Key) : "";
                d.Owner = Peers.IsHere(owner) ? owner : "";
                bool theirs = d.Owner.Length > 0 && d.Owner != Net.LocalName;
                d.Badges.Draw(d.Contract, d.Owner, theirs, theirs && hide);
            }
        }

        /// <summary>The deal behind an entry of the journal, or null when it is something else.</summary>
        public static Deal For(Quest quest) => quest != null && Open.TryGetValue(quest.GetInstanceID(), out Deal d) ? d : null;

        private static Deal Find(string key)
        {
            foreach (Deal d in Open.Values)
                if (d.Key == key)
                    return d;
            return null;
        }

        /// <summary>The others' deals stay off this player's screen, map and compass. The journal always has them all.</summary>
        public static bool Hide
        {
            get
            {
                if (!_hideRead && Store.Ready)
                {
                    _hideRead = true;
                    _hide = Store.Get(HideKey).Length > 0;
                }
                return _hide;
            }
            set
            {
                _hide = value;
                Store.Set(HideKey, value ? "1" : "");
                _nextPoll = 0f;
            }
        }

        // ---- Changing hands ----

        private static void OnOwnerChanged(string key, string owner, string by)
        {
            if (!key.StartsWith(Prefix))
                return;
            Owners.TryGetValue(key, out string before);
            if (owner.Length > 0)
                Owners[key] = owner;
            else
                Owners.Remove(key);
            _nextPoll = 0f;

            string me = Net.LocalName;
            Deal d = Find(key);
            if (string.IsNullOrEmpty(before) || by == me || d == null || !Peers.IsHere(owner))
                return;
            if (before == me)
                Feed.System(Text.Pick($"{Ui.Name(owner)} took over the deal with {d.Customer}", $"{Ui.Name(owner)} pegou a entrega de {d.Customer}"));
            else if (owner == me)
                Feed.System(Text.Pick($"{Ui.Name(before)} left the deal with {d.Customer} to you", $"{Ui.Name(before)} deixou a entrega de {d.Customer} pra você"));
        }

        // Runs on the host while the player who leaves is still there. When the whole game is being left instead, the
        // deals keep their owners for the next time.
        private static void LetGo(Player leaving)
        {
            if (!Peers.WorldReady)
                return;
            Collect();
            string who = leaving.PlayerName, last = "";
            int count = 0;
            foreach (Deal d in Open.Values)
                if (Claims.OwnerOf(d.Key) == who)
                {
                    count++;
                    last = d.Key;
                    Claims.Set(d.Key, "");
                }
            if (count == 0)
                return;
            string number = count.ToString(CultureInfo.InvariantCulture);
            Net.Send(Freed, Net.LocalName, who, number, last);
            TellFreed(who, number, last);
        }

        private static void TellFreed(string who, string count, string key)
        {
            Deal d = Find(key);
            if (count != "1")
                Feed.System(Text.Pick($"{Ui.Name(who)}'s {Ui.Safe(count)} deals are free again", $"As {Ui.Safe(count)} entregas de {Ui.Name(who)} ficaram sem ninguém"));
            else if (d != null)
                Feed.System(Text.Pick($"The deal with {d.Customer} is free again", $"A entrega de {d.Customer} ficou sem ninguém"));
        }

        // ---- Running out of time ----

        // Every PC works this out alone, both see the same deals and the same clock.
        private static void Warn()
        {
            SleepController sleep = NetworkSingleton<SleepController>.Instance;
            if (!Peers.WorldReady || Player.Local == null || Player.Local.IsSleeping || (sleep != null && sleep.IsSleepInProgress))
                return;
            Late.Clear();
            foreach (Deal d in Open.Values)
            {
                if (d.Warned || !d.Contract.Expires || d.Contract.DeliveryLocation == null || d.Contract.DeliveryLocation.CustomerStandPoint == null)
                    continue;
                int left = d.Contract.GetMinsUntilExpiry();
                if (left <= 0 || left > WarnMinutes || IsOnTheWay(d))
                    continue;
                d.Warned = true;
                Late.Add(d);
            }
            if (Late.Count == 1)
                Feed.Alert(Text.Pick($"Time is running out for {Late[0].Customer}: {Place(Late[0])}", $"O prazo de {Late[0].Customer} tá acabando: {Place(Late[0])}") + $" ({Holder(Late[0])})");
            else if (Late.Count > 1)
                Feed.Alert(Text.Pick($"Time is running out for {Late.Count} deals: ", $"O prazo de {Late.Count} entregas tá acabando: ") + string.Join(", ", Late.ConvertAll(d => d.Customer)));
        }

        // Whoever is handing over the goods stands at the spot too, so nobody gets told in the middle of it.
        private static bool IsOnTheWay(Deal d)
        {
            Vector3 spot = d.Contract.DeliveryLocation.CustomerStandPoint.position;
            foreach (Player p in Player.PlayerList)
                if (p != null && (d.Owner.Length == 0 || p.PlayerName == d.Owner) && Vector3.Distance(p.transform.position, spot) <= (d.Owner.Length == 0 ? OnTheSpot : FarAway))
                    return true;
            return false;
        }

        private static string Place(Deal d) => Text.Display(d.Contract.DeliveryLocation.Name);

        private static string Holder(Deal d) =>
            d.Owner.Length == 0 ? Text.Pick("nobody has it", "ninguém pegou")
            : d.Owner == Net.LocalName ? Text.Pick("yours", "com você")
            : Text.Pick($"{Ui.Safe(d.Owner)} has it", $"com {Ui.Safe(d.Owner)}");
    }
}
