using System;
using System.Collections.Generic;
using Il2CppScheduleOne.Vehicles;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace S1CoopTalk
{
    /// <summary>
    /// The mod's full-size screen: tabs on top, a list that works with keyboard, mouse wheel or controller, and a picture
    /// or longer text next to it when the chosen line has one.
    /// </summary>
    public static class Panel
    {
        private const float RowHeight = 46f, TallRow = 62f, ListWidth = 780f, SideWidth = 520f, Height = 690f, EdgeRoom = 285f, SmallestWide = 1100f, RefreshSeconds = 0.4f, StandingStill = 3f;

        public sealed class Row
        {
            /// <summary>Tells the same line apart after a refresh, so the selection stays where it was.</summary>
            public string Key;
            public string Text, Detail, Right;
            public Color? Dot;
            public string DotLetter;
            public Sprite Icon;
            public bool Heading;
            public string ConfirmLabel, SecondLabel, ThirdLabel;
            public Action Confirm, Second, Third;
            public Func<Texture> Picture;
            public Func<string> Side;
        }

        public sealed class Tab
        {
            public string Name;
            public Func<string> Title;
            public Func<List<Row>> Rows;
            /// <summary>Shown when there are no lines.</summary>
            public Func<string> Empty;
            /// <summary>One line under the tabs.</summary>
            public Func<string> Note;
            /// <summary>What the button for leaving is called when it does not simply close the screen.</summary>
            public Func<string> Back;
        }

        private sealed class Line
        {
            public RectTransform Root;
            public Image Back, Icon, Dot;
            public TextMeshProUGUI Text, Right, Letter;
        }

        private static readonly List<Line> Lines = new List<Line>();
        private static readonly List<TextMeshProUGUI> TabLabels = new List<TextMeshProUGUI>();
        private static List<Tab> _tabs;
        private static List<Row> _rows = new List<Row>();
        private static int _tab, _selected, _first, _openedFrame;
        private static string _selectedKey;
        private static float _nextRefresh;
        private static GameObject _root;
        private static RectTransform _box, _main, _list, _side, _underline, _tabBar;
        private static TextMeshProUGUI _note, _empty, _sideText, _more;
        private static HintLine _hints;
        private static RawImage _picture;

        public static bool IsOpen => _tabs != null;
        public static string OpenTab => _tabs != null ? _tabs[_tab].Name : "";

        public static void Open(List<Tab> tabs, string start = null)
        {
            if (tabs == null || tabs.Count == 0 || !Wheel.PlayerIsFree || MustStopFirst())
                return;
            Wheel.Close();
            Build();
            _tabs = tabs;
            _openedFrame = Time.frameCount;
            _root.SetActive(true);
            _root.transform.SetAsLastSibling();
            ShowTab(Mathf.Max(0, tabs.FindIndex(t => t.Name == start)));
        }

        /// <summary>Nobody loses the steering wheel to a screen while driving. Tells the player when that is the reason.</summary>
        public static bool MustStopFirst()
        {
            LandVehicle vehicle = Wheel.Vehicle;
            if (vehicle == null || !vehicle.LocalPlayerIsDriver || vehicle.AbsoluteSpeed_Kmh <= StandingStill)
                return false;
            Feed.System(Text.Pick("Stop the car first", "Para o carro primeiro"));
            return true;
        }

        public static void Close()
        {
            _tabs = null;
            _rows = new List<Row>();
            if (_root != null)
                _root.SetActive(false);
        }

        /// <summary>Closes for another screen. The returned action opens it again at the same place.</summary>
        public static Action Pause()
        {
            if (_tabs == null)
                return () => { };
            List<Tab> tabs = _tabs;
            string tab = OpenTab, key = _selectedKey;
            Close();
            return () =>
            {
                Open(tabs, tab);
                if (_tabs == null)
                    return;
                _selectedKey = key;
                Reload();
            };
        }

        /// <summary>Shows changes at once instead of at the next regular refresh.</summary>
        public static void Refresh() => _nextRefresh = 0f;

        public static void Tick()
        {
            if (_tabs == null)
                return;

            if (!Wheel.PlayerIsFree && !Keys.Typing)
            {
                Close();
                return;
            }
            Block.Want(Block.Hands);
            Block.Want(Block.Legs);

            if (Time.unscaledTime >= _nextRefresh)
                Reload();
            // The press that opened the screen must not also choose its first line or close it again.
            if (Keys.Typing || Time.frameCount == _openedFrame)
                return;

            int step = Keys.Step();
            if (step != 0)
                Move(step);
            else if (_tabs.Count > 1 && Keys.NextTab)
                ShowTab((_tab + 1) % _tabs.Count);
            else if (_tabs.Count > 1 && Keys.PreviousTab)
                ShowTab((_tab + _tabs.Count - 1) % _tabs.Count);
            else if (Keys.Back || Keys.WheelDown)
                Close();
            else if (_selected >= 0 && _selected < _rows.Count)
            {
                Row row = _rows[_selected];
                Action act = Keys.Confirm ? row.Confirm : Keys.Second ? row.Second : Keys.Third ? row.Third : null;
                if (act != null)
                {
                    act();
                    Refresh();
                }
            }
        }

        // ---- Content ----

        private static void ShowTab(int index)
        {
            _tab = index;
            _selected = -1;
            _selectedKey = null;
            _first = 0;
            for (int i = 0; i < Mathf.Max(_tabs.Count, TabLabels.Count); i++)
            {
                if (i >= TabLabels.Count)
                    TabLabels.Add(Ui.Label(_tabBar, 23f));
                bool used = i < _tabs.Count;
                TabLabels[i].gameObject.SetActive(used);
                if (!used)
                    continue;
                TabLabels[i].text = _tabs[i].Title();
                TabLabels[i].fontStyle = i == index ? FontStyles.Bold : FontStyles.Normal;
                TabLabels[i].color = i == index ? Color.white : new Color(1f, 1f, 1f, 0.5f);
            }
            float x = 0f;
            for (int i = 0; i < _tabs.Count; i++)
            {
                float w = TabLabels[i].preferredWidth;
                RectTransform r = TabLabels[i].rectTransform.At(0f, 0.5f, x);
                r.sizeDelta = new Vector2(w + 4f, 40f);
                if (i == index)
                {
                    _underline.At(0f, 0f, x);
                    _underline.sizeDelta = new Vector2(w, 3f);
                    _underline.GetComponent<Image>().color = Team.ColorOf(Net.LocalName);
                }
                x += w + 34f;
            }
            Reload();
        }

        private static void Reload()
        {
            _nextRefresh = Time.unscaledTime + RefreshSeconds;
            Tab tab = _tabs[_tab];
            _rows = tab.Rows() ?? new List<Row>();
            int same = _selectedKey == null ? -1 : _rows.FindIndex(r => r.Key == _selectedKey && !r.Heading);
            _selected = same >= 0 ? same : Mathf.Clamp(_selected, 0, _rows.Count - 1);
            while (_selected >= 0 && _selected < _rows.Count && _rows[_selected].Heading)
                _selected++;
            if (_selected >= _rows.Count)
                _selected = _rows.FindLastIndex(r => !r.Heading);
            _selectedKey = _selected >= 0 ? _rows[_selected].Key : null;

            Ui.Set(_note, tab.Note?.Invoke() ?? "");
            Ui.Set(_empty, _rows.Count == 0 ? tab.Empty?.Invoke() ?? "" : "");
            Draw();
        }

        private static void Move(int step)
        {
            int next = _selected;
            do
                next += step;
            while (next >= 0 && next < _rows.Count && _rows[next].Heading);
            if (next < 0 || next >= _rows.Count)
            {
                if (step < 0)
                    _first = 0;
                Draw();
                return;
            }
            _selected = next;
            _selectedKey = _rows[next].Key;
            Draw();
        }

        // ---- Drawing ----

        private static float HeightOf(Row r) => string.IsNullOrEmpty(r.Detail) ? RowHeight : TallRow;

        private static void Draw()
        {
            bool side = _rows.Exists(r => r.Picture != null || r.Side != null);
            if (_side.gameObject.activeSelf != side)
                _side.gameObject.SetActive(side);
            // On a squarer screen the wide form gets narrower, or it would cover the quests and the partner panel at the edges.
            float room = Feed.Root.GetComponent<RectTransform>().rect.width - 2f * EdgeRoom;
            float fit = side ? Mathf.Min(1f, Mathf.Max(SmallestWide, room) / (ListWidth + SideWidth)) : 1f;
            float listWidth = ListWidth * fit, sideWidth = side ? SideWidth * fit : 0f;
            _box.sizeDelta = new Vector2(listWidth + sideWidth, Height);
            _main.sizeDelta = new Vector2(listWidth, Height);
            _side.sizeDelta = new Vector2(sideWidth, Height);

            room = _list.rect.height;
            if (_selected >= 0)
            {
                if (_selected < _first)
                    _first = _selected > 0 && _rows[_selected - 1].Heading ? _selected - 1 : _selected;
                while (_first < _selected)
                {
                    float used = 0f;
                    for (int i = _first; i <= _selected; i++)
                        used += HeightOf(_rows[i]) + 4f;
                    if (used <= room)
                        break;
                    _first++;
                }
            }
            _first = Mathf.Clamp(_first, 0, Mathf.Max(0, _rows.Count - 1));

            float y = 0f;
            int line = 0, last = _first;
            for (int i = _first; i < _rows.Count; i++)
            {
                float h = HeightOf(_rows[i]);
                if (y + h > room)
                    break;
                DrawLine(line++, _rows[i], i == _selected, y, h);
                y += h + 4f;
                last = i + 1;
            }
            for (; line < Lines.Count; line++)
                if (Lines[line].Root.gameObject.activeSelf)
                    Lines[line].Root.gameObject.SetActive(false);
            Ui.Set(_more, last < _rows.Count ? $"▼ {_rows.Count - last}" : "");

            Row row = _selected >= 0 && _selected < _rows.Count ? _rows[_selected] : null;
            if (side)
            {
                Texture picture = row?.Picture?.Invoke();
                _picture.gameObject.SetActive(picture != null);
                float below = 24f;
                if (picture != null)
                {
                    _picture.texture = picture;
                    float w = sideWidth - 48f, h = w * picture.height / Mathf.Max(1, picture.width);
                    if (h > 460f)
                    {
                        w *= 460f / h;
                        h = 460f;
                    }
                    _picture.rectTransform.sizeDelta = new Vector2(w, h);
                    below = h + 40f;
                }
                _sideText.rectTransform.Fill(8f, 24f, 24f, below);
                Ui.Set(_sideText, row?.Side?.Invoke() ?? "");
            }

            var hints = new List<Hint>();
            if (row?.Confirm != null)
                hints.Add(new Hint(Keys.ConfirmPath, row.ConfirmLabel));
            if (row?.Second != null)
                hints.Add(new Hint(Keys.SecondPath, row.SecondLabel));
            if (row?.Third != null)
                hints.Add(new Hint(Keys.ThirdPath, row.ThirdLabel));
            if (_tabs.Count > 1)
                hints.Add(new Hint(Keys.TabsPath, Text.Pick("pages", "páginas")));
            hints.Add(new Hint(Keys.BackPath, _tabs[_tab].Back?.Invoke() ?? Text.Pick("close", "fechar")));
            _hints.Set(hints.ToArray());
            _hints.Root.localScale = Vector3.one * Mathf.Min(1f, (listWidth - 130f) / Mathf.Max(1f, _hints.Width));
        }

        private static void DrawLine(int index, Row row, bool selected, float y, float h)
        {
            while (Lines.Count <= index)
                Lines.Add(NewLine());
            Line l = Lines[index];
            if (!l.Root.gameObject.activeSelf)
                l.Root.gameObject.SetActive(true);
            l.Root.anchoredPosition = new Vector2(0f, -y);
            l.Root.sizeDelta = new Vector2(0f, h);

            Color mine = Team.ColorOf(Net.LocalName);
            l.Back.enabled = !row.Heading;
            l.Back.color = selected ? new Color(mine.r, mine.g, mine.b, 0.3f) : Ui.Row;

            float x = row.Heading ? 4f : 16f;
            l.Icon.gameObject.SetActive(row.Icon != null);
            if (row.Icon != null)
            {
                l.Icon.sprite = row.Icon;
                l.Icon.rectTransform.At(0f, 0.5f, x);
                x += 46f;
            }
            l.Dot.gameObject.SetActive(row.Dot.HasValue);
            if (row.Dot.HasValue)
            {
                l.Dot.color = row.Dot.Value;
                l.Dot.rectTransform.At(0f, 0.5f, x);
                Ui.Set(l.Letter, row.DotLetter ?? "");
                x += 38f;
            }

            Ui.Set(l.Right, row.Right ?? "");
            float right = string.IsNullOrEmpty(row.Right) ? 12f : Mathf.Min(l.Right.preferredWidth, 300f) + 28f;
            l.Right.rectTransform.At(1f, 0.5f, -16f);
            l.Right.rectTransform.sizeDelta = new Vector2(Mathf.Max(0f, right - 26f), h);
            l.Text.rectTransform.Fill(x, 0f, right, 0f);
            l.Text.fontStyle = row.Heading ? FontStyles.Bold : FontStyles.Normal;
            l.Text.color = row.Heading ? Ui.Muted : Color.white;
            Ui.Set(l.Text, string.IsNullOrEmpty(row.Detail) ? row.Text : $"{row.Text}\n<size=78%><color=#BDBDC2>{row.Detail}</color></size>");
        }

        private static Line NewLine()
        {
            var l = new Line { Root = Ui.Box(_list, "Line", new Vector2(0f, RowHeight), Ui.Row) };
            l.Root.anchorMin = new Vector2(0f, 1f);
            l.Root.anchorMax = Vector2.one;
            l.Root.pivot = new Vector2(0.5f, 1f);
            l.Back = l.Root.GetComponent<Image>();

            var icon = new GameObject("Icon");
            icon.transform.SetParent(l.Root, false);
            l.Icon = icon.AddComponent<Image>();
            l.Icon.preserveAspect = true;
            l.Icon.raycastTarget = false;
            l.Icon.rectTransform.sizeDelta = new Vector2(36f, 36f);

            RectTransform dot = Team.NewIcon(l.Root, Color.white, "", 28f, out l.Dot, out l.Letter);
            dot.sizeDelta = new Vector2(28f, 28f);
            l.Text = Ui.Label(l.Root, 21f, TextAlignmentOptions.MidlineLeft);
            l.Right = Ui.Label(l.Root, 19f, TextAlignmentOptions.MidlineRight);
            l.Right.color = Ui.Muted;
            return l;
        }

        private static void Build()
        {
            if (_root != null)
                return;
            Feed.Ensure();
            Lines.Clear();
            TabLabels.Clear();
            _box = Ui.Box(Feed.Root.transform, "Panel", new Vector2(ListWidth, Height), Ui.Dark).At(0.5f, 0.5f);
            _root = _box.gameObject;

            _main = Ui.Box(_box, "Main", new Vector2(ListWidth, Height)).At(0f, 0.5f);
            _tabBar = Ui.Box(_main, "Tabs", Vector2.zero);
            _tabBar.anchorMin = new Vector2(0f, 1f);
            _tabBar.anchorMax = Vector2.one;
            _tabBar.pivot = new Vector2(0.5f, 1f);
            _tabBar.offsetMin = new Vector2(28f, -64f);
            _tabBar.offsetMax = new Vector2(-28f, -16f);
            _underline = Ui.Box(_tabBar, "Underline", Vector2.zero);
            Image under = _underline.gameObject.AddComponent<Image>();
            under.raycastTarget = false;

            _note = Ui.Label(_main, 18f, TextAlignmentOptions.MidlineLeft);
            _note.color = Ui.Muted;
            _note.rectTransform.anchorMin = new Vector2(0f, 1f);
            _note.rectTransform.anchorMax = Vector2.one;
            _note.rectTransform.offsetMin = new Vector2(28f, -102f);
            _note.rectTransform.offsetMax = new Vector2(-28f, -72f);

            _list = Ui.Box(_main, "List", Vector2.zero).Fill(20f, 64f, 20f, 110f);
            _empty = Ui.Label(_main, 21f, TextAlignmentOptions.Center, true);
            _empty.color = Ui.Muted;
            _empty.rectTransform.Fill(70f, 70f, 70f, 110f);

            _hints = new HintLine(_main, 18f, false, 24f);
            _hints.Root.At(0f, 0f, 24f, 16f);
            _more = Ui.Label(_main, 17f, TextAlignmentOptions.MidlineRight);
            _more.color = Ui.Muted;
            _more.rectTransform.anchorMin = _more.rectTransform.anchorMax = new Vector2(1f, 0f);
            _more.rectTransform.pivot = new Vector2(1f, 0f);
            _more.rectTransform.sizeDelta = new Vector2(120f, 30f);
            _more.rectTransform.anchoredPosition = new Vector2(-28f, 20f);

            _side = Ui.Box(_box, "Side", new Vector2(SideWidth, Height)).At(1f, 0.5f);
            var picture = new GameObject("Picture");
            picture.transform.SetParent(_side, false);
            _picture = picture.AddComponent<RawImage>();
            _picture.raycastTarget = false;
            _picture.rectTransform.At(0.5f, 1f, -8f, -24f);
            _sideText = Ui.Label(_side, 20f, TextAlignmentOptions.TopLeft, true);
            _root.SetActive(false);
        }
    }
}
