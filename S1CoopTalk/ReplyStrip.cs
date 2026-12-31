using Il2CppScheduleOne.Messaging;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace S1CoopTalk
{
    /// <summary>One small line above the replies of the open conversation, and the fading of those replies.</summary>
    internal static class ReplyStrip
    {
        private const float Height = 56f, Gap = 6f, Icon = 34f, Faded = 0.45f;
        private static readonly Color Calm = new Color(0.9f, 0.92f, 0.95f), Question = new Color(1f, 0.85f, 0.5f), Letters = new Color(0.2f, 0.2f, 0.2f);

        private static MSGConversation _on;
        private static RectTransform _root;
        private static Image _back, _icon;
        private static TextMeshProUGUI _text, _letter;

        public static void Reset()
        {
            _on = null;
            _root = null;
        }

        /// <param name="text">Empty for no line.</param>
        public static void Show(MSGConversation c, string who, string text, bool question, bool faded)
        {
            if (c.container == null || c.scrollRectContainer == null || c.responseContainer == null)
                return;
            if (_on != null && _on.ConversationId != c.ConversationId)
                Hide();
            _on = c;
            Fade(c, faded);
            if (text.Length == 0)
            {
                TakeAway(c);
                return;
            }
            if (_root == null)
                Build(c.container);
            float below = Below(c);
            _root.offsetMin = new Vector2(20f, below + Gap);
            _root.offsetMax = new Vector2(-20f, below + Gap + Height);
            _back.color = question ? Question : Calm;
            _icon.color = Team.ColorOf(who);
            Ui.Set(_letter, Team.LetterOf(who));
            Ui.Set(_text, text);
            MakeRoom(c, below + Height + 2f * Gap);
        }

        public static void Hide()
        {
            if (_on == null)
                return;
            if (_on.container != null && _on.scrollRectContainer != null && _on.responseContainer != null)
            {
                Fade(_on, false);
                TakeAway(_on);
            }
            _on = null;
        }

        private static void TakeAway(MSGConversation c)
        {
            if (_root == null)
                return;
            Object.Destroy(_root.gameObject);
            _root = null;
            MakeRoom(c, Below(c));
        }

        private static void Build(RectTransform page)
        {
            _root = Ui.Box(page, "S1 Reply Line", Vector2.zero, Calm);
            _root.anchorMin = Vector2.zero;
            _root.anchorMax = new Vector2(1f, 0f);
            _back = _root.GetComponent<Image>();
            Team.NewIcon(_root, Color.white, "", Icon, out _icon, out _letter).At(0f, 0.5f, 12f);
            _text = Ui.Label(_root, 24f, TextAlignmentOptions.Left, true);
            _text.rectTransform.Fill(Icon + 24f, 2f, 12f, 2f);
            _text.color = Letters;
            _text.fontSizeMin = 14f;
            _text.fontSizeMax = 24f;
            _text.enableAutoSizing = true;
        }

        // How much of the page the game itself gives to the replies.
        private static float Below(MSGConversation c) => c.responseContainer.gameObject.activeSelf ? c.responseContainer.sizeDelta.y : 0f;

        // The game sets this edge whenever replies come or go, so it is compared every time.
        private static void MakeRoom(MSGConversation c, float bottom)
        {
            RectTransform messages = c.scrollRectContainer;
            if (Mathf.Abs(messages.offsetMin.y - bottom) < 0.5f)
                return;
            ScrollRect scroll = c.scrollRect;
            bool atEnd = scroll != null && scroll.content != null && scroll.content.rect.height > messages.rect.height && scroll.verticalNormalizedPosition < 0.02f;
            messages.offsetMin = new Vector2(messages.offsetMin.x, bottom);
            if (atEnd)
                scroll.verticalNormalizedPosition = 0f;
        }

        // The game never replaces the box around the replies, only what is in it.
        private static void Fade(MSGConversation c, bool faded)
        {
            CanvasGroup group = c.responseContainer.GetComponent<CanvasGroup>();
            if (group == null && !faded)
                return;
            if (group == null)
                group = c.responseContainer.gameObject.AddComponent<CanvasGroup>();
            group.alpha = faded ? Faded : 1f;
        }
    }
}
