using Il2CppScheduleOne.Graffiti;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace S1CoopTalk
{
    /// <summary>The two small cards of the drawing game: the word for the one who paints and the answers for the one who guesses.</summary>
    public static class DrawCards
    {
        private const float WordWidth = 430f, WordHeight = 112f, GuessWidth = 620f, GuessHeight = 158f, Edge = 24f, UnderCompass = 84f;

        // Left, up, right and down on the controller, 1 to 4 on the keyboard.
        private static readonly string[] Pad = { "<Gamepad>/dpad/left", "<Gamepad>/dpad/up", "<Gamepad>/dpad/right", "<Gamepad>/dpad/down" };

        private static GameObject _word, _guess;
        private static TextMeshProUGUI _title, _line, _state;
        private static RectTransform _wordBar, _guessBar;
        private static readonly HintLine[] Answers = new HintLine[4];
        private static readonly CanvasGroup[] Fades = new CanvasGroup[4];

        public static void Hide()
        {
            if (_word != null)
                _word.SetActive(false);
            if (_guess != null)
                _guess.SetActive(false);
        }

        /// <param name="left">How much of the time is left, or below 0 for no bar.</param>
        /// <param name="wall">The wall being painted, which the card must not cover.</param>
        public static void Word(string title, string line, float left, SpraySurface wall)
        {
            Build();
            _guess.SetActive(false);
            if (!_word.activeSelf)
            {
                _word.SetActive(true);
                Place(_word.transform.Cast<RectTransform>(), 0.5f, UnderCompass);
            }
            Ui.Set(_title, title);
            Ui.Set(_line, line);
            Bar(_wordBar, left);
            if (wall != null)
                KeepOff(wall);
        }

        public static void Guess(int[] words, bool[] wrong, bool ready, string state, float left)
        {
            Build();
            _word.SetActive(false);
            _guess.SetActive(true);
            // A question from the mod comes up in the same place.
            _guess.transform.Cast<RectTransform>().anchoredPosition = new Vector2(0f, Prompt.IsOpen ? 345f : 150f);
            for (int i = 0; i < Answers.Length; i++)
            {
                string word = DrawWords.Show(words[i]);
                Answers[i].Set(new Hint(Keys.OnPad ? Pad[i] : "<Keyboard>/" + (i + 1), wrong[i] ? $"<s>{word}</s>" : word));
                Fades[i].alpha = wrong[i] ? 0.35f : ready ? 1f : 0.55f;
            }
            Ui.Set(_state, state);
            Bar(_guessBar, left);
        }

        private static void Bar(RectTransform bar, float left)
        {
            bar.gameObject.SetActive(left >= 0f);
            bar.anchorMax = new Vector2(Mathf.Clamp01(left), 0f);
        }

        private static void Place(RectTransform card, float x, float fromTop) => card.At(x, 1f, x <= 0f ? Edge : x >= 1f ? -Edge : 0f, -fromTop);

        // The wall fills a different part of the screen each time, so the first free spot is taken.
        private static void KeepOff(SpraySurface wall)
        {
            Camera cam = Camera.main;
            if (cam == null || wall.BottomLeftPoint == null)
                return;
            Vector3 a = cam.WorldToScreenPoint(wall.BottomLeftPoint.position), b = cam.WorldToScreenPoint(wall.TopRightPoint);
            if (a.z <= 0f || b.z <= 0f)
                return;
            float scale = 1080f / Mathf.Max(Screen.height, 1), width = Screen.width * scale;
            Rect canvas = Rect.MinMaxRect(Mathf.Min(a.x, b.x) * scale, Mathf.Min(a.y, b.y) * scale, Mathf.Max(a.x, b.x) * scale, Mathf.Max(a.y, b.y) * scale);
            RectTransform card = _word.transform.Cast<RectTransform>();
            if (Covered(canvas, card.anchorMin.x, -card.anchoredPosition.y, width) <= 0f)
                return;
            float best = float.MaxValue, bestX = 0f, bestTop = UnderCompass;
            foreach (float top in new[] { UnderCompass, 360f, 620f })
                foreach (float x in new[] { 0.5f, 0f, 1f })
                {
                    float covered = Covered(canvas, x, top, width);
                    if (covered >= best)
                        continue;
                    best = covered;
                    bestX = x;
                    bestTop = top;
                }
            Place(card, bestX, bestTop);
        }

        private static float Covered(Rect canvas, float x, float fromTop, float width)
        {
            float left = x <= 0f ? Edge : x >= 1f ? width - Edge - WordWidth : (width - WordWidth) / 2f, top = 1080f - fromTop;
            float across = Mathf.Min(canvas.xMax, left + WordWidth) - Mathf.Max(canvas.xMin, left);
            float down = Mathf.Min(canvas.yMax, top) - Mathf.Max(canvas.yMin, top - WordHeight);
            return Mathf.Max(across, 0f) * Mathf.Max(down, 0f);
        }

        private static void Build()
        {
            if (_word != null && _guess != null)
                return;
            Feed.Ensure();
            RectTransform word = Ui.Box(Feed.Root.transform, "Word", new Vector2(WordWidth, WordHeight), Ui.Dark);
            _word = word.gameObject;
            _title = Ui.Label(word, 27f, TextAlignmentOptions.Center);
            _title.rectTransform.Fill(16f, 58f, 16f, 10f);
            _line = Ui.Label(word, 17f, TextAlignmentOptions.Center, true);
            _line.rectTransform.Fill(16f, 12f, 16f, 54f);
            _line.color = Ui.Muted;
            _wordBar = NewBar(word);
            _word.SetActive(false);

            RectTransform guess = Ui.Box(Feed.Root.transform, "Guess", new Vector2(GuessWidth, GuessHeight), Ui.Dark).At(0.5f, 0f, 0f, 150f);
            _guess = guess.gameObject;
            _state = Ui.Label(guess, 19f, TextAlignmentOptions.Center);
            _state.rectTransform.Fill(16f, 116f, 16f, 8f);
            for (int i = 0; i < Answers.Length; i++)
            {
                Answers[i] = new HintLine(guess, 22f, false);
                Answers[i].Root.At(0f, 0f, i % 2 == 0 ? 28f : GuessWidth / 2f + 14f, i < 2 ? 70f : 22f);
                Fades[i] = Answers[i].Root.gameObject.AddComponent<CanvasGroup>();
            }
            _guessBar = NewBar(guess);
            _guess.SetActive(false);
        }

        private static RectTransform NewBar(Transform card)
        {
            RectTransform bar = Ui.Box(card, "Time", Vector2.zero);
            Image fill = bar.gameObject.AddComponent<Image>();
            fill.color = new Color(1f, 1f, 1f, 0.5f);
            fill.raycastTarget = false;
            bar.anchorMin = Vector2.zero;
            bar.anchorMax = new Vector2(1f, 0f);
            bar.pivot = Vector2.zero;
            bar.offsetMin = new Vector2(12f, 5f);
            bar.offsetMax = new Vector2(-12f, 8f);
            return bar;
        }
    }
}
