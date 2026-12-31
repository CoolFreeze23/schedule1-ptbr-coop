using System;
using System.Collections.Generic;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.ItemFramework;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.UI.Items;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// Handing cash and items to another player. An item is offered first and only leaves the hand after the other game
    /// has said how much of it fits.
    /// </summary>
    public static partial class Give
    {
        private const string OfferType = "ofr", YesType = "yes", NoType = "no", OffType = "off";
        private const float LookWithin = 2.5f, StartWithin = 3.5f, GiveWithin = 4f, AnswerSeconds = 15f, OfferSeconds = 17f, DragSeconds = 5f;

        private sealed class Offer
        {
            public string Id, To, Text;
            public HotbarSlot Slot;
            public ItemInstance Item;
            public int Amount, Agreed;
            public float Until;
        }

        private static Offer _offer;
        private static readonly Dictionary<string, string> Asking = new Dictionary<string, string>();
        private static string _to = "";

        public static void Install()
        {
            Ledger.Install();
            Ledger.Arrived += OnArrived;
            Wire.On(OfferType, OnOffer);
            Wire.On(YesType, OnYes);
            Wire.On(NoType, OnNo);
            Wire.On(OffType, (from, id) => Forget(from, id));

            Reach.Add(1, LookAtPlayer);
            Menus.AddPage(Menus.Spot.Main, 3, () => Text.Pick("Give something", "Dar item"), () => ItemPage(Peers.Nearest(StartWithin)), () => Peers.Others().Count > 0);
            Menus.Add(Menus.Spot.Give, 0, () => Labeled(Text.Pick("Give all", "Dar tudo"), Held), () => Start(Held), () => CanOffer(1));
            Menus.Add(Menus.Spot.Give, 1, () => Labeled(Text.Pick("Give half", "Dar metade"), Half), () => Start(Half), () => CanOffer(3));
            Menus.Add(Menus.Spot.Give, 2, () => Text.Pick("Give 1", "Dar 1"), () => Start(1), () => CanOffer(2));
            InstallMoney();
        }

        public static void Tick()
        {
            Ledger.Tick();
            Reach.Tick();
            if (Asking.Count > 0)
                CheckQuestions();
            if (_offer == null)
                return;
            Player to = Peers.Find(_offer.To);
            if (to == null || InTrouble || Peers.DistanceTo(to) > GiveWithin || Time.unscaledTime > _offer.Until)
            {
                CallOff(Text.Pick($"{Ui.Name(_offer.To)} didn't take it", $"{Ui.Name(_offer.To)} não pegou"));
                return;
            }
            // Taking from a slot that is being dragged around at this moment would confuse the game's own screen.
            if (_offer.Agreed > 0 && !Dragging)
                HandOver();
        }

        public static void Reset()
        {
            _offer = null;
            _to = "";
            Asking.Clear();
            Reach.Reset();
            Ledger.Reset();
            _paying.Clear();
        }

        private static bool InTrouble => Player.Local == null || Player.Local.IsArrested || Player.Local.IsUnconscious || Player.Local.IsSleeping;

        private static bool Dragging => Singleton<ItemUIManager>.InstanceExists && Singleton<ItemUIManager>.Instance.IsCurrentlyDragging;

        /// <summary>Whether something can be handed to them now. Tells the player why not if asked to.</summary>
        private static bool CanSend(string to, bool tell)
        {
            if (tell ? !Peers.Check(to) : !Peers.Ready(to) || Peers.SameNameTwice(to))
                return false;
            if (Wire.Ready(to))
                return true;
            if (tell)
                Feed.System(Text.Pick($"{Ui.Name(to)} is still loading, try again in a moment", $"{Ui.Name(to)} ainda tá carregando, tenta de novo já já"));
            return false;
        }

        // ---- Choosing ----

        private static int Held => Bag.Held?.Quantity ?? 0;
        private static int Half => (Held + 1) / 2;
        private static string Labeled(string label, int amount) => amount > 0 ? $"{label} ({amount})" : label;
        private static bool CanOffer(int atLeast) => _to.Length > 0 && Held >= atLeast;

        private static ItemInstance InHand
        {
            get
            {
                PlayerInventory inventory = PlayerSingleton<PlayerInventory>.Instance;
                return inventory != null && inventory.isAnythingEquipped ? inventory.EquippedItem : null;
            }
        }

        private static Reach.Target LookAtPlayer()
        {
            ItemInstance hand = InHand;
            bool cash = hand != null && hand.ID == "cash";
            if (!cash && Bag.Held == null)
                return null;
            // On a controller the same button reloads. A gun can still be given from the wheel.
            if (PlayerSingleton<PlayerInventory>.Instance.Equippable?.TryCast<Il2CppScheduleOne.Equipping.Equippable_RangedWeapon>() != null)
                return null;
            foreach (Player p in Peers.Others())
            {
                if (!Peers.Ready(p.PlayerName) || !Reach.LooksAt(p, LookWithin))
                    continue;
                return new Reach.Target
                {
                    Key = "give:" + p.PlayerCode,
                    Label = Text.Pick("Give", "Dar"),
                    At = p.transform,
                    Offset = Reach.Chest,
                    Go = () => Wheel.Open(cash ? MoneyPage(p) : ItemPage(p), false),
                };
            }
            return null;
        }

        private static Wheel.Page ItemPage(Player to)
        {
            _to = Menus.GiveTo = to != null ? to.PlayerName : "";
            _cashTo = _to.Length > 0 ? _to : Peers.Nearest()?.PlayerName ?? "";
            string title = to == null ? Text.Pick("Get closer", "Chega mais perto")
                : Held > 0 ? Text.Pick("Give to ", "Dar pra ") + Ui.Safe(_to)
                : InHand == null || InHand.ID == "cash" ? Text.Pick("Hold an item", "Segura um item")
                : Text.Pick("You can't give that", "Isso não dá pra dar");
            return Menus.Page(Menus.Spot.Give, title);
        }

        // ---- The giver ----

        private static void Start(int amount)
        {
            HotbarSlot slot = Bag.Held;
            if (slot == null || amount <= 0 || !CanSend(_to, true))
                return;
            if (_offer != null)
                Wire.Send(_offer.To, OffType, _offer.Id);
            ItemInstance item = slot.ItemInstance;
            amount = Math.Min(amount, slot.Quantity);
            _offer = new Offer
            {
                Id = Ledger.NewId(), To = _to, Slot = slot, Item = item, Amount = amount, Text = Bag.ToText(item, amount),
                Until = Time.unscaledTime + OfferSeconds,
            };
            string what = $"{amount}× {Ledger.NameOf(item)}";
            Feed.System(Text.Pick($"Offering {what} to {Ui.Name(_to)}…", $"Oferecendo {what} pra {Ui.Name(_to)}…"));
            Wire.Send(_to, OfferType, _offer.Id + "\n" + amount + "\n" + _offer.Text);
        }

        private static void CallOff(string why)
        {
            Wire.Send(_offer.To, OffType, _offer.Id);
            _offer = null;
            Feed.System(why);
        }

        private static void OnYes(string from, string body)
        {
            string[] f = body.Split('\n');
            if (_offer == null || _offer.Id != f[0] || _offer.To != from || _offer.Agreed > 0 || f.Length < 2 || !int.TryParse(f[1], out int fits) || fits <= 0)
                return;
            _offer.Agreed = Math.Min(fits, _offer.Amount);
            _offer.Until = Time.unscaledTime + DragSeconds;
        }

        private static void HandOver()
        {
            Offer o = _offer;
            HotbarSlot slot = FindSlot(o);
            if (slot == null)
            {
                CallOff(Text.Pick("You no longer have that", "Você não tem mais isso"));
                return;
            }
            _offer = null;
            // The slot may hold something newer of the same kind by now, so it is read again.
            var parcel = new Ledger.Parcel
            {
                Id = o.Id, From = Net.LocalName, Source = Player.Local.PlayerCode, Target = Peers.Find(o.To).PlayerCode,
                Item = Bag.ToText(slot.ItemInstance, Math.Min(o.Agreed, slot.Quantity)),
            };
            string name = Ledger.NameOf(slot.ItemInstance);
            parcel.Amount = Bag.Take(slot, o.Agreed);
            if (parcel.Amount <= 0)
                return;
            Ledger.Send(parcel, took =>
            {
                if (took > 0)
                    Feed.System(Text.Pick($"You gave {took}× {name} to {Ui.Name(o.To)}", $"Você deu {took}× {name} pra {Ui.Name(o.To)}"));
                if (took >= 0 && took < parcel.Amount)
                    Feed.System(Text.Pick($"{Ui.Name(o.To)} has no room for the rest", $"{Ui.Name(o.To)} ficou sem espaço pro resto"));
            });
        }

        // The stack can have moved to another slot since it was offered.
        private static HotbarSlot FindSlot(Offer o)
        {
            if (Bag.CanGive(o.Slot) && Ledger.Same(o.Slot, o.Item))
                return o.Slot;
            Il2CppSystem.Collections.Generic.List<HotbarSlot> slots = PlayerSingleton<PlayerInventory>.Instance.hotbarSlots;
            for (int i = 0; i < slots.Count; i++)
                if (Bag.CanGive(slots[i]) && slots[i].ItemInstance.Pointer == o.Item.Pointer)
                    return slots[i];
            return null;
        }

        private static void OnNo(string from, string body)
        {
            string[] f = body.Split('\n');
            if (_offer == null || _offer.Id != f[0] || _offer.To != from || f.Length < 2)
                return;
            _offer = null;
            string who = Ui.Name(from);
            Feed.System(f[1] == "full" ? Text.Pick($"{who} has no room for it", $"{who} tá sem espaço")
                : f[1] == "new" ? Text.Pick($"{who}'s game doesn't know that item yet, try again in a moment", $"O jogo de {who} ainda não conhece esse item, tenta de novo já já")
                : f[1] == "busy" ? Text.Pick($"{who} can't take it right now", $"{who} não pode pegar agora")
                : Text.Pick($"{who} doesn't want it", $"{who} não quis"));
        }

        // ---- The receiver ----

        private static string KeyFor(string from, string id) => "give:" + from + ":" + id;

        private static void OnOffer(string from, string body)
        {
            string[] f = body.Split('\n', 3);
            if (f.Length < 3 || !int.TryParse(f[1], out int amount) || amount <= 0)
                return;
            string id = f[0];
            ItemInstance item = Bag.FromText(f[2]);
            string problem = item == null ? "new" : InTrouble ? "busy" : Bag.RoomFor(item) == 0 ? "full" : null;
            if (problem != null)
            {
                Wire.Send(from, NoType, id + "\n" + problem);
                if (problem == "full")
                    Feed.System(Text.Pick($"{Ui.Name(from)} wants to give you {amount}× {Ledger.NameOf(item)}, but your hands are full", $"{Ui.Name(from)} quer te dar {amount}× {Ledger.NameOf(item)}, mas suas mãos tão cheias"));
                return;
            }
            if (Asking.TryGetValue(from, out string older))
                Forget(from, older);
            Asking[from] = id;
            Prompt.Ask(KeyFor(from, id), Text.Pick($"{Ui.Name(from)} wants to give you {amount}× {Ledger.NameOf(item)}", $"{Ui.Name(from)} quer te dar {amount}× {Ledger.NameOf(item)}"),
                Text.Pick("take it", "pegar"), Text.Pick("no thanks", "não quero"),
                () =>
                {
                    Asking.Remove(from);
                    int fits = Math.Min(amount, Bag.RoomFor(item));
                    Wire.Send(from, fits > 0 ? YesType : NoType, id + "\n" + (fits > 0 ? fits.ToString() : "full"));
                },
                () =>
                {
                    Asking.Remove(from);
                    Wire.Send(from, NoType, id + "\nno");
                }, AnswerSeconds);
        }

        private static void Forget(string from, string id)
        {
            Prompt.Withdraw(KeyFor(from, id));
            if (Asking.TryGetValue(from, out string open) && open == id)
                Asking.Remove(from);
        }

        // The giver takes a question back when they walk off. This is for when they cannot, or this player went down.
        private static void CheckQuestions()
        {
            foreach (KeyValuePair<string, string> q in new List<KeyValuePair<string, string>>(Asking))
                if (InTrouble || !Peers.IsHere(q.Key))
                {
                    Forget(q.Key, q.Value);
                    Wire.Send(q.Key, NoType, q.Value + "\nbusy");
                }
        }

        private static void OnArrived(Ledger.Parcel p, int amount)
        {
            if (p.Item.Length == 0)
            {
                OnCashArrived(p, amount);
                return;
            }
            string what = Ledger.Describe(p, amount);
            Feed.System(p.IsBack ? Text.Pick($"{what} came back to you", $"{what} voltou pra você")
                : p.Source == Ledger.World ? Text.Pick($"You took {what}", $"Você pegou {what}")
                : Text.Pick($"{Ui.Name(p.From)} gave you {what}", $"{Ui.Name(p.From)} te deu {what}"));
        }
    }
}
