using System.Collections.Generic;
using Il2CppScheduleOne;
using Il2CppScheduleOne.UI;
using Il2CppTMPro;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>The last changes, in a small box to the left of the slots of an open storage.</summary>
    internal static class ShelfStrip
    {
        // The gap leaves room for the game's own box about an item, which is wider than a slot.
        private const float MaxWidth = 390f, MinWidth = 190f, TooNarrow = 130f, Gap = 60f, LineHeight = 25f, Border = 14f, Head = 28f;

        private static readonly List<TextMeshProUGUI> Labels = new List<TextMeshProUGUI>();
        private static RectTransform _box;
        private static TextMeshProUGUI _title;

        public static void Hide()
        {
            if (_box != null && _box.gameObject.activeSelf)
                _box.gameObject.SetActive(false);
        }

        public static void Show(StorageMenu menu, List<ShelfLog.Change> changes)
        {
            if (changes.Count == 0 || !TryMeasureSlots(menu, out Rect slots))
            {
                Hide();
                return;
            }
            Build();
            _box.gameObject.SetActive(true);
            Ui.Set(_title, Text.Pick("Recent changes", "Últimas mudanças"));
            float width = Mathf.Max(MinWidth, _title.preferredWidth);
            int line = 0;
            for (int i = changes.Count - 1; i >= 0; i--)
            {
                ShelfLog.Change c = changes[i];
                if (!Registry.ItemExists(c.Item))
                    continue;
                if (line == Labels.Count)
                    Labels.Add(Ui.Label(_box, 17f));
                TextMeshProUGUI label = Labels[line];
                label.gameObject.SetActive(true);
                string who = ShelfLog.Doer(c);
                Ui.Set(label, $"{ShelfLog.What(c)} <color=#BDBDC2>· {(who.Length > 0 ? who + " · " : "")}{ShelfLog.When(c)}</color>");
                label.rectTransform.At(0f, 1f, Border, -Border - Head - line * LineHeight);
                width = Mathf.Max(width, label.preferredWidth);
                line++;
            }
            for (int i = line; i < Labels.Count; i++)
                Labels[i].gameObject.SetActive(false);
            if (line == 0)
            {
                Hide();
                return;
            }
            width = Mathf.Min(width + 4f, Mathf.Min(MaxWidth, slots.xMin - Gap - 2f * Border));
            if (width < TooNarrow)
            {
                Hide();
                return;
            }
            _title.rectTransform.sizeDelta = new Vector2(width, LineHeight);
            for (int i = 0; i < line; i++)
                Labels[i].rectTransform.sizeDelta = new Vector2(width, LineHeight);
            _box.sizeDelta = new Vector2(width + 2f * Border, Head + line * LineHeight + 2f * Border);
            _box.anchoredPosition = new Vector2(slots.xMin - Gap, slots.yMax);
        }

        private static bool TryMeasureSlots(StorageMenu menu, out Rect slots)
        {
            slots = default;
            bool any = false;
            foreach (ItemSlotUI slot in menu.SlotsUIs)
            {
                if (slot == null || !Beside.TryMeasure(slot.transform.TryCast<RectTransform>(), out Rect r))
                    continue;
                slots = any ? Rect.MinMaxRect(Mathf.Min(slots.xMin, r.xMin), Mathf.Min(slots.yMin, r.yMin), Mathf.Max(slots.xMax, r.xMax), Mathf.Max(slots.yMax, r.yMax)) : r;
                any = true;
            }
            return any;
        }

        private static void Build()
        {
            if (_box != null)
                return;
            Feed.Ensure();
            Labels.Clear();
            _box = Ui.Box(Feed.Root.transform, "Shelf changes", Vector2.zero, Ui.Dark);
            _box.anchorMin = _box.anchorMax = Vector2.zero;
            _box.pivot = Vector2.one;
            _title = Ui.Label(_box, 16f);
            _title.color = Ui.Muted;
            _title.rectTransform.At(0f, 1f, Border, -Border);
        }
    }
}
