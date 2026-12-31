using System;
using System.Collections.Generic;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Growing;
using Il2CppScheduleOne.Interaction;
using Il2CppScheduleOne.ItemFramework;
using Il2CppScheduleOne.UI;
using Il2CppScheduleOne.UI.Handover;
using Il2CppScheduleOne.UI.Items;
using Il2CppScheduleOne.UI.Phone;
using Il2CppScheduleOne.UI.Phone.Delivery;
using Il2CppScheduleOne.UI.Phone.Messages;
using Il2CppScheduleOne.UI.Shop;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace S1CoopTalk
{
    /// <summary>
    /// A slim box over the game's own shops and storage screens: what this shop has from the list, and one button that puts
    /// the item under the cursor on it.
    /// </summary>
    public static class ShoppingBar
    {
        private const float LookSeconds = 0.25f, RepeatFirst = 0.45f, RepeatNext = 0.1f, SendQuiet = 0.6f, ToastSeconds = 1.6f, PotRange = 5f, MaxWidth = 900f;
        private const int Names = 5;

        private static RectTransform _box;
        private static TextMeshProUGUI _text;
        private static HintLine _hint;
        private static float _nextLook, _nextRepeat, _sendAt, _toastUntil;
        private static string _list = "", _item, _toast = "";
        private static int _batch;
        private static bool _screen, _canAdd, _changed;
        private static Vector2 _spot;
        private static ShopInterface _shop;
        private static GrowContainer _pot;

        /// <summary>The last thing on a shelf the player pointed at.</summary>
        public static string LastPointed { get; private set; }

        public static void Reset()
        {
            Hide();
            _batch = 0;
            _item = LastPointed = null;
            _list = "";
            _toastUntil = 0f;
            _screen = false;
            _shop = null;
            _pot = null;
        }

        public static void Tick()
        {
            float now = Time.unscaledTime;
            if (now >= _nextLook)
            {
                _nextLook = now + LookSeconds;
                _changed = true;
                Look();
            }
            if (_batch > 0 && (now >= _sendAt || !_screen))
                Send();
            if (!_screen)
                return;
            if (_canAdd)
                ReadButton(now);
            if (_changed)
                Draw(now);
            _changed = false;
        }

        // ---- What is open ----

        private static void Look()
        {
            _shop = null;
            _screen = _canAdd = false;
            _list = "";
            StorageMenu storage = Singleton<StorageMenu>.Instance;
            ItemUIManager items = Singleton<ItemUIManager>.Instance;
            Phone phone = PlayerSingleton<Phone>.Instance;
            if (storage != null && storage.IsOpen)
            {
                _screen = _canAdd = true;
                _spot = Above(storage.TitleLabel != null ? storage.TitleLabel.rectTransform : null);
                LastPointed = Pointed() ?? LastPointed;
            }
            else if (OpenShop() is ShopInterface shop)
            {
                _shop = shop;
                _screen = _canAdd = true;
                _spot = Above(shop.Container);
                _list = FromList(id => Sells(shop, id));
            }
            else if (phone != null && phone.IsOpen)
            {
                // Items can be dragged here too, but the button would only be in the way.
                _list = PhoneShop();
                _screen = _list.Length > 0;
                _spot = Above(null);
            }
            else if (items != null && items.DraggingEnabled && Singleton<HandoverScreen>.Instance?.IsOpen != true)
            {
                _screen = _canAdd = true;
                _spot = Above(null);
            }
            else
            {
                NotePot();
            }
            if (!_screen)
                Hide();
        }

        private static ShopInterface OpenShop()
        {
            for (int i = 0; i < ShopInterface.AllShops.Count; i++)
                if (ShopInterface.AllShops[i] != null && ShopInterface.AllShops[i].IsOpen)
                    return ShopInterface.AllShops[i];
            return null;
        }

        private static bool Sells(ShopInterface shop, string id)
        {
            for (int i = 0; shop != null && i < shop.Listings.Count; i++)
            {
                ShopListing l = shop.Listings[i];
                if (l.Item != null && l.Item.ID == id)
                    return l.ShouldShow() && (l.IsUnlimitedStock || l.CurrentStockMinusCart > 0);
            }
            return false;
        }

        private static string PhoneShop()
        {
            PhoneShopInterface order = PlayerSingleton<MessagesApp>.Instance?.PhoneShopInterface;
            if (order != null && order.IsOpen)
                return FromList(id =>
                {
                    for (int i = 0; i < order._items.Count; i++)
                        if (order._items[i].Item != null && order._items[i].Item.ID == id)
                            return true;
                    return false;
                });
            DeliveryApp app = PlayerSingleton<DeliveryApp>.Instance;
            for (int i = 0; app != null && app.isOpen && i < app.deliveryShops.Count; i++)
            {
                DeliveryShop shop = app.deliveryShops[i];
                if (shop != null && shop.IsOpen)
                    return FromList(id => Sells(shop.MatchingShop, id));
            }
            return "";
        }

        private static string FromList(Func<string, bool> sold)
        {
            var names = new List<string>();
            foreach (ShoppingList.Line l in Shopping.List.Lines)
                if (l.Item.Length > 0 && l.Missing > l.Coming && sold(l.Item))
                    names.Add(Shopping.NameOf(l.Item, "", l.Missing - l.Coming));
            return names.Count == 0 ? "" : $"<color=#BDBDC2>{Text.Pick("From the list:", "Da lista:")}</color> " + Shopping.Join(names, Names);
        }

        /// <summary>The item under the cursor, or the one chosen with the controller.</summary>
        private static string Pointed()
        {
            ItemDefinition item = null;
            if (_shop != null)
            {
                ListingUI listing = _shop.DetailPanel != null ? _shop.DetailPanel._listingUI : null;
                // The game's box about an item only opens when there is something to say about it.
                for (int i = 0; i < _shop.listingUI.Count && listing == null; i++)
                    if (_shop.listingUI[i] != null && IsChosen(_shop.listingUI[i]))
                        listing = _shop.listingUI[i];
                item = listing != null ? listing.Listing?.Item : null;
            }
            else
            {
                ItemSlotUI slot = Singleton<ItemUIManager>.Instance?.HoveredSlot;
                ItemInstance inside = slot != null ? slot.assignedSlot?.ItemInstance : null;
                item = inside?.Definition;
            }
            return item != null && item.ID != "cash" && item.ID != "managementclipboard" ? item.ID : null;
        }

        private static bool IsChosen(ListingUI listing)
        {
            if (Keys.OnPad)
                return _shop.listingPanel != null && _shop.listingPanel.IsSelected && _shop.listingPanel.CurrentSelectedSelectable != null && listing.Selectable == _shop.listingPanel.CurrentSelectedSelectable;
            return IsUnderMouse(listing.transform.TryCast<RectTransform>())
                && (_shop.ListingScrollRect == null || IsUnderMouse(_shop.ListingScrollRect.transform.TryCast<RectTransform>()));
        }

        private static bool IsUnderMouse(RectTransform element)
        {
            Mouse mouse = Mouse.current;
            return mouse != null && Beside.TryMeasure(element, out Rect r) && r.Contains(mouse.position.ReadValue() * (Beside.ScreenHeight / Mathf.Max(1, Screen.height)));
        }

        // ---- A pot without soil ----

        // The game stops pointing at things as soon as a menu opens, so the pot has to be remembered from before.
        private static void NotePot()
        {
            if (Panel.IsOpen || Wheel.IsOpen)
                return;
            InteractableObject seen = Singleton<InteractionManager>.Instance?.HoveredInteractableObject;
            GrowContainer pot = seen != null ? seen.GetComponentInParent<GrowContainer>() : null;
            if (pot != null)
                _pot = pot;
        }

        /// <summary>The soil bought last that fits the empty pot in front of the player. Null when there is no such pot.</summary>
        public static string SoilForPot(List<string> bought)
        {
            if (_pot == null || _pot.IsFullyFilledWithSoil || Il2CppScheduleOne.PlayerScripts.Player.Local == null
                || Vector3.Distance(_pot.transform.position, Il2CppScheduleOne.PlayerScripts.Player.Local.transform.position) > PotRange)
                return null;
            string best = null;
            int bestAt = int.MaxValue;
            for (int i = 0; _pot.AllowedSoils != null && i < _pot.AllowedSoils.Length; i++)
            {
                if (_pot.AllowedSoils[i] == null)
                    continue;
                string id = _pot.AllowedSoils[i].ID;
                int at = bought.IndexOf(id);
                if (best != null && (at < 0 || at >= bestAt))
                    continue;
                best = id;
                bestAt = at < 0 ? int.MaxValue : at;
            }
            return best;
        }

        // ---- The button ----

        private static void ReadButton(float now)
        {
            if (Prompt.IsOpen || Keys.Typing || InTextField())
                return;
            bool pressed = Keys.WheelDown;
            if (!pressed && !(Keys.WheelHeld && _item != null && now >= _nextRepeat))
                return;
            string item = Pointed();
            if (item == null)
                return;
            if (item != _item || !pressed && _batch == 0)
            {
                if (!pressed)
                    return; // The cursor moved on while the button was held.
                Send();
            }
            _item = item;
            _batch++;
            _sendAt = now + SendQuiet;
            _nextRepeat = now + (pressed ? RepeatFirst : RepeatNext);
            _toast = Text.Pick($"+{_batch} {Bag.NameOf(item)} on the list", $"+{_batch} {Bag.NameOf(item)} na lista");
            _toastUntil = now + ToastSeconds;
            _changed = true;
        }

        private static bool InTextField()
        {
            GameObject chosen = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            TMP_InputField field = chosen != null ? chosen.GetComponent<TMP_InputField>() : null;
            return field != null && field.isFocused;
        }

        private static void Send()
        {
            int amount = _batch;
            _batch = 0;
            if (amount > 0 && !Shopping.Add(_item, amount))
                _toastUntil = 0f;
        }

        // ---- Drawing ----

        private static Vector2 Above(RectTransform element)
        {
            float top = Beside.ScreenHeight - 24f;
            if (!Beside.TryMeasure(element, out Rect r))
                return new Vector2(Beside.ScreenWidth / 2f, top - 80f);
            return new Vector2(r.center.x, Mathf.Min(r.yMax + 12f, top - 80f));
        }

        private static void Hide()
        {
            if (_box != null && _box.gameObject.activeSelf)
                _box.gameObject.SetActive(false);
        }

        private static void Draw(float now)
        {
            bool toast = now < _toastUntil;
            // Alone and without a list nobody needs to know about the button.
            bool hint = _canAdd && !toast && (Shopping.List.Lines.Count > 0 || Peers.Others().Count > 0);
            string text = toast ? (_list.Length > 0 ? _list + "\n" : "") + $"<color=#A8E6A1>{_toast}</color>" : _list;
            if (text.Length == 0 && !hint)
            {
                Hide();
                return;
            }
            Build();
            _box.gameObject.SetActive(true);
            Ui.Set(_text, text);
            _text.gameObject.SetActive(text.Length > 0);
            _hint.Root.gameObject.SetActive(hint);
            if (hint)
                _hint.Set(new Hint(Keys.WheelPath, Text.Pick("put on the list", "botar na lista")));
            Vector2 size = text.Length > 0 ? _text.GetPreferredValues(text, MaxWidth, 0f) : Vector2.zero;
            float width = Mathf.Max(Mathf.Min(size.x, MaxWidth), hint ? _hint.Width : 0f), high = hint ? 34f : 0f;
            _text.rectTransform.sizeDelta = new Vector2(Mathf.Min(size.x, MaxWidth) + 2f, size.y);
            _text.rectTransform.anchoredPosition = new Vector2(0f, -8f);
            _hint.Root.anchoredPosition = new Vector2(0f, 7f);
            _box.sizeDelta = new Vector2(width + 32f, size.y + high + 16f);
            _box.anchoredPosition = _spot;
        }

        private static void Build()
        {
            if (_box != null)
                return;
            Feed.Ensure();
            _box = Ui.Box(Feed.Root.transform, "Shopping bar", Vector2.zero, Ui.Dark);
            _box.anchorMin = _box.anchorMax = Vector2.zero;
            _box.pivot = new Vector2(0.5f, 0f);
            _text = Ui.Label(_box, 19f, TextAlignmentOptions.Top, true);
            _text.rectTransform.At(0.5f, 1f);
            _hint = new HintLine(_box, 18f, true);
            _hint.Root.At(0.5f, 0f);
        }
    }
}
