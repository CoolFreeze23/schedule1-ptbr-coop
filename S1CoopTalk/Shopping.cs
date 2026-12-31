using System;
using System.Collections.Generic;
using System.Text.Json;
using Il2CppFishNet;
using Il2CppScheduleOne;
using Il2CppScheduleOne.Delivery;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Economy;
using Il2CppScheduleOne.ItemFramework;
using Il2CppScheduleOne.NPCs;
using Il2CppScheduleOne.Quests;
using Il2CppScheduleOne.Storage;
using Il2CppScheduleOne.UI.Phone.Delivery;
using Il2CppScheduleOne.Variables;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// One shopping list for everybody in a saved game. The host keeps it and carries out what the others ask for. What
    /// anybody buys is ticked off by itself, and what was ordered once it has arrived.
    /// </summary>
    public static class Shopping
    {
        private const string Ask = "shop.ask", Answer = "shop.list", StoreKey = "shop", ClaimPrefix = "s:";
        private const float SendDelay = 0.4f, NewsQuiet = 3f, NewsLongest = 10f, ArrivalCheck = 5f, OrderGrace = 30f;
        private const int Remembered = 60, NamesInNews = 4, InSide = 3, SideOrder = 40;

        private sealed class Request
        {
            public int Number;
            public string What, First, Second;
        }

        private sealed class State
        {
            public int Number { get; set; }
            public ShoppingList List { get; set; } = new ShoppingList();
            public List<ShoppingList.News> News { get; set; } = new List<ShoppingList.News>();
            /// <summary>Which of the receiver's requests are already in this list.</summary>
            public List<int> Handled { get; set; } = new List<int>();
        }

        // The host's side.
        private static readonly Dictionary<string, List<int>> Handled = new Dictionary<string, List<int>>();
        private static readonly Dictionary<string, List<ShoppingList.News>> Outbox = new Dictionary<string, List<ShoppingList.News>>();
        private static readonly Dictionary<string, float> OrderedAt = new Dictionary<string, float>();
        private static float _sendAt = float.MaxValue, _nextArrival;
        private static int _number;

        // Every PC.
        private static readonly List<Request> Open = new List<Request>();
        private static readonly List<ShoppingList.News> Heard = new List<ShoppingList.News>();
        private static readonly Dictionary<string, int> Bought = new Dictionary<string, int>(), Ordered = new Dictionary<string, int>();
        private static ShoppingList _list = new ShoppingList(), _shown = _list;
        private static bool _loaded, _ordering, _sideChanged;
        private static float _tellAt, _tellBy, _nextSide;
        private static int _seen, _requests;

        /// <summary>The list as this player should see it, with their own latest changes.</summary>
        public static ShoppingList List => _shown;

        public static void Install()
        {
            Type self = typeof(Shopping);
            Repairs.Patch(typeof(VariableDatabase), nameof(VariableDatabase.NotifyItemAcquired), self, prefix: nameof(OnAcquired));
            Repairs.Patch(typeof(DeliveryShop), nameof(DeliveryShop.SubmitOrder), self, prefix: nameof(BeginOrder), finalizer: nameof(EndOrder));
            Repairs.Patch(typeof(Supplier), nameof(Supplier.DeaddropConfirmed), self, prefix: nameof(BeginOrder), finalizer: nameof(EndOrder));

            Mail.On(Ask, OnAsk);
            Mail.On(Answer, OnAnswer);
            Peers.Arrived += who =>
            {
                if (!InstanceFinder.IsServer)
                    return;
                // Their game starts counting again.
                Handled.Remove(who);
                Load();
                SendTo(who);
            };
            Claims.KeepWhile(ClaimPrefix, key => !_loaded || int.TryParse(key.Substring(ClaimPrefix.Length), out int id) && _list.Find(id) != null);
            Claims.Changed += (key, owner, by) => _sideChanged |= key.StartsWith(ClaimPrefix);
            ShoppingPages.Install();
        }

        public static void Tick()
        {
            if (InstanceFinder.IsServer)
                Load();
            Report(Bought, ShoppingList.Bought);
            Report(Ordered, ShoppingList.Ordered);
            float now = Time.unscaledTime;
            if (now >= _sendAt)
                SendAll();
            if (_loaded && now >= _nextArrival)
                CheckArrivals();
            if (Heard.Count > 0 && now >= Mathf.Min(_tellAt, _tellBy))
                TellNews();
            if (_sideChanged || now >= _nextSide)
                DrawSide();
            ShoppingPages.Tick();
            ShoppingBar.Tick();
        }

        public static void Reset()
        {
            Handled.Clear();
            Outbox.Clear();
            OrderedAt.Clear();
            Open.Clear();
            Heard.Clear();
            Bought.Clear();
            Ordered.Clear();
            _list = _shown = new ShoppingList();
            _loaded = _ordering = _sideChanged = false;
            _sendAt = float.MaxValue;
            _number = _seen = _requests = 0;
            ShoppingPages.Reset();
            ShoppingBar.Reset();
        }

        // ---- What players do ----

        public static bool Add(string item, int amount) => HasRoom(l => l.Item == item) && Do(ShoppingList.Add, item, amount.ToString());
        public static bool AddNote(string note) => HasRoom(l => l.Note == note) && Do(ShoppingList.Write, note, "");
        public static void Less(int line, int amount) => Do(ShoppingList.Less, line.ToString(), amount.ToString());
        public static void Remove(int line) => Do(ShoppingList.Off, line.ToString(), "");

        public static string OwnerOf(ShoppingList.Line line) => line.Id > 0 ? Claims.OwnerOf(ClaimPrefix + line.Id) : "";
        public static void Claim(ShoppingList.Line line, string owner) => Claims.Set(ClaimPrefix + line.Id, owner);

        private static bool HasRoom(Predicate<ShoppingList.Line> same)
        {
            if (_shown.Lines.Count < ShoppingList.MaxLines || _shown.Lines.Exists(same))
                return true;
            Feed.System(Text.Pick("The list is full", "A lista tá cheia"));
            return false;
        }

        private static bool Do(string what, string first, string second)
        {
            if (InstanceFinder.IsServer)
            {
                if (_loaded)
                    Carry(Net.LocalName, what, first, second);
                return _loaded;
            }
            var request = new Request { Number = _requests + 1, What = what, First = first, Second = second };
            string body = $"{request.Number}\n{what}\n{first}\n{second}";
            Action failed = () =>
            {
                Open.Remove(request);
                Refresh();
            };
            // Nobody pressed anything for these, so there is nobody to explain a failure to.
            bool quiet = what == ShoppingList.Bought || what == ShoppingList.Ordered;
            if (!AskHost.Send(Ask, body, null, failed))
            {
                if (!quiet)
                    AskHost.TellWhyNot();
                return false;
            }
            _requests++;
            Open.Add(request);
            Refresh();
            return true;
        }

        // The new lines on a guest's copy get numbers below zero, so nothing mistakes them for a line the host knows.
        private static void Refresh()
        {
            _sideChanged = true;
            if (Open.Count == 0)
            {
                _shown = _list;
                return;
            }
            _shown = _list.Copy();
            _shown.LastId = int.MinValue / 2;
            foreach (Request r in Open)
                _shown.Do(Net.LocalName, r.What, r.First, r.Second);
        }

        // ---- Host ----

        private static void Load()
        {
            if (_loaded || !Store.Ready || !Peers.WorldReady)
                return;
            _loaded = true;
            _nextArrival = Time.unscaledTime + OrderGrace;
            string saved = Store.Get(StoreKey);
            if (saved.Length == 0)
                return;
            try
            {
                _list = _shown = JsonSerializer.Deserialize<ShoppingList>(saved) ?? new ShoppingList();
                _sideChanged = true;
            }
            catch (JsonException e)
            {
                Mod.Log.Warning("The shopping list could not be read: " + e.Message);
            }
        }

        private static void OnAsk(string from, string body)
        {
            string[] f = body.Split('\n');
            if (!InstanceFinder.IsServer || !_loaded || f.Length != 4 || !int.TryParse(f[0], out int number))
                return;
            if (!Handled.TryGetValue(from, out List<int> handled))
                Handled[from] = handled = new List<int>();
            handled.Add(number);
            if (handled.Count > Remembered)
                handled.RemoveAt(0);
            Carry(from, f[1], Cut(f[2], f[1] == ShoppingList.Write ? ShoppingList.MaxText : 2000), f[3]);
        }

        private static string Cut(string text, int most) => text.Length > most ? text.Substring(0, most) : text;

        private static void Carry(string who, string what, string first, string second)
        {
            if (what == ShoppingList.Add && !Registry.ItemExists(first))
            {
                Share();
                return;
            }
            List<ShoppingList.News> news = _list.Do(who, what, first, second);
            foreach (ShoppingList.News n in news)
                if (n.What == ShoppingList.Ordered)
                    OrderedAt[n.Item] = Time.unscaledTime;
            Store.Set(StoreKey, JsonSerializer.Serialize(_list));
            foreach (Il2CppScheduleOne.PlayerScripts.Player p in Peers.Others())
            {
                if (!Peers.Ready(p.PlayerName))
                    continue;
                if (!Outbox.TryGetValue(p.PlayerName, out List<ShoppingList.News> box))
                    Outbox[p.PlayerName] = box = new List<ShoppingList.News>();
                box.AddRange(news);
            }
            Hear(news);
            _sideChanged = true;
            Share();
        }

        private static void Share() => _sendAt = Mathf.Min(_sendAt, Time.unscaledTime + SendDelay);

        private static void SendAll()
        {
            _sendAt = float.MaxValue;
            foreach (Il2CppScheduleOne.PlayerScripts.Player p in Peers.Others())
                if (Peers.Ready(p.PlayerName))
                    SendTo(p.PlayerName);
            Outbox.Clear();
        }

        private static void SendTo(string who)
        {
            // Before the list is loaded it only looks empty.
            if (!_loaded)
                return;
            var state = new State { Number = ++_number, List = _list };
            if (Outbox.Remove(who, out List<ShoppingList.News> news))
                state.News = news;
            if (Handled.TryGetValue(who, out List<int> handled))
                state.Handled = handled;
            Mail.Send(who, Answer, JsonSerializer.Serialize(state));
        }

        // What was ordered counts as bought once it is no longer on its way anywhere.
        private static void CheckArrivals()
        {
            _nextArrival = Time.unscaledTime + ArrivalCheck;
            foreach (ShoppingList.Line line in _list.Lines.FindAll(l => l.Coming > 0))
                if ((!OrderedAt.TryGetValue(line.Item, out float at) || Time.unscaledTime - at > OrderGrace) && !IsOnItsWay(line.Item))
                    Carry("", ShoppingList.Arrived, line.Item, "");
        }

        private static bool IsOnItsWay(string item)
        {
            DeliveryManager deliveries = NetworkSingleton<DeliveryManager>.Instance;
            for (int i = 0; deliveries != null && i < deliveries.Deliveries.Count; i++)
            {
                DeliveryInstance d = deliveries.Deliveries[i];
                if (d != null && d.Status != EDeliveryStatus.Completed && Contains(d.Items, item))
                    return true;
            }
            for (int i = 0; i < NPCManager.NPCRegistry.Count; i++)
            {
                Supplier supplier = NPCManager.NPCRegistry[i]?.TryCast<Supplier>();
                if (supplier != null && supplier._deadDropPreparing && Contains(supplier._deaddropItems, item))
                    return true;
            }
            for (int i = 0; i < DeaddropQuest.DeaddropQuests.Count; i++)
            {
                DeaddropQuest quest = DeaddropQuest.DeaddropQuests[i];
                if (quest != null && quest.State == EQuestState.Active && quest.Drop != null && Contains(quest.Drop.Storage, item))
                    return true;
            }
            return false;
        }

        private static bool Contains(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<StringIntPair> items, string id)
        {
            for (int i = 0; items != null && i < items.Length; i++)
                if (items[i] != null && items[i].String == id)
                    return true;
            return false;
        }

        private static bool Contains(StorageEntity storage, string id)
        {
            for (int i = 0; storage != null && i < storage.ItemSlots.Count; i++)
                if (storage.ItemSlots[i].ItemInstance != null && storage.ItemSlots[i].ItemInstance.ID == id)
                    return true;
            return false;
        }

        // ---- Guest ----

        private static void OnAnswer(string from, string body)
        {
            if (InstanceFinder.IsServer)
                return;
            State state = JsonSerializer.Deserialize<State>(body);
            Hear(state.News);
            if (state.Number <= _seen)
                return;
            _seen = state.Number;
            _list = state.List;
            Open.RemoveAll(r => state.Handled.Contains(r.Number));
            Refresh();
        }

        // ---- Buying ----

        // The game calls this on the buyer's PC only, after the money is gone. It must never keep the goods back.
        private static void OnAcquired(string __0, int __1)
        {
            if (string.IsNullOrEmpty(__0) || __1 <= 0)
                return;
            Dictionary<string, int> into = _ordering ? Ordered : Bought;
            into.TryGetValue(__0, out int before);
            into[__0] = before + __1;
        }

        private static void BeginOrder() => _ordering = true;

        private static Exception EndOrder(Exception __exception)
        {
            _ordering = false;
            return __exception;
        }

        private static void Report(Dictionary<string, int> amounts, string how)
        {
            if (amounts.Count == 0)
                return;
            string all = ShoppingList.WriteAmounts(amounts);
            amounts.Clear();
            Do(how, all, "");
        }

        // ---- News ----

        private static void Hear(List<ShoppingList.News> news)
        {
            foreach (ShoppingList.News n in news)
            {
                bool mine = n.Who == Net.LocalName;
                // Own presses already show on the list. Only what ticked itself off is worth a word.
                if (mine && n.What != ShoppingList.Bought && n.What != ShoppingList.Ordered)
                    continue;
                float now = Time.unscaledTime;
                if (Heard.Count == 0)
                    _tellBy = now + NewsLongest;
                _tellAt = now + (mine ? 0.5f : NewsQuiet);
                ShoppingList.News same = Heard.Find(h => h.Who == n.Who && h.What == n.What && h.Item == n.Item && h.Note == n.Note);
                if (same != null)
                    same.Amount += n.Amount;
                else
                    Heard.Add(new ShoppingList.News { Who = n.Who, What = n.What, Item = n.Item, Note = n.Note, Amount = n.Amount });
            }
        }

        private static void TellNews()
        {
            // Added and crossed off again before anyone heard of it.
            foreach (ShoppingList.News off in Heard.FindAll(h => h.What == ShoppingList.Off))
                if (Heard.RemoveAll(h => h.What == ShoppingList.Add && h.Who == off.Who && h.Item == off.Item && h.Note == off.Note) > 0)
                    Heard.Remove(off);
            while (Heard.Count > 0)
            {
                ShoppingList.News first = Heard[0];
                List<ShoppingList.News> group = Heard.FindAll(h => h.Who == first.Who && h.What == first.What);
                Heard.RemoveAll(group.Contains);
                var names = new List<string>();
                foreach (ShoppingList.News n in group)
                    if (n.Item.Length == 0 || Registry.ItemExists(n.Item))
                        names.Add(NameOf(n.Item, n.Note, n.What == ShoppingList.Off ? 0 : n.Amount));
                if (names.Count == 0)
                    continue;
                if (first.Who == Net.LocalName && first.What == ShoppingList.Bought)
                    Effects.Chime();
                Feed.System(Sentence(first) + Join(names, NamesInNews));
            }
        }

        private static string Sentence(ShoppingList.News n)
        {
            string name = Ui.Name(n.Who);
            bool mine = n.Who == Net.LocalName;
            switch (n.What)
            {
                case ShoppingList.Bought:
                    return mine ? Text.Pick("Ticked off the list: ", "Riscado da lista: ") : Text.Pick($"{name} bought from the list: ", $"{name} comprou da lista: ");
                case ShoppingList.Ordered:
                    return mine ? Text.Pick("From the list, on its way: ", "Da lista, a caminho: ") : Text.Pick($"{name} ordered from the list: ", $"{name} encomendou da lista: ");
                case ShoppingList.Arrived: return Text.Pick("From the list, arrived: ", "Da lista, chegou: ");
                case ShoppingList.Off: return Text.Pick($"{name} crossed off the list: ", $"{name} riscou da lista: ");
                default: return Text.Pick($"{name} put on the list: ", $"{name} botou na lista: ");
            }
        }

        public static string NameOf(string item, string note, int amount) =>
            item.Length == 0 ? Ui.Safe(note) : amount > 0 ? $"{Bag.NameOf(item)} ×{amount}" : Bag.NameOf(item);

        public static string Join(List<string> names, int most)
        {
            if (names.Count <= most)
                return string.Join(", ", names);
            int more = names.Count - most;
            return string.Join(", ", names.GetRange(0, most)) + Text.Pick($" and {more} more", $" e mais {more}");
        }

        // ---- Right edge ----

        private static void DrawSide()
        {
            _sideChanged = false;
            _nextSide = Time.unscaledTime + 2f;
            var mine = new List<string>();
            var free = new List<string>();
            foreach (ShoppingList.Line l in _shown.Lines)
            {
                if (l.Item.Length > 0 && (!Registry.ItemExists(l.Item) || l.Missing <= l.Coming))
                    continue;
                string owner = OwnerOf(l);
                if (owner.Length > 0 && owner != Net.LocalName)
                    continue;
                (owner.Length > 0 ? mine : free).Add((owner.Length > 0 ? "• " : "") + NameOf(l.Item, l.Note, l.Missing - l.Coming));
            }
            mine.AddRange(free);
            if (mine.Count == 0)
            {
                Side.Remove("shop");
                return;
            }
            string title = $"<size=85%><color=#BDBDC2>{Text.Pick("Shopping list", "Lista de compras")}</color></size>\n";
            Side.Set("shop", SideOrder, title + string.Join("\n", mine.GetRange(0, Mathf.Min(InSide, mine.Count))));
        }
    }
}
