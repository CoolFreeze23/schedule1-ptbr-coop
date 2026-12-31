using System;
using System.Collections.Generic;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.UI.Input;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace S1CoopTalk
{
    /// <summary>A button with a few words around it, for example "hold", G, "not now".</summary>
    public readonly struct Hint
    {
        public readonly string Before, Button, After;

        /// <param name="button">A control path like the ones in Keys. Two paths with | between them show both buttons.</param>
        public Hint(string button, string after, string before = "")
        {
            Button = button;
            After = after;
            Before = before;
        }
    }

    /// <summary>One line of hints, drawn with the key caps and controller buttons the game itself shows.</summary>
    public sealed class HintLine
    {
        private const float IconSize = 32f, Space = 9f;

        private readonly List<TextMeshProUGUI> _texts = new List<TextMeshProUGUI>();
        private readonly List<(Image icon, TextMeshProUGUI cap)> _icons = new List<(Image, TextMeshProUGUI)>();
        private readonly float _size, _gap;
        private readonly bool _centered;
        private string _drawn;
        private int _usedTexts, _usedIcons;
        private float _x;

        public readonly RectTransform Root;

        /// <summary>The line sits at its anchor and grows to the right, or to both sides when centered.</summary>
        public HintLine(Transform parent, float size, bool centered, float gap = 30f)
        {
            Root = Ui.Box(parent, "Hints", new Vector2(0f, IconSize));
            _size = size;
            _gap = gap;
            _centered = centered;
        }

        public float Width { get; private set; }

        /// <summary>Call it while the line is visible: hidden text has no size yet. Calling it every frame is fine.</summary>
        public void Set(params Hint[] hints)
        {
            string key = string.Join("\n", Array.ConvertAll(hints, h => $"{h.Before}\t{h.Button}\t{h.After}"));
            if (key == _drawn || !Root.gameObject.activeInHierarchy)
                return;
            _drawn = key;
            _usedTexts = _usedIcons = 0;
            _x = 0f;
            for (int i = 0; i < hints.Length; i++)
            {
                if (i > 0)
                    _x += _gap;
                if (!string.IsNullOrEmpty(hints[i].Before))
                    Word(hints[i].Before);
                foreach (string path in hints[i].Button.Split('|'))
                    Icon(path);
                if (!string.IsNullOrEmpty(hints[i].After))
                    Word(hints[i].After);
            }
            for (int i = _usedTexts; i < _texts.Count; i++)
                _texts[i].gameObject.SetActive(false);
            for (int i = _usedIcons; i < _icons.Count; i++)
                _icons[i].icon.gameObject.SetActive(false);
            Width = Mathf.Max(0f, _x - Space);
            if (_centered)
                foreach (Transform child in Children())
                    child.Cast<RectTransform>().anchoredPosition -= new Vector2(Width / 2f, 0f);
        }

        private IEnumerable<Transform> Children()
        {
            for (int i = 0; i < _usedTexts; i++)
                yield return _texts[i].transform;
            for (int i = 0; i < _usedIcons; i++)
                yield return _icons[i].icon.transform;
        }

        private void Place(RectTransform r, float width)
        {
            r.anchorMin = r.anchorMax = new Vector2(_centered ? 0.5f : 0f, 0.5f);
            r.pivot = new Vector2(0f, 0.5f);
            r.anchoredPosition = new Vector2(_x, 0f);
            r.sizeDelta = new Vector2(width, IconSize);
            _x += width + Space;
        }

        private void Word(string text)
        {
            if (_usedTexts == _texts.Count)
                _texts.Add(Ui.Label(Root, _size));
            TextMeshProUGUI label = _texts[_usedTexts++];
            label.gameObject.SetActive(true);
            label.text = text;
            Place(label.rectTransform, Mathf.Ceil(label.GetPreferredValues(text).x) + 2f);
        }

        private void Icon(string path)
        {
            if (_usedIcons == _icons.Count)
            {
                Image image = Ui.Box(Root, "Button", new Vector2(IconSize, IconSize), Color.white).GetComponent<Image>();
                TextMeshProUGUI text = Ui.Label(image.transform, 17f, TextAlignmentOptions.Center);
                text.rectTransform.Fill();
                text.fontStyle = FontStyles.Bold;
                _icons.Add((image, text));
            }
            (Image icon, TextMeshProUGUI cap) = _icons[_usedIcons++];
            icon.gameObject.SetActive(true);
            Sprite picture = Pictures.Find(path);
            cap.gameObject.SetActive(picture == null);
            if (picture != null)
            {
                icon.sprite = picture;
                icon.type = Image.Type.Simple;
                icon.color = Color.white;
                // The two small middle buttons fill only half of their picture.
                float side = path.EndsWith("/select") || path.EndsWith("/start") ? IconSize * 1.4f : IconSize;
                Place(icon.rectTransform, side);
                icon.rectTransform.sizeDelta = new Vector2(side, side);
                return;
            }
            string name = Pictures.NameOf(path);
            icon.sprite = Pictures.KeyCap ?? Ui.Rounded();
            icon.type = Image.Type.Sliced;
            icon.pixelsPerUnitMultiplier = Pictures.KeyCap != null ? 4f : 1f;
            icon.color = new Color(0.22f, 0.22f, 0.22f);
            cap.text = name;
            Place(icon.rectTransform, Mathf.Max(IconSize, Mathf.Ceil(cap.GetPreferredValues(name).x) + 18f));
        }
    }

    /// <summary>The game's pictures for controller buttons and its blank key cap.</summary>
    public static class Pictures
    {
        private const string PadSheet = "Input_SteamDeck_Spritesheet", KeyMark = "<Keyboard>/";

        // On the game's sheet but not in its table: the two small buttons in the middle and the left stick pressed in.
        private static readonly Dictionary<string, Rect> Extra = new Dictionary<string, Rect>
        {
            ["<Gamepad>/select"] = new Rect(768f, 384f, 64f, 64f),
            ["<Gamepad>/start"] = new Rect(0f, 384f, 64f, 64f),
            ["<Gamepad>/leftStickPress"] = new Rect(128f, 192f, 64f, 64f),
        };

        private static readonly Dictionary<string, Sprite> Known = new Dictionary<string, Sprite>();
        private static Sprite _keyCap;

        public static Sprite KeyCap
        {
            get
            {
                Load();
                return _keyCap;
            }
        }

        public static Sprite Find(string path)
        {
            Load();
            return Known.TryGetValue(path, out Sprite s) && s != null ? s : null;
        }

        /// <summary>What to write on the key when there is no picture.</summary>
        public static string NameOf(string path)
        {
            string name = path.Substring(path.IndexOf('/') + 1);
            switch (name.ToLowerInvariant())
            {
                case "escape": return "Esc";
                case "enter": return "Enter";
                case "space": return Text.Pick("Space", "Espaço");
                case "leftbutton": return Text.Pick("Click", "Clique");
                default: return name.Length == 1 ? name.ToUpperInvariant() : char.ToUpperInvariant(name[0]) + name.Substring(1);
            }
        }

        private static void Load()
        {
            if (_keyCap != null)
                return;
            Known.Clear();
            InputPromptsManager prompts = Singleton<InputPromptsManager>.Instance;
            if (prompts == null || prompts._bindingDataList == null)
                return;
            Texture2D sheet = null;
            foreach (InputPromptsBindingData b in prompts._bindingDataList)
            {
                if (b == null || b.Sprite == null || !prompts.HasCorrectPlatformType(b.PlatformType))
                    continue;
                if (b.ControlPath.StartsWith(KeyMark))
                    _keyCap ??= b.Sprite;
                else
                    Known[b.ControlPath] = b.Sprite;
                if (b.Sprite.texture != null && b.Sprite.texture.name == PadSheet)
                    sheet = b.Sprite.texture;
            }
            if (sheet == null)
                return;
            foreach (KeyValuePair<string, Rect> e in Extra)
                if (e.Value.xMax <= sheet.width && e.Value.yMax <= sheet.height)
                {
                    Sprite s = Sprite.Create(sheet, e.Value, new Vector2(0.5f, 0.5f), 100f);
                    s.hideFlags = HideFlags.HideAndDontSave;
                    Known[e.Key] = s;
                }
        }
    }
}
