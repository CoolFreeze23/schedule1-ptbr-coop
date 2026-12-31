using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Law;
using Il2CppScheduleOne.Money;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.UI;
using Il2CppTMPro;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// A wanted poster for every arrest. The arrested player's PC sends the real crimes, a police photo and the fine; the
    /// partner adds the last line and can pay the fine back.
    /// </summary>
    public static class Poster
    {
        public const int Width = 720, Height = 960;
        private const string NewMail = "poster.new", FineMail = "poster.fine", PayMessage = "f5", Emotion = "s1ct_mugshot";
        private const int MugSize = 420, MaxCrimes = 24, CrimesShown = 7, MaxLine = 70, Remembered = 6;
        private const float PollEvery = 0.25f, PhotoAfter = 0.6f, FineWait = 90f, PaySeconds = 300f, FinishAfter = 480f, AnswerSeconds = 12f;

        private static readonly (string en, string pt)[] Lines =
        {
            ("Last seen running with a bag of soil.", "Última pista: correndo com um saco de terra."), ("Danger: will chat with anyone.", "Perigo: puxa conversa com todo mundo."),
            ("Claims the soil was for the garden.", "Diz que a terra era pro jardim."), ("Swears it was oregano.", "Jura que era orégano."),
            ("Runs slower than expected.", "Corre menos do que pensa."), ("If found, do not lend money.", "Se encontrar, não empresta dinheiro."),
            ("Also answers to “honey”.", "Também atende por “amor”."), ("Please return before dinner.", "Quem achar, favor devolver antes do jantar."),
            ("Guilt: 100%. Regret: 0%.", "Culpa: 100%. Arrependimento: 0%."), ("Tried to get away on a skateboard.", "Tentou fugir de skate. Não deu."),
        };

        // The poster names a crime in the language of whoever finishes it, so only its id travels.
        private static readonly Dictionary<string, Func<Crime>> KnownCrimes = new Dictionary<string, Func<Crime>>
        {
            ["possessing_controlled_substances"] = () => new PossessingControlledSubstances(), ["possessing_low_severity_drug"] = () => new PossessingLowSeverityDrug(),
            ["possessing_moderate_severity_drug"] = () => new PossessingModerateSeverityDrug(), ["possessing_high_severity_drug"] = () => new PossessingHighSeverityDrug(),
            ["evading"] = () => new Evading(), ["failure_to_comply"] = () => new FailureToComply(), ["violating_curfew"] = () => new ViolatingCurfew(),
            ["attempting_to_sell"] = () => new AttemptingToSell(), ["assault"] = () => new Assault(), ["deadly_assault"] = () => new DeadlyAssault(),
            ["vandalism"] = () => new Vandalism(), ["theft"] = () => new Theft(), ["brandishing_weapon"] = () => new BrandishingWeapon(),
            ["discharge_firearm"] = () => new DischargeFirearm(), ["vehicular_assault"] = () => new VehicularAssault(),
            ["transporting_illicit_items"] = () => new TransportingIllicitItems(), ["drug_trafficking"] = () => new DrugTrafficking(),
        };

        public sealed class Charge
        {
            public string Id { get; set; }
            public string Name { get; set; }
            public int Count { get; set; }
        }

        public sealed class Arrest
        {
            public string Id { get; set; }
            public string Name { get; set; }
            public int Day { get; set; }
            public List<Charge> Crimes { get; set; }
        }

        private sealed class Case
        {
            public Arrest Arrest;
            public Texture2D Mug, Draft;
            public string DraftLook = "";
            public bool Drafting, Asked;
            /// <summary>The last line is chosen, or the poster is already in the album.</summary>
            public bool Finishing;
            /// <summary>What still has to be printed. The fine may take a while.</summary>
            public string ToPrint;
            /// <summary>Below zero until the police has done the sums.</summary>
            public float Fine = -1f, Paid = -1f, FineAt, Since;
            public bool Settled;
        }

        private static readonly List<Case> Cases = new List<Case>();
        // On a slow connection the fine can be here before the photo.
        private static readonly Dictionary<string, (string from, string body)> EarlyFines = new Dictionary<string, (string, string)>();
        private static float _nextPoll, _photoAt = -1f, _asking = -1f;
        private static bool _wasArrested;
        private static Arrest _mine;
        private static string _promised, _askedCase;
        private static TextMeshProUGUI _overlay;

        public static void Install()
        {
            Repairs.Patch(typeof(PenaltyHandler), nameof(PenaltyHandler.ProcessCrimes), typeof(Poster), postfix: nameof(AfterFine));
            Mail.On(NewMail, OnNew);
            Mail.On(FineMail, OnFine);
            Net.On(PayMessage, OnPay);
            Give.CashArrived += OnCash;
            Album.Received += p =>
            {
                if (p.Kind != Album.Poster)
                    return;
                Close(p.Case);
                Announce(p);
            };
        }

        public static void Tick()
        {
            if (_photoAt >= 0f && Time.unscaledTime >= _photoAt)
            {
                _photoAt = -1f;
                SendArrest();
            }
            if (Time.unscaledTime < _nextPoll)
                return;
            _nextPoll = Time.unscaledTime + PollEvery;

            Player me = Player.Local;
            bool arrested = me != null && me.IsArrested;
            if (arrested && !_wasArrested)
                Book(me);
            _wasArrested = arrested;

            if (_asking >= 0f && Time.unscaledTime > _asking)
            {
                _asking = -1f;
                Feed.System(Text.Pick("No answer, the fine wasn't paid", "Sem resposta, a multa não foi paga"));
            }
            for (int i = Cases.Count - 1; i >= 0; i--)
            {
                Case c = Cases[i];
                // Nobody had time for it: the poster still ends up in the album.
                if (Time.unscaledTime - c.Since > FinishAfter && !c.Finishing && !Viewer.IsOpen && IsFirstViewer(c.Arrest.Name))
                    Finish(c, "");
                if (c.ToPrint != null && FineIsSettled(c))
                    PrintIt(c);
            }
        }

        public static void Reset()
        {
            foreach (Case c in Cases)
                Destroy(c);
            Cases.Clear();
            EarlyFines.Clear();
            _photoAt = _asking = -1f;
            _wasArrested = false;
            _mine = null;
            _promised = _askedCase = null;
            _overlay = null;
        }

        private static void Destroy(Case c)
        {
            if (c.Mug != null)
                UnityEngine.Object.Destroy(c.Mug);
            if (c.Draft != null)
                UnityEngine.Object.Destroy(c.Draft);
        }

        // ---- On the PC of whoever got arrested ----

        private static void Book(Player me)
        {
            // Without this the fine of this arrest could end up on the poster of an earlier one.
            _mine = null;
            if (!Peers.Others().Exists(p => Peers.Ready(p.PlayerName)))
                return;
            _mine = new Arrest { Id = Guid.NewGuid().ToString("N").Substring(0, 8), Name = Net.LocalName, Day = Album.Day, Crimes = new List<Charge>() };
            _promised = null;
            _photoAt = Time.unscaledTime + PhotoAfter;
            if (me.Avatar != null && me.Avatar.EmotionManager != null && me.Avatar.EmotionManager.HasEmotion("Concerned"))
                me.Avatar.EmotionManager.AddEmotionOverride("Concerned", Emotion, 3f, 50);
        }

        private static void SendArrest()
        {
            if (_mine == null)
                return;
            try
            {
                ArrestNoticeScreen notice = Singleton<ArrestNoticeScreen>.Instance;
                if (notice != null && notice.recordedCrimes != null)
                    foreach (Il2CppSystem.Collections.Generic.KeyValuePair<Crime, int> e in notice.recordedCrimes)
                        if (e.Key != null && _mine.Crimes.Count < MaxCrimes)
                            _mine.Crimes.Add(new Charge { Id = e.Key.CrimeId, Name = e.Key.CrimeName, Count = e.Value });
            }
            catch (Exception e)
            {
                Mod.Log.Warning("The crimes could not be read: " + e.Message);
            }

            byte[] photo = null;
            try
            {
                photo = Snapshot.Portrait(Player.Local, MugSize);
            }
            catch (Exception e)
            {
                Mod.Log.Warning("The police photo failed: " + e.Message);
            }
            Color32 wall = Snapshot.Wall;
            // A photo with next to nobody on it, or with nothing but clothes in front of the lens, is no use.
            float filled = photo != null ? Paper.PolicePhoto(photo, MugSize, wall.r, wall.g, wall.b, 4) : 0f;
            if (filled < 0.05f || filled > 0.95f)
            {
                photo = Paper.Nobody(MugSize, wall.r, wall.g, wall.b);
                Paper.PolicePhoto(photo, MugSize, wall.r, wall.g, wall.b, 4);
            }
            byte[] jpg = Snapshot.ToJpg(photo, MugSize);
            if (jpg == null)
                return;
            string body = JsonSerializer.Serialize(_mine) + "\n" + Convert.ToBase64String(jpg);
            foreach (Player p in Peers.Others())
                if (Peers.Ready(p.PlayerName))
                    Mail.Send(p.PlayerName, NewMail, body);
        }

        // Runs once for every arrest, when the notice opens and the money is taken.
        private static void AfterFine(PenaltyResult __result)
        {
            try
            {
                if (_mine == null || __result == null)
                    return;
                string body = string.Join("|", _mine.Id, __result.Fine.ToString(CultureInfo.InvariantCulture), __result.FinePaid.ToString(CultureInfo.InvariantCulture));
                foreach (Player p in Peers.Others())
                    if (Peers.Ready(p.PlayerName))
                        Mail.Send(p.PlayerName, FineMail, body);
            }
            catch (Exception e)
            {
                Mod.Log.Warning("The fine could not be shared: " + e.Message);
            }
        }

        // ---- On the other PCs ----

        private static void OnNew(string from, string body)
        {
            int end = body.IndexOf('\n');
            if (end <= 0 || body.Length > 600000)
                return;
            Arrest a;
            byte[] jpg;
            try
            {
                a = JsonSerializer.Deserialize<Arrest>(body.Substring(0, end));
                jpg = Convert.FromBase64String(body.Substring(end + 1));
            }
            catch (Exception e) when (e is JsonException || e is FormatException)
            {
                Mod.Log.Warning($"An arrest report from {from} arrived broken");
                return;
            }
            if (a == null || a.Name != from || !IsCase(a.Id) || a.Crimes == null || Find(a.Id) != null || Album.HasPosterOf(a.Id))
                return;
            a.Day = Mathf.Clamp(a.Day, 0, 99999);
            a.Crimes.RemoveAll(c => c == null);
            if (a.Crimes.Count > MaxCrimes)
                a.Crimes.RemoveRange(MaxCrimes, a.Crimes.Count - MaxCrimes);
            Cases.Add(new Case { Arrest = a, Mug = Snapshot.FromJpg(jpg), Since = Time.unscaledTime });
            if (EarlyFines.Remove(a.Id, out (string from, string body) early))
                OnFine(early.from, early.body);
            while (Cases.Count > Remembered)
            {
                Prompt.Withdraw("poster " + Cases[0].Arrest.Id);
                Destroy(Cases[0]);
                Cases.RemoveAt(0);
            }

            string text = Text.Pick($"{Ui.Name(from)}'s wanted poster is out", $"Saiu o cartaz de {Ui.Name(from)}");
            if (Me.InTrouble)
                Feed.System(text);
            else
                Prompt.Ask("poster " + a.Id, text, Text.Pick("see it", "ver"), Text.Pick("later", "depois"), () =>
                {
                    Open(a.Id);
                    // It can't open while driving, on the phone or at a station.
                    if (!Viewer.IsOpen)
                        SayItWaits();
                }, SayItWaits, 20f);
        }

        private static void SayItWaits() => Feed.System(Text.Pick("It's waiting in the album", "Ele fica esperando no álbum"));

        private static bool IsCase(string id)
        {
            if (id == null || id.Length != 8)
                return false;
            foreach (char c in id)
                if (!Uri.IsHexDigit(c))
                    return false;
            return true;
        }

        private static Case Find(string id) => Cases.Find(c => c.Arrest.Id == id);

        private static void OnFine(string from, string body)
        {
            string[] parts = body.Split('|');
            if (parts.Length != 3 || !IsCase(parts[0]) || !Amount(parts[1], out float fine) || !Amount(parts[2], out float paid))
                return;
            Case c = Find(parts[0]);
            if (c == null && EarlyFines.Count < Remembered)
                EarlyFines[parts[0]] = (from, body);
            if (c == null || c.Arrest.Name != from)
                return;
            c.Fine = fine;
            c.Paid = Mathf.Min(paid, fine);
            c.FineAt = Time.unscaledTime;
        }

        private static bool Amount(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 0f && v < 10000000f;

        private static bool IsFirstViewer(string arrested)
        {
            foreach (Player p in Peers.Others())
                if (p.PlayerName != arrested && Peers.Ready(p.PlayerName) && string.CompareOrdinal(p.PlayerName, Net.LocalName) < 0)
                    return false;
            return true;
        }

        private static void Close(string id)
        {
            Case c = Find(id);
            Prompt.Withdraw("poster " + id);
            // It stays while there is still a fine to pay back.
            if (c == null)
                return;
            c.Finishing = true;
            c.ToPrint = null;
        }

        /// <summary>The posters that still wait for their last line, for the top of the album.</summary>
        public static List<Panel.Row> Rows()
        {
            var rows = new List<Panel.Row>();
            foreach (Case c in Cases)
            {
                if (c.Finishing && !CanPay(c))
                    continue;
                string id = c.Arrest.Id;
                rows.Add(new Panel.Row
                {
                    Key = "case " + id,
                    Text = Text.Pick($"{Ui.Name(c.Arrest.Name)}'s wanted poster", $"Cartaz de {Ui.Name(c.Arrest.Name)}"),
                    Detail = c.Finishing ? Text.Pick("You can still pay the fine", "Ainda dá pra pagar a multa") : Text.Pick("The last line is missing", "Falta a última linha"),
                    Right = Album.DayName(c.Arrest.Day),
                    Dot = new Color(0.86f, 0.3f, 0.26f),
                    DotLetter = "★",
                    Picture = () => DraftOf(c),
                    ConfirmLabel = c.Finishing ? null : Text.Pick("open", "abrir"),
                    Confirm = c.Finishing ? null : () => Open(id),
                    ThirdLabel = PayLabel(c),
                    Third = CanPay(c) ? () => Pay(c) : (Action)null,
                });
            }
            return rows;
        }

        // ---- The card ----

        private static void Open(string id)
        {
            Case c = Find(id);
            if (c == null || c.Finishing)
                return;
            Panel.Close();
            Viewer.Open(new Viewer.Sheet
            {
                Valid = () => Find(id) == c && !c.Finishing,
                Picture = () => DraftOf(c),
                Title = () => Text.Pick("How should the poster end?", "Como termina o cartaz?"),
                Dress = Preview,
                Rows = () =>
                {
                    bool pay = CanPay(c);
                    var rows = new List<Panel.Row>();
                    for (int i = 0; i <= Lines.Length; i++)
                    {
                        int n = i;
                        bool own = i == Lines.Length;
                        rows.Add(new Panel.Row
                        {
                            Text = own ? Text.Pick("Something else…", "Outra coisa…") : LineAt(n),
                            ConfirmLabel = own ? Text.Pick("type", "digitar") : Text.Pick("print it", "imprimir"),
                            Confirm = own ? (() => Write.Ask(Text.Pick("The last line", "A última linha"), "", MaxLine, typed =>
                            {
                                if (typed.Length > 0 && !c.Finishing)
                                    Finish(c, Album.Cut(typed, MaxLine));
                            })) : () => Finish(c, LineAt(n)),
                            ThirdLabel = PayLabel(c),
                            Third = pay ? () => Pay(c) : (Action)null,
                        });
                    }
                    return rows;
                },
            });
        }

        private static string LineAt(int n) => n < Lines.Length ? Text.Pick(Lines[n].en, Lines[n].pt) : "…";

        // The chosen line in handwriting right on the unfinished poster.
        private static void Preview(RectTransform picture, int selected)
        {
            if (_overlay == null)
            {
                _overlay = Ui.Label(picture, 30f, TextAlignmentOptions.Center, true);
                _overlay.color = Ink;
            }
            float scale = picture.rect.width / Width;
            _overlay.rectTransform.At(0.5f, 1f, 0f, -LineTop * scale);
            _overlay.rectTransform.sizeDelta = new Vector2(LineWidth, LineHeight);
            _overlay.rectTransform.localScale = Vector3.one * scale;
            _overlay.rectTransform.localRotation = Quaternion.Euler(0f, 0f, LineTurn);
            if (_overlay.text == LineAt(selected))
                return;
            _overlay.text = LineAt(selected);
            Handwriting(_overlay);
        }

        private static void Handwriting(TextMeshProUGUI label)
        {
            label.enableAutoSizing = true;
            label.fontSizeMin = 22f;
            label.fontSizeMax = 46f;
            label.ByHand();
        }

        private static bool FineIsSettled(Case c) => c.Fine >= 0f || Time.unscaledTime - c.Since > FineWait;

        private static void Finish(Case c, string line)
        {
            c.Finishing = true;
            c.ToPrint = line;
            Prompt.Withdraw("poster " + c.Arrest.Id);
            Viewer.Close();
            if (!FineIsSettled(c))
                Feed.System(Text.Pick("It goes to print as soon as the fine is known", "Vai pra gráfica assim que sair a multa"));
        }

        private static void PrintIt(Case c)
        {
            string line = c.ToPrint;
            c.ToPrint = null;
            Press.Make(Width, Height, HavePaper, page => Lay(page, c, line, true), picture =>
            {
                // Somebody else was faster.
                if (Album.HasPosterOf(c.Arrest.Id))
                {
                    if (picture != null)
                        UnityEngine.Object.Destroy(picture);
                    return;
                }
                Album.Picture p = picture != null ? Album.Add(Snapshot.ToJpg(picture), Album.Poster, new List<string> { c.Arrest.Name }, line, c.Arrest.Id) : null;
                if (p != null)
                {
                    Announce(p);
                    return;
                }
                c.Finishing = false;
                c.Since = Time.unscaledTime;
            });
        }

        private static void Announce(Album.Picture p)
        {
            Feed.System(Text.Pick($"The wanted poster is in the album: {Album.Names(p.Who)}", $"O cartaz tá no álbum: {Album.Names(p.Who)}"));
            if (Me.InTrouble || Viewer.IsOpen || Panel.IsOpen)
                return;
            Glance.Show(Album.TextureOf(p.Id), Album.TitleOf(p), 9f);
            Effects.Notice();
        }

        // ---- The poster itself ----

        private const float LineTop = 736f, LineWidth = 584f, LineHeight = 98f, LineTurn = 1.4f;
        private static readonly Color Print = new Color(0.18f, 0.133f, 0.1f), Faded = new Color(0.37f, 0.29f, 0.21f), Red = new Color(0.6f, 0.125f, 0.1f), Ink = new Color(0.12f, 0.17f, 0.4f);

        private static bool English => Text.Pick("en", "pt") == "en";
        private static Texture2D Sheet() => Press.Drawing("poster", Width, Height, () => Paper.Old(Width, Height, 7));
        private static Texture2D Headline() => English ? Press.Drawing("WANTED", 600, 112, () => Paper.Lettering("WANTED", 600, 112, 0.35f, 1)) : Press.Drawing("PROCURA-SE", 600, 112, () => Paper.Lettering("PROCURA-SE", 600, 112, 0.35f, 1));
        private static Texture2D Stamp() => English ? Press.Drawing("BUSTED", 300, 84, () => Paper.Lettering("BUSTED", 300, 84, 0.5f, 2)) : Press.Drawing("DANÇOU", 300, 104, () => Paper.Lettering("DANÇOU", 300, 104, 0.5f, 2));

        // Asking for all three at once lets them be drawn side by side.
        private static bool HavePaper() => Sheet() != null & Headline() != null & Stamp() != null;

        private static Texture2D DraftOf(Case c)
        {
            string look = Text.Pick("en", "pt") + (c.Fine < 0f ? "?" : Text.Money(c.Fine));
            if (c.DraftLook == look || c.Drafting)
                return c.Draft;
            c.Drafting = true;
            Press.Make(Width, Height, HavePaper, page => Lay(page, c, "", false), picture =>
            {
                c.Drafting = false;
                c.DraftLook = look;
                if (!Cases.Contains(c))
                {
                    if (picture != null)
                        UnityEngine.Object.Destroy(picture);
                    return;
                }
                if (c.Draft != null)
                    UnityEngine.Object.Destroy(c.Draft);
                c.Draft = picture;
            });
            return c.Draft;
        }

        private static void Lay(RectTransform page, Case c, string line, bool finished)
        {
            Press.Picture(page, Sheet(), Width, Height);
            Edge(page, 34f, 5f);
            Edge(page, 44f, 2f);
            TextMeshProUGUI office = Press.Line(page, Text.Pick("HYLAND POINT POLICE", "POLÍCIA DE HYLAND POINT"), 22f, 60f, 56f, 600f, 34f, Print, TextAlignmentOptions.Center);
            office.fontStyle = FontStyles.Bold;
            office.characterSpacing = 8f;
            Press.Picture(page, Headline(), 600f, 112f, Print).rectTransform.From(60f, 96f);
            Press.Bar(page, 600f, 3f, Print).From(60f, 222f);

            Press.Bar(page, 312f, 312f, Print).From(60f, 244f);
            Press.Bar(page, 306f, 306f, new Color(0.94f, 0.9f, 0.8f)).From(63f, 247f);
            if (c.Mug != null)
                Press.Picture(page, c.Mug, 300f, 300f).rectTransform.From(66f, 250f);

            const float left = 396f, width = 264f;
            TextMeshProUGUI name = Press.Line(page, Ui.Safe(c.Arrest.Name.ToUpperInvariant()), 34f, left, 240f, width, 44f, Print);
            name.fontStyle = FontStyles.Bold;
            Press.Line(page, $"{Album.DayName(c.Arrest.Day).ToUpperInvariant()}  •  {Text.Pick("CASE", "CASO")} {c.Arrest.Id.Substring(0, 4).ToUpperInvariant()}", 17f, left, 284f, width, 26f, Faded);
            Press.Bar(page, width, 2f, Print).From(left, 316f);
            float top = 328f;
            List<Charge> crimes = c.Arrest.Crimes;
            int shown = crimes.Count > CrimesShown ? CrimesShown - 1 : crimes.Count;
            // A short list has room for long names on two lines.
            bool roomy = crimes.Count <= 4;
            float step = roomy ? 56f : 32f, high = step - 2f, letters = roomy ? 21f : 19f;
            for (int i = 0; i < shown; i++, top += step)
            {
                bool many = crimes[i].Count > 1;
                TextAlignmentOptions side = roomy ? TextAlignmentOptions.TopLeft : TextAlignmentOptions.Left;
                Press.Line(page, "•", letters, left, top, 18f, high, Print, side);
                Press.Line(page, Ui.Safe(CrimeName(crimes[i])), letters, left + 20f, top, width - (many ? 62f : 20f), high, Print, side).enableWordWrapping = roomy;
                if (many)
                    Press.Line(page, "×" + Mathf.Min(crimes[i].Count, 999), letters, left + width - 40f, top, 40f, high, Print, roomy ? TextAlignmentOptions.TopRight : TextAlignmentOptions.Right).fontStyle = FontStyles.Bold;
            }
            if (shown < crimes.Count)
                Press.Line(page, Text.Pick($"and {crimes.Count - shown} more", $"e mais {crimes.Count - shown}"), 17f, left + 20f, top, width - 20f, 30f, Faded);
            else if (crimes.Count == 0)
                Press.Line(page, Text.Pick("Still finding out", "Ainda apurando"), 19f, left, top, width, 30f, Print);

            Press.Bar(page, 600f, 2f, Print).From(60f, 576f);
            bool offers = c.Fine >= 1f;
            TextMeshProUGUI reward = Press.Line(page, Text.Pick("REWARD", "RECOMPENSA"), 24f, 64f, 588f, 330f, 34f, Print);
            reward.fontStyle = FontStyles.Bold;
            reward.characterSpacing = 6f;
            TextMeshProUGUI amount = Press.Line(page, offers ? Text.Money(c.Fine) : c.Fine >= 0f ? Text.Pick("A HUG", "UM ABRAÇO") : Text.Pick("TO BE AGREED", "A COMBINAR"), offers ? 76f : 48f, 62f, 618f, 330f, 92f, Red);
            amount.fontStyle = FontStyles.Bold;
            Press.Bar(page, 600f, 2f, Print).From(60f, 716f);

            RectTransform stamp = Ui.Box(page, "Stamp", new Vector2(246f, 100f)).From(414f, 594f);
            stamp.pivot = new Vector2(0.5f, 0.5f);
            stamp.anchoredPosition = new Vector2(534f, -646f);
            stamp.localRotation = Quaternion.Euler(0f, 0f, 9f);
            Color stamped = new Color(0.68f, 0.12f, 0.1f, 0.88f);
            Frame(stamp, 246f, 100f, 5f, stamped);
            Press.Picture(stamp, Stamp(), 210f, English ? 60f : 74f, stamped).rectTransform.anchoredPosition = new Vector2(0f, English ? 0f : -3f);

            if (finished && line.Length > 0)
            {
                TextMeshProUGUI written = Ui.Label(page, 30f, TextAlignmentOptions.Center, true);
                written.color = Ink;
                written.text = Ui.Safe(line);
                written.rectTransform.sizeDelta = new Vector2(LineWidth, LineHeight);
                written.rectTransform.At(0.5f, 1f, 0f, -LineTop);
                written.rectTransform.localRotation = Quaternion.Euler(0f, 0f, LineTurn);
                Handwriting(written);
                TextMeshProUGUI signed = Press.Line(page, "– " + Ui.Safe(Net.LocalName), 34f, 360f, 838f, 290f, 44f, Ink, TextAlignmentOptions.Right);
                signed.ByHand();
            }
            Press.Line(page, Text.Pick("Hand this poster in at the counter", "Entregue este cartaz no balcão"), 15f, 60f, 884f, 600f, 24f, Faded, TextAlignmentOptions.Center);
        }

        private static void Edge(RectTransform page, float inset, float thick)
        {
            RectTransform box = Ui.Box(page, "Edge", new Vector2(Width - inset * 2f, Height - inset * 2f));
            Frame(box, box.sizeDelta.x, box.sizeDelta.y, thick, Print);
        }

        private static void Frame(RectTransform box, float width, float height, float thick, Color color)
        {
            Press.Bar(box, width, thick, color).At(0.5f, 1f);
            Press.Bar(box, width, thick, color).At(0.5f, 0f);
            Press.Bar(box, thick, height - thick * 2f, color).At(0f, 0.5f);
            Press.Bar(box, thick, height - thick * 2f, color).At(1f, 0.5f);
        }

        private static string CrimeName(Charge charge)
        {
            try
            {
                ArrestNoticeScreen notice = Singleton<ArrestNoticeScreen>.Instance;
                if (charge.Id != null && KnownCrimes.TryGetValue(charge.Id, out Func<Crime> make) && notice != null && notice._crimeNamesTable != null)
                {
                    string name = make().GetLocalizedName(notice._crimeNamesTable.TableReference);
                    if (!string.IsNullOrEmpty(name))
                        return Album.Cut(name, 60);
                }
            }
            catch (Exception e)
            {
                Mod.Log.Warning("The name of a crime could not be found: " + e.Message);
            }
            string sent = Album.Cut(charge.Name, 60);
            return sent.Length > 0 ? Text.Display(sent) : Text.Pick("Mysterious crime", "Crime misterioso");
        }

        // ---- Paying the fine back ----

        private static bool CanPay(Case c) =>
            c.Paid >= 1f && !c.Settled && !c.Asked && Time.unscaledTime - c.FineAt < PaySeconds && Peers.IsHere(c.Arrest.Name);

        private static string PayLabel(Case c) => c.Paid < 1f ? null : Text.Pick($"pay the fine ({Text.Money(c.Paid)})", $"pagar a multa ({Text.Money(c.Paid)})");

        // The arrested player's PC says yes to one payer only, so two partners can't both pay.
        private static void Pay(Case c)
        {
            if (!CanPay(c) || _asking >= 0f || !Peers.Check(c.Arrest.Name))
                return;
            if (Affordable(c) < 1f)
            {
                Feed.System(Text.Pick("You don't have any cash on you", "Você tá sem dinheiro vivo"));
                return;
            }
            _askedCase = c.Arrest.Id;
            _asking = Time.unscaledTime + AnswerSeconds;
            Net.Send(PayMessage, Net.LocalName, c.Arrest.Name, _askedCase, "ask");
        }

        private static float Affordable(Case c)
        {
            MoneyManager money = NetworkSingleton<MoneyManager>.Instance;
            return money != null ? Mathf.Floor(Mathf.Min(Mathf.Round(c.Paid), money.cashBalance)) : 0f;
        }

        private static void OnPay(string who, string to, string arrest, string what)
        {
            if (to != Net.LocalName)
                return;
            if (what == "ask")
            {
                bool mine = _mine != null && _mine.Id == arrest && Peers.IsHere(who) && (_promised == null || _promised == who);
                if (mine)
                    _promised = who;
                Net.Send(PayMessage, Net.LocalName, who, arrest, mine ? "ok" : "no");
                return;
            }
            Case c = Find(arrest);
            if (_asking < 0f || arrest != _askedCase || c == null || c.Arrest.Name != who)
                return;
            _asking = -1f;
            c.Asked = true;
            if (what != "ok")
            {
                Feed.System(Text.Pick("That fine can't be paid any more", "Essa multa não dá mais pra pagar"));
                return;
            }
            float amount = Affordable(c);
            if (amount < 1f || c.Settled)
            {
                c.Asked = false;
                return;
            }
            Give.Cash(who, amount, "f" + arrest, "fine", arrived =>
            {
                c.Settled = c.Asked = arrived;
                Feed.System(arrived
                    ? Text.Pick($"You paid {Ui.Name(who)}'s fine: {Text.Money(amount)}", $"Você pagou a multa de {Ui.Name(who)}: {Text.Money(amount)}")
                    : Text.Pick("The fine wasn't paid, the cash is back with you", "A multa não foi paga, a grana voltou pra você"));
            });
        }

        private static void OnCash(string from, float amount, string id, string reason)
        {
            if (_mine == null || id != "f" + _mine.Id && reason != "fine")
                return;
            Feed.System(Text.Pick($"{Ui.Name(from)} paid your fine: {Text.Money(amount)}", $"{Ui.Name(from)} pagou sua multa: {Text.Money(amount)}"));
        }
    }
}
