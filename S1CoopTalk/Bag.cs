using System;
using System.Collections.Generic;
using Il2CppScheduleOne;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.ItemFramework;
using Il2CppScheduleOne.Persistence;
using Il2CppScheduleOne.PlayerScripts;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// The items this player carries. The game's own way of adding an item throws away what does not fit, so the mod puts
    /// things in by itself and keeps the rest until there is room.
    /// </summary>
    public static class Bag
    {
        private const float RetrySeconds = 0.5f, RemindSeconds = 20f;

        private sealed class Waiting
        {
            public ItemInstance Item;
            public int Amount;
            public Action Done;
            public float RemindAt;
        }

        private static readonly List<Waiting> Queue = new List<Waiting>();
        private static float _nextTry;

        private static Il2CppSystem.Collections.Generic.List<HotbarSlot> Slots => PlayerSingleton<PlayerInventory>.Instance?.hotbarSlots;

        /// <summary>The slot in the player's hand when it holds something that can change hands, otherwise null.</summary>
        public static HotbarSlot Held
        {
            get
            {
                PlayerInventory inventory = PlayerSingleton<PlayerInventory>.Instance;
                int i = inventory != null ? inventory.EquippedSlotIndex : -1;
                if (i < 0 || i >= inventory.hotbarSlots.Count)
                    return null;
                HotbarSlot slot = inventory.hotbarSlots[i];
                return CanGive(slot) ? slot : null;
            }
        }

        public static bool CanGive(ItemSlot slot) =>
            slot != null && slot.ItemInstance != null && !slot.IsLocked && !slot.IsRemovalLocked && slot.Quantity > 0
            && slot.ItemInstance.ID != "managementclipboard" && slot.ItemInstance.ID != "cash" && slot.ItemInstance.IsValidInstance();

        /// <summary>Takes out up to that many and returns how many really left the slot.</summary>
        public static int Take(ItemSlot slot, int amount)
        {
            int before = slot.Quantity;
            slot.ChangeQuantity(-Math.Min(amount, before), false);
            return before - slot.Quantity;
        }

        public static int RoomFor(ItemInstance item)
        {
            int room = 0;
            for (int i = 0; Slots != null && i < Slots.Count; i++)
            {
                HotbarSlot s = Slots[i];
                if (s.IsLocked || s.IsAddLocked)
                    continue;
                if (s.ItemInstance == null)
                    room += item.StackLimit;
                else if (s.ItemInstance.CanStackWith(item, false))
                    room += Math.Max(0, s.ItemInstance.StackLimit - s.Quantity);
            }
            return room;
        }

        /// <summary>Adds what fits and returns what is left over.</summary>
        public static int Add(ItemInstance item, int amount)
        {
            for (int pass = 0; Slots != null && pass < 2; pass++)
                for (int i = 0; i < Slots.Count && amount > 0; i++)
                {
                    HotbarSlot s = Slots[i];
                    if (s.IsLocked || s.IsAddLocked)
                        continue;
                    int before = s.Quantity;
                    if (pass == 0 && s.ItemInstance != null && s.ItemInstance.CanStackWith(item, false))
                    {
                        int fits = Math.Min(amount, s.ItemInstance.StackLimit - before);
                        if (fits > 0)
                            s.ChangeQuantity(fits, false);
                    }
                    else if (pass == 1 && s.ItemInstance == null)
                    {
                        s.SetStoredItem(item.GetCopy(Math.Min(amount, item.StackLimit)), false);
                    }
                    amount -= s.Quantity - before;
                }
            return amount;
        }

        /// <summary>Adds everything, keeping what does not fit yet until the player makes room. Done runs once all of it is in.</summary>
        public static void Put(ItemInstance item, int amount, Action done = null)
        {
            int left = Add(item, amount);
            if (left <= 0)
            {
                done?.Invoke();
                return;
            }
            Queue.Add(new Waiting { Item = item, Amount = left, Done = done });
        }

        /// <summary>How much is still waiting for room.</summary>
        public static int WaitingCount => Queue.Count;

        public static void Tick()
        {
            if (Queue.Count == 0 || Time.unscaledTime < _nextTry || Player.Local == null)
                return;
            _nextTry = Time.unscaledTime + RetrySeconds;
            for (int i = 0; i < Queue.Count; i++)
            {
                Waiting w = Queue[i];
                w.Amount = Add(w.Item, w.Amount);
                if (w.Amount <= 0)
                {
                    Queue.RemoveAt(i--);
                    w.Done?.Invoke();
                }
                else if (Time.unscaledTime >= w.RemindAt)
                {
                    w.RemindAt = Time.unscaledTime + RemindSeconds;
                    Feed.Alert(Text.Pick($"Your hands are full. Make room for {w.Amount}x {w.Item.Name}", $"Suas mãos tão cheias. Abre espaço pra {w.Amount}x {w.Item.Name}"));
                }
            }
        }

        public static void Reset() => Queue.Clear();

        // ---- Items as text, the way the game's own saves hold them ----

        public static string ToText(ItemInstance item, int amount) => item.GetCopy(amount).GetItemData().GetJson(false);

        /// <summary>Null when this game does not know the item, for example a mix that has not arrived yet.</summary>
        public static ItemInstance FromText(string text)
        {
            try
            {
                return string.IsNullOrEmpty(text) ? null : ItemDeserializer.LoadItem(text);
            }
            catch (Exception e)
            {
                Mod.Log.Warning("An item could not be read: " + e.Message);
                return null;
            }
        }

        /// <summary>The name in this player's language, with the nickname the players gave it.</summary>
        public static string NameOf(string id)
        {
            ItemDefinition d = Registry.ItemExists(id) ? Registry.GetItem(id) : null;
            string name = d != null ? d.Name : id, nickname = Nicknames.Of(id);
            return nickname.Length > 0 ? $"{name} “{nickname}”" : name;
        }

        public static Sprite IconOf(string id) => Registry.ItemExists(id) ? Registry.GetItem(id)?.Icon : null;
    }
}
