using System;
using System.Collections.Generic;
using System.Text.Json;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.GameTime;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.UI;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace S1CoopTalk
{
    /// <summary>
    /// A notebook page for every day with its photos and one line from each player. It lies next to the game's day summary
    /// while that is open, never waits for anybody, and can be finished later from the album.
    /// </summary>
    public static class Diary
    {
        public const int Width = 720, Height = 960;
        private const string LineMail = "photo.line", PagesMail = "photo.pages", StoreKey = "diary";
        private const int Keep = 120, SendNewest = 10, MaxPhotos = 3, MaxLine = 60, MaxLines = 4, MaxTextures = 4;
        private const float ShownHeight = 560f, Gap = 26f, CheckEvery = 0.25f, GlanceWait = 60f, PhotoWait = 10f;

        private static readonly (string en, string pt)[] Lines =
        {
            ("Today was good", "Hoje foi bom"), ("Phew…", "Ufa…"), ("Love you", "Te amo"), ("What a crazy day", "Que dia doido"), ("Same again tomorrow?", "Bora de novo amanhã?"),
            ("I'm wiped out", "Tô só o pó"), ("We make a great team", "A gente manda bem demais"), ("Tomorrow will be better", "Amanhã a gente se vinga"),
        };

        public sealed class Page
        {
            /// <summary>The day, and which of the two halves the night fell in: sleeping before and after midnight count the same day.</summary>
            public string Key { get; set; }
            public int Day { get; set; }
            public int Weekday { get; set; }
            /// <summary>The photos taken between these two moments belong to the page.</summary>
            public int From { get; set; }
            public int At { get; set; }
            /// <summary>What each player wrote: the number of a ready-made line, or their own words after a quote mark.</summary>
            public Dictionary<string, string> Lines { get; set; } = new Dictionary<string, string>();
        }

        private static readonly Dictionary<string, (string look, Texture2D texture)> Made = new Dictionary<string, (string, Texture2D)>();
        private static readonly List<string> MadeOrder = new List<string>();
        private static readonly HashSet<string> Making = new HashSet<string>();
        private static List<Page> _pages;
        private static Page _today;
        private static int _choice;
        private static string _glance;
        private static float _glanceUntil, _nextCheck;
        private static bool _placed;

        private static GameObject _root;
        private static RectTransform _sheet, _chooser;
        private static RawImage _picture;
        private static TextMeshProUGUI _line;
        private static HintLine _hints;

        public static void Install()
        {
            Me.DayEnded += Begin;
            Mail.On(LineMail, (from, body) => Merge(from, body));
            Mail.On(PagesMail, (from, body) => Merge(from, body));
            Peers.Arrived += who =>
            {
                List<Page> newest = Pages.FindAll(p => !IsEmpty(p));
                if (newest.Count > SendNewest)
                    newest.RemoveRange(0, newest.Count - SendNewest);
                if (newest.Count > 0)
                    Mail.Send(who, PagesMail, JsonSerializer.Serialize(newest));
            };
        }

        public static void Tick()
        {
            if (_today != null)
                TickSummary();
            if (_glance == null)
                return;
            if (Time.unscaledTime > _glanceUntil)
            {
                _glance = null;
                return;
            }
            // It shows once the notebook is closed.
            if (Viewer.IsOpen || Panel.IsOpen)
                return;
            Page page = Find(_glance);
            // Its photos can still be on their way. After a while the page shows without them.
            Texture2D picture = page != null && (!IsEmpty(page) || Time.unscaledTime > _glanceUntil - GlanceWait + PhotoWait) ? TextureOf(page) : null;
            if (picture == null)
                return;
            S1CoopTalk.Glance.Show(picture, Album.DayName(page.Day), 9f);
            _glance = null;
        }

        public static void Reset()
        {
            Hide();
            _today = null;
            _pages = null;
            _glance = null;
            foreach ((string look, Texture2D texture) in Made.Values)
                UnityEngine.Object.Destroy(texture);
            Made.Clear();
            MadeOrder.Clear();
            Making.Clear();
        }

        // ---- The pages ----

        private static List<Page> Pages
        {
            get
            {
                if (_pages != null)
                    return _pages;
                if (!Store.Ready)
                    return new List<Page>();
                string saved = Store.Get(StoreKey);
                _pages = saved.Length > 0 ? Read(saved) : new List<Page>();
                return _pages;
            }
        }

        private static List<Page> Read(string json)
        {
            try
            {
                List<Page> pages = JsonSerializer.Deserialize<List<Page>>(json) ?? new List<Page>();
                pages.RemoveAll(p => p == null || string.IsNullOrEmpty(p.Key) || p.Key.Length > 12 || p.At < 0 || p.From > p.At || p.Day < 0 || p.Day > 99999);
                foreach (Page p in pages)
                {
                    p.Weekday = ((p.Weekday % 7) + 7) % 7;
                    p.Lines ??= new Dictionary<string, string>();
                }
                return pages;
            }
            catch (JsonException e)
            {
                Mod.Log.Warning("Diary pages could not be read: " + e.Message);
                return new List<Page>();
            }
        }

        private static Page Find(string key) => Pages.Find(p => p.Key == key);
        private static List<Album.Picture> PhotosOf(Page p) => Album.PhotosBetween(p.From, p.At, MaxPhotos);
        private static bool IsEmpty(Page p) => p.Lines.Count == 0 && PhotosOf(p).Count == 0;

        private static void Save()
        {
            List<Page> all = Pages;
            all.Sort((a, b) => a.At.CompareTo(b.At));
            if (all.Count > Keep)
                all.RemoveRange(0, all.Count - Keep);
            Store.Set(StoreKey, JsonSerializer.Serialize(all.FindAll(p => !IsEmpty(p))));
        }

        // A player's own line always wins over a copy of it that somebody else had.
        private static void Merge(string from, string body)
        {
            if (!Store.Ready)
                return;
            foreach (Page theirs in Read(body))
            {
                Page mine = Find(theirs.Key);
                if (mine == null)
                {
                    mine = new Page { Key = theirs.Key, Day = theirs.Day, Weekday = theirs.Weekday, From = theirs.From, At = theirs.At };
                    Pages.Add(mine);
                }
                foreach (KeyValuePair<string, string> line in theirs.Lines)
                    if (IsLine(line.Value) && line.Key.Length <= 40 && (line.Key == from || line.Key != Net.LocalName && !mine.Lines.ContainsKey(line.Key)) && (mine.Lines.ContainsKey(line.Key) || mine.Lines.Count < MaxLines))
                        mine.Lines[line.Key] = line.Value;
            }
            Save();
        }

        private static bool IsLine(string s) => !string.IsNullOrEmpty(s) && s.Length <= MaxLine + 1 && (s[0] == '"' && s.Length > 1 || int.TryParse(s, out int n) && n >= 0 && n < Lines.Length);

        private static string Read(Page p, string who)
        {
            if (!p.Lines.TryGetValue(who, out string s))
                return "";
            return s[0] == '"' ? s.Substring(1) : int.TryParse(s, out int n) && n >= 0 && n < Lines.Length ? Text.Pick(Lines[n].en, Lines[n].pt) : "";
        }

        private static void Write(Page p, string line)
        {
            if (!IsLine(line))
                return;
            if (Find(p.Key) == null)
                Pages.Add(p);
            p.Lines[Net.LocalName] = line;
            Save();
            string body = JsonSerializer.Serialize(new List<Page>
            {
                new Page { Key = p.Key, Day = p.Day, Weekday = p.Weekday, From = p.From, At = p.At, Lines = new Dictionary<string, string> { [Net.LocalName] = line } },
            });
            foreach (Player other in Peers.Others())
                if (Peers.Ready(other.PlayerName))
                    Mail.Send(other.PlayerName, LineMail, body);
        }

        // ---- Next to the day summary ----

        private static void Begin()
        {
            TimeManager time = NetworkSingleton<TimeManager>.Instance;
            if (time == null || !Store.Ready)
                return;
            int now = Album.Now, day = Album.Day;
            string key = day + (time.CurrentTime < 1200 ? "a" : "b");
            _today = Find(key);
            if (_today == null)
            {
                int from = Mathf.Max(0, now - 1440) - 1;
                foreach (Page p in Pages)
                    if (p.At < now)
                        from = Mathf.Max(from, p.At);
                _today = new Page { Key = key, Day = day, Weekday = (int)time.CurrentDay, From = from, At = now };
                Pages.Add(_today);
                Save();
            }
            _choice = 0;
            _placed = false;
            _nextCheck = 0f;
        }

        private static void TickSummary()
        {
            DailySummary summary = NetworkSingleton<DailySummary>.Instance;
            if (summary == null || !summary.IsInProgress)
            {
                Hide();
                _today = null;
                return;
            }
            if (summary.Canvas == null || !summary.Canvas.enabled || !summary.Canvas.gameObject.activeInHierarchy)
            {
                Hide();
                return;
            }
            Texture2D picture = TextureOf(_today);
            if (picture == null && !_placed)
                return;
            Build();
            _root.SetActive(true);
            if (picture != null)
                _picture.texture = picture;
            if (Time.unscaledTime >= _nextCheck)
            {
                _nextCheck = Time.unscaledTime + CheckEvery;
                Place(summary);
            }

            bool written = _today.Lines.ContainsKey(Net.LocalName);
            if (!Keys.Typing)
            {
                // None of these buttons does anything in the summary itself.
                int step = Keys.NextTab ? 1 : Keys.PreviousTab ? -1 : 0;
                _choice = (_choice + step + Lines.Length) % Lines.Length;
                if (Keys.Second)
                {
                    Write(_today, _choice.ToString());
                    Effects.Chime();
                }
            }
            Ui.Set(_line, Text.Pick(Lines[_choice].en, Lines[_choice].pt));
            _hints.Set(new Hint(Keys.TabsPath, Text.Pick("choose", "escolher")), new Hint(Keys.SecondPath, written ? Text.Pick("change it", "trocar") : Text.Pick("write it down", "escrever")));
        }

        private static void Hide()
        {
            if (_root != null)
                _root.SetActive(false);
        }

        // To the right of the summary, wherever that is on this screen.
        private static void Place(DailySummary summary)
        {
            RectTransform screen = Feed.Root.transform.Cast<RectTransform>();
            Camera eye = summary.Canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : summary.Canvas.worldCamera;
            float right = 0f;
            foreach (Graphic g in summary.Container.GetComponentsInChildren<Graphic>())
            {
                Rect r = g.rectTransform.rect;
                float from = RectTransformUtility.WorldToScreenPoint(eye, g.rectTransform.TransformPoint(new Vector3(r.xMin, r.center.y))).x / Mathf.Max(Screen.width, 1);
                float to = RectTransformUtility.WorldToScreenPoint(eye, g.rectTransform.TransformPoint(new Vector3(r.xMax, r.center.y))).x / Mathf.Max(Screen.width, 1);
                // A backdrop over the whole screen is not the card.
                if (to < 0.8f && to - from < 0.6f)
                    right = Mathf.Max(right, to - 0.5f);
            }
            float left = Mathf.Max(right * screen.rect.width, 160f) + Gap, room = screen.rect.width / 2f - left - 20f;
            float height = Mathf.Min(ShownHeight, room * Height / Width);
            _sheet.sizeDelta = new Vector2(height * Width / Height, height);
            _sheet.anchoredPosition = new Vector2(left + _sheet.sizeDelta.x / 2f, 10f);
            _chooser.anchoredPosition = new Vector2(_sheet.anchoredPosition.x, 10f - height / 2f - 58f);
            _placed = true;
        }

        private static void Build()
        {
            if (_root != null)
                return;
            Feed.Ensure();
            RectTransform root = Ui.Box(Feed.Root.transform, "Diary", Vector2.zero).Fill();
            _root = root.gameObject;
            _sheet = Ui.Box(root, "Sheet", Vector2.zero);
            _sheet.localRotation = Quaternion.Euler(0f, 0f, -1.6f);
            _picture = Press.Picture(_sheet, null, 0f, 0f);
            _picture.rectTransform.Fill();
            _chooser = Ui.Box(root, "Chooser", new Vector2(420f, 84f), Ui.Dark);
            _line = Ui.Label(_chooser, 24f, TextAlignmentOptions.Center);
            _line.rectTransform.Fill(14f, 42f, 14f, 6f);
            _hints = new HintLine(_chooser, 18f, true, 30f);
            _hints.Root.At(0.5f, 0f, 0f, 8f);
            _root.SetActive(false);
        }

        // ---- What a page looks like ----

        /// <summary>The page as a picture, made again when something on it changed. Null while the first one is being made.</summary>
        private static Texture2D TextureOf(Page p)
        {
            List<Album.Picture> photos = PhotosOf(p);
            var lines = new List<(string who, string text)>();
            foreach (string who in p.Lines.Keys)
                lines.Add((who, Read(p, who)));
            lines.Sort((a, b) => string.CompareOrdinal(a.who, b.who));
            string look = Text.Pick("en", "pt") + string.Join("|", photos.ConvertAll(x => x.Id)) + string.Join("|", lines);

            bool have = Made.TryGetValue(p.Key, out (string look, Texture2D texture) made);
            if (have && made.look == look || !Making.Add(p.Key))
                return have ? made.texture : null;
            string key = p.Key;
            Press.Make(Width, Height, () => Sheet() != null, page => Lay(page, p, photos, lines), picture =>
            {
                Making.Remove(key);
                if (picture == null)
                    return;
                if (Made.TryGetValue(key, out (string look, Texture2D texture) old))
                    UnityEngine.Object.Destroy(old.texture);
                Made[key] = (look, picture);
                MadeOrder.Remove(key);
                MadeOrder.Add(key);
                if (MadeOrder.Count <= MaxTextures)
                    return;
                UnityEngine.Object.Destroy(Made[MadeOrder[0]].texture);
                Made.Remove(MadeOrder[0]);
                MadeOrder.RemoveAt(0);
            });
            return have ? made.texture : null;
        }

        private const int FirstRule = 208, Rule = 46, Margin = 92, Left = 116;

        private static Texture2D Sheet() => Press.Drawing("page", Width, Height, () => Paper.Ruled(Width, Height, FirstRule, Rule, Margin, 3));

        private static void Lay(RectTransform page, Page p, List<Album.Picture> photos, List<(string who, string text)> lines)
        {
            var pen = new Color(0.14f, 0.17f, 0.36f);
            Press.Picture(page, Sheet(), Width, Height);
            string weekday = TimeManagerExtensions.GetName((EDay)p.Weekday);
            Press.Line(page, Album.DayName(p.Day), 104f, Left, 62f, 360f, 130f, pen, TextAlignmentOptions.BottomLeft).ByHand();
            Press.Line(page, weekday, 46f, 430f, 104f, 250f, 80f, new Color(0.45f, 0.48f, 0.6f), TextAlignmentOptions.BottomRight).ByHand();
            RectTransform stroke = Press.Bar(page, 330f, 4f, new Color(0.86f, 0.36f, 0.34f, 0.8f)).From(Left, 186f);
            stroke.localRotation = Quaternion.Euler(0f, 0f, 0.8f);

            float below = photos.Count > 0 ? 700f : 330f;
            if (photos.Count == 1)
                Polaroid(page, photos[0], 402f, 452f, 470f, -2.4f, 0);
            else if (photos.Count == 2)
            {
                Polaroid(page, photos[0], 300f, 372f, 340f, -4f, 0);
                Polaroid(page, photos[1], 500f, 545f, 340f, 3.4f, 1);
            }
            else if (photos.Count > 2)
            {
                Polaroid(page, photos[0], 268f, 352f, 296f, -5f, 0);
                Polaroid(page, photos[1], 536f, 378f, 296f, 4f, 1);
                Polaroid(page, photos[2], 400f, 574f, 296f, -1.6f, 2);
            }
            else
                foreach ((string mark, float x, float y, float size, float turn, Color color) in new[]
                {
                    ("★", 560f, 740f, 74f, 14f, new Color(0.95f, 0.72f, 0.2f)), ("♥", 190f, 800f, 84f, -12f, new Color(0.88f, 0.34f, 0.38f)), ("♪", 430f, 830f, 78f, 8f, new Color(0.35f, 0.55f, 0.8f)),
                })
                {
                    TextMeshProUGUI doodle = Press.Line(page, mark, size, x - 60f, y - 60f, 120f, 120f, color, TextAlignmentOptions.Center);
                    doodle.rectTransform.localRotation = Quaternion.Euler(0f, 0f, turn);
                }

            if (lines.Count == 0)
            {
                Written(page, Text.Pick("How was it today?", "E aí, como foi hoje?"), below, new Color(0.5f, 0.53f, 0.62f, 0.75f), 50f);
                return;
            }
            int most = photos.Count > 0 ? 4 : 5;
            foreach ((string who, string text) in lines)
            {
                if (most-- <= 0)
                    break;
                Color.RGBToHSV(Team.ColorOf(who), out float hue, out float strength, out _);
                Written(page, $"<color=#{ColorUtility.ToHtmlStringRGB(Color.HSVToRGB(hue, Mathf.Max(strength, 0.6f), 0.62f))}>{Ui.Safe(who)}:</color> {Ui.Safe(text)}", below, pen, 50f);
                below += photos.Count > 0 ? Rule : Rule * 2f;
            }
        }

        // Handwriting sits on the next blue line below that height.
        private static void Written(RectTransform page, string text, float top, Color color, float size)
        {
            float rule = FirstRule + Mathf.Ceil((top + 44f - FirstRule) / Rule) * Rule;
            Press.Line(page, text, size, Left, rule - 41f, Width - Left - 34f, 70f, color, TextAlignmentOptions.BaselineLeft).ByHand();
        }

        private static void Polaroid(RectTransform page, Album.Picture photo, float x, float y, float width, float turn, int seed)
        {
            float inner = width - 28f, high = inner * 0.75f;
            RectTransform card = Ui.Box(page, "Photo", new Vector2(width, high + 60f)).From(0f, 0f);
            card.pivot = new Vector2(0.5f, 0.5f);
            card.anchoredPosition = new Vector2(x, -y);
            card.localRotation = Quaternion.Euler(0f, 0f, turn);
            RectTransform shadow = Press.Bar(card, width + 6f, high + 66f, new Color(0f, 0f, 0f, 0.2f));
            shadow.anchoredPosition = new Vector2(4f, -5f);
            Press.Bar(card, width, high + 60f, new Color(0.985f, 0.98f, 0.96f));
            Texture2D texture = Album.TextureOf(photo.Id);
            RawImage picture = Press.Picture(card, texture, inner, high, texture == null ? new Color(0.3f, 0.31f, 0.34f) : Color.white);
            picture.rectTransform.At(0.5f, 1f, 0f, -14f);
            TextMeshProUGUI names = Press.Line(card, Album.Names(photo.Who), 32f, 14f, high + 14f, inner, 44f, new Color(0.2f, 0.22f, 0.3f), TextAlignmentOptions.Center);
            names.ByHand();
            RectTransform tape = Press.Bar(card, 104f, 30f, new Color(0.95f, 0.88f, 0.62f, 0.72f)).At(0.5f, 1f, (seed - 1) * 26f, 15f);
            tape.localRotation = Quaternion.Euler(0f, 0f, seed % 2 == 0 ? 3.5f : -5f);
        }

        // ---- In the album ----

        public static List<(int at, Panel.Row row)> Rows()
        {
            var rows = new List<(int, Panel.Row)>();
            foreach (Page p in Pages)
            {
                if (IsEmpty(p))
                    continue;
                var lines = new List<string>();
                foreach (string who in p.Lines.Keys)
                    lines.Add($"{Ui.Safe(who)}: {Ui.Safe(Read(p, who))}");
                rows.Add((p.At, new Panel.Row
                {
                    Key = "day " + p.Key,
                    Text = Album.DayName(p.Day),
                    Detail = lines.Count > 0 ? string.Join("  •  ", lines) : Text.Pick("Nobody wrote anything yet", "Ninguém escreveu nada ainda"),
                    Right = TimeManagerExtensions.GetName((EDay)p.Weekday),
                    Dot = new Color(0.98f, 0.62f, 0.72f),
                    DotLetter = "♥",
                    Picture = () => TextureOf(p),
                    ConfirmLabel = Text.Pick("write", "escrever"),
                    Confirm = () => ChooseLine(p),
                    SecondLabel = Text.Pick("show", "mostrar"),
                    Second = () => Album.ShowPage(p.Key),
                }));
            }
            return rows;
        }

        private static void ChooseLine(Page p)
        {
            Panel.Close();
            Viewer.Open(new Viewer.Sheet
            {
                Picture = () => TextureOf(p),
                Title = () => Text.Pick("Your line for this day", "O que você escreve nesse dia?"),
                Rows = () =>
                {
                    var rows = new List<Panel.Row>();
                    for (int i = 0; i < Lines.Length; i++)
                    {
                        int n = i;
                        rows.Add(new Panel.Row { Text = Text.Pick(Lines[i].en, Lines[i].pt), ConfirmLabel = Text.Pick("write", "escrever"), Confirm = () => Write(p, n.ToString()) });
                    }
                    rows.Add(new Panel.Row
                    {
                        Text = Text.Pick("Something else…", "Outra coisa…"), ConfirmLabel = Text.Pick("type", "digitar"),
                        Confirm = () => S1CoopTalk.Write.Ask(Text.Pick("Your line", "Sua frase"), "", MaxLine, typed => Write(p, "\"" + Album.Cut(typed, MaxLine))),
                    });
                    return rows;
                },
            });
        }

        public static void ShowLarge(string key)
        {
            Page p = Find(key);
            if (p != null)
                Viewer.Open(new Viewer.Sheet { Picture = () => TextureOf(p) });
        }

        public static void Glance(string key)
        {
            _glance = key;
            _glanceUntil = Time.unscaledTime + GlanceWait;
        }
    }
}
