using System;
using System.Collections.Generic;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.UI;
using Il2CppScheduleOne.Vehicles;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace S1CoopTalk
{
    /// <summary>
    /// The round menu. Hold the button, point with the mouse or right stick and let go, or press it briefly to keep the
    /// menu open and choose with the confirm button.
    /// </summary>
    public static class Wheel
    {
        private const float TapSeconds = 0.3f, StickOn = 0.5f, MouseOn = 38f, MouseMax = 120f, IdleSeconds = 20f;

        public sealed class Slot
        {
            public readonly string Label;
            public readonly Action Pick;
            public readonly Func<Page> Next;
            public readonly bool Enabled;

            public Slot(string label, Action pick, bool enabled = true)
            {
                Label = label;
                Pick = pick;
                Enabled = enabled;
            }

            public Slot(string label, Func<Page> next, bool enabled = true)
            {
                Label = label;
                Next = next;
                Enabled = enabled;
            }
        }

        public sealed class Page
        {
            public readonly string Title;
            public readonly List<Slot> Slots = new List<Slot>();

            public Page(string title) => Title = title;

            public Page Add(string label, Action pick, bool enabled = true)
            {
                Slots.Add(new Slot(label, pick, enabled));
                return this;
            }

            public Page Add(string label, Func<Page> next, bool enabled = true)
            {
                Slots.Add(new Slot(label, next, enabled));
                return this;
            }
        }

        private static readonly Stack<Page> Behind = new Stack<Page>();
        private static readonly List<Image> Slices = new List<Image>();
        private static readonly List<TextMeshProUGUI> Labels = new List<TextMeshProUGUI>();
        private static Page _page;
        private static GameObject _root;
        private static TextMeshProUGUI _title, _hint;
        private static HintLine _choose, _leave;
        private static Vector2 _pointer;
        private static int _aim = -1, _drawnAim = -2;
        private static bool _holding;
        private static float _openedAt, _touchedAt;

        public static bool IsOpen => _page != null;

        /// <summary>A free moment: nobody is typing and no screen of the game is open.</summary>
        public static bool PlayerIsFree
        {
            get
            {
                Player me = Player.Local;
                if (me == null || Keys.Typing || me.IsArrested || me.IsUnconscious || me.IsSleeping)
                    return false;
                PauseMenu pause = Singleton<PauseMenu>.Instance;
                PlayerCamera cam = PlayerSingleton<PlayerCamera>.Instance;
                if ((pause != null && pause.IsPaused) || cam == null || cam.ActiveUIElementCount > 0)
                    return false;
                // Sleep screens, the Steam overlay and similar push a state of their own without counting as a screen.
                if (Player.LocalPlayerState != null && Player.LocalPlayerState.IsActive)
                    return true;
                LandVehicle vehicle = Vehicle;
                return (vehicle != null && vehicle.State != null && vehicle.State.IsActive) || me.ActiveSkateboard != null;
            }
        }

        /// <summary>The car the player sits in, as driver or passenger.</summary>
        public static LandVehicle Vehicle
        {
            get
            {
                Player me = Player.Local;
                return me != null && me.CurrentVehicle != null ? me.CurrentVehicle.GetComponent<LandVehicle>() : null;
            }
        }

        public static void Open(Page page, bool holding)
        {
            Close();
            Behind.Clear();
            Show(page);
            _holding = holding;
            _openedAt = Time.unscaledTime;
        }

        public static void Close()
        {
            _page = null;
            if (_root != null)
                _root.SetActive(false);
        }

        public static void Tick()
        {
            if (_page == null)
                return;

            if (!PlayerIsFree || Time.unscaledTime - _touchedAt > IdleSeconds)
            {
                Close();
                return;
            }

            Block.Want(Block.Hands);
            Aim();
            Draw();
            DrawHints();

            if (_holding && !Keys.WheelHeld)
            {
                // A short press leaves the wheel open to choose with a button, a long one ends when the key is let go.
                _holding = false;
                if (Time.unscaledTime - _openedAt > TapSeconds)
                {
                    if (_aim >= 0 && _page.Slots[_aim].Enabled)
                        Choose();
                    else
                        Close();
                    return;
                }
            }
            else if (!_holding && (Keys.Confirm || Keys.WheelDown))
            {
                if (_aim >= 0)
                    Choose();
                else if (Keys.WheelDown)
                    Close();
                return;
            }

            if (Keys.Back)
            {
                if (Behind.Count > 0)
                    Show(Behind.Pop());
                else
                    Close();
            }
        }

        private static void Choose()
        {
            Slot slot = _page.Slots[_aim];
            if (!slot.Enabled)
                return;
            if (slot.Next != null)
            {
                Page from = _page;
                Page next = slot.Next();
                if (next == null)
                    return;
                Behind.Push(from);
                Show(next);
                return;
            }
            Close();
            slot.Pick?.Invoke();
        }

        // ---- Aiming ----

        private static void Aim()
        {
            Vector2 stick = Keys.AimStick;
            Vector2 mouse = Keys.MouseMove;
            if (stick.magnitude > StickOn)
            {
                _pointer = Vector2.zero;
                PointAt(stick);
            }
            else if (mouse.sqrMagnitude > 0.01f)
            {
                _pointer = Vector2.ClampMagnitude(_pointer + mouse * (1080f / Mathf.Max(Screen.height, 1)), MouseMax);
                if (_pointer.magnitude > MouseOn)
                    PointAt(_pointer);
                else
                    _aim = -1;
            }
        }

        private static void PointAt(Vector2 direction)
        {
            _touchedAt = Time.unscaledTime;
            float turn = Mathf.Repeat(Mathf.Atan2(direction.x, direction.y) / (2f * Mathf.PI), 1f);
            int count = _page.Slots.Count;
            _aim = Mathf.RoundToInt(turn * count) % count;
        }

        // ---- Drawing ----

        private static void Show(Page page)
        {
            Build();
            _page = page;
            _aim = -1;
            _drawnAim = -2;
            _pointer = Vector2.zero;
            _touchedAt = Time.unscaledTime;
            _root.SetActive(true);
            _root.transform.SetAsLastSibling();

            int count = page.Slots.Count;
            Sprite wedge = Ui.Wedge(count, out Vector2 size, out float pivotY);
            while (Slices.Count < count)
            {
                RectTransform slice = Ui.Box(_root.transform, "Slice", size, Color.white);
                Slices.Add(slice.GetComponent<Image>());
                TextMeshProUGUI label = Ui.Label(_root.transform, 21f, TextAlignmentOptions.Center, true);
                label.enableAutoSizing = true;
                label.fontSizeMin = 15f;
                label.fontSizeMax = 21f;
                Labels.Add(label);
            }
            foreach (TextMeshProUGUI label in Labels)
                label.transform.SetAsLastSibling();

            float middle = (Ui.WheelInner + Ui.WheelOuter) / 2f;
            float room = count >= 7 ? 126f : count >= 5 ? 146f : 176f;
            for (int i = 0; i < Slices.Count; i++)
            {
                bool used = i < count;
                Slices[i].gameObject.SetActive(used);
                Labels[i].gameObject.SetActive(used);
                if (!used)
                    continue;
                float angle = 2f * Mathf.PI * i / count;
                Slices[i].sprite = wedge;
                Slices[i].type = Image.Type.Simple;
                RectTransform r = Slices[i].rectTransform;
                r.sizeDelta = size;
                r.pivot = new Vector2(0.5f, pivotY);
                r.anchoredPosition = Vector2.zero;
                r.localRotation = Quaternion.Euler(0f, 0f, -angle * Mathf.Rad2Deg);
                RectTransform l = Labels[i].rectTransform;
                // Left and right the text runs across the ring, which is narrower there than a slice at the top.
                l.sizeDelta = new Vector2(Mathf.Abs(Mathf.Sin(angle)) > 0.8f ? Mathf.Min(room, Ui.WheelOuter - Ui.WheelInner - 18f) : room, 92f);
                l.anchoredPosition = new Vector2(Mathf.Sin(angle), Mathf.Cos(angle)) * middle;
                Slot slot = page.Slots[i];
                Labels[i].text = slot.Next != null ? slot.Label + "\n<size=75%>• • •</size>" : slot.Label;
            }
            _title.text = page.Title;
        }

        private static void Draw()
        {
            if (_drawnAim == _aim)
                return;
            _drawnAim = _aim;
            Color mine = Team.ColorOf(Net.LocalName);
            for (int i = 0; i < _page.Slots.Count; i++)
            {
                bool on = _page.Slots[i].Enabled, aimed = i == _aim;
                Slices[i].color = aimed && on ? mine : aimed ? new Color(0.25f, 0.25f, 0.28f, 0.93f) : Ui.Dark;
                Labels[i].color = !on ? new Color(1f, 1f, 1f, 0.33f) : aimed ? Ui.Ink : Color.white;
            }
        }

        private static void DrawHints()
        {
            _hint.gameObject.SetActive(_holding);
            _choose.Root.gameObject.SetActive(!_holding);
            _leave.Root.gameObject.SetActive(!_holding);
            if (_holding)
            {
                Ui.Set(_hint, Text.Pick("Let go to choose", "Solta pra escolher"));
                return;
            }
            _choose.Set(new Hint(Keys.ConfirmPath, Text.Pick("choose", "escolher")));
            _leave.Set(new Hint(Keys.BackPath, Behind.Count > 0 ? Text.Pick("back", "voltar") : Text.Pick("close", "fechar")));
        }

        private static void Build()
        {
            if (_root != null)
                return;
            Feed.Ensure();
            RectTransform root = Ui.Box(Feed.Root.transform, "Wheel", Vector2.zero).At(0.5f, 0.5f);
            _root = root.gameObject;
            Slices.Clear();
            Labels.Clear();
            RectTransform middle = Ui.Box(root, "Middle", new Vector2(186f, 186f));
            Image disc = middle.gameObject.AddComponent<Image>();
            disc.sprite = Team.Circle();
            disc.color = Ui.Dark;
            disc.raycastTarget = false;
            _title = Ui.Label(middle, 22f, TextAlignmentOptions.Center, true);
            _title.rectTransform.sizeDelta = new Vector2(156f, 62f);
            _title.rectTransform.anchoredPosition = new Vector2(0f, 36f);
            _title.fontStyle = FontStyles.Bold;
            _hint = Ui.Label(middle, 16f, TextAlignmentOptions.Center, true);
            _hint.rectTransform.sizeDelta = new Vector2(160f, 70f);
            _hint.rectTransform.anchoredPosition = new Vector2(0f, -34f);
            _hint.color = Ui.Muted;
            _choose = new HintLine(middle, 16f, true);
            _choose.Root.anchoredPosition = new Vector2(0f, -14f);
            _choose.Root.localScale = Vector3.one * 0.9f;
            _leave = new HintLine(middle, 16f, true);
            _leave.Root.anchoredPosition = new Vector2(0f, -48f);
            _leave.Root.localScale = Vector3.one * 0.9f;
        }
    }
}
