using System;
using System.Collections.Generic;
using Il2CppScheduleOne.Audio;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Economy;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.UI;
using Il2CppTMPro;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>Looking for a gift: the clue at the edge of the screen, a heartbeat that gets faster, and the card at the end.</summary>
    public static class GiftSearch
    {
        private const string PromptKey = "gift:", SideKey = "gift", SeenKey = "gift.seen", SearchKey = "gift.search", Beat = "S1CoopTalk gift";
        private const float Hearing = 60f, LightOn = 5f, LightOff = 10f, LookSeconds = 0.2f, CardSeconds = 8f, CardWidth = 520f;
        private const int SideOrder = 45, BeatPriority = 5, SeenLength = 60;

        private static readonly HashSet<string> Opened = new HashSet<string>(), Asked = new HashSet<string>(), Lit = new HashSet<string>();
        private static string _searching = "", _searchLoaded;
        private static bool _beating;
        private static float _nextLook, _cardUntil;
        private static RectTransform _card;
        private static TextMeshProUGUI _title, _text;

        public static void Install() => Repairs.Patch(typeof(DeadDrop), nameof(DeadDrop.UpdateDeadDrop), typeof(GiftSearch), postfix: nameof(KeepDark));

        public static void Reset()
        {
            StopBeat();
            Opened.Clear();
            Asked.Clear();
            Lit.Clear();
            _searching = "";
            _searchLoaded = null;
            HideCard();
        }

        public static bool IsSearching(Gifts.Gift g) => _searching == g.Id;

        public static bool WasOpened(Gifts.Gift g) => Opened.Contains(g.Id);

        public static void Search(Gifts.Gift g)
        {
            _searching = g != null ? g.Id : "";
            Store.Set(SearchKey, _searching);
            if (g == null)
                StopBeat();
        }

        // ---- News from the host ----

        public static void Announce(Gifts.Gift g)
        {
            if (_searchLoaded == null)
                _searching = _searchLoaded = Store.Get(SearchKey);
            if (Opened.Contains(g.Id) || !Asked.Add(g.Id))
                return;
            Relight(g);
            string seen = Store.Get(SeenKey);
            if (seen.Contains(g.Id))
                return;
            Store.Set(SeenKey, g.Id + (seen.Length < SeenLength ? "," + seen : ""));
            string from = Ui.Name(g.From), clue = $"“{GiftPages.ReadClue(g.Clue, g)}” · {Gifts.Region(g)}";
            Effects.Notice();
            Feed.System(Text.Pick($"{from} hid a gift for you: ", $"{from} escondeu um presente pra você: ") + clue);
            Prompt.Ask(PromptKey + g.Id, Text.Pick($"You got a hidden gift from {from}\n{clue}", $"Você ganhou um presente escondido de {from}\n{clue}"),
                Text.Pick("search", "procurar"), Text.Pick("later", "depois"), () => Search(g), null, 25f);
        }

        /// <summary>Found, taken back or over: nothing of the search stays behind.</summary>
        public static void Ended(Gifts.Gift g)
        {
            if (g.To != Net.LocalName)
                return;
            Prompt.Withdraw(PromptKey + g.Id);
            if (IsSearching(g))
                Search(null);
            Relight(g);
        }

        // ---- The light ----

        // Any drop with something in it lights up, which would give the place away. Nothing of this leaves this PC.
        private static void KeepDark(DeadDrop __instance)
        {
            if (Gifts.Mine.Count == 0 || __instance.Light == null)
                return;
            string id = Gifts.IdOf(__instance);
            if (!Lit.Contains(id) && Pending(id) != null)
                __instance.Light.Enabled = false;
        }

        private static Gifts.Gift Pending(string drop) => Gifts.Mine.Find(g => g.To == Net.LocalName && g.Drop == drop && !Opened.Contains(g.Id));

        private static void Relight(Gifts.Gift g)
        {
            DeadDrop drop = Gifts.FindDrop(g.Drop);
            if (drop != null)
                drop.UpdateDeadDrop();
        }

        // ---- Searching ----

        public static void Tick()
        {
            if (Time.unscaledTime < _nextLook)
                return;
            _nextLook = Time.unscaledTime + LookSeconds;
            float near = -1f;
            string side = "";
            StorageMenu menu = Singleton<StorageMenu>.Instance;
            bool open = menu != null && menu.IsOpen;
            foreach (Gifts.Gift g in Gifts.Mine.ToArray())
            {
                if (g.To != Net.LocalName || Opened.Contains(g.Id))
                    continue;
                DeadDrop drop = Gifts.FindDrop(g.Drop);
                if (drop == null || drop.Storage == null || Player.Local == null)
                    continue;
                if (open && menu.OpenedStorageEntity == drop.Storage)
                {
                    if (Gifts.Has(drop, g.Item))
                        OpenGift(g, menu);
                    continue;
                }
                float d = Vector3.Distance(drop.Storage.transform.position, Player.Local.transform.position);
                if (d < LightOn ? Lit.Add(g.Drop) : d > LightOff && Lit.Remove(g.Drop))
                    drop.UpdateDeadDrop();
                if (IsSearching(g) && Me.CanMove)
                    near = Mathf.Max(near, 1f - d / Hearing);
                string line = Text.Pick("Gift: ", "Presente: ") + GiftPages.ReadClue(g.Clue, g) + $" · {Gifts.Region(g)}";
                side += (side.Length > 0 ? "\n" : "") + line;
            }
            Side.Set(SideKey, SideOrder, side);
            if (near > 0f)
                KeepBeating(near);
            else
                StopBeat();
            if (_cardUntil > 0f && Time.unscaledTime > _cardUntil && !open)
                HideCard();
        }

        private static HeartbeatSoundController Heart => PlayerSingleton<PlayerCamera>.Instance?.HeartbeatSoundController;

        private static void KeepBeating(float near)
        {
            HeartbeatSoundController heart = Heart;
            if (heart == null)
                return;
            _beating = true;
            heart.VolumeController.AddOverride(0.15f + 0.45f * near, BeatPriority, Beat);
            heart.PitchController.AddOverride(0.85f + 0.75f * near, BeatPriority, Beat);
        }

        private static void StopBeat()
        {
            if (!_beating)
                return;
            _beating = false;
            HeartbeatSoundController heart = Heart;
            if (heart == null)
                return;
            heart.VolumeController.RemoveOverride(Beat);
            heart.PitchController.RemoveOverride(Beat);
        }

        // ---- Found ----

        private static void OpenGift(Gifts.Gift g, StorageMenu menu)
        {
            Opened.Add(g.Id);
            Ended(g);
            ShowCard(g, menu);
            Effects.Fanfare();
            Effects.ConfettiFor(Player.Local);
            Gifts.ToHost("found", g.Id);
        }

        private static void ShowCard(Gifts.Gift g, StorageMenu menu)
        {
            Build();
            _card.gameObject.SetActive(true);
            string note = GiftPages.ReadNote(g.Note);
            _title.text = "♥  " + Text.Pick($"From: {Ui.Name(g.From)}", $"De: {Ui.Name(g.From)}");
            _text.text = note;
            float height = note.Length > 0 ? _text.GetPreferredValues(note, CardWidth - 56f, 0f).y + 12f : 0f;
            _card.sizeDelta = new Vector2(CardWidth, 72f + height);
            float top = Beside.TryMeasure(menu.CloseButtonContainer, out Rect button) ? button.yMin - 18f : 260f;
            _card.anchoredPosition = new Vector2(0f, Mathf.Max(top, 90f + height));
            _cardUntil = Time.unscaledTime + CardSeconds;
        }

        private static void HideCard()
        {
            _cardUntil = 0f;
            if (_card != null)
                _card.gameObject.SetActive(false);
        }

        private static void Build()
        {
            if (_card != null)
                return;
            Feed.Ensure();
            _card = Ui.Box(Feed.Root.transform, "Gift card", new Vector2(CardWidth, 80f), Ui.Dark);
            _card.anchorMin = _card.anchorMax = new Vector2(0.5f, 0f);
            _card.pivot = new Vector2(0.5f, 1f);
            _title = Ui.Label(_card, 27f, TextAlignmentOptions.Top);
            _title.rectTransform.Fill(28f, 0f, 28f, 18f);
            _text = Ui.Label(_card, 23f, TextAlignmentOptions.Top, true);
            _text.rectTransform.Fill(28f, 0f, 28f, 62f);
        }
    }
}
