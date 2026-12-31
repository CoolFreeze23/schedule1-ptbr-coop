using System;
using System.Collections.Generic;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace S1CoopTalk
{
    /// <summary>Shapes and building blocks shared by the mod's menus. Sizes are for a 1080-line screen.</summary>
    public static class Ui
    {
        public static readonly Color Dark = new Color(0.055f, 0.062f, 0.078f, 0.93f), Row = new Color(1f, 1f, 1f, 0.055f),
            Muted = new Color(0.78f, 0.78f, 0.8f), Ink = new Color(0.08f, 0.08f, 0.08f);

        private static readonly Dictionary<int, Sprite> Wedges = new Dictionary<int, Sprite>();
        private static Sprite _round;

        public const float WheelOuter = 262f, WheelInner = 104f;

        public static RectTransform Box(Transform parent, string name, Vector2 size, Color? color = null)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform r = go.AddComponent<RectTransform>();
            r.sizeDelta = size;
            if (color.HasValue)
            {
                Image img = go.AddComponent<Image>();
                img.sprite = Rounded();
                img.type = Image.Type.Sliced;
                img.pixelsPerUnitMultiplier = 1f;
                img.color = color.Value;
                img.raycastTarget = false;
            }
            return r;
        }

        /// <summary>Pins a box to one spot of its parent: (0,0) is bottom left, (1,1) top right.</summary>
        public static RectTransform At(this RectTransform r, float x, float y, float offsetX = 0f, float offsetY = 0f)
        {
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(x, y);
            r.anchoredPosition = new Vector2(offsetX, offsetY);
            return r;
        }

        public static RectTransform Fill(this RectTransform r, float left = 0f, float bottom = 0f, float right = 0f, float top = 0f)
        {
            r.anchorMin = Vector2.zero;
            r.anchorMax = Vector2.one;
            r.offsetMin = new Vector2(left, bottom);
            r.offsetMax = new Vector2(-right, -top);
            return r;
        }

        public static TextMeshProUGUI Label(Transform parent, float size, TextAlignmentOptions align = TextAlignmentOptions.Left, bool wrap = false)
        {
            var go = new GameObject("Text");
            go.transform.SetParent(parent, false);
            TextMeshProUGUI t = Feed.NewLabel(go, size);
            t.alignment = align;
            t.enableWordWrapping = wrap;
            t.overflowMode = TextOverflowModes.Ellipsis;
            return t;
        }

        public static void Set(TextMeshProUGUI label, string text)
        {
            if (label.text != text)
                label.text = text;
        }

        public static string Hex(Color c, string s) => $"<color=#{ColorUtility.ToHtmlStringRGB(c)}>{s}</color>";

        /// <summary>The same color, light enough for text on our dark boxes.</summary>
        public static Color Readable(Color c)
        {
            const float Enough = 0.62f;
            float light = 0.299f * c.r + 0.587f * c.g + 0.114f * c.b;
            return light >= Enough ? c : Color.Lerp(c, Color.white, (Enough - light) / (1f - light));
        }

        /// <summary>Another player's name in their color.</summary>
        public static string Name(string player) => $"<color={Team.HexOf(player)}><b>{Safe(player)}</b></color>";

        /// <summary>Text typed by a player must not restyle anything.</summary>
        public static string Safe(string typed) => (typed ?? "").Replace("<", "<noparse><</noparse>");

        public static Sprite Rounded()
        {
            if (_round != null)
                return _round;
            const int size = 32;
            const float radius = 11f;
            return _round = Draw(size, size, (x, y) =>
            {
                float dx = Mathf.Max(Mathf.Abs(x - size / 2f) - (size / 2f - radius), 0f), dy = Mathf.Max(Mathf.Abs(y - size / 2f) - (size / 2f - radius), 0f);
                return radius - Mathf.Sqrt(dx * dx + dy * dy);
            }, new Vector4(radius + 1f, radius + 1f, radius + 1f, radius + 1f));
        }

        /// <summary>One slice of the wheel, pointing up, for a wheel of that many slices.</summary>
        public static Sprite Wedge(int slices, out Vector2 size, out float pivotY)
        {
            const float gap = 3.5f, corner = 13f;
            float half = Mathf.PI / slices;
            float width = 2f * WheelOuter * (slices <= 2 ? 1f : Mathf.Sin(half)), bottom = slices <= 2 ? 0f : WheelInner * Mathf.Cos(half);
            size = new Vector2(width, WheelOuter - bottom);
            pivotY = -bottom / size.y;
            if (Wedges.TryGetValue(slices, out Sprite sprite) && sprite != null)
                return sprite;

            int w = Mathf.CeilToInt(size.x), h = Mathf.CeilToInt(size.y);
            sprite = Draw(w, h, (px, py) =>
            {
                float x = px - w / 2f, y = py + bottom, radius = Mathf.Sqrt(x * x + y * y), angle = Mathf.Abs(Mathf.Atan2(x, y));
                float across = Mathf.Max(radius - WheelOuter, WheelInner - radius) + corner;
                float along = (angle - half > Mathf.PI / 2f ? radius : Mathf.Sin(Mathf.Max(angle - half, -Mathf.PI / 2f)) * radius) + gap + corner;
                float outside = new Vector2(Mathf.Max(across, 0f), Mathf.Max(along, 0f)).magnitude + Mathf.Min(Mathf.Max(across, along), 0f);
                return corner - outside;
            }, Vector4.zero);
            Wedges[slices] = sprite;
            return sprite;
        }

        private static Sprite Draw(int w, int h, Func<float, float, float> inside, Vector4 border)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    pixels[y * w + x] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01(inside(x + 0.5f, y + 0.5f) + 0.5f) * 255f));
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            Sprite s = Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, border);
            s.hideFlags = HideFlags.HideAndDontSave;
            return s;
        }
    }
}
