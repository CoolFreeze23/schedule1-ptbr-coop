using System;
using System.Collections.Generic;
using Il2CppScheduleOne;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.UI.Phone;
using UnityEngine;
using UnityEngine.Events;

namespace S1CoopTalk
{
    /// <summary>
    /// The two buttons under a deal in the journal: one to take it or pass it on, one to keep the others' deals off the
    /// screen.
    /// </summary>
    internal static class DealButtons
    {
        private const float LookSeconds = 0.25f, PressSeconds = 0.5f, PassOnSeconds = 4f;
        private const float RowOne = -25f, RowTwo = -61f, Left = 10f, Middle = 170f, WidestClaim = 245f, WidestSwitch = 440f, KeyScale = 0.75f;

        private static UnityAction _onClaim, _onSwitch;
        private static GameButton _claim, _switch;
        private static HintLine _key;
        private static RectTransform _panel;
        private static Deals.Deal _deal;
        private static bool _open;
        private static float _nextLook, _nextPress;

        // With three or more players a second press passes the deal on, always in the order of the first press.
        private static readonly List<string> Line = new List<string>();
        private static string _passing = "";
        private static float _passingUntil;

        public static void Reset()
        {
            _claim = _switch = null;
            _key = null;
            _panel = null;
            _deal = null;
            _open = false;
            _nextLook = _nextPress = _passingUntil = 0f;
            _passing = "";
        }

        /// <summary>Every frame for the button while the journal is open, otherwise only a look now and then.</summary>
        public static void Tick()
        {
            if (Time.unscaledTime >= _nextLook)
            {
                _nextLook = Time.unscaledTime + LookSeconds;
                Look();
            }
            if (_open && _deal != null && _claim != null && !Panel.IsOpen && Keys.Second)
                Claim();
        }

        private static void Look()
        {
            JournalApp journal = Deals.Shared ? PlayerSingleton<JournalApp>.Instance : null;
            _open = journal != null && journal.isOpen && PlayerSingleton<Phone>.Instance.IsOpen;
            RectTransform panel = _open ? journal.currentDetailsPanel : null;
            _deal = panel != null ? Deals.For(journal.currentDetailsPanelQuest) : null;
            if (_deal == null || panel != _panel)
                Remove();
            if (_deal == null)
                return;
            if (_claim == null || !_claim.Exists)
                Build(panel);
            if (_claim != null)
                Write();
        }

        private static void Remove()
        {
            _claim?.Destroy();
            _switch?.Destroy();
            if (_key != null && _key.Root != null)
                UnityEngine.Object.Destroy(_key.Root.gameObject);
            _claim = _switch = null;
            _key = null;
            _panel = null;
        }

        // Both are copies of the game's "Show on map", which stays where it is.
        private static void Build(RectTransform panel)
        {
            Transform contents = panel.Find("OuterContainer/Contents"), map = contents != null ? contents.Find("ShowOnMap") : null;
            if (map == null)
                return;
            RectTransform row = _deal.Contract.journalEntry;
            UISelectable like = row != null ? row.GetComponentInChildren<UISelectable>(true) : null;
            _onClaim ??= new Action(Claim);
            _onSwitch ??= new Action(Switch);
            _panel = panel;
            _claim = new GameButton(map.gameObject, contents, "S1 Claim", _onClaim, like);
            _switch = new GameButton(map.gameObject, contents, "S1 Hide Others", _onSwitch, like) { Color = new Color(0.45f, 0.46f, 0.5f) };
            Place(_claim.Rect, Middle, RowOne);
            Place(_switch.Rect, Left, RowTwo);
            UIPanel around = panel.GetComponentInParent<UIPanel>();
            _claim.Join(around);
            _switch.Join(around);
            _key = new HintLine(contents, 14f, false);
            _key.Root.localScale = new Vector3(KeyScale, KeyScale, 1f);
        }

        private static void Place(RectTransform r, float x, float y)
        {
            r.anchorMin = r.anchorMax = new Vector2(0f, 1f);
            r.pivot = new Vector2(0f, 0.5f);
            r.anchoredPosition = new Vector2(x, y);
        }

        private static void Write()
        {
            string to = Next();
            _claim.Visible = to.Length > 0;
            _key.Root.gameObject.SetActive(to.Length > 0);
            if (to.Length > 0)
            {
                _claim.Set(to == Net.LocalName ? Text.Pick("I'll take it", "Eu pego") : Text.Pick($"Leave it to {Ui.Safe(to)}", $"Deixa pra {Ui.Safe(to)}"), WidestClaim);
                Place(_key.Root, Middle + _claim.Rect.sizeDelta.x + 8f, RowOne);
                _key.Set(new Hint(Keys.SecondPath, ""));
            }
            List<Player> others = Peers.Others();
            _switch.Set(Deals.Hide ? Text.Pick("Show everything", "Mostrar tudo")
                : others.Count == 1 ? Text.Pick($"Hide {Ui.Safe(others[0].PlayerName)}'s deals", $"Esconder as entregas de {Ui.Safe(others[0].PlayerName)}")
                : Text.Pick("Hide the others' deals", "Esconder as entregas dos outros"), WidestSwitch);
        }

        // ---- Who gets it ----

        /// <summary>Who has the deal after the button is pressed. Empty when there is nobody to leave it to.</summary>
        private static string Next()
        {
            bool passing = _passing == _deal.Key && Time.unscaledTime < _passingUntil;
            if (!passing && _deal.Owner != Net.LocalName)
                return Net.LocalName;
            if (!passing)
                LineUp();
            Line.RemoveAll(name => !Peers.Ready(name) || !Peers.IsHere(name));
            return Line.Count > 0 ? Line[(Line.IndexOf(_deal.Owner) + 1) % Line.Count] : "";
        }

        // Closest first.
        private static void LineUp()
        {
            List<Player> others = Peers.Others();
            others.Sort((a, b) => Peers.DistanceTo(a).CompareTo(Peers.DistanceTo(b)));
            Line.Clear();
            foreach (Player p in others)
                Line.Add(p.PlayerName);
        }

        private static void Claim()
        {
            if (_deal == null || Time.unscaledTime < _nextPress)
                return;
            string to = Next();
            if (to.Length == 0)
                return;
            _nextPress = Time.unscaledTime + PressSeconds;
            _passing = to != Net.LocalName && Line.Count > 1 ? _deal.Key : "";
            _passingUntil = Time.unscaledTime + PassOnSeconds;
            Claims.Set(_deal.Key, to);
        }

        private static void Switch()
        {
            Deals.Hide = !Deals.Hide;
            _nextLook = 0f;
        }
    }
}
