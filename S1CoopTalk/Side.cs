using System.Collections.Generic;
using Il2CppTMPro;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// Short lines under the partner panel at the right edge, for things worth keeping in view for a while. When there are
    /// too many, the ones with the highest order wait until there is room again.
    /// </summary>
    public static class Side
    {
        private const int MaxLines = 6;

        private sealed class Note
        {
            public int Order;
            public string Text;
            public TextMeshProUGUI Label;
        }

        private static readonly Dictionary<string, Note> Notes = new Dictionary<string, Note>();
        private static bool _changed;

        public static bool Any => Notes.Count > 0;

        /// <summary>Shows or replaces the note with this key. No text takes it away.</summary>
        public static void Set(string key, int order, string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                Remove(key);
                return;
            }
            if (!Notes.TryGetValue(key, out Note n))
                Notes[key] = n = new Note();
            if (n.Text == text && n.Order == order)
                return;
            n.Text = text;
            n.Order = order;
            _changed = true;
        }

        public static void Remove(string key)
        {
            if (!Notes.TryGetValue(key, out Note n))
                return;
            Notes.Remove(key);
            _changed = true;
            if (n.Label != null)
                Object.Destroy(n.Label.gameObject);
        }

        public static void Reset()
        {
            foreach (string key in new List<string>(Notes.Keys))
                Remove(key);
        }

        /// <summary>Called by the panel while it draws itself.</summary>
        public static void Draw(Transform panel)
        {
            if (!_changed && !Missing())
                return;
            _changed = false;
            var sorted = new List<Note>(Notes.Values);
            sorted.Sort((a, b) => a.Order.CompareTo(b.Order));
            for (int i = 0; i < sorted.Count; i++)
            {
                Note n = sorted[i];
                if (n.Label == null)
                    n.Label = Ui.Label(panel, 16f, TextAlignmentOptions.TopLeft, true);
                n.Label.overflowMode = TextOverflowModes.Overflow;
                Ui.Set(n.Label, n.Text);
                n.Label.gameObject.SetActive(i < MaxLines);
                n.Label.transform.SetAsLastSibling();
            }
        }

        private static bool Missing()
        {
            foreach (Note n in Notes.Values)
                if (n.Label == null)
                    return true;
            return false;
        }
    }
}
