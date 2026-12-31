using System;
using System.Collections.Generic;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace S1CoopTalk
{
    /// <summary>One picture as large as the screen allows, with a short list of choices next to it when there is something to choose.</summary>
    public static class Viewer
    {
        private const float MaxHeight = 880f, MaxWidth = 1240f, ListWidth = 620f, ListLeft = 40f, RowHeight = 50f;

        public sealed class Sheet
        {
            public Func<Texture> Picture;
            public Func<string> Title, Caption;
            /// <summary>Uses the text, the labels and the actions of a line, nothing else.</summary>
            public Func<List<Panel.Row>> Rows;
            /// <summary>Draws on top of the picture: (the box of the picture, the chosen line).</summary>
            public Action<RectTransform, int> Dress;
            /// <summary>False when there is nothing left to show.</summary>
            public Func<bool> Valid;
        }

        private static readonly List<(RectTransform root, Image back, TextMeshProUGUI text)> Lines = new List<(RectTransform, Image, TextMeshProUGUI)>();
        private static Sheet _sheet;
        private static Action _behind;
        private static GameObject _root;
        private static RectTransform _list, _box;
        private static RawImage _picture;
        private static TextMeshProUGUI _title, _caption, _wait;
        private static HintLine _hints;
        private static int _selected, _openedAt;
        private static float _backBy;

        public static bool IsOpen => _sheet != null;

        /// <summary>Opens over the game. The notebook makes room for it and comes back afterwards.</summary>
        public static void Open(Sheet sheet)
        {
            if (!Wheel.PlayerIsFree || Pong.IsOn || Panel.MustStopFirst())
                return;
            Action behind = Panel.IsOpen ? Panel.Pause() : null;
            Close();
            Wheel.Close();
            Build();
            _behind = behind;
            _sheet = sheet;
            _selected = 0;
            _backBy = 0f;
            _openedAt = Time.frameCount;
            _root.SetActive(true);
            _root.transform.SetAsLastSibling();
        }

        public static void Close()
        {
            if (_sheet == null)
                return;
            _sheet = null;
            foreach (Transform dressing in Dressing())
                UnityEngine.Object.Destroy(dressing.gameObject);
            if (_root != null)
                _root.SetActive(false);
        }

        private static void CloseAndReturn()
        {
            Action behind = _behind;
            Close();
            _behind = null;
            behind?.Invoke();
        }

        public static void Reset()
        {
            _behind = null;
            Close();
        }

        public static void Tick()
        {
            if (_sheet == null)
                return;
            // The game's text screen lies below this one, and gives control back a moment after it closed.
            if (Keys.Typing || !Wheel.PlayerIsFree && Time.unscaledTime < _backBy)
            {
                if (Keys.Typing)
                    _backBy = Time.unscaledTime + 1.5f;
                _root.SetActive(false);
                _openedAt = Time.frameCount;
                return;
            }
            if (!Wheel.PlayerIsFree || Wheel.IsOpen || Panel.IsOpen || Me.InTrouble || _sheet.Valid != null && !_sheet.Valid())
            {
                Reset();
                return;
            }
            Block.Want(Block.Hands);
            Block.Want(Block.Legs);
            if (!_root.activeSelf)
                _root.SetActive(true);

            List<Panel.Row> rows = _sheet.Rows?.Invoke() ?? new List<Panel.Row>();
            _selected = Mathf.Clamp(_selected, 0, Mathf.Max(0, rows.Count - 1));
            Draw(rows);

            // The press that opened this must not choose something in it.
            if (Time.frameCount <= _openedAt + 1)
                return;
            int step = rows.Count > 0 ? Keys.Step() : 0;
            if (step != 0)
            {
                _selected = Mathf.Clamp(_selected + step, 0, rows.Count - 1);
                return;
            }
            if (Keys.Back)
            {
                CloseAndReturn();
                return;
            }
            if (rows.Count == 0)
            {
                if (Keys.Confirm)
                    CloseAndReturn();
                return;
            }
            Panel.Row row = rows[_selected];
            (Keys.Confirm ? row.Confirm : Keys.Second ? row.Second : Keys.Third ? row.Third : null)?.Invoke();
        }

        private static void Draw(List<Panel.Row> rows)
        {
            bool list = rows.Count > 0;
            Texture picture = _sheet.Picture();
            _box.gameObject.SetActive(picture != null);
            _wait.gameObject.SetActive(picture == null);
            _wait.rectTransform.anchoredPosition = new Vector2(list ? -330f : 0f, 0f);
            if (picture != null)
            {
                float scale = Mathf.Min(MaxHeight / picture.height, (list ? 700f : MaxWidth) / picture.width);
                var size = new Vector2(picture.width, picture.height) * scale;
                _picture.texture = picture;
                _box.sizeDelta = size + new Vector2(12f, 12f);
                _box.anchoredPosition = new Vector2(list ? -size.x / 2f - 10f : 0f, 22f);
                _sheet.Dress?.Invoke(_picture.rectTransform, _selected);
            }

            _list.gameObject.SetActive(list);
            if (list)
            {
                Ui.Set(_title, _sheet.Title?.Invoke() ?? "");
                for (int i = 0; i < Mathf.Max(rows.Count, Lines.Count); i++)
                {
                    if (i >= Lines.Count)
                    {
                        RectTransform line = Ui.Box(_list, "Line", new Vector2(ListWidth, RowHeight - 6f), Ui.Row);
                        TextMeshProUGUI text = Ui.Label(line, 21f, TextAlignmentOptions.MidlineLeft);
                        text.rectTransform.Fill(18f, 0f, 14f, 0f);
                        text.enableAutoSizing = true;
                        text.fontSizeMax = 21f;
                        text.fontSizeMin = 14f;
                        Lines.Add((line, line.GetComponent<Image>(), text));
                    }
                    bool used = i < rows.Count;
                    Lines[i].root.gameObject.SetActive(used);
                    if (!used)
                        continue;
                    Lines[i].root.At(0f, 1f, 0f, -86f - i * RowHeight);
                    Color mine = Team.ColorOf(Net.LocalName);
                    Lines[i].back.color = i == _selected ? new Color(mine.r, mine.g, mine.b, 0.32f) : Ui.Row;
                    Ui.Set(Lines[i].text, rows[i].Text);
                }
            }
            string caption = list ? "" : _sheet.Caption?.Invoke() ?? "";
            Ui.Set(_caption, caption);

            var hints = new List<Hint>();
            if (list)
            {
                Panel.Row row = rows[_selected];
                if (row.Confirm != null)
                    hints.Add(new Hint(Keys.ConfirmPath, row.ConfirmLabel));
                if (row.Second != null)
                    hints.Add(new Hint(Keys.SecondPath, row.SecondLabel));
                if (row.Third != null)
                    hints.Add(new Hint(Keys.ThirdPath, row.ThirdLabel));
            }
            hints.Add(new Hint(Keys.BackPath, Text.Pick("close", "fechar")));
            _hints.Set(hints.ToArray());
        }

        private static List<Transform> Dressing()
        {
            var found = new List<Transform>();
            if (_picture != null)
                for (int i = 0; i < _picture.transform.childCount; i++)
                    found.Add(_picture.transform.GetChild(i));
            return found;
        }

        private static void Build()
        {
            if (_root != null)
                return;
            Feed.Ensure();
            Lines.Clear();
            RectTransform root = Ui.Box(Feed.Root.transform, "Viewer", Vector2.zero).Fill();
            _root = root.gameObject;
            Image dim = _root.AddComponent<Image>();
            dim.color = new Color(0.02f, 0.022f, 0.03f, 0.9f);
            dim.raycastTarget = false;

            _box = Ui.Box(root, "Edge", Vector2.zero);
            Image edge = _box.gameObject.AddComponent<Image>();
            edge.color = new Color(0.93f, 0.92f, 0.89f);
            edge.raycastTarget = false;
            _picture = Press.Picture(_box, null, 0f, 0f);
            _picture.rectTransform.Fill(6f, 6f, 6f, 6f);
            _wait = Ui.Label(root, 22f, TextAlignmentOptions.Center);
            _wait.color = Ui.Muted;
            _wait.rectTransform.sizeDelta = new Vector2(500f, 60f);
            _wait.text = "…";

            _list = Ui.Box(root, "List", new Vector2(ListWidth, 760f));
            _list.pivot = new Vector2(0f, 0.5f);
            _list.anchoredPosition = new Vector2(ListLeft, 22f);
            _title = Ui.Label(_list, 28f, TextAlignmentOptions.BottomLeft, true);
            _title.rectTransform.sizeDelta = new Vector2(ListWidth, 76f);
            _title.rectTransform.At(0f, 1f, 2f, 0f);

            _caption = Ui.Label(root, 22f, TextAlignmentOptions.Center);
            _caption.rectTransform.sizeDelta = new Vector2(MaxWidth, 34f);
            _caption.rectTransform.At(0.5f, 0f, 0f, 56f);
            _hints = new HintLine(root, 19f, true, 40f);
            _hints.Root.At(0.5f, 0f, 0f, 18f);
            _root.SetActive(false);
        }
    }

    /// <summary>A picture on a white card that slides in at the right edge for a few seconds and never needs an answer.</summary>
    public static class Glance
    {
        private const float Side = 340f, Slide = 0.35f, Hidden = 460f;

        private static GameObject _root;
        private static RectTransform _card;
        private static RawImage _picture;
        private static TextMeshProUGUI _caption;
        private static float _from, _until;

        public static bool IsOpen => _root != null && _root.activeSelf;

        public static void Show(Texture picture, string caption, float seconds = 7f)
        {
            if (picture == null)
                return;
            Build();
            float scale = Side / Mathf.Max(picture.width, picture.height);
            float w = picture.width * scale, h = picture.height * scale;
            _picture.texture = picture;
            _picture.rectTransform.sizeDelta = new Vector2(w, h);
            _card.sizeDelta = new Vector2(w + 28f, h + 74f);
            _caption.text = caption;
            _caption.ByHand();
            _from = Time.unscaledTime;
            _until = _from + seconds;
            _root.SetActive(true);
            _root.transform.SetAsLastSibling();
            Move(Hidden);
        }

        public static void Hide()
        {
            if (_root != null)
                _root.SetActive(false);
        }

        public static void Tick()
        {
            if (!IsOpen)
                return;
            float now = Time.unscaledTime;
            // The album may have dropped the picture in the meantime.
            if (now >= _until || _picture.texture == null)
            {
                Hide();
                return;
            }
            float away = Mathf.Max(1f - (now - _from) / Slide, 1f - (_until - now) / Slide, 0f);
            Move(away * away * Hidden);
        }

        private static void Move(float away) => _card.anchoredPosition = new Vector2(-36f + away, 150f);

        private static void Build()
        {
            if (_root != null)
                return;
            Feed.Ensure();
            RectTransform root = Ui.Box(Feed.Root.transform, "Glance", Vector2.zero).Fill();
            _root = root.gameObject;
            _card = Press.Bar(root, Side, Side, new Color(0.96f, 0.95f, 0.92f)).At(1f, 0f);
            _card.localRotation = Quaternion.Euler(0f, 0f, 2.2f);
            _picture = Press.Picture(_card, null, Side, Side);
            _picture.rectTransform.At(0.5f, 1f, 0f, -14f);
            _caption = Ui.Label(_card, 30f, TextAlignmentOptions.Center);
            _caption.color = new Color(0.13f, 0.15f, 0.28f);
            _caption.enableAutoSizing = true;
            _caption.fontSizeMin = 14f;
            _caption.fontSizeMax = 32f;
            _caption.rectTransform.anchorMin = Vector2.zero;
            _caption.rectTransform.anchorMax = new Vector2(1f, 0f);
            _caption.rectTransform.offsetMin = new Vector2(14f, 6f);
            _caption.rectTransform.offsetMax = new Vector2(-14f, 58f);
            _root.SetActive(false);
        }
    }
}
