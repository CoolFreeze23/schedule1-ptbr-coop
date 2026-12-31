using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Il2CppFishNet;
using Il2CppFishNet.Object;
using Il2CppScheduleOne;
using Il2CppScheduleOne.Delivery;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Economy;
using Il2CppScheduleOne.Employees;
using Il2CppScheduleOne.EntityFramework;
using Il2CppScheduleOne.GameTime;
using Il2CppScheduleOne.ItemFramework;
using Il2CppScheduleOne.ObjectScripts;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.Product;
using Il2CppScheduleOne.Storage;
using Il2CppScheduleOne.UI;
using Il2CppScheduleOne.UI.Phone.ProductManagerApp;
using Il2CppScheduleOne.Vehicles;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// The last changes on shelves, in safes and in trunks. Only the host sees every change together with its sender, so it
    /// keeps the list and tells the player who opens a storage. A name is only shown when it is certain. Nothing is saved.
    /// </summary>
    public static class ShelfLog
    {
        private const string Ask = "shelf.ask", Answer = "shelf.lines", Edited = "s6", Everywhere = "*", Cash = "cash";
        private const int PerPlace = 12, MaxPlaces = 200, InStrip = 5, InTab = 40;
        private const float Quiet = 4f, LongestVisit = 60f, PushPause = 1f, EditQuiet = 2f, NameSeconds = 5f;

        public enum Kind { Moved, Price, ForSale, NotForSale }

        public sealed class Change
        {
            public Kind Kind { get; set; }
            /// <summary>The storage, by the numbers the network gives it. Empty for prices.</summary>
            public string Place { get; set; } = "";
            /// <summary>The host's name for it, for a player whose game cannot find it.</summary>
            public string PlaceName { get; set; } = "";
            public string Who { get; set; } = "";
            public bool Worker { get; set; }
            public string Item { get; set; } = "";
            /// <summary>Pieces, or money for cash. For a price the new one.</summary>
            public float Amount { get; set; }
            public float Before { get; set; }
            public int Day { get; set; }
            public int Time { get; set; }

            // Fields stay on this PC, only properties travel.
            public float Begun, Last;
        }

        private sealed class Lines
        {
            public int Number { get; set; }
            public string Place { get; set; } = "";
            public List<Change> Changes { get; set; } = new List<Change>();
        }

        private sealed class Viewer
        {
            public string Place;
            public int Request;
        }

        private sealed class Edit
        {
            public ProductDefinition Product;
            public float Price, Until;
            public bool Listed;
        }

        private struct Content
        {
            public bool Known;
            public string Item;
            public int Amount;
        }

        // The host's side.
        private static readonly Dictionary<string, List<Change>> ByPlace = new Dictionary<string, List<Change>>();
        private static readonly Dictionary<string, float> CashIn = new Dictionary<string, float>();
        private static readonly Dictionary<string, bool> Watched = new Dictionary<string, bool>();
        private static readonly Dictionary<string, int> Known = new Dictionary<string, int>();
        private static readonly Dictionary<string, Viewer> Viewers = new Dictionary<string, Viewer>();
        private static readonly HashSet<string> Fresh = new HashSet<string>();
        private static float _nextPush;
        private static int _number;

        // What this PC is looking at.
        private static readonly Dictionary<string, (string text, float until)> Names = new Dictionary<string, (string, float)>();
        private static readonly Dictionary<string, Edit> Edits = new Dictionary<string, Edit>();
        private static Lines _answer;
        private static string _wanted = "";
        private static int _requests;
        private static float _nextLook;
        private static bool _failed;

        public static void Install()
        {
            Type self = typeof(ShelfLog);
            bool whole = Repairs.Find(typeof(StorageEntity), "RpcLogic___SetStoredInstance_Internal").Count > 0
                && Repairs.Find(typeof(StorageEntity), "RpcLogic___SetItemSlotQuantity_Internal").Count > 0;
            // Half of the changes would be a wrong story, so it is both or none.
            if (whole)
            {
                Items.NoteActors();
                Repairs.Patch(typeof(StorageEntity), "RpcLogic___SetStoredInstance_Internal", self, prefix: nameof(BeforeItem), postfix: nameof(AfterItem));
                Repairs.Patch(typeof(StorageEntity), "RpcLogic___SetItemSlotQuantity_Internal", self, prefix: nameof(BeforeAmount), postfix: nameof(AfterAmount));
            }
            Repairs.Patch(typeof(ProductManager), nameof(ProductManager.SendPrice), self, prefix: nameof(OnPrice));
            Repairs.Patch(typeof(ProductAppDetailPanel), "ListingToggled", self, prefix: nameof(OnToggle));
            Repairs.Patch(typeof(ProductManagerApp), "OnProductListedEvent", self, prefix: nameof(OnListed));

            // Somebody who loads in again starts counting their questions anew.
            Peers.Arrived += who => Viewers.Remove(who);
            Net.On(Edited, OnEdited);
            Mail.On(Ask, (from, body) =>
            {
                if (InstanceFinder.IsServer)
                    OnAsk(from, body);
            });
            Mail.On(Answer, (from, body) =>
            {
                Lines lines = JsonSerializer.Deserialize<Lines>(body);
                if (lines != null && (_answer == null || lines.Number > _answer.Number))
                    _answer = lines;
            });
            Menus.AddTab(2, new Panel.Tab
            {
                Name = "log",
                Title = () => Text.Pick("Changes", "Registro"),
                Rows = Rows,
                Empty = () => Text.Pick("Nothing moved on the shelves today", "Nada mudou nas prateleiras hoje"),
            });
        }

        public static void Tick()
        {
            if (InstanceFinder.IsServer && Viewers.Count > 0 && Fresh.Count > 0 && Time.unscaledTime >= _nextPush)
                Push();
            if (Edits.Count > 0)
                ReportEdits();
            if (Time.unscaledTime < _nextLook)
                return;
            _nextLook = Time.unscaledTime + 0.25f;
            Look();
        }

        public static void Reset()
        {
            ByPlace.Clear();
            CashIn.Clear();
            Watched.Clear();
            Known.Clear();
            Viewers.Clear();
            Fresh.Clear();
            Names.Clear();
            Edits.Clear();
            _answer = null;
            _wanted = "";
            _requests = _number = 0;
            ShelfStrip.Hide();
        }

        // ---- What happens in a slot, on the host ----

        private static void BeforeItem(StorageEntity __instance, int __1, out Content __state) => __state = Read(__instance, __1, true);
        private static void AfterItem(StorageEntity __instance, int __1, Content __state) => Compare(__instance, __1, __state);
        private static void BeforeAmount(StorageEntity __instance, int __0, out Content __state) => __state = Read(__instance, __0, true);
        private static void AfterAmount(StorageEntity __instance, int __0, Content __state) => Compare(__instance, __0, __state);

        // Loading and the night move items without anybody doing it.
        private static bool Paused
        {
            get
            {
                SleepController sleep = NetworkSingleton<SleepController>.Instance;
                return !Peers.WorldReady || sleep != null && sleep.IsSleepInProgress;
            }
        }

        private static Content Read(StorageEntity storage, int index, bool first)
        {
            var c = new Content { Item = "" };
            try
            {
                if (!InstanceFinder.IsServer || index < 0 || index >= storage.ItemSlots.Count)
                    return c;
                if (first && Paused)
                {
                    // Sums from before would turn into somebody's doing afterwards.
                    CashIn.Clear();
                    return c;
                }
                if (first && !IsWatched(storage))
                    return c;
                c.Known = true;
                if (first)
                    NoteCash(storage);
                ItemInstance item = storage.ItemSlots[index].ItemInstance;
                if (item != null && item.ID != Cash)
                {
                    c.Item = item.ID;
                    c.Amount = item.Quantity;
                }
            }
            catch (Exception e)
            {
                c.Known = false;
                Failed(e);
            }
            return c;
        }

        private static void Compare(StorageEntity storage, int index, Content before)
        {
            if (!before.Known)
                return;
            Content now = Read(storage, index, false);
            if (!now.Known)
                return;
            try
            {
                if (now.Item != before.Item)
                {
                    Record(storage, before.Item, -before.Amount);
                    Record(storage, now.Item, now.Amount);
                }
                else
                {
                    Record(storage, now.Item, now.Amount - before.Amount);
                }
                // A pile of cash is changed first and sent after, so its slot already shows the new amount in between.
                float cash = CountCash(storage), was = CashIn[KeyOf(storage)];
                CashIn[KeyOf(storage)] = cash;
                Record(storage, Cash, cash - was);
            }
            catch (Exception e)
            {
                Failed(e);
            }
        }

        private static void Failed(Exception e)
        {
            if (!_failed)
                Mod.Log.Warning("A change on a shelf could not be noted: " + e.Message);
            _failed = true;
        }

        private static float CountCash(StorageEntity storage)
        {
            float sum = 0f;
            for (int i = 0; i < storage.ItemSlots.Count; i++)
            {
                ItemInstance item = storage.ItemSlots[i].ItemInstance;
                if (item != null && item.ID == Cash)
                    sum += item.TryCast<CashInstance>()?.Balance ?? 0f;
            }
            return sum;
        }

        private static void NoteCash(StorageEntity storage)
        {
            string key = KeyOf(storage);
            if (!CashIn.ContainsKey(key))
                CashIn[key] = CountCash(storage);
        }

        private static string KeyOf(StorageEntity storage) => storage.ObjectId + "/" + storage.ComponentIndex;

        // The network gives the number of a shelf that was picked up to something new later on.
        private static void ForgetOldOwner(string key, StorageEntity storage)
        {
            int id = storage.GetInstanceID();
            if (Known.TryGetValue(key, out int was) && was == id)
                return;
            Known[key] = id;
            Watched.Remove(key);
            CashIn.Remove(key);
            ByPlace.Remove(key);
        }

        // Wages, a supplier's own stash and what the game empties every night are nobody's shelf.
        private static bool IsWatched(StorageEntity storage)
        {
            string key = KeyOf(storage);
            ForgetOldOwner(key, storage);
            if (!Watched.TryGetValue(key, out bool yes))
                Watched[key] = yes = !storage.EmptyOnSleep && storage.GetComponentInParent<EmployeeHome>() == null
                    && storage.GetComponentInParent<SupplierStash>() == null && storage.GetComponentInParent<Bed>() == null;
            return yes && !Gifts.Hides(storage);
        }

        private static void Record(StorageEntity storage, string item, float amount)
        {
            if (string.IsNullOrEmpty(item) || Mathf.Abs(amount) < 0.01f)
                return;
            string who = "";
            bool worker = Items.Worker != null;
            if (worker)
            {
                who = Items.Worker.FirstName;
            }
            else if (Items.Sender != null && !Items.Sender.IsLocalClient)
            {
                Player from = Items.PlayerByConnection(Items.Sender);
                who = from != null ? from.PlayerName : "";
            }
            else
            {
                StorageMenu menu = Singleton<StorageMenu>.Instance;
                if (menu != null && menu.IsOpen && menu.OpenedStorageEntity == storage)
                    who = Net.LocalName;
            }
            if (who.Length == 0 && storage.GetComponentInParent<DeliveryVehicle>() != null)
                return; // A van being loaded before it sets off.

            string key = KeyOf(storage);
            float now = Time.unscaledTime;
            List<Change> list = ListOf(key);
            Player inside = storage.CurrentPlayerAccessor;
            bool visiting = inside != null && who.Length > 0 && inside.PlayerName == who;
            Change c = list.FindLast(x => x.Item == item && x.Who == who && x.Worker == worker && now - x.Begun < LongestVisit && (visiting || now - x.Last < Quiet));
            if (c != null)
            {
                list.Remove(c);
                c.Amount += amount;
            }
            else
            {
                c = new Change { Place = key, PlaceName = Describe(storage), Who = who, Worker = worker, Item = item, Amount = amount, Begun = now };
            }
            c.Last = now;
            // Taken out and put back is no change.
            if (Mathf.Abs(c.Amount) >= 0.01f)
                Append(list, c);
            Note(key);
        }

        private static void Note(string place)
        {
            if (Viewers.Count > 0)
                Fresh.Add(place);
        }

        private static List<Change> ListOf(string key)
        {
            if (ByPlace.TryGetValue(key, out List<Change> list))
                return list;
            if (ByPlace.Count >= MaxPlaces)
            {
                string oldest = null;
                float at = float.MaxValue;
                foreach (KeyValuePair<string, List<Change>> p in ByPlace)
                {
                    float last = p.Value.Count > 0 ? p.Value[p.Value.Count - 1].Last : 0f;
                    if (last < at)
                    {
                        at = last;
                        oldest = p.Key;
                    }
                }
                ByPlace.Remove(oldest);
            }
            return ByPlace[key] = new List<Change>();
        }

        private static void Append(List<Change> list, Change c)
        {
            TimeManager clock = NetworkSingleton<TimeManager>.Instance;
            c.Day = clock != null ? clock.ElapsedDays : 0;
            c.Time = clock != null ? clock.CurrentTime : 0;
            list.Add(c);
            if (list.Count > PerPlace)
                list.RemoveAt(0);
        }

        // ---- Telling the player who looks ----

        private static List<Change> Collect(string place)
        {
            if (place != Everywhere)
            {
                if (!ByPlace.TryGetValue(place, out List<Change> list))
                    return new List<Change>();
                return list.GetRange(Math.Max(0, list.Count - InStrip), Math.Min(InStrip, list.Count));
            }
            var all = new List<Change>();
            TimeManager clock = NetworkSingleton<TimeManager>.Instance;
            int today = clock != null ? clock.ElapsedDays : 0;
            foreach (List<Change> list in ByPlace.Values)
                foreach (Change c in list)
                    if (c.Day == today)
                        all.Add(c);
            all.Sort((a, b) => a.Last.CompareTo(b.Last));
            return all.GetRange(Math.Max(0, all.Count - InTab), Math.Min(InTab, all.Count));
        }

        private static void OnAsk(string from, string body)
        {
            string[] f = body.Split('\n');
            if (f.Length != 2 || !int.TryParse(f[0], out int request) || Viewers.TryGetValue(from, out Viewer v) && v.Request >= request)
                return;
            Viewers[from] = new Viewer { Place = f[1], Request = request };
            Tell(from, f[1]);
        }

        private static void Tell(string to, string place)
        {
            if (place.Length == 0)
                return;
            StorageEntity storage = place != Everywhere ? Find(place) : null;
            bool shown = place == Everywhere || storage != null && IsWatched(storage);
            Mail.Send(to, Answer, JsonSerializer.Serialize(new Lines { Number = ++_number, Place = place, Changes = shown ? Collect(place) : new List<Change>() }));
        }

        private static void Push()
        {
            _nextPush = Time.unscaledTime + PushPause;
            foreach (string who in new List<string>(Viewers.Keys))
            {
                string place = Viewers[who].Place;
                if (!Peers.IsHere(who))
                    Viewers.Remove(who);
                else if (place == Everywhere || Fresh.Contains(place))
                    Tell(who, place);
            }
            Fresh.Clear();
        }

        // Runs four times a second on every PC.
        private static void Look()
        {
            StorageMenu menu = Singleton<StorageMenu>.Instance;
            StorageEntity open = menu != null && menu.IsOpen ? menu.OpenedStorageEntity : null;
            if (open != null && IsWatched(open))
            {
                string key = KeyOf(open);
                Want(key);
                if (InstanceFinder.IsServer)
                    NoteCash(open);
                ShelfStrip.Show(menu, Seen(key));
                return;
            }
            ShelfStrip.Hide();
            Want(Panel.OpenTab == "log" ? Everywhere : "");
        }

        private static void Want(string place)
        {
            if (place == _wanted)
                return;
            if (InstanceFinder.IsServer)
            {
                _wanted = place;
                return;
            }
            if (AskHost.Send(Ask, (_requests + 1) + "\n" + place))
            {
                _requests++;
                _wanted = place;
            }
        }

        private static List<Change> Seen(string place)
        {
            if (InstanceFinder.IsServer)
                return Collect(place);
            return _answer != null && _answer.Place == place ? _answer.Changes : new List<Change>();
        }

        // ---- Words ----

        /// <summary>"−20 OG Kush", or what happened to a price.</summary>
        public static string What(Change c)
        {
            string name = Bag.NameOf(c.Item);
            switch (c.Kind)
            {
                case Kind.Price: return Text.Pick($"Price of {name}: ", $"Preço de {name}: ") + Prices(c.Before, c.Amount);
                case Kind.ForSale: return Text.Pick($"{name} is for sale", $"{name} tá à venda");
                case Kind.NotForSale: return Text.Pick($"{name} is no longer for sale", $"{name} saiu da venda");
            }
            string sign = c.Amount < 0f ? "−" : "+";
            return c.Item == Cash ? sign + Text.Money(Mathf.Abs(c.Amount)) : $"{sign}{Mathf.RoundToInt(Mathf.Abs(c.Amount))} {name}";
        }

        public static string When(Change c)
        {
            TimeManager clock = NetworkSingleton<TimeManager>.Instance;
            int days = clock != null ? clock.ElapsedDays - c.Day : 0, h = c.Time / 100, m = c.Time % 100;
            string at = Text.Pick($"{(h + 11) % 12 + 1}:{m:00} {(h < 12 ? "AM" : "PM")}", $"{h:00}:{m:00}");
            if (days <= 0)
                return at;
            return days == 1 ? Text.Pick("yesterday ", "ontem ") + at : Text.Pick($"{days} days ago", $"há {days} dias");
        }

        public static string Doer(Change c) => c.Worker ? Ui.Safe(c.Who) : c.Who.Length > 0 ? Ui.Name(c.Who) : "";

        private static string Prices(float before, float now) => $"{Text.Money(before)} → {Mathf.RoundToInt(now)}";

        private static StorageEntity Find(string place)
        {
            string[] f = place.Split('/');
            if (f.Length != 2 || !int.TryParse(f[0], out int id) || !int.TryParse(f[1], out int part))
                return null;
            if (InstanceFinder.ClientManager == null || !InstanceFinder.ClientManager.Objects.Spawned.TryGetValue(id, out NetworkObject found) || found == null)
                return null;
            return part >= 0 && part < found.NetworkBehaviours.Length ? found.NetworkBehaviours[part]?.TryCast<StorageEntity>() : null;
        }

        private static string NameOf(Change c)
        {
            if (Names.TryGetValue(c.Place, out (string text, float until) known) && Time.unscaledTime < known.until)
                return known.text;
            StorageEntity storage = Find(c.Place);
            string name = storage != null ? Describe(storage) : c.PlaceName;
            Names[c.Place] = (name, Time.unscaledTime + NameSeconds);
            return name;
        }

        private static string Describe(StorageEntity storage)
        {
            BuildableItem built = storage.GetComponentInParent<BuildableItem>();
            if (built != null)
            {
                string shelf = built.TryCast<PlaceableStorageEntity>()?.Name;
                if (string.IsNullOrEmpty(shelf))
                    shelf = built.ItemInstance != null ? built.ItemInstance.Name : Text.Display(storage.StorageEntityName);
                return built.ParentProperty != null ? $"{shelf}, {built.ParentProperty.PropertyName}" : shelf;
            }
            LandVehicle vehicle = storage.GetComponentInParent<LandVehicle>();
            if (vehicle != null)
                return Text.Pick($"Trunk, {vehicle.VehicleName}", $"Porta-malas, {vehicle.VehicleName}");
            string title = Text.Display(storage.StorageEntityName), more = storage.StorageEntitySubtitle;
            return string.IsNullOrEmpty(more) ? title : $"{title}, {Text.Display(more)}";
        }

        private static List<Panel.Row> Rows()
        {
            var rows = new List<Panel.Row>();
            List<Change> changes = Seen(Everywhere);
            for (int i = changes.Count - 1; i >= 0; i--)
            {
                Change c = changes[i];
                if (c.Item.Length == 0 || !Registry.ItemExists(c.Item))
                    continue;
                bool player = c.Who.Length > 0 && !c.Worker;
                string where = c.Place.Length > 0 ? Ui.Safe(NameOf(c)) : "", who = Doer(c);
                rows.Add(new Panel.Row
                {
                    Key = $"{c.Place}/{c.Item}/{c.Who}/{c.Day}/{c.Time}/{c.Kind}",
                    Icon = Bag.IconOf(c.Item),
                    Dot = player ? Team.ColorOf(c.Who) : (Color?)null,
                    DotLetter = player ? Team.LetterOf(c.Who) : null,
                    Text = What(c),
                    Detail = who.Length > 0 && where.Length > 0 ? $"{who} · {where}" : who + where,
                    Right = When(c),
                });
            }
            return rows;
        }

        // ---- Prices and what is for sale ----

        private static void OnPrice(string __0) => Touch(Registry.ItemExists(__0) ? Registry.GetItem(__0)?.TryCast<ProductDefinition>() : null);
        private static void OnToggle(ProductAppDetailPanel __instance) => Touch(__instance.ActiveProduct);
        private static void OnListed(ProductDefinition __0) => Touch(__0);

        // The buttons change a price step by step. Only where it ends up is worth a line.
        private static void Touch(ProductDefinition product)
        {
            try
            {
                if (product == null)
                    return;
                if (!Edits.TryGetValue(product.ID, out Edit edit))
                    Edits[product.ID] = edit = new Edit { Product = product, Price = PriceOf(product), Listed = ProductManager.ListedProducts.Contains(product) };
                edit.Until = Time.unscaledTime + EditQuiet;
            }
            catch (Exception e)
            {
                Failed(e);
            }
        }

        private static float PriceOf(ProductDefinition product) => NetworkSingleton<ProductManager>.Instance.GetPrice(product);

        private static void ReportEdits()
        {
            foreach (string id in new List<string>(Edits.Keys))
            {
                Edit e = Edits[id];
                if (Time.unscaledTime < e.Until)
                    continue;
                Edits.Remove(id);
                if (e.Product == null)
                    continue;
                float price = PriceOf(e.Product);
                bool listed = ProductManager.ListedProducts.Contains(e.Product);
                if (Mathf.Abs(price - e.Price) >= 0.5f)
                    Report(Kind.Price, id, e.Price, price);
                if (listed != e.Listed)
                    Report(listed ? Kind.ForSale : Kind.NotForSale, id, 0f, 0f);
            }
        }

        private static void Report(Kind kind, string product, float before, float now)
        {
            Net.Send(Edited, Net.LocalName, product, ((int)kind).ToString(), before.ToString(CultureInfo.InvariantCulture) + "/" + now.ToString(CultureInfo.InvariantCulture));
            RecordEdit(Net.LocalName, kind, product, before, now);
        }

        private static void OnEdited(string who, string product, string kindText, string body)
        {
            string[] f = body.Split('/');
            if (who == Net.LocalName || f.Length != 2 || !int.TryParse(kindText, out int k) || k < (int)Kind.Price || k > (int)Kind.NotForSale || !Registry.ItemExists(product)
                || !float.TryParse(f[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float before)
                || !float.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float now))
                return;
            var kind = (Kind)k;
            string name = Ui.Name(who), item = Bag.NameOf(product);
            if (kind == Kind.Price)
                Feed.System(Text.Pick($"{name} changed the price of {item}: ", $"{name} mudou o preço de {item}: ") + Prices(before, now));
            else if (kind == Kind.ForSale)
                Feed.System(Text.Pick($"{name} put {item} up for sale", $"{name} botou {item} à venda"));
            else
                Feed.System(Text.Pick($"{name} took {item} off sale", $"{name} tirou {item} da venda"));
            RecordEdit(who, kind, product, before, now);
        }

        private static void RecordEdit(string who, Kind kind, string product, float before, float now)
        {
            if (!InstanceFinder.IsServer)
                return;
            Append(ListOf(""), new Change { Kind = kind, Who = who, Item = product, Before = before, Amount = now, Last = Time.unscaledTime });
            Note("");
        }
    }
}
