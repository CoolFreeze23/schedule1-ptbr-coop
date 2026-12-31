using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using HarmonyLib;
using Il2CppFishNet;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.ItemFramework;
using Il2CppScheduleOne.Money;
using Il2CppScheduleOne.Persistence;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.Product;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// Items and cash on their way from one player to another. Every move goes through the host, who holds on to it until
    /// the other side has it and sends back what did not fit. The host also knows which side of a move is in the saved
    /// game: players are written one by one, also when somebody leaves, so after a crash one side can be older than the
    /// other. What is missing or doubled then is put right on the next start.
    /// </summary>
    public static class Ledger
    {
        /// <summary>Stands for a station as the place something came from or goes to.</summary>
        public const string World = "world";

        private const string Have = "have", Put = "put", Got = "got", End = "end", Undo = "undo", Undone = "undone";
        private const string OpenKey = "give.open", PaidKey = "give.paid";
        private const float RetrySeconds = 2f, RemindSeconds = 20f, MostCash = 1e9f;
        private const int PaidMax = 200;

        public sealed class Parcel
        {
            public string Id { get; set; } = "";
            /// <summary>The name of whoever hands it over.</summary>
            public string From { get; set; } = "";
            /// <summary>Player codes, or World.</summary>
            public string Source { get; set; } = "";
            public string Target { get; set; } = "";
            /// <summary>For a station: whose game reaches into it, and which one it is.</summary>
            public string Via { get; set; } = "";
            public int Station { get; set; } = -1;
            /// <summary>The item as text. Empty for cash.</summary>
            public string Item { get; set; } = "";
            public int Amount { get; set; }
            /// <summary>Only for payments that must happen once: what for, and the payer's own name for it.</summary>
            public string Reason { get; set; } = "";
            public string Key { get; set; } = "";

            /// <summary>The sender knows how it went. From then on it stays with its target until there is room.</summary>
            public bool Told { get; set; }
            public bool Placed { get; set; }
            /// <summary>In the saved game it is already gone from the source, or already at the target.</summary>
            public bool SourceSaved { get; set; }
            public bool TargetSaved { get; set; }
            /// <summary>The saved game had it on both sides, so it has to leave the source once more.</summary>
            public bool Twice { get; set; }

            internal bool Asked;
            internal float NextTry;
            internal bool IsBack => Source == Target;
            internal bool Uneven => SourceSaved != TargetSaved;
            internal string PaidMark => Source + "|" + Key;

            internal Parcel Part(int amount)
            {
                var p = (Parcel)MemberwiseClone();
                p.Amount = amount;
                return p;
            }
        }

        private sealed class Notes
        {
            /// <summary>The moment of the save these notes belong to.</summary>
            public long Save { get; set; }
            public List<Parcel> Open { get; set; } = new List<Parcel>();
        }

        // On the host.
        private static readonly List<Parcel> Open = new List<Parcel>();
        private static readonly List<string> Paid = new List<string>(), PaidSaved = new List<string>();
        private static bool _loaded, _dirty;
        private static string _saveFolder = "";

        // On every PC.
        private static readonly Dictionary<string, Action<int>> Waiting = new Dictionary<string, Action<int>>();
        private static readonly Dictionary<string, float> Reminded = new Dictionary<string, float>();

        /// <summary>Puts a parcel into a station and returns how much went in.</summary>
        public static Func<Parcel, int> PlaceInStation;

        /// <summary>That much of a parcel arrived in this player's pockets.</summary>
        public static event Action<Parcel, int> Arrived;

        public static void Install()
        {
            Wire.Install();
            Wire.On(Have, OnHave);
            Wire.On(Put, OnPut);
            Wire.On(Got, OnGot);
            Wire.On(End, OnEnd);
            Wire.On(Undo, OnUndo);
            Wire.On(Undone, OnUndone);
            Lifecycle.Leaving += OnLeaving;
            Repairs.Patch(typeof(Player), nameof(Player.WriteData), typeof(Ledger), prefix: nameof(BeforePlayerSaved));
            Repairs.PatchMethod(AccessTools.Method(typeof(SaveManager), nameof(SaveManager.Save), new[] { typeof(string) }), typeof(Ledger),
                prefix: nameof(BeforeWorldSaved), postfix: nameof(AfterWorldSaved));
        }

        public static void Reset()
        {
            if (_dirty)
                WriteNotes();
            Open.Clear();
            Paid.Clear();
            PaidSaved.Clear();
            Reminded.Clear();
            _loaded = _dirty = false;
            _saveFolder = "";
            Wire.Reset();
            var open = new List<Action<int>>(Waiting.Values);
            Waiting.Clear();
            foreach (Action<int> end in open)
                Parts.Raise(end, -1);
        }

        public static string NewId() => Guid.NewGuid().ToString("N").Substring(0, 12);

        /// <summary>
        /// Hands over what this game has just taken out of a pocket or a station, in the same frame. End runs once and gets
        /// how much the other side took; the rest is on its way back. Below zero means the game was left before an answer.
        /// </summary>
        public static void Send(Parcel p, Action<int> end = null)
        {
            if (end != null)
                Waiting[p.Id] = end;
            Wire.Send(Wire.Host, Have, JsonSerializer.Serialize(p));
        }

        // ---- The host ----

        private static Player ByCode(string code)
        {
            if (Player.PlayerList != null)
                foreach (Player p in Player.PlayerList)
                    if (p != null && p.PlayerCode == code)
                        return p;
            return null;
        }

        /// <summary>The player whose game has to do the next step, or null while they are not here.</summary>
        private static string Reach(string code, string via)
        {
            string who = code == World ? via : ByCode(code)?.PlayerName;
            return !string.IsNullOrEmpty(who) && Wire.Ready(who) && Peers.IsHere(who) ? who : null;
        }

        private static void OnHave(string from, string body)
        {
            if (!InstanceFinder.IsServer)
                return;
            Parcel p = JsonSerializer.Deserialize<Parcel>(body);
            if (p.Reason.Length > 0 && Paid.Contains(p.PaidMark))
            {
                // Paid before, perhaps in an earlier session: the payer gets this one back and the same good answer.
                Answer(p, p.Amount);
                p.Target = p.Source;
                p.Reason = "";
            }
            Open.Add(p);
            Pass(p);
        }

        private static void Pass(Parcel p)
        {
            p.NextTry = Time.unscaledTime + RetrySeconds;
            string who = Reach(p.Target, p.Via);
            if (who == null && !p.Told && p.Source != World)
            {
                TurnBack(p);
                who = Reach(p.Target, p.Via);
            }
            if (who == null)
                return;
            p.Asked = true;
            Wire.Send(who, Put, JsonSerializer.Serialize(p));
        }

        private static void TurnBack(Parcel p)
        {
            Answer(p, 0);
            PaidSaved.Remove(p.PaidMark);
            p.Target = p.Source;
            p.Reason = "";
        }

        private static void Answer(Parcel p, int amount)
        {
            if (p.Told)
                return;
            p.Told = true;
            string who = Reach(p.Source, p.Via);
            if (who != null)
                Wire.Send(who, End, p.Id + "\n" + amount);
        }

        private static void OnGot(string from, string body)
        {
            string[] f = body.Split('\n');
            Parcel p = Open.Find(o => o.Id == f[0] && o.Asked);
            if (p == null || f.Length < 2 || !int.TryParse(f[1], out int amount))
                return;
            p.Asked = false;
            amount = Math.Clamp(amount, 0, p.Amount);
            bool turns = amount < p.Amount && !p.Told && p.Source != World;
            if (amount > 0)
            {
                if (p.Reason.Length > 0 && !Paid.Contains(p.PaidMark))
                    Paid.Add(p.PaidMark);
                Parcel done = p;
                if (amount < p.Amount)
                {
                    done = p.Part(amount);
                    p.Amount -= amount;
                    Open.Add(done);
                }
                done.Placed = true;
                // Back where it came from before anything was saved: nothing happened.
                if (done.IsBack && !done.SourceSaved)
                    Open.Remove(done);
                _dirty |= done.Uneven;
            }
            if (amount > 0 || !turns)
                Answer(p, amount);
            if (turns)
            {
                TurnBack(p);
                Pass(p);
            }
        }

        // Still here, but no longer counted as listening. They are saved right after this.
        private static void OnLeaving(Player leaver)
        {
            if (!InstanceFinder.IsServer)
                return;
            foreach (Parcel p in Open.ToArray())
            {
                if (!p.Asked)
                    continue;
                string at = p.Twice ? p.Source : p.Target;
                if (at == leaver.PlayerCode || (at == World && p.Via == leaver.PlayerName))
                {
                    p.Asked = false;
                    if (!p.Twice)
                        Pass(p);
                }
            }
        }

        public static void Tick()
        {
            Wire.Tick();
            if (!InstanceFinder.IsServer)
                return;
            if (!_loaded)
            {
                if (!Peers.WorldReady || !Store.Ready)
                    return;
                _loaded = true;
                ReadNotes();
            }
            if (_dirty && !PersistentSingleton<SaveManager>.Instance.IsSaving)
                WriteNotes();
            float now = Time.unscaledTime;
            for (int i = 0; i < Open.Count; i++)
            {
                Parcel p = Open[i];
                if (p.Placed || p.Asked || now < p.NextTry)
                    continue;
                if (p.Twice)
                    AskUndo(p);
                else
                    Pass(p);
            }
        }

        // ---- What the saved game knows ----

        // A guest's inventory on the host follows theirs on the same connection as our messages, so what the host has booked
        // by now is exactly what gets written here.
        private static void BeforePlayerSaved(Player __instance)
        {
            try
            {
                if (InstanceFinder.IsServer)
                    Saved(__instance.PlayerCode);
            }
            catch (Exception e)
            {
                Mod.Log.Error("Booking a saved player: " + e);
            }
        }

        private static void BeforeWorldSaved(SaveManager __instance, out bool __state) => __state = __instance.IsSaving;

        // The stations are written down before this method returns, the players a little later. It also returns without
        // saving anything, for example in the tutorial.
        private static void AfterWorldSaved(SaveManager __instance, bool __state)
        {
            try
            {
                if (InstanceFinder.IsServer && !__state && __instance.IsSaving)
                    Saved(World);
            }
            catch (Exception e)
            {
                Mod.Log.Error("Booking a saved world: " + e);
            }
        }

        private static void Saved(string side)
        {
            foreach (Parcel p in Open)
            {
                if (p.Twice)
                {
                    p.TargetSaved |= p.Placed && p.Source == side;
                    continue;
                }
                p.SourceSaved |= p.Source == side;
                p.TargetSaved |= p.Placed && p.Target == side;
                if (p.Reason.Length > 0 && (p.SourceSaved || p.TargetSaved) && !PaidSaved.Contains(p.PaidMark))
                    PaidSaved.Add(p.PaidMark);
            }
            Open.RemoveAll(p => p.SourceSaved && p.TargetSaved);
            _dirty = true;
        }

        private static long SaveMoment()
        {
            string file = Path.Combine(_saveFolder, "Metadata.json");
            return _saveFolder.Length > 0 && File.Exists(file) ? File.GetLastWriteTimeUtc(file).Ticks : 0L;
        }

        private static void WriteNotes()
        {
            _dirty = false;
            List<Parcel> uneven = Open.FindAll(p => p.Uneven);
            if (PaidSaved.Count > PaidMax)
                PaidSaved.RemoveRange(0, PaidSaved.Count - PaidMax);
            Store.Set(OpenKey, uneven.Count == 0 ? "" : JsonSerializer.Serialize(new Notes { Save = SaveMoment(), Open = uneven }));
            Store.Set(PaidKey, string.Join("\n", PaidSaved));
            Store.Write();
        }

        private static void ReadNotes()
        {
            _saveFolder = PersistentSingleton<LoadManager>.Instance.ActiveSaveInfo?.SavePath ?? "";
            PaidSaved.AddRange(Store.Get(PaidKey).Split('\n', StringSplitOptions.RemoveEmptyEntries));
            Paid.AddRange(PaidSaved);
            string text = Store.Get(OpenKey);
            if (text.Length == 0)
                return;
            Notes notes;
            try
            {
                notes = JsonSerializer.Deserialize<Notes>(text);
            }
            catch (JsonException e)
            {
                Mod.Log.Warning("Open transfers could not be read: " + e.Message);
                return;
            }
            // The save was put back from a copy or played on without the mod, so these notes are about another one.
            if (notes.Save != SaveMoment())
            {
                Mod.Log.Warning($"{notes.Open.Count} open transfers belong to another save and are left out");
                _dirty = true;
                return;
            }
            foreach (Parcel p in notes.Open)
            {
                p.Told = true;
                p.Placed = false;
                if (!p.Twice && !p.SourceSaved)
                {
                    // Nobody can take it back out of a station, or put it back into one: the player's side is the one to change.
                    p.Source = p.Source == World ? p.Target : p.Source;
                    p.Target = "";
                    p.Twice = p.SourceSaved = true;
                    p.TargetSaved = false;
                }
                else if (!p.Twice && p.Target == World)
                {
                    p.Target = p.Source;
                }
                Open.Add(p);
            }
            Mod.Log.Msg($"{notes.Open.Count} transfers from before are being put right");
        }

        private static void AskUndo(Parcel p)
        {
            p.NextTry = Time.unscaledTime + RetrySeconds;
            string who = Reach(p.Source, "");
            if (who == null)
                return;
            p.Asked = true;
            Wire.Send(who, Undo, JsonSerializer.Serialize(p));
        }

        private static void OnUndone(string from, string id)
        {
            Parcel p = Open.Find(o => o.Id == id && o.Twice && o.Asked);
            if (p == null)
                return;
            p.Asked = false;
            p.Placed = true;
        }

        // ---- The game that takes it ----

        private static void OnPut(string from, string body)
        {
            Parcel p = JsonSerializer.Deserialize<Parcel>(body);
            int amount = 0;
            try
            {
                amount = p.Target == World ? PlaceInStation?.Invoke(p) ?? 0 : p.Item.Length == 0 ? PocketCash(p.Amount) : PocketItem(p);
            }
            finally
            {
                // Always answered, and right after the change, so the host never books something else than what happened.
                Wire.Send(Wire.Host, Got, p.Id + "\n" + amount);
            }
            if (p.Target == World)
                return;
            if (amount > 0)
            {
                Reminded.Remove(p.Id);
                Parts.Raise(Arrived, p, amount);
            }
            if (amount < p.Amount && (p.Told || p.Source == World))
                Remind(p, p.Amount - amount);
        }

        private static void Remind(Parcel p, int left)
        {
            if (Reminded.TryGetValue(p.Id, out float at) && Time.unscaledTime < at)
                return;
            Reminded[p.Id] = Time.unscaledTime + RemindSeconds;
            string what = Describe(p, left);
            Feed.Alert(Text.Pick($"Your hands are full. Make room for {what}", $"Suas mãos tão cheias. Abre espaço pra {what}"));
        }

        private static int PocketItem(Parcel p)
        {
            ItemInstance item = Bag.FromText(p.Item);
            if (item == null)
                return 0;
            int before = Count(item);
            try
            {
                Bag.Add(item, p.Amount);
            }
            catch (Exception e)
            {
                Mod.Log.Error("Adding an item: " + e);
            }
            return Math.Clamp(Count(item) - before, 0, p.Amount);
        }

        private static int PocketCash(int amount)
        {
            MoneyManager money = NetworkSingleton<MoneyManager>.Instance;
            if (money == null || money.cashBalance + amount > MostCash)
                return 0;
            float before = money.cashBalance;
            money.ChangeCashBalance(amount, true, true);
            return money.cashBalance > before ? amount : 0;
        }

        private static void OnEnd(string from, string body)
        {
            string[] f = body.Split('\n');
            if (Waiting.Remove(f[0], out Action<int> end))
                Parts.Raise(end, int.Parse(f[1]));
        }

        // The save holds this player from before they gave it away, and the other one from after they got it.
        private static void OnUndo(string from, string body)
        {
            Parcel p = JsonSerializer.Deserialize<Parcel>(body);
            try
            {
                if (p.Item.Length == 0)
                    TakeCash((int)Math.Min(p.Amount, NetworkSingleton<MoneyManager>.Instance.cashBalance));
                else
                    TakeItem(Bag.FromText(p.Item), p.Amount);
            }
            finally
            {
                Wire.Send(Wire.Host, Undone, p.Id);
            }
            string what = Describe(p, p.Amount);
            Feed.System(Text.Pick($"The save had {what} twice, that's fixed now", $"O save tinha {what} em dobro, já tá certo"));
        }

        // ---- Pockets ----

        /// <summary>Takes cash out of this player's pocket, all of it or nothing.</summary>
        public static bool TakeCash(int amount)
        {
            MoneyManager money = NetworkSingleton<MoneyManager>.Instance;
            if (money == null || amount <= 0 || money.cashBalance < amount)
                return false;
            float before = money.cashBalance;
            money.ChangeCashBalance(-amount, true, true);
            return money.cashBalance < before;
        }

        private static void TakeItem(ItemInstance item, int amount)
        {
            Il2CppSystem.Collections.Generic.List<HotbarSlot> slots = PlayerSingleton<PlayerInventory>.Instance.hotbarSlots;
            for (int i = 0; item != null && i < slots.Count && amount > 0; i++)
                if (Same(slots[i], item))
                    amount -= Bag.Take(slots[i], amount);
        }

        private static int Count(ItemInstance item)
        {
            int count = 0;
            Il2CppSystem.Collections.Generic.List<HotbarSlot> slots = PlayerSingleton<PlayerInventory>.Instance.hotbarSlots;
            for (int i = 0; i < slots.Count; i++)
                if (slots[i].ItemInstance != null && slots[i].ItemInstance.ID == item.ID)
                    count += slots[i].Quantity;
            return count;
        }

        /// <summary>The slot holds the same kind of thing: same item, quality and packaging.</summary>
        public static bool Same(ItemSlot slot, ItemInstance item) =>
            slot.ItemInstance != null && slot.ItemInstance.ID == item.ID && (item.StackLimit <= 1 || slot.ItemInstance.CanStackWith(item, false));

        // ---- Words ----

        /// <summary>The name in this player's language, telling packed product from loose.</summary>
        public static string NameOf(ItemInstance item)
        {
            if (item == null)
                return "?";
            ProductItemInstance product = item.TryCast<ProductItemInstance>();
            string name = Ui.Safe(Bag.NameOf(item.ID));
            return product != null && product.AppliedPackaging != null ? name + Text.Pick(" (packed)", " (embalado)") : name;
        }

        /// <summary>"5× OG Kush", or an amount of cash.</summary>
        public static string Describe(Parcel p, int amount) =>
            p.Item.Length == 0 ? Text.Money(amount) : $"{amount}× {NameOf(Bag.FromText(p.Item))}";
    }
}
