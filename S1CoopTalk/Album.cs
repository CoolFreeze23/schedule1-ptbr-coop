using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.GameTime;
using Il2CppScheduleOne.PlayerScripts;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// The photos and posters of one saved game. Every player has their own copy in the mod's folder, and what a player
    /// missed while away is sent when they are back.
    /// </summary>
    public static class Album
    {
        public const string Photo = "photo", Poster = "poster";
        private const string PictureMail = "photo.pic", KnownMail = "photo.have", WantMail = "photo.want", ShowMessage = "f2";
        private const string StoreKey = "album", PagePrefix = "day:";
        private const int Keep = 200, KeepBin = 100, KeepGone = 400, FreshMinutes = 180, SendNewest = 30, MaxBytes = 700000, MaxLoaded = 6, IdLength = 16, MaxLine = 90;
        private const float AskAgain = 60f, SureSeconds = 4f, ShowWait = 60f;

        public sealed class Picture
        {
            /// <summary>The start of the file's checksum, so it is the same for everybody.</summary>
            public string Id { get; set; }
            public string Kind { get; set; }
            /// <summary>The day the way the game's day summary counts it.</summary>
            public int Day { get; set; }
            /// <summary>Minutes since this saved game began.</summary>
            public int At { get; set; }
            public long Taken { get; set; }
            public string By { get; set; }
            public List<string> Who { get; set; }
            public string Line { get; set; }
            /// <summary>For posters: which arrest it is about.</summary>
            public string Case { get; set; }
        }

        private sealed class Book
        {
            public string Folder { get; set; }
            public List<Picture> Pictures { get; set; } = new List<Picture>();
            /// <summary>Thrown away here, so nobody sends them again.</summary>
            public List<string> Gone { get; set; } = new List<string>();
            public bool ToldFull { get; set; }
        }

        private static readonly Book Closed = new Book();
        private static readonly List<(string from, string body)> Waiting = new List<(string, string)>();
        private static readonly List<(string to, string id)> Queue = new List<(string, string)>();
        private static readonly HashSet<string> Sending = new HashSet<string>();
        private static readonly Dictionary<string, float> Asked = new Dictionary<string, float>();
        private static readonly List<(string id, Texture2D texture)> Loaded = new List<(string, Texture2D)>();
        private static Book _book;
        private static string _sure, _show, _showFrom;
        private static float _sureUntil, _showUntil;

        /// <summary>A picture from another player is in the album now.</summary>
        public static event Action<Picture> Received;

        public static void Install()
        {
            Mail.On(PictureMail, OnPicture);
            Mail.On(KnownMail, OnKnown);
            Mail.On(WantMail, (from, body) =>
            {
                if (IsId(body) && Find(body) != null)
                    Send(from, body);
            });
            Net.On(ShowMessage, OnShow);
            Peers.Arrived += Greet;
            Menus.AddTab(3, new Panel.Tab
            {
                Name = "album",
                Title = () => Text.Pick("Album", "Álbum"),
                Rows = Rows,
                Empty = () => Text.Pick("No photos yet.\nTogether → Take a photo", "Ainda não tem foto.\nJuntos → Tirar foto"),
            });
        }

        public static void Tick()
        {
            Press.Tick();
            Viewer.Tick();
            Glance.Tick();
            if (!Store.Ready)
                return;
            while (Waiting.Count > 0)
            {
                (string from, string body) = Waiting[0];
                Waiting.RemoveAt(0);
                TakeIn(from, body);
            }
            SendNext();
            if (_show != null)
                ShowWhenHere();
        }

        public static void Reset()
        {
            Viewer.Reset();
            Glance.Hide();
            Press.Reset();
            foreach ((string id, Texture2D texture) in Loaded)
                UnityEngine.Object.Destroy(texture);
            Loaded.Clear();
            Waiting.Clear();
            Queue.Clear();
            Sending.Clear();
            Asked.Clear();
            _book = null;
            _sure = _show = null;
        }

        // ---- The game's calendar ----

        public static int Day => Now / 1440 + 1;

        public static int Now
        {
            get
            {
                TimeManager time = NetworkSingleton<TimeManager>.Instance;
                return time != null ? time.ElapsedDays * 1440 + time.CurrentTime / 100 * 60 + time.CurrentTime % 100 : 0;
            }
        }

        public static string DayName(int day) => Text.Pick($"Day {day}", $"Dia {day}");

        // ---- Storage ----

        private static Book Open
        {
            get
            {
                if (_book != null)
                    return _book;
                if (!Store.Ready)
                    return Closed;
                try
                {
                    string saved = Store.Get(StoreKey);
                    _book = saved.Length > 0 ? JsonSerializer.Deserialize<Book>(saved) : null;
                }
                catch (Exception e)
                {
                    Mod.Log.Warning("The album's list could not be read, starting a new one: " + e.Message);
                }
                _book ??= new Book();
                _book.Pictures ??= new List<Picture>();
                _book.Gone ??= new List<string>();
                _book.Pictures.RemoveAll(p => p == null || !IsId(p.Id));
                if (string.IsNullOrEmpty(_book.Folder) || _book.Folder != Path.GetFileName(_book.Folder))
                    _book.Folder = Guid.NewGuid().ToString("N").Substring(0, 8);
                return _book;
            }
        }

        private static void Save() => Store.Set(StoreKey, JsonSerializer.Serialize(Open));

        private static string Folder
        {
            get
            {
                string dir = Path.Combine(Store.Folder, "photos", Open.Folder);
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        private static string Bin
        {
            get
            {
                string dir = Path.Combine(Folder, "Recycle");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        private static bool IsId(string id)
        {
            if (id == null || id.Length != IdLength)
                return false;
            foreach (char c in id)
                if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f'))
                    return false;
            return true;
        }

        private static string IdOf(byte[] jpg)
        {
            using (SHA1 sha = SHA1.Create())
                return BitConverter.ToString(sha.ComputeHash(jpg)).Replace("-", "").Substring(0, IdLength).ToLowerInvariant();
        }

        public static Picture Find(string id) => Open.Pictures.Find(p => p.Id == id);

        public static bool HasPosterOf(string arrest) => Open.Pictures.Exists(p => p.Kind == Poster && p.Case == arrest);

        /// <summary>The newest photos taken after one moment and up to another, oldest first.</summary>
        public static List<Picture> PhotosBetween(int after, int until, int most)
        {
            List<Picture> found = Open.Pictures.FindAll(p => p.Kind == Photo && p.At > after && p.At <= until);
            found.Sort(ByTime);
            if (found.Count > most)
                found.RemoveRange(0, found.Count - most);
            return found;
        }

        private static int ByTime(Picture a, Picture b)
        {
            int order = a.At.CompareTo(b.At);
            return order != 0 ? order : a.Taken != b.Taken ? a.Taken.CompareTo(b.Taken) : string.CompareOrdinal(a.Id, b.Id);
        }

        /// <summary>Keeps a new picture made on this PC and sends it to everybody. Null when it could not be saved.</summary>
        public static Picture Add(byte[] jpg, string kind, List<string> who, string line = "", string arrest = "")
        {
            if (jpg == null || !Store.Ready)
                return null;
            var p = new Picture
            {
                Id = IdOf(jpg), Kind = kind, Day = Day, At = Now, Taken = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), By = Net.LocalName, Who = who, Line = line, Case = arrest,
            };
            if (!PutIn(p, jpg))
                return null;
            foreach (Player other in Peers.Others())
                if (Peers.Ready(other.PlayerName))
                    Send(other.PlayerName, p.Id);
            return p;
        }

        private static bool PutIn(Picture p, byte[] jpg)
        {
            try
            {
                string file = Path.Combine(Folder, p.Id + ".jpg"), temp = file + ".tmp";
                File.WriteAllBytes(temp, jpg);
                File.Move(temp, file, true);
            }
            catch (Exception e)
            {
                Mod.Log.Warning("A picture could not be saved: " + e.Message);
                Feed.System(Text.Pick("The picture couldn't be saved. Is the disk full?", "Não deu pra salvar a foto. O disco tá cheio?"));
                return false;
            }
            Book book = Open;
            book.Pictures.RemoveAll(o => o.Id == p.Id);
            book.Pictures.Add(p);
            // Two players can finish the same poster at the same moment. Everybody keeps the same one of the two.
            if (p.Kind == Poster && !string.IsNullOrEmpty(p.Case))
            {
                List<Picture> same = book.Pictures.FindAll(o => o.Kind == Poster && o.Case == p.Case);
                same.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
                for (int i = 1; i < same.Count; i++)
                    ThrowAway(same[i]);
            }
            Trim(book);
            Save();
            return true;
        }

        private static void Trim(Book book)
        {
            if (book.Pictures.Count <= Keep)
                return;
            var old = new List<Picture>(book.Pictures);
            old.Sort(ByTime);
            foreach (Picture p in old)
            {
                if (book.Pictures.Count <= Keep)
                    break;
                if (WallPictures.IsHanging(p.Id))
                    continue;
                ThrowAway(p);
                if (book.ToldFull)
                    continue;
                book.ToldFull = true;
                Feed.System(Text.Pick($"The album keeps the newest {Keep} pictures. Older ones go to its Recycle folder.", $"O álbum guarda as {Keep} fotos mais novas. As antigas vão pra pasta Recycle dele."));
            }
        }

        // Nothing is deleted for good at once: the file moves next door and stays there for a while.
        private static void ThrowAway(Picture p)
        {
            Book book = Open;
            book.Pictures.Remove(p);
            book.Gone.Remove(p.Id);
            book.Gone.Add(p.Id);
            if (book.Gone.Count > KeepGone)
                book.Gone.RemoveRange(0, book.Gone.Count - KeepGone);
            Save();
            try
            {
                string file = Path.Combine(Folder, p.Id + ".jpg"), there = Path.Combine(Bin, p.Id + ".jpg");
                if (File.Exists(file))
                {
                    File.Move(file, there, true);
                    File.SetLastWriteTimeUtc(there, DateTime.UtcNow);
                }
                FileInfo[] thrown = new DirectoryInfo(Bin).GetFiles("*.jpg");
                Array.Sort(thrown, (a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
                if (thrown.Length <= KeepBin)
                    return;
                // A copy of the world shares this folder and may still have the picture in its album.
                string others = Store.OthersWith(book.Folder);
                thrown = Array.FindAll(thrown, f => !WallPictures.IsHanging(Path.GetFileNameWithoutExtension(f.Name)) && !others.Contains(Path.GetFileNameWithoutExtension(f.Name)));
                for (int i = 0; i < thrown.Length - KeepBin; i++)
                    thrown[i].Delete();
            }
            catch (Exception e)
            {
                Mod.Log.Warning("A picture could not be moved: " + e.Message);
            }
        }

        /// <summary>The file, also when it was thrown away here but still hangs on a wall. Null when it is gone.</summary>
        public static byte[] Read(string id)
        {
            if (!IsId(id) || !Store.Ready)
                return null;
            try
            {
                foreach (string file in new[] { Path.Combine(Folder, id + ".jpg"), Path.Combine(Bin, id + ".jpg") })
                    if (File.Exists(file) && new FileInfo(file).Length <= MaxBytes)
                        return File.ReadAllBytes(file);
            }
            catch (Exception e)
            {
                Mod.Log.Warning("A picture could not be read: " + e.Message);
            }
            return null;
        }

        /// <summary>For showing it on screen. The album owns the texture and drops the ones nobody asked for lately.</summary>
        public static Texture2D TextureOf(string id)
        {
            int at = Loaded.FindIndex(l => l.id == id);
            (string, Texture2D texture) found = at >= 0 ? Loaded[at] : (id, Unpack(id));
            if (at >= 0)
                Loaded.RemoveAt(at);
            Loaded.Add(found);
            if (Loaded.Count > MaxLoaded)
            {
                if (Loaded[0].texture != null)
                    UnityEngine.Object.Destroy(Loaded[0].texture);
                Loaded.RemoveAt(0);
            }
            return found.texture;
        }

        private static Texture2D Unpack(string id)
        {
            byte[] jpg = Read(id);
            return jpg != null ? Snapshot.FromJpg(jpg) : null;
        }

        // ---- Exchange ----

        private static void Greet(string who)
        {
            var known = new List<string>(Open.Gone);
            foreach (Picture p in Open.Pictures)
                known.Add(p.Id);
            Mail.Send(who, KnownMail, string.Join(",", known));
        }

        private static void OnKnown(string from, string body)
        {
            var theirs = new HashSet<string>(body.Split(','));
            var newest = new List<Picture>(Open.Pictures);
            newest.Sort((a, b) => ByTime(b, a));
            for (int i = 0; i < newest.Count && i < SendNewest; i++)
                if (!theirs.Contains(newest[i].Id) && IsMineToSend(newest[i], from))
                    Send(from, newest[i].Id);
        }

        // With three or more players only one of them sends each picture: whoever made it, or the first one here.
        private static bool IsMineToSend(Picture p, string to)
        {
            if (p.By == Net.LocalName)
                return true;
            if (p.By != to && Peers.IsHere(p.By) && Peers.Ready(p.By))
                return false;
            foreach (Player other in Peers.Others())
                if (other.PlayerName != to && Peers.Ready(other.PlayerName) && string.CompareOrdinal(other.PlayerName, Net.LocalName) < 0)
                    return false;
            return true;
        }

        private static void Send(string to, string id)
        {
            if (!Queue.Contains((to, id)))
                Queue.Add((to, id));
        }

        // One picture at a time for each player, so other messages get through in between.
        private static void SendNext()
        {
            for (int i = 0; i < Queue.Count; i++)
            {
                (string to, string id) = Queue[i];
                if (Sending.Contains(to))
                    continue;
                Queue.RemoveAt(i--);
                Picture p = Find(id);
                byte[] jpg = p != null && Peers.IsHere(to) ? Read(id) : null;
                if (jpg == null)
                    continue;
                Sending.Add(to);
                // Who gets nothing now, for example because they left, gets it when they are back.
                Mail.Send(to, PictureMail, JsonSerializer.Serialize(p) + "\n" + Convert.ToBase64String(jpg), () => Sending.Remove(to), () => Sending.Remove(to));
            }
        }

        /// <summary>Asks the others for a picture this PC doesn't have.</summary>
        public static void AskFor(string id)
        {
            if (!IsId(id) || Asked.TryGetValue(id, out float at) && Time.unscaledTime - at < AskAgain)
                return;
            Asked[id] = Time.unscaledTime;
            foreach (Player p in Peers.Others())
                if (Peers.Ready(p.PlayerName))
                    Mail.Send(p.PlayerName, WantMail, id);
        }

        private static void OnPicture(string from, string body)
        {
            if (Store.Ready)
                TakeIn(from, body);
            else if (Waiting.Count < SendNewest)
                Waiting.Add((from, body));
        }

        private static void TakeIn(string from, string body)
        {
            int end = body.IndexOf('\n');
            if (end <= 0 || body.Length - end > MaxBytes * 4 / 3 + 8)
                return;
            Picture p;
            byte[] jpg;
            try
            {
                p = JsonSerializer.Deserialize<Picture>(body.Substring(0, end));
                jpg = Convert.FromBase64String(body.Substring(end + 1));
            }
            catch (Exception e) when (e is JsonException || e is FormatException)
            {
                Mod.Log.Warning($"A picture from {from} arrived broken");
                return;
            }
            bool wanted = p != null && Asked.ContainsKey(p.Id ?? "");
            if (p == null || !IsId(p.Id) || p.Kind != Photo && p.Kind != Poster || p.Id != IdOf(jpg) || !Snapshot.Size(jpg, out _, out _) || Find(p.Id) != null || Open.Gone.Contains(p.Id) && !wanted)
                return;
            p.Day = Mathf.Clamp(p.Day, 0, 99999);
            p.At = Mathf.Max(p.At, 0);
            p.By = Cut(p.By, 40);
            p.Line = Cut(p.Line, MaxLine);
            p.Case = Cut(p.Case, 16);
            p.Who = (p.Who ?? new List<string>()).ConvertAll(n => Cut(n, 40));
            if (p.Who.Count > 8)
                p.Who.RemoveRange(8, p.Who.Count - 8);
            Open.Gone.Remove(p.Id);
            if (!PutIn(p, jpg))
                return;
            Asked.Remove(p.Id);
            Loaded.RemoveAll(l => l.id == p.Id && l.texture == null);
            if (Find(p.Id) != null && IsFresh(p))
                Parts.Raise(Received, p);
        }

        // By the game's clock, which is the same for everybody. The clocks of two PCs may not be.
        private static bool IsFresh(Picture p) => Mathf.Abs(Now - p.At) < FreshMinutes;

        public static string Cut(string s, int most) => string.IsNullOrEmpty(s) ? "" : s.Length <= most ? s : s.Substring(0, most);

        // ---- The notebook page ----

        private static List<Panel.Row> Rows()
        {
            var rows = new List<(int at, long taken, Panel.Row row)>();
            foreach (Picture p in Open.Pictures)
                rows.Add((p.At, p.Taken, RowOf(p)));
            foreach ((int at, Panel.Row row) in Diary.Rows())
                rows.Add((at, long.MaxValue, row));
            rows.Sort((a, b) => a.at != b.at ? b.at.CompareTo(a.at) : b.taken.CompareTo(a.taken));
            List<Panel.Row> list = S1CoopTalk.Poster.Rows();
            foreach ((int at, long taken, Panel.Row row) in rows)
                list.Add(row);
            return list;
        }

        private static Panel.Row RowOf(Picture p)
        {
            bool poster = p.Kind == Poster, sure = _sure == p.Id && Time.unscaledTime < _sureUntil;
            string hour = $"{p.At / 60 % 24:00}:{p.At % 60:00}";
            return new Panel.Row
            {
                Key = p.Id,
                Text = TitleOf(p),
                Detail = !string.IsNullOrEmpty(p.Line) ? Ui.Safe(p.Line) : hour,
                Right = DayName(p.Day),
                Dot = poster ? new Color(0.86f, 0.3f, 0.26f) : (Color)Team.ColorOf(p.By),
                DotLetter = poster ? "★" : Team.LetterOf(p.By),
                Picture = () => TextureOf(p.Id),
                Side = () => Text.Pick($"{(poster ? "Finished" : "Taken")} by {Ui.Safe(p.By)}", $"{(poster ? "Cartaz de" : "Foto de")} {Ui.Safe(p.By)}") + $"\n<color=#BDBDC2>{DayName(p.Day)}, {hour}</color>"
                    + (WallPictures.IsHanging(p.Id) ? "\n<color=#BDBDC2>" + Text.Pick("On the wall", "Tá na parede") + "</color>" : ""),
                ConfirmLabel = Text.Pick("hang up", "pendurar"),
                Confirm = () => WallPictures.Choose(p.Id),
                SecondLabel = Text.Pick("show", "mostrar"),
                Second = () => Show(p.Id),
                ThirdLabel = sure ? Text.Pick("really delete?", "apagar mesmo?") : Text.Pick("delete", "apagar"),
                Third = () =>
                {
                    // Somebody who joins later still needs the file of what hangs on a wall.
                    if (WallPictures.IsHanging(p.Id))
                    {
                        Feed.System(Text.Pick("It's on a wall. Take it down first", "Tá na parede. Tira de lá primeiro"));
                        return;
                    }
                    if (!sure)
                    {
                        _sure = p.Id;
                        _sureUntil = Time.unscaledTime + SureSeconds;
                        return;
                    }
                    _sure = null;
                    ThrowAway(p);
                },
            };
        }

        public static string TitleOf(Picture p)
        {
            string names = Names(p.Who);
            if (p.Kind == Poster)
                return Text.Pick($"Wanted: {names}", $"Procura-se: {names}");
            return names.Length > 0 ? names : Text.Pick("Nobody in sight", "Ninguém na foto");
        }

        public static string Names(List<string> names)
        {
            if (names == null || names.Count == 0)
                return "";
            List<string> safe = names.ConvertAll(Ui.Safe);
            string last = safe[safe.Count - 1];
            safe.RemoveAt(safe.Count - 1);
            return safe.Count == 0 ? last : string.Join(", ", safe) + Text.Pick(" and ", " e ") + last;
        }

        // ---- Showing one to the others ----

        public static void Show(string id)
        {
            Net.Send(ShowMessage, Net.LocalName, "", "", id);
            ShowLarge(id);
        }

        public static void ShowPage(string page)
        {
            Net.Send(ShowMessage, Net.LocalName, "", "", PagePrefix + page);
            Diary.ShowLarge(page);
        }

        private static void ShowLarge(string id)
        {
            Picture p = Find(id);
            if (p != null)
                Viewer.Open(new Viewer.Sheet { Picture = () => TextureOf(id), Caption = () => TitleOf(p) + "  •  " + DayName(p.Day) });
        }

        private static void OnShow(string who, string a, string b, string body)
        {
            bool page = body.StartsWith(PagePrefix);
            if (who == Net.LocalName || !Peers.IsHere(who) || !page && !IsId(body))
                return;
            Feed.System(Text.Pick($"{Ui.Name(who)} is showing you a picture", $"{Ui.Name(who)} tá te mostrando uma foto"));
            if (Me.InTrouble)
                return;
            if (page)
            {
                Diary.Glance(body.Substring(PagePrefix.Length));
                return;
            }
            _show = body;
            _showFrom = who;
            _showUntil = Time.unscaledTime + ShowWait;
            if (Find(body) == null && Read(body) == null)
                AskFor(body);
        }

        private static void ShowWhenHere()
        {
            if (Time.unscaledTime > _showUntil || !Peers.IsHere(_showFrom))
            {
                _show = null;
                return;
            }
            if (Viewer.IsOpen || Panel.IsOpen)
                return;
            // One that was thrown away here is not in the list, but its file is still there for a while.
            Texture2D picture = TextureOf(_show);
            if (picture == null)
                return;
            Picture p = Find(_show);
            // A space, because the handwriting font refuses an empty text.
            Glance.Show(picture, p != null ? TitleOf(p) : " ", 9f);
            _show = null;
        }
    }
}
