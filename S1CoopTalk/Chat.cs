using System;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace S1CoopTalk
{
    /// <summary>Text chat and its commands.</summary>
    public static class Chat
    {
        private const int MaxLength = 200;

        /// <summary>Raised for every line of the text chat: (who, what).</summary>
        public static event Action<string, string> Said;

        private static GameObject _box;
        private static TMP_InputField _input;
        private static bool _closeNextFrame;

        private static readonly string[] Exits = { "PrimaryExit", "SecondaryExit", "UIBack", "TogglePause" };

        public static bool IsOpen => _box != null && _box.activeSelf;

        public static void Tick()
        {
            if (_closeNextFrame)
            {
                _closeNextFrame = false;
                Close();
            }

            if (!IsOpen)
                return;
            // Esc closes only the box. The game would open its pause menu with the same press.
            Block.Want(Exits);

            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null && kb.escapeKey.wasPressedThisFrame)
            {
                Close();
                return;
            }
            if (kb != null && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame))
            {
                string message = _input.text.Trim();
                _closeNextFrame = true;
                if (message.Length > 0)
                    Submit(message);
            }
        }

        // ---- Input box ----

        public static void Toggle()
        {
            Build();
            if (IsOpen)
            {
                Close();
                return;
            }
            _box.SetActive(true);
            _input.text = "";
            _input.ActivateInputField();
            if (EventSystem.current != null)
                EventSystem.current.SetSelectedGameObject(_input.gameObject);
        }

        /// <summary>The box outlives the scene, and nothing reads Esc and Enter for it in the menu.</summary>
        public static void Reset()
        {
            _closeNextFrame = false;
            if (IsOpen)
                Close();
        }

        private static void Close()
        {
            if (_box != null)
                _box.SetActive(false);
            if (EventSystem.current != null)
                EventSystem.current.SetSelectedGameObject(null);
        }

        private static void Build()
        {
            if (_box != null)
                return;
            Feed.Ensure();

            _box = new GameObject("S1 Chat Input");
            _box.transform.SetParent(Feed.Root.transform, false);
            RectTransform r = _box.AddComponent<RectTransform>();
            r.anchorMin = r.anchorMax = Vector2.zero;
            r.pivot = Vector2.zero;
            r.anchoredPosition = new Vector2(24f, 128f);
            r.sizeDelta = new Vector2(470f, 34f);
            Image bg = _box.AddComponent<Image>();
            bg.color = new Color(0f, 0f, 0f, 0.82f);

            var area = new GameObject("Text Area");
            area.transform.SetParent(_box.transform, false);
            RectTransform ar = area.AddComponent<RectTransform>();
            ar.anchorMin = Vector2.zero;
            ar.anchorMax = Vector2.one;
            ar.offsetMin = new Vector2(10f, 4f);
            ar.offsetMax = new Vector2(-10f, -4f);
            area.AddComponent<RectMask2D>();

            var textGo = new GameObject("Text");
            textGo.transform.SetParent(area.transform, false);
            TextMeshProUGUI text = Feed.NewLabel(textGo, 18f);
            text.enableWordWrapping = false;
            RectTransform tr = textGo.GetComponent<RectTransform>();
            tr.anchorMin = Vector2.zero;
            tr.anchorMax = Vector2.one;
            tr.offsetMin = tr.offsetMax = Vector2.zero;

            var placeholderGo = new GameObject("Placeholder");
            placeholderGo.transform.SetParent(area.transform, false);
            TextMeshProUGUI placeholder = Feed.NewLabel(placeholderGo, 18f);
            placeholder.color = new Color(1f, 1f, 1f, 0.45f);
            placeholder.enableWordWrapping = false;
            placeholder.text = Text.Ui("chat_hint");
            RectTransform pr = placeholderGo.GetComponent<RectTransform>();
            pr.anchorMin = Vector2.zero;
            pr.anchorMax = Vector2.one;
            pr.offsetMin = pr.offsetMax = Vector2.zero;

            _input = _box.AddComponent<TMP_InputField>();
            _input.textViewport = ar;
            _input.textComponent = text;
            _input.placeholder = placeholder;
            _input.characterLimit = MaxLength;
            _input.lineType = TMP_InputField.LineType.SingleLine;
            _box.SetActive(false);
        }

        public static void Submit(string message)
        {
            string[] words = message.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string first = words[0].ToLowerInvariant();
            if (first == "/grana" || first == "/cash" || first == "/dar" || first == "/give")
            {
                Give.CashCommand(words);
                return;
            }

            if (first == "/sync")
            {
                Sync.RequestNow();
                return;
            }

            Net.Send(Net.ChatLine, Net.LocalName, "", "", message);
            if (!Mod.Echo.Value)
                ShowChat(Net.LocalName, message);
        }

        public static void ShowChat(string who, string message)
        {
            // Player text is not rich text: a typed tag must not restyle the feed.
            string safe = message.Replace("<", "<noparse><</noparse>");
            Feed.Speech(who, safe, Team.HexOf(who));
            Parts.Raise(Said, who, message);
        }
    }
}
