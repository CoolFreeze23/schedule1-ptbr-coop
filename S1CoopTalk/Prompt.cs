using System;
using System.Collections.Generic;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace S1CoopTalk
{
    /// <summary>
    /// A question that can be answered with one button while playing: a tap of the wheel button says yes, holding it says
    /// no, and no answer in time counts as no.
    /// </summary>
    public static class Prompt
    {
        private const float HoldSeconds = 0.55f, ReadSeconds = 0.3f, Width = 620f;
        private const int MaxWaiting = 4;

        private sealed class Question
        {
            public string Key, Text, Yes, No;
            public Action OnYes, OnNo;
            public float Seconds, Until;
        }

        private static readonly List<Question> Waiting = new List<Question>();
        private static GameObject _root;
        private static TextMeshProUGUI _text;
        private static HintLine _answers;
        private static RectTransform _bar, _hold;
        private static Question _shown;
        private static float _pressedAt = -1f;

        public static bool IsOpen => _shown != null;

        /// <summary>Asks. A second question with the same key takes the place of the first one.</summary>
        public static void Ask(string key, string text, string yes, string no, Action onYes, Action onNo = null, float seconds = 15f)
        {
            Withdraw(key);
            var q = new Question { Key = key, Text = text, Yes = yes, No = no, OnYes = onYes, OnNo = onNo, Seconds = seconds };
            Waiting.Add(q);
            if (Waiting.Count > MaxWaiting)
            {
                Question dropped = Waiting[0];
                Waiting.RemoveAt(0);
                dropped.OnNo?.Invoke();
            }
        }

        /// <summary>Takes a question back without an answer, for example because it no longer matters.</summary>
        public static void Withdraw(string key)
        {
            Waiting.RemoveAll(q => q.Key == key);
            if (_shown != null && _shown.Key == key)
                Hide();
        }

        public static void Reset()
        {
            Waiting.Clear();
            Hide();
        }

        /// <summary>Runs before the wheel, because both use the same button.</summary>
        public static void Tick()
        {
            if (_shown == null)
            {
                if (Waiting.Count == 0 || Wheel.IsOpen || Panel.IsOpen || Keys.WheelHeld)
                    return;
                _shown = Waiting[0];
                Waiting.RemoveAt(0);
                _shown.Until = Time.unscaledTime + _shown.Seconds;
                _pressedAt = -1f;
                Show();
            }

            // These two use the same button. The question waits until they are closed and keeps its time.
            if (Wheel.IsOpen || Panel.IsOpen)
            {
                _shown.Until += Time.unscaledDeltaTime;
                _pressedAt = -1f;
                _root.SetActive(false);
                return;
            }
            if (!_root.activeSelf)
                _root.SetActive(true);
            // A large picture, the viewfinder and Pong would cover it, and the button still answers.
            if ((Viewer.IsOpen || Photos.IsAiming || Pong.IsOn) && _root.transform.GetSiblingIndex() < Feed.Root.transform.childCount - 1)
                _root.transform.SetAsLastSibling();

            float now = Time.unscaledTime;
            float left = Mathf.Clamp01((_shown.Until - now) / _shown.Seconds);
            _bar.anchorMax = new Vector2(left, 0f);

            // Someone about to open the wheel must not say yes to a question that has only just come up.
            if (Keys.WheelDown && now > _shown.Until - _shown.Seconds + ReadSeconds)
                _pressedAt = now;
            float held = _pressedAt < 0f ? 0f : now - _pressedAt;
            _hold.localScale = new Vector3(Mathf.Clamp01(held < 0.12f ? 0f : held / HoldSeconds), 1f, 1f);

            if (_pressedAt >= 0f && held >= HoldSeconds)
                Answer(false);
            else if (_pressedAt >= 0f && !Keys.WheelHeld)
                Answer(true);
            else if (left <= 0f && _pressedAt < 0f)
                Answer(false);
        }

        private static void Answer(bool yes)
        {
            Question q = _shown;
            Hide();
            (yes ? q.OnYes : q.OnNo)?.Invoke();
        }

        private static void Hide()
        {
            _shown = null;
            _pressedAt = -1f;
            if (_root != null)
                _root.SetActive(false);
        }

        private static void Show()
        {
            Build();
            _root.SetActive(true);
            _text.text = _shown.Text;
            _answers.Set(new Hint(Keys.WheelPath, _shown.Yes), new Hint(Keys.WheelPath, _shown.No, Text.Pick("hold", "segura")));
            float height = _text.GetPreferredValues(_shown.Text, Width - 48f, 0f).y;
            _root.transform.Cast<RectTransform>().sizeDelta = new Vector2(Width, height + 84f);
        }

        private static void Build()
        {
            if (_root != null)
                return;
            Feed.Ensure();
            RectTransform root = Ui.Box(Feed.Root.transform, "Prompt", new Vector2(Width, 130f), Ui.Dark).At(0.5f, 0f, 0f, 190f);
            _root = root.gameObject;

            _hold = Ui.Box(root, "Hold", Vector2.zero, new Color(1f, 0.45f, 0.38f, 0.22f)).Fill();
            _hold.pivot = new Vector2(0f, 0.5f);
            _hold.offsetMin = _hold.offsetMax = Vector2.zero;

            _text = Ui.Label(root, 23f, TextAlignmentOptions.Top, true);
            _text.rectTransform.Fill(24f, 54f, 24f, 14f);
            _answers = new HintLine(root, 19f, true, 46f);
            _answers.Root.At(0.5f, 0f, 0f, 16f);

            _bar = Ui.Box(root, "Time", Vector2.zero);
            Image fill = _bar.gameObject.AddComponent<Image>();
            fill.color = new Color(1f, 1f, 1f, 0.5f);
            fill.raycastTarget = false;
            _bar.anchorMin = Vector2.zero;
            _bar.anchorMax = new Vector2(1f, 0f);
            _bar.pivot = new Vector2(0f, 0f);
            _bar.offsetMin = new Vector2(12f, 5f);
            _bar.offsetMax = new Vector2(-12f, 8f);
            _root.SetActive(false);
        }
    }
}
