using Il2CppScheduleOne.Map;
using Il2CppScheduleOne.Quests;
using Il2CppScheduleOne.UI;
using Il2CppScheduleOne.UI.Compass;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace S1CoopTalk
{
    /// <summary>
    /// What one deal looks like on this screen: the owner's color and letter on its HUD line, journal row, map marker
    /// and compass marker, with the partner's deals faded or left out. The game's own state of the deal is never
    /// touched, because it is saved.
    /// </summary>
    public sealed class DealBadges
    {
        private const float Faded = 0.45f;

        /// <summary>One round badge. The game throws some of its pieces away and builds new ones, so every round looks again.</summary>
        private sealed class Badge
        {
            private RectTransform _root;
            private Image _back;
            private TextMeshProUGUI _letter;

            public void Draw(Transform on, string owner, float size, Vector2 anchor, Vector2 at)
            {
                bool wanted = on != null && owner.Length > 0;
                if (_root != null && (!wanted || _root.parent != on))
                {
                    Object.Destroy(_root.gameObject);
                    _root = null;
                }
                if (!wanted)
                    return;
                if (_root == null)
                {
                    _root = Team.NewIcon(on, Color.white, "", size, out _back, out _letter);
                    _root.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
                    _root.anchorMin = _root.anchorMax = anchor;
                }
                _root.anchoredPosition = at;
                _back.color = Team.ColorOf(owner);
                Ui.Set(_letter, Team.LetterOf(owner));
            }

            public bool Is(Transform t) => _root != null && _root == t;
        }

        private readonly Badge _line = new Badge(), _row = new Badge(), _map = new Badge(), _compass = new Badge();
        private bool _faded, _hidden;

        /// <summary>Called a few times a second. An empty owner, not faded and not hidden is how the game made it.</summary>
        public void Draw(Contract deal, string owner, bool faded, bool hidden)
        {
            if (deal == null)
                return;
            QuestEntry entry = deal.Entries.Count > 0 ? deal.Entries[0] : null;
            POI poi = entry != null ? entry.PoI : null;
            Transform marker = poi != null ? poi.UI : null;
            CompassManager.Element element = entry != null ? entry.compassElement : null;
            Transform needle = element != null ? element.Rect : null;

            DrawLine(deal.hudUI, owner);
            _row.Draw(deal.journalEntry, owner, 22f, new Vector2(1f, 0.5f), new Vector2(-97f, 0f));
            _map.Draw(marker, owner, 20f, Vector2.one, new Vector2(-2f, -2f));
            _compass.Draw(needle, owner, 13f, new Vector2(0.5f, 0.5f), new Vector2(17f, 6f));

            if (faded || _faded)
                Fade(deal.hudUI, poi, needle, faded);
            _faded = faded;
            if (hidden)
                TakeOff(deal, entry);
            else if (_hidden)
                PutBack(deal, entry);
            _hidden = hidden;
        }

        // Right behind the title, which can be long and gets a new text every minute.
        private void DrawLine(QuestHUDUI line, string owner)
        {
            RectTransform title = line != null && line.MainLabel != null ? line.MainLabel.rectTransform : null;
            float room = title != null ? title.rect.width : 0f;
            if (room <= 0f)
            {
                _line.Draw(null, "", 0f, Vector2.zero, Vector2.zero);
                return;
            }
            float left = title.anchoredPosition.x - title.pivot.x * room, top = title.anchoredPosition.y + (1f - title.pivot.y) * title.rect.height;
            _line.Draw(line.transform, owner, 16f, new Vector2(0f, 1f), new Vector2(left + Mathf.Min(line.MainLabel.preferredWidth, room) + 13f, top - 9.5f));
        }

        private void Fade(QuestHUDUI line, POI poi, Transform needle, bool faded)
        {
            float alpha = faded ? Faded : 1f;
            if (line != null)
            {
                // The line itself fades in and out by the game's hand.
                SetAlpha(line.MainLabel != null ? line.MainLabel.transform : null, alpha);
                SetAlpha(line.EntryContainer, alpha);
            }
            SetAlpha(poi != null ? poi.IconContainer : null, alpha);
            if (needle != null)
                for (int i = 0; i < needle.childCount; i++)
                    if (!_compass.Is(needle.GetChild(i)))
                        SetAlpha(needle.GetChild(i), alpha);
        }

        private static void SetAlpha(Transform t, float alpha)
        {
            if (t == null)
                return;
            CanvasGroup group = t.GetComponent<CanvasGroup>();
            if (group == null)
                group = t.gameObject.AddComponent<CanvasGroup>();
            group.alpha = alpha;
        }

        // The game shows them again whenever something about the deal changes. The next round takes them off again.
        private static void TakeOff(Contract deal, QuestEntry entry)
        {
            if (deal.hudUI != null && deal.hudUI.gameObject.activeSelf)
                deal.hudUI.gameObject.SetActive(false);
            if (entry == null)
                return;
            if (entry.PoI != null && entry.PoI.gameObject.activeSelf)
                entry.PoI.gameObject.SetActive(false);
            if (entry.compassElement != null && entry.compassElement.Visible)
                entry.compassElement.Visible = false;
        }

        private static void PutBack(Contract deal, QuestEntry entry)
        {
            if (deal.hudUI != null)
                deal.hudUI.gameObject.SetActive(deal.IsTracked && deal.State == EQuestState.Active);
            if (entry == null)
                return;
            if (entry.PoI != null)
                entry.PoI.gameObject.SetActive(entry.ShouldShowPoI());
            if (entry.compassElement != null)
                entry.UpdateCompassElement();
        }
    }
}
