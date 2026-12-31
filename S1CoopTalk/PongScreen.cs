using System;
using Il2CppScheduleOne.Audio;
using Il2CppScheduleOne.Core.Audio;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.TV;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace S1CoopTalk
{
    /// <summary>The old TV set Pong is played on. It only shows and sounds, the match itself runs in Pong.</summary>
    public static class PongScreen
    {
        private const float Scale = 6.8f, Bezel = 34f, Footer = 62f, PaddleWidth = 2.6f, Volume = 0.22f;
        private static readonly Color Glass = new Color(0.016f, 0.03f, 0.042f, 1f), Phosphor = new Color(0.86f, 0.95f, 0.92f);

        // Three columns and five rows for each digit, row by row from the top.
        private static readonly string[] Digits =
        {
            "111101101101111", "010110010010111", "111001111100111", "111001111001111", "101101111001001",
            "111100111001111", "111100111101111", "111001001001001", "111101111101111", "111101111001111",
        };

        private static readonly string[] Logo = { "1111 1111 1001 1111", "1001 1001 1101 1000", "1111 1001 1011 1011", "1000 1001 1001 1001", "1000 1111 1001 1111" };

        // With an empty column on both sides, so no edge of the next digit shows when the picture is scaled.
        private const int DigitCell = 5;

        private static GameObject _root;
        private static RectTransform _me, _them, _ball, _band;
        private static RawImage _mine, _yours, _count, _logo;
        private static Image _meGlow, _themGlow;
        private static GameObject _net;
        private static TextMeshProUGUI _myName, _theirName, _card, _note;
        private static HintLine _hints;
        private static Texture2D _digits;
        private static AudioSource _speaker;
        private static AudioClip _click, _shot, _win;

        public static bool IsOpen => _root != null && _root.activeSelf;

        public static void Open(string me, string other, Color mine, Color theirs)
        {
            Build();
            _root.SetActive(true);
            // Chat lines and questions stay readable in front of it.
            _root.transform.SetAsFirstSibling();
            Tint(_me, _meGlow, mine);
            Tint(_them, _themGlow, theirs);
            Ui.Set(_myName, me);
            Ui.Set(_theirName, other);
        }

        public static void Close()
        {
            if (_root != null)
                _root.SetActive(false);
        }

        /// <param name="card">Text over the court. While there is one, the ball is not shown.</param>
        public static void Draw(PongCourt court, bool logo, string card, string note, params Hint[] hints)
        {
            bool playing = string.IsNullOrEmpty(card);
            Put(_me, PongCourt.Near - PongCourt.BallHalf - PaddleWidth / 2f, court.Paddle);
            Put(_them, PongCourt.Far + PongCourt.BallHalf + PaddleWidth / 2f, court.Other);
            Show(_ball, playing && court.BallVisible);
            Put(_ball, court.BallX, court.BallY);
            Show(_net, playing);
            // On the title card the name of the game stands where the score is.
            Show(_mine, !logo);
            Show(_yours, !logo);
            Digit(_mine, court.Mine);
            Digit(_yours, court.Yours);
            int count = playing ? Mathf.CeilToInt(court.Countdown) : 0;
            Show(_count, count > 0);
            if (count > 0)
                Digit(_count, Mathf.Min(count, 9));
            Show(_logo, logo);
            Show(_card, !playing);
            if (!playing)
                Ui.Set(_card, card);
            Ui.Set(_note, note ?? "");
            _hints.Set(hints);
            float height = PongCourt.Height * Scale;
            _band.anchoredPosition = new Vector2(0f, height - Mathf.Repeat(Time.unscaledTime * 55f, height + 160f));
        }

        // ---- Sound: what the game's own TV games use ----

        public static void Play(PongSound sound)
        {
            if (sound == PongSound.Point)
                Play(_shot, 1f, 0.6f);
            else
                Play(_click, sound == PongSound.Paddle ? 1f : 0.7f, 1f);
        }

        public static void PlayWin() => Play(_win, 1f, 1f);

        private static void Play(AudioClip clip, float pitch, float loud)
        {
            AudioManager audio = Singleton<AudioManager>.Instance;
            if (clip == null || _speaker == null || audio == null)
                return;
            _speaker.pitch = pitch;
            _speaker.PlayOneShot(clip, audio.GetVolume(EAudioType.FX) * Volume * loud);
        }

        private static void FindSounds()
        {
            if (_click != null)
                return;
            foreach (Snake game in Resources.FindObjectsOfTypeAll<Snake>())
            {
                if (game == null)
                    continue;
                _click = ClipOf(game.transform, "Eat sound");
                _shot = ClipOf(game.transform, "Hit sound");
                _win = ClipOf(game.transform, "High score sound");
                if (_click != null)
                    return;
            }
        }

        private static AudioClip ClipOf(Transform game, string name)
        {
            Transform child = game.Find(name);
            AudioSource source = child != null ? child.GetComponent<AudioSource>() : null;
            return source != null ? source.clip : null;
        }

        // ---- Parts ----

        private static void Show(Component part, bool on) => Show(part.gameObject, on);

        private static void Show(GameObject part, bool on)
        {
            if (part.activeSelf != on)
                part.SetActive(on);
        }

        private static void Put(RectTransform part, float x, float y) => part.anchoredPosition = new Vector2(x, y) * Scale;

        private static bool DigitDot(int digit, int column, int row) => column >= 0 && column < 3 && Digits[digit][row * 3 + column] == '1';

        private static void Digit(RawImage image, int digit)
        {
            var at = new Rect((digit * DigitCell + 1f) / (10f * DigitCell), 0f, 3f / (10f * DigitCell), 1f);
            if (image.uvRect != at)
                image.uvRect = at;
        }

        private static void Tint(RectTransform paddle, Image glow, Color color)
        {
            paddle.GetComponent<RawImage>().color = Color.Lerp(color, Color.white, 0.35f);
            glow.color = new Color(color.r, color.g, color.b, 0.3f);
        }

        private static void Build()
        {
            FindSounds();
            if (_root != null)
                return;
            Feed.Ensure();
            float width = PongCourt.Width * Scale, height = PongCourt.Height * Scale;
            // A little to the right, so chat lines do not cover the own paddle.
            RectTransform root = Ui.Box(Feed.Root.transform, "Pong", new Vector2(width + 2f * Bezel, height + Bezel + Footer), new Color(0.085f, 0.082f, 0.09f, 0.99f)).At(0.5f, 0.5f, 60f, 20f);
            _root = root.gameObject;
            // Its own canvas, so a moving ball does not redraw the rest of the mod's screen parts.
            Canvas canvas = _root.AddComponent<Canvas>();
            canvas.additionalShaderChannels = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;
            _speaker = _root.AddComponent<AudioSource>();
            _speaker.playOnAwake = false;
            _speaker.spatialBlend = 0f;

            RectTransform glass = Ui.Box(root, "Glass", new Vector2(width, height), Glass).At(0.5f, 1f, 0f, -Bezel);
            glass.gameObject.AddComponent<RectMask2D>();
            Texture2D glow = Paint(64, 64, FilterMode.Bilinear, TextureWrapMode.Clamp, (x, y) => Fade(1f - From(x, y, 64f)));

            RawImage net = Picture(glass, "Net", Paint(1, 2, FilterMode.Point, TextureWrapMode.Repeat, (x, y) => y == 0 ? (byte)255 : (byte)0), 0.7f * Scale, height);
            net.uvRect = new Rect(0f, 0f, 1f, 15f);
            net.color = new Color(Phosphor.r, Phosphor.g, Phosphor.b, 0.32f);
            Put(net.rectTransform, PongCourt.Width / 2f, PongCourt.Height / 2f);
            _net = net.gameObject;

            _digits = Paint(10 * DigitCell, 5, FilterMode.Point, TextureWrapMode.Clamp, (x, y) => DigitDot(x / DigitCell, x % DigitCell - 1, 4 - y) ? (byte)255 : (byte)0);
            _mine = Number(glass, 58f, 77f, 1f);
            _yours = Number(glass, 102f, 77f, 1f);
            _count = Number(glass, 80f, 45f, 2.2f);
            _myName = Name(glass, 30f);
            _theirName = Name(glass, 130f);

            _me = Block(glass, "Me", PaddleWidth, 2f * PongCourt.PaddleHalf, glow, out _meGlow);
            _them = Block(glass, "Them", PaddleWidth, 2f * PongCourt.PaddleHalf, glow, out _themGlow);
            _ball = Block(glass, "Ball", 2f * PongCourt.BallHalf, 2f * PongCourt.BallHalf, glow, out Image ballGlow);
            Tint(_ball, ballGlow, Phosphor);

            _logo = Picture(glass, "Logo", Paint(19, 5, FilterMode.Point, TextureWrapMode.Clamp, (x, y) => Logo[4 - y][x] == '1' ? (byte)255 : (byte)0), 19f * 2.6f * Scale, 5f * 2.6f * Scale);
            _logo.color = Phosphor;
            Put(_logo.rectTransform, PongCourt.Width / 2f, 61f);
            _card = Ui.Label(glass, 28f, TextAlignmentOptions.Center, true);
            _card.rectTransform.sizeDelta = new Vector2(width * 0.72f, height * 0.5f);
            _card.rectTransform.anchorMin = _card.rectTransform.anchorMax = Vector2.zero;
            Put(_card.rectTransform, PongCourt.Width / 2f, 30f);
            _card.color = Phosphor;

            RawImage lines = Picture(glass, "Lines", Paint(1, 4, FilterMode.Bilinear, TextureWrapMode.Repeat, (x, y) => y < 2 ? (byte)70 : (byte)0), width, height);
            lines.uvRect = new Rect(0f, 0f, 1f, height / 4f);
            lines.color = Color.black;
            Put(lines.rectTransform, PongCourt.Width / 2f, PongCourt.Height / 2f);
            RawImage band = Picture(glass, "Band", Paint(1, 32, FilterMode.Bilinear, TextureWrapMode.Clamp, (x, y) => Fade(1f - Mathf.Abs(y - 15.5f) / 16f)), width, 160f);
            band.color = new Color(1f, 1f, 1f, 0.035f);
            _band = band.rectTransform;
            _band.anchorMin = _band.anchorMax = _band.pivot = Vector2.zero;
            RawImage corners = Picture(glass, "Corners", Paint(64, 64, FilterMode.Bilinear, TextureWrapMode.Clamp, (x, y) => Fade((From(x, y, 64f) - 0.72f) * 0.95f)), width, height);
            corners.color = Color.black;
            Put(corners.rectTransform, PongCourt.Width / 2f, PongCourt.Height / 2f);

            _note = Ui.Label(root, 17f, TextAlignmentOptions.Left);
            _note.rectTransform.At(0f, 0f, Bezel + 4f, 15f).sizeDelta = new Vector2(width * 0.5f, 32f);
            _note.color = Ui.Muted;
            _hints = new HintLine(root, 18f, true);
            _hints.Root.At(0.74f, 0f, 0f, 15f);
        }

        private static RawImage Picture(Transform parent, string name, Texture2D texture, float width, float height)
        {
            RectTransform r = Ui.Box(parent, name, new Vector2(width, height));
            r.anchorMin = r.anchorMax = Vector2.zero;
            RawImage image = r.gameObject.AddComponent<RawImage>();
            image.texture = texture;
            image.raycastTarget = false;
            return image;
        }

        private static RawImage Number(Transform parent, float x, float y, float size)
        {
            RawImage image = Picture(parent, "Digit", _digits, 9f * size * Scale, 15f * size * Scale);
            image.color = new Color(Phosphor.r, Phosphor.g, Phosphor.b, 0.85f);
            Put(image.rectTransform, x, y);
            return image;
        }

        private static TextMeshProUGUI Name(Transform parent, float x)
        {
            TextMeshProUGUI label = Ui.Label(parent, 22f, TextAlignmentOptions.Center);
            label.rectTransform.anchorMin = label.rectTransform.anchorMax = Vector2.zero;
            label.rectTransform.sizeDelta = new Vector2(36f * Scale, 34f);
            Put(label.rectTransform, x, 83f);
            return label;
        }

        private static RectTransform Block(Transform parent, string name, float width, float height, Texture2D glow, out Image light)
        {
            RawImage image = Picture(parent, name, Texture2D.whiteTexture, width * Scale, height * Scale);
            RectTransform behind = Ui.Box(image.transform, "Glow", new Vector2(width + 11f, height + 11f) * Scale);
            light = behind.gameObject.AddComponent<Image>();
            light.sprite = Sprite.Create(glow, new Rect(0f, 0f, 64f, 64f), new Vector2(0.5f, 0.5f));
            light.sprite.hideFlags = HideFlags.HideAndDontSave;
            light.raycastTarget = false;
            return image.rectTransform;
        }

        private static float From(int x, int y, float size) => new Vector2(x + 0.5f - size / 2f, y + 0.5f - size / 2f).magnitude / (size / 2f);

        private static byte Fade(float strength)
        {
            strength = Mathf.Clamp01(strength);
            return (byte)(strength * strength * 255f);
        }

        // White, with the given strength for each pixel.
        private static Texture2D Paint(int w, int h, FilterMode filter, TextureWrapMode wrap, Func<int, int, byte> strength)
        {
            var texture = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = filter, wrapMode = wrap };
            var pixels = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    pixels[y * w + x] = new Color32(255, 255, 255, strength(x, y));
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }
    }
}
