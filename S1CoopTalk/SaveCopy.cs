using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Il2CppFishNet;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.GameTime;
using Il2CppScheduleOne.Networking;
using Il2CppScheduleOne.Persistence;
using Il2CppScheduleOne.PlayerScripts;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// Sends a copy of the world to the partner, so that either of the two can host it with their own character. Whoever
    /// hosts sends, and the other one is asked first. Also remembers which of the two copies got further. Everything that
    /// touches files is in SavePacker.
    /// </summary>
    public static class SaveCopy
    {
        private const string Card = "save.card", Have = "save.have", Offer = "save.offer", Answer = "save.answer", Part = "save.part", Result = "save.result",
            Halt = "save.stop", Key = "savecopy";
        private const int PartBytes = 15000, Players = 2, SideOrder = 90, PlaceWaitMs = 8000;
        private const float PollSeconds = 0.2f, AskSeconds = 40f, AnswerSeconds = 90f, SaveSeconds = 60f, WaitSeconds = 160f, PartSeconds = 300f, CheckSeconds = 90f,
            LeftSeconds = 6f, WarnSeconds = 30f, SureSeconds = 4f, PlayedOnSeconds = 60f;

        private enum Step { Ask, Save, Pack, Send, Check, Wait, Get, Place }

        private sealed class Job
        {
            public string Id = "", With = "", WithId = "", World = "", Slot = "", Mail, Hash, Trouble;
            public bool Sending, Local, Saved, Settled;
            public Step Step;
            public int Day, Next, Count;
            public double Played;
            public float Since, MissingSince = -1f, Progress = -1f;
            public byte[] Packed;
            public MemoryStream Got;
            public Task<byte[]> Packing;
            public Task<int> Placing;
        }

        private sealed class Asked
        {
            public string Id, From, World;
            public int Day;
            public bool Full;
        }

        /// <summary>What was true when the last copy went from one to the other, for one world and one partner.</summary>
        public sealed class Record
        {
            public string Name { get; set; } = "";
            /// <summary>The day the partner had when we last met, 0 for none.</summary>
            public int Day { get; set; }
            /// <summary>Seconds played in every slot of this world on this PC, when the copy was made.</summary>
            public Dictionary<string, double> Slots { get; set; } = new Dictionary<string, double>();
        }

        private static readonly Dictionary<string, (SavedWorld world, bool playedOn)> Theirs = new Dictionary<string, (SavedWorld, bool)>();
        private static readonly HashSet<string> Told = new HashSet<string>();
        private static Dictionary<string, Record> _records;
        private static List<(string path, SavePacker.Note note)> _waiting;
        private static Job _job;
        private static Asked _asked;
        private static SavedWorld _here, _mine;
        private static string _host = "", _world = "", _sure;
        private static float _nextPoll, _warnedUntil, _sureUntil;

        public static void Install()
        {
            Mail.On(Card, OnCard);
            Mail.On(Have, OnHave);
            Mail.On(Offer, OnOffer);
            Mail.On(Answer, OnAnswer);
            Mail.On(Part, OnPart);
            Mail.On(Result, OnResult);
            Mail.On(Halt, OnHalt);
            Peers.Arrived += Meet;
            Menus.AddTab(4, new Panel.Tab
            {
                Name = Key,
                Title = () => Text.Pick("Save copy", "Cópia do save"),
                Note = () => Text.Pick("A new save on the other PC with this same world, so either of you can host it.", "Um save novo no outro PC com este mesmo mundo, pra qualquer um hospedar."),
                Rows = Rows,
            });
            try
            {
                SavePacker.CleanUp();
            }
            catch (Exception e)
            {
                Mod.Log.Warning("An unfinished save copy could not be cleared away: " + e.Message);
            }
        }

        public static void Reset()
        {
            // The menu reads the save slots only once. A copy that lands after that would leave its slot looking empty, and a new
            // game there would delete it.
            if (_job?.Placing != null)
            {
                Task.WaitAny(new Task[] { _job.Placing }, PlaceWaitMs);
                if (_job.Placing.IsFaulted)
                    Mod.Log.Warning("A save copy could not be put into a slot: " + _job.Placing.Exception.GetBaseException().Message);
            }
            _job = null;
            _asked = null;
            _here = _mine = null;
            _host = _world = "";
            _records = null;
            _waiting = null;
            _sure = null;
            _warnedUntil = 0f;
            Theirs.Clear();
            Told.Clear();
        }

        // ---- Which world this is, and who has how much of it ----

        /// <summary>The world being played, on the PC that hosts it.</summary>
        private static SavedWorld Here
        {
            get
            {
                LoadManager loads = PersistentSingleton<LoadManager>.Instance;
                if (!SavePacker.Ready || !InstanceFinder.IsServer || loads == null || string.IsNullOrEmpty(loads.LoadedGameFolderPath))
                    return null;
                _here ??= SavePacker.Read(loads.LoadedGameFolderPath);
                TimeManager time = NetworkSingleton<TimeManager>.Instance;
                if (_here != null && time != null)
                {
                    _here.Day = time.ElapsedDays + 1;
                    _here.Played = Math.Max(_here.Played, time.Playtime);
                }
                return _here;
            }
        }

        private static Dictionary<string, Record> Records
        {
            get
            {
                if (_records != null)
                    return _records;
                try
                {
                    _records = JsonSerializer.Deserialize<Dictionary<string, Record>>(SavePacker.ReadText(SavePacker.Notes, RecordFile));
                }
                catch (Exception)
                {
                    // Not there yet, or damaged. It only holds what the menu says about days, so starting over is fine.
                }
                return _records ??= new Dictionary<string, Record>();
            }
        }

        // Two people can play on one PC, each with their own saves.
        private static string RecordFile => $"copies_{Player.Local.PlayerCode}.json";

        private static Record RecordOf(string world, string partnerId, bool create = false)
        {
            string key = world + "_" + partnerId;
            if (!Records.TryGetValue(key, out Record r) && create)
                Records[key] = r = new Record();
            return r;
        }

        private static void WriteRecords()
        {
            try
            {
                SavePacker.WriteText(SavePacker.Notes, RecordFile, JsonSerializer.Serialize(Records));
            }
            catch (Exception e)
            {
                Mod.Log.Warning("The notes about save copies could not be written: " + e.Message);
            }
        }

        private static bool PlayedOn(SavedWorld w, Record sinceCopy) =>
            w != null && sinceCopy != null && sinceCopy.Slots.TryGetValue(w.Slot, out double then) && w.Played > then + PlayedOnSeconds;

        private static string IdOf(string player) => Peers.Find(player)?.PlayerCode ?? "";

        private static string Pack(SavedWorld w, bool playedOn) =>
            w == null ? "" : string.Join("|", w.Key, w.Day.ToString(CultureInfo.InvariantCulture), w.Played.ToString("F0", CultureInfo.InvariantCulture), playedOn ? "1" : "0");

        private static SavedWorld Unpack(string body, out bool playedOn)
        {
            string[] f = body.Split('|');
            playedOn = f.Length > 3 && f[3] == "1";
            return f.Length > 3 && int.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int day) && day > 0
                && double.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double played)
                ? new SavedWorld { Key = f[0], Day = day, Played = played } : null;
        }

        /// <summary>The host tells whoever arrives which world this is, and hears back what they have of it.</summary>
        private static void Meet(string who)
        {
            SavedWorld here = Here;
            if (here != null)
                Mail.Send(who, Card, Pack(here, false));
        }

        private static void OnCard(string from, string body)
        {
            SavedWorld theirs = Unpack(body, out _);
            if (InstanceFinder.IsServer || !SavePacker.Ready || theirs == null)
                return;
            _host = from;
            _world = theirs.Key;
            LookAndTell();
            if (_mine != null && _mine.Played > theirs.Played + PlayedOnSeconds && Told.Add(from))
                Feed.System(Text.Pick($"Your own PC has this world further along: day {_mine.Day}, here it's day {theirs.Day}", $"No seu PC este mundo tá mais à frente: dia {_mine.Day}, aqui é o dia {theirs.Day}"));
        }

        // With several copies of one world, the one played last is the one that counts.
        private static void LookAndTell()
        {
            _mine = null;
            foreach (SavedWorld w in SavePacker.SlotsWith(_world))
                if (_mine == null || w.LastUsed > _mine.LastUsed)
                    _mine = w;
            if (Peers.IsHere(_host))
                Mail.Send(_host, Have, Pack(_mine, PlayedOn(_mine, RecordOf(_world, IdOf(_host)))));
        }

        private static void OnHave(string from, string body)
        {
            SavedWorld here = Here;
            string id = IdOf(from);
            if (here == null || id.Length == 0)
                return;
            SavedWorld theirs = Unpack(body, out bool playedOn);
            if (theirs != null && theirs.Key != here.Key)
                theirs = null;
            Theirs[from] = (theirs, playedOn);
            Record r = RecordOf(here.Key, id, theirs != null);
            if (r != null && (r.Name != from || r.Day != (theirs?.Day ?? 0)))
            {
                r.Name = from;
                r.Day = theirs?.Day ?? 0;
                WriteRecords();
            }
            if (theirs == null || theirs.Played <= here.Played + PlayedOnSeconds && !(playedOn && PlayedOn(here, r)) || !Told.Add(from))
                return;
            string name = Ui.Name(from);
            Feed.System(playedOn && PlayedOn(here, r)
                ? Text.Pick($"You and {name} both played on after the last copy: day {here.Day} here, day {theirs.Day} there", $"Você e {name} jogaram depois da última cópia: aqui é o dia {here.Day}, lá é o dia {theirs.Day}")
                : Text.Pick($"{name} has this world further along: day {theirs.Day}, here it's day {here.Day}. To go on from there, {name} hosts.", $"{name} tem este mundo mais à frente: dia {theirs.Day}, aqui é o dia {here.Day}. Pra seguir de lá, {name} hospeda."));
        }

        // ---- The host sends ----

        /// <summary>What keeps a copy from going out right now, or null.</summary>
        private static string Hindrance()
        {
            int others = Peers.Others().Count;
            if (others == 0)
                return Text.Pick("Needs somebody else in the game", "Precisa de mais alguém no jogo");
            if (others >= Players || TooMany)
                return Text.Pick("Only with just the two of you in the game", "Só com vocês dois no jogo, sem mais ninguém");
            return null;
        }

        // The save goes only to the partner, but the lobby chat it may travel through reaches everybody in the lobby.
        private static bool TooMany
        {
            get
            {
                Lobby lobby = PersistentSingleton<Lobby>.Instance;
                return Peers.Others().Count >= Players || (lobby != null && lobby.IsInLobby && lobby.PlayerCount > Players);
            }
        }

        /// <summary>Nobody is asleep, arrested or knocked out, and the game is not saving, so a save is a normal one.</summary>
        private static bool Calm
        {
            get
            {
                SaveManager saves = PersistentSingleton<SaveManager>.Instance;
                if (saves == null || saves.IsSaving || (NetworkSingleton<SleepController>.InstanceExists && NetworkSingleton<SleepController>.Instance.IsSleepInProgress))
                    return false;
                foreach (Player p in Player.PlayerList)
                    if (p != null && (p.IsSleeping || p.IsArrested || p.IsUnconscious))
                        return false;
                return true;
            }
        }

        /// <summary>What the host should know before an unwise copy goes out, or null.</summary>
        private static string Doubt(string who)
        {
            SavedWorld here = Here;
            if (here == null || !Theirs.TryGetValue(who, out (SavedWorld world, bool playedOn) t) || t.world == null)
                return null;
            if (t.playedOn && PlayedOn(here, RecordOf(here.Key, IdOf(who))))
                return Text.Pick("You both played on after the last copy", "Vocês dois jogaram depois da última cópia");
            if (t.world.Played > here.Played + PlayedOnSeconds)
                return Text.Pick($"{Ui.Name(who)} already has a later day than this", $"{Ui.Name(who)} já tem um dia mais novo que este");
            return null;
        }

        private static void Begin(string who)
        {
            if (_job != null || !Peers.Check(who))
                return;
            SavedWorld here = Here;
            string partner = IdOf(who);
            if (!Calm || here == null || partner.Length == 0 || Hindrance() != null)
            {
                Feed.System(Text.Pick("Not right now, the game is busy. Try again in a moment.", "Agora não dá, o jogo tá ocupado. Tenta de novo daqui a pouco."));
                return;
            }
            if (Doubt(who) != null && Time.unscaledTime > _warnedUntil)
            {
                _warnedUntil = Time.unscaledTime + WarnSeconds;
                Panel.Refresh();
                return;
            }
            _warnedUntil = 0f;
            var job = new Job { Id = Guid.NewGuid().ToString("N").Substring(0, 8), With = who, WithId = partner, World = here.Key, Sending = true };
            _job = job;
            Go(Step.Ask);
            job.Mail = Mail.Send(who, Offer, $"{job.Id}|{here.Key}|{here.Day}|{Application.version}", null, () => job.Trouble = "left", AnswerSeconds);
        }

        private static void OnAnswer(string from, string body)
        {
            string[] f = body.Split('|');
            if (f.Length < 2)
                return;
            if (!IsAbout(f[0], from, true) || _job.Step != Step.Ask)
            {
                // Called off in the meantime. The other side must not wait for something that will never come.
                if (f[1] == "yes")
                    Mail.Send(from, Halt, f[0] + "|stopped");
                return;
            }
            if (f[1] == "yes")
                Go(Step.Save);
            else if (f[1] == "no")
            {
                Drop();
                Feed.System(Text.Pick($"{Ui.Name(from)} doesn't want the copy right now", $"{Ui.Name(from)} não quer a cópia agora"));
            }
            else
                GiveUp(f[1], false);
        }

        // Saves the game and then reads the whole save at once, so that the copy is one moment and not a mix of two.
        private static void SaveAndPack(Job job)
        {
            SaveManager saves = PersistentSingleton<SaveManager>.Instance;
            if (!job.Saved)
            {
                if (!Calm)
                    return;
                saves.Save();
                job.Saved = true;
                if (!saves.IsSaving)
                    GiveUp("save", true);
                return;
            }
            // One look later everything that takes notes after a save has done so too.
            if (saves.IsSaving || !job.Settled)
            {
                job.Settled = !saves.IsSaving;
                return;
            }
            string folder = PersistentSingleton<LoadManager>.Instance.LoadedGameFolderPath;
            SavedWorld saved = SaveManager.SaveError ? null : SavePacker.Read(folder);
            if (saved == null || saved.Key != job.World)
            {
                GiveUp("save", true);
                return;
            }
            job.Slot = saved.Slot;
            job.Day = saved.Day;
            job.Played = saved.Played;
            Dictionary<string, byte[]> files;
            try
            {
                files = SavePacker.ReadAll(folder);
            }
            catch (Exception e)
            {
                Mod.Log.Warning("The save could not be read for a copy: " + e.Message);
                GiveUp("files", true);
                return;
            }
            var note = new SavePacker.Note
            {
                Game = Application.version, World = saved.Key, Day = saved.Day, Played = saved.Played, From = Player.Local.PlayerCode, To = job.WithId, FromName = Net.LocalName,
                Notes = SavePacker.WorldNotes(), Slot = saved.Slot, Written = saved.Written.Ticks,
            };
            job.Packing = Task.Run(() => SavePacker.Pack(files, note));
            Go(Step.Pack);
        }

        private static void SendNext(Job job)
        {
            if (_job != job)
                return;
            job.Since = Time.unscaledTime;
            if (job.Next == job.Count)
            {
                Go(Step.Check);
                return;
            }
            int part = job.Next++, start = part * PartBytes;
            string data = Convert.ToBase64String(job.Packed, start, Math.Min(PartBytes, job.Packed.Length - start));
            job.Mail = Mail.Send(job.With, Part, $"{job.Id}|{part}|{job.Count}|{job.Hash}|{data}", () => SendNext(job), () => job.Trouble = "late", PartSeconds, done =>
            {
                job.Since = Time.unscaledTime;
                job.Progress = (part + done) / job.Count;
            });
        }

        private static void OnResult(string from, string body)
        {
            string[] f = body.Split('|');
            // It can be here before the confirmation of the last part.
            if (f.Length < 2 || !int.TryParse(f[1], out int slot) || !IsAbout(f[0], from, true) || (_job.Step != Step.Check && _job.Step != Step.Send))
                return;
            Job job = _job;
            Drop();
            Remember(job);
            if (slot > 0)
            {
                // For the day this player joins there.
                Store.Write();
                SavePacker.CarryNotes(SavePacker.Notes, SavePacker.NotesName(job.Slot, job.World), SavePacker.NotesName("SaveGame_" + slot, job.World, job.WithId), null);
            }
            Feed.System(slot > 0
                ? Text.Pick($"{Ui.Name(from)} has the copy of day {job.Day} now", $"{Ui.Name(from)} já tem a cópia do dia {job.Day}")
                : Text.Pick($"{Ui.Name(from)} got the copy, it only needs a free save slot there", $"{Ui.Name(from)} recebeu a cópia, só falta um espaço livre nos saves de lá"));
            Effects.Chime();
        }

        // ---- The partner gets it ----

        private static void OnOffer(string from, string body)
        {
            string[] f = body.Split('|');
            if (f.Length < 4 || !int.TryParse(f[2], out int day))
                return;
            string slots = SavePacker.Slots;
            string no = _job != null || InstanceFinder.IsServer ? "busy" : f[3] != Application.version ? "version" : slots == null ? "folder" : null;
            if (no != null)
            {
                Mail.Send(from, Answer, f[0] + "|" + no);
                return;
            }
            _asked = new Asked { Id = f[0], From = from, World = f[1], Day = day, Full = SavePacker.FreeSlot(slots) == null };
            Prompt.Ask(Key, Question(), Text.Pick("take it", "aceitar"), Text.Pick("not now", "agora não"), () => Reply(true), () => Reply(false), AskSeconds);
            Effects.Notice();
        }

        private static string Question()
        {
            string name = Ui.Name(_asked.From);
            string text = Text.Pick($"{name} wants to send you a copy of this world (day {_asked.Day})", $"{name} quer te mandar uma cópia deste mundo (dia {_asked.Day})");
            string more = Extra();
            return more.Length > 0 ? $"{text}\n<size=80%>{more}</size>" : text;
        }

        private static string Extra() => _asked.Full
            ? Text.Pick("Your 5 save slots are taken, so it waits in the notebook for a free one.", "Seus 5 espaços de save tão ocupados, então ela espera um livre no caderno.")
            : _mine != null ? Text.Pick($"The day {_mine.Day} you already have stays as it is.", $"O dia {_mine.Day} que você já tem fica como tá.") : "";

        private static void Reply(bool yes)
        {
            if (_asked == null)
                return;
            Asked a = _asked;
            _asked = null;
            Prompt.Withdraw(Key);
            Mail.Send(a.From, Answer, a.Id + (yes ? "|yes" : "|no"));
            if (!yes)
                return;
            _job = new Job { Id = a.Id, With = a.From, WithId = IdOf(a.From), World = a.World, Day = a.Day };
            Go(Step.Wait);
        }

        private static void OnPart(string from, string body)
        {
            string[] f = body.Split('|', 5);
            if (f.Length != 5 || !IsAbout(f[0], from, false) || !int.TryParse(f[1], out int part) || !int.TryParse(f[2], out int count))
                return;
            Job job = _job;
            if (job.Step == Step.Wait)
            {
                job.Count = count;
                job.Hash = f[3];
                job.Got = new MemoryStream();
                Go(Step.Get);
            }
            if (job.Step != Step.Get)
                return;
            // The other side sends one part after the other, so one out of turn means that something is wrong.
            var data = new byte[PartBytes];
            if (part != job.Next || count != job.Count || count < 1 || count > SavePacker.MaxZip / PartBytes + 1 || !Convert.TryFromBase64String(f[4], data, out int bytes))
            {
                GiveUp("damaged", true);
                return;
            }
            job.Got.Write(data, 0, bytes);
            job.Next++;
            job.Since = Time.unscaledTime;
            job.Progress = (float)job.Next / count;
            if (job.Next < count)
                return;

            byte[] packed = job.Got.ToArray();
            string me = Player.Local.PlayerCode, them = job.WithId, game = Application.version, slots = SavePacker.Slots, workshop = SavePacker.Workshop, notes = SavePacker.Notes;
            if (SavePacker.Hash(packed) != job.Hash || slots == null)
            {
                GiveUp(slots == null ? "folder" : "damaged", true);
                return;
            }
            Store.Write();
            job.Placing = Task.Run(() => SavePacker.Receive(packed, them, me, game, slots, workshop, notes));
            Go(Step.Place);
        }

        private static void PlaceWaiting(string path, SavePacker.Note note)
        {
            if (_job != null || _asked != null)
                return;
            string slots = SavePacker.Slots;
            if (slots == null || SavePacker.FreeSlot(slots) == null)
            {
                Feed.System(slots == null ? Failure("folder", "") : Text.Pick("Still no free slot. Move an old SaveGame folder from AppData/LocalLow/TVGS/Schedule I/Saves to another place, then try again.", "Ainda sem espaço livre. Passa uma pasta SaveGame antiga de AppData/LocalLow/TVGS/Schedule I/Saves pra outro lugar e tenta de novo."));
                return;
            }
            string me = Player.Local.PlayerCode, game = Application.version, workshop = SavePacker.Workshop, notes = SavePacker.Notes;
            _job = new Job { With = note.FromName ?? "", WithId = note.From, World = note.World, Day = note.Day, Local = true };
            Store.Write();
            _job.Placing = Task.Run(() => SavePacker.PlaceWaiting(path, me, game, slots, workshop, notes));
            Go(Step.Place);
        }

        private static void DropWaiting(string path, bool sure)
        {
            // One that is being put in right now is still needed.
            if (_job != null)
                return;
            if (!sure)
            {
                _sure = path;
                _sureUntil = Time.unscaledTime + SureSeconds;
                return;
            }
            _sure = null;
            _waiting = null;
            SavePacker.DropWaiting(path);
        }

        private static void Placed(Job job)
        {
            _waiting = null;
            _sure = null;
            if (job.Placing.IsFaulted)
            {
                string why = WhyOf(job.Placing.Exception, "disk");
                GiveUp(job.Local && why == "version" ? "old" : why, !job.Local);
                return;
            }
            int slot = job.Placing.Result;
            Drop();
            if (!job.Local && Peers.IsHere(job.With))
                Mail.Send(job.With, Result, job.Id + "|" + slot.ToString(CultureInfo.InvariantCulture));
            if (slot == 0)
            {
                Feed.System(Text.Pick($"The copy of day {job.Day} waits in the notebook until one of your 5 save slots is free", $"A cópia do dia {job.Day} tá guardada no caderno até abrir um dos seus 5 espaços de save"));
                return;
            }
            Remember(job);
            Feed.System(Text.Pick($"Day {job.Day} is in slot {slot} of your saves now. Next time you can host it.", $"O dia {job.Day} tá no espaço {slot} dos seus saves. Da próxima vez dá pra você hospedar."));
            Effects.Chime();
            if (!InstanceFinder.IsServer && _world == job.World)
                LookAndTell();
        }

        // From here on, both sides can tell whether somebody played on in their copy.
        private static void Remember(Job job)
        {
            Record r = RecordOf(job.World, job.WithId, true);
            r.Name = job.With;
            r.Day = job.Day;
            r.Slots.Clear();
            foreach (SavedWorld w in SavePacker.SlotsWith(job.World))
                r.Slots[w.Slot] = w.Played;
            if (job.Sending)
                r.Slots[job.Slot] = job.Played;
            WriteRecords();
        }

        // ---- Both ----

        private static bool IsAbout(string id, string from, bool sending) => _job != null && _job.Id == id && _job.With == from && _job.Sending == sending && !_job.Local;

        private static void Go(Step step)
        {
            _job.Step = step;
            _job.Since = Time.unscaledTime;
            Panel.Refresh();
        }

        private static void Drop()
        {
            if (_job.Mail != null)
                Mail.Cancel(_job.Mail);
            _job = null;
            Side.Remove(Key);
            Panel.Refresh();
        }

        private static void GiveUp(string why, bool tell)
        {
            Job job = _job;
            Drop();
            if (tell && Peers.IsHere(job.With))
                Mail.Send(job.With, Halt, job.Id + "|" + why);
            Mod.Log.Warning($"Save copy ended: {why}");
            Feed.System(Failure(why, job.With));
        }

        private static void OnHalt(string from, string body)
        {
            string[] f = body.Split('|');
            if (f.Length < 2)
                return;
            if (_asked != null && _asked.Id == f[0] && _asked.From == from)
            {
                _asked = null;
                Prompt.Withdraw(Key);
            }
            // Once everything has arrived, the copy is complete whatever happens to the other side.
            else if (_job != null && _job.Id == f[0] && _job.With == from && _job.Step != Step.Place)
                GiveUp(f[1], false);
        }

        public static void Tick()
        {
            Job job = _job;
            if (Time.unscaledTime < _nextPoll || (job == null && _asked == null))
                return;
            float now = Time.unscaledTime;
            _nextPoll = now + PollSeconds;
            if (_asked != null && !Peers.IsHere(_asked.From))
            {
                _asked = null;
                Prompt.Withdraw(Key);
            }
            if (job == null)
                return;

            if (job.Step == Step.Place)
            {
                if (job.Placing.IsCompleted)
                    Placed(job);
                return;
            }
            job.MissingSince = Peers.IsHere(job.With) ? -1f : job.MissingSince < 0f ? now : job.MissingSince;
            bool gone = job.MissingSince >= 0f && now - job.MissingSince > LeftSeconds, late = now - job.Since > LimitOf(job.Step);
            if (job.Step == Step.Check)
            {
                // They have everything by now, so all that is missing is their word for it.
                if (gone || late)
                    GiveUp("unsure", false);
            }
            else if (job.Trouble != null || gone)
                GiveUp(job.MissingSince >= 0f ? "left" : job.Trouble, true);
            else if (TooMany)
                GiveUp("more", true);
            else if (late)
                GiveUp("late", true);
            else if (job.Step == Step.Save)
                SaveAndPack(job);
            else if (job.Step == Step.Pack && job.Packing.IsFaulted)
                GiveUp(WhyOf(job.Packing.Exception, "files"), true);
            else if (job.Step == Step.Pack && job.Packing.IsCompleted)
            {
                job.Packed = job.Packing.Result;
                job.Hash = SavePacker.Hash(job.Packed);
                job.Count = (job.Packed.Length + PartBytes - 1) / PartBytes;
                job.Progress = 0f;
                Go(Step.Send);
                SendNext(job);
            }
            if (_job != null)
                Side.Set(Key, SideOrder, Text.Pick("Save copy: ", "Cópia do save: ") + (Percent(_job) ?? Text.Pick("one moment", "só um momento")));
        }

        private static float LimitOf(Step step)
        {
            switch (step)
            {
                case Step.Ask: return AnswerSeconds;
                case Step.Save: return SaveSeconds;
                case Step.Wait: return WaitSeconds;
                case Step.Send:
                case Step.Get: return PartSeconds;
                default: return CheckSeconds;
            }
        }

        private static string Percent(Job job) => job.Progress >= 0f ? Mathf.FloorToInt(Mathf.Clamp01(job.Progress) * 100f) + "%" : null;

        private static string WhyOf(AggregateException e, string otherwise)
        {
            Exception inner = e.GetBaseException();
            Mod.Log.Warning("Save copy: " + inner);
            return inner is SavePacker.Refused r ? r.Why : otherwise;
        }

        private static string Failure(string why, string who)
        {
            string name = Ui.Name(who), reason;
            switch (why)
            {
                case "stopped": return Text.Pick("The save copy was called off. Nothing was changed.", "A cópia do save foi cancelada. Nada mudou.");
                case "unsure": return Text.Pick($"No word from {name} about the copy. If it arrived whole, it's in the saves over there.", $"Não deu pra confirmar a cópia com {name}. Se ela chegou inteira, já tá nos saves de lá.");
                case "left": reason = Text.Pick($"{name} left", $"{name} saiu"); break;
                case "more": reason = Text.Pick("somebody else joined", "entrou mais gente no jogo"); break;
                case "late": reason = Text.Pick("it took too long", "demorou demais"); break;
                case "busy": reason = Text.Pick("another copy is under way", "já tem outra cópia rolando"); break;
                case "version": reason = Text.Pick("you two have different versions of the game", "vocês tão com versões diferentes do jogo"); break;
                case "old": reason = Text.Pick("it's from another version of the game, ask for a new one", "ela é de outra versão do jogo, pede uma nova"); break;
                case "players": reason = Text.Pick("the save doesn't have a character for each of you yet", "o save ainda não tem um personagem pra cada um de vocês"); break;
                case "files": reason = Text.Pick("a file of the save is missing or can't be read", "falta um arquivo no save, ou não dá pra ler"); break;
                case "size": reason = Text.Pick("the save is too big to send", "o save é grande demais pra mandar"); break;
                case "save": reason = Text.Pick("the game couldn't save", "o jogo não conseguiu salvar"); break;
                case "disk": reason = Text.Pick("it couldn't be written to the disk", "não deu pra gravar no disco"); break;
                case "folder": reason = Text.Pick("the game hasn't found the save folder yet, restarting it helps", "o jogo ainda não achou a pasta dos saves, reiniciar ele resolve"); break;
                case "full": reason = Text.Pick("no save slot is free", "não tem espaço de save livre"); break;
                default: reason = Text.Pick("it arrived damaged", "ela chegou com defeito"); break;
            }
            return Text.Pick($"No save copy: {reason}. Nothing was changed.", $"A cópia do save não rolou: {reason}. Nada mudou.");
        }

        // ---- The page in the notebook ----

        private static string DayLabel(int day) => Text.Pick("day ", "dia ") + day.ToString(CultureInfo.InvariantCulture);

        private static List<Panel.Row> Rows()
        {
            var rows = new List<Panel.Row>
            {
                new Panel.Row { Key = "about", Heading = true, Text = Text.Pick("Each keeps their own character", "Cada um fica com o próprio personagem"), Detail = Text.Pick("Saves you already have stay as they are.", "Os saves que já existem não mudam.") },
            };
            if (!SavePacker.Ready)
                return rows;
            if (_asked != null)
                rows.Add(new Panel.Row
                {
                    Key = "asked", Text = Text.Pick($"{Ui.Name(_asked.From)} wants to send you a copy", $"{Ui.Name(_asked.From)} quer te mandar uma cópia"), Detail = Extra(), Right = DayLabel(_asked.Day),
                    ConfirmLabel = Text.Pick("take it", "aceitar"), Confirm = () => Reply(true), SecondLabel = Text.Pick("not now", "agora não"), Second = () => Reply(false),
                });
            if (_job != null)
                rows.Add(JobRow(_job));

            TimeManager time = NetworkSingleton<TimeManager>.Instance;
            if (time != null)
                rows.Add(new Panel.Row { Key = "here", Text = Text.Pick("This world", "Este mundo"), Right = DayLabel(time.ElapsedDays + 1) });
            if (InstanceFinder.IsServer)
                AddPartners(rows);
            else if (_world.Length > 0)
            {
                rows.Add(_mine == null
                    ? new Panel.Row { Key = "mine", Text = Text.Pick("You don't have this world on your PC yet", "Você ainda não tem este mundo no seu PC") }
                    : new Panel.Row { Key = "mine", Text = Text.Pick("The one on your PC", "O que tá no seu PC"), Detail = Text.Pick("slot ", "espaço ") + _mine.Slot.Substring(_mine.Slot.Length - 1), Right = DayLabel(_mine.Day) });
                if (_job == null && _asked == null)
                    rows.Add(new Panel.Row { Key = "how", Text = Text.Pick($"{Ui.Name(_host)} is hosting", $"{Ui.Name(_host)} tá hospedando"), Detail = Text.Pick("Whoever hosts can send a copy from this page.", "Quem hospeda pode mandar uma cópia por esta página.") });
            }
            AddWaiting(rows);
            return rows;
        }

        private static Panel.Row JobRow(Job job)
        {
            string name = Ui.Name(job.With), text;
            switch (job.Step)
            {
                case Step.Ask: text = Text.Pick($"Asking {name}…", $"Perguntando pra {name}…"); break;
                case Step.Save:
                case Step.Pack: text = Text.Pick("Saving and packing…", "Salvando e empacotando…"); break;
                case Step.Send: text = Text.Pick($"Sending it to {name}…", $"Mandando pra {name}…"); break;
                case Step.Check: text = Text.Pick($"{name}'s PC is checking it…", $"O PC de {name} tá conferindo…"); break;
                case Step.Wait: text = Text.Pick($"{name}'s PC is getting it ready…", $"O PC de {name} tá preparando a cópia…"); break;
                case Step.Get: text = Text.Pick($"Getting it from {name}…", $"Recebendo de {name}…"); break;
                default: text = Text.Pick("Checking it…", "Conferindo tudo…"); break;
            }
            var row = new Panel.Row { Key = "job", Text = text, Right = Percent(job) };
            if (job.Step != Step.Place && job.Step != Step.Check)
            {
                row.SecondLabel = Text.Pick("call it off", "cancelar");
                row.Second = () =>
                {
                    if (_job == job)
                        GiveUp("stopped", true);
                };
            }
            return row;
        }

        private static void AddPartners(List<Panel.Row> rows)
        {
            SavedWorld here = Here;
            if (here == null)
                return;
            foreach (Player p in Peers.Others())
            {
                string who = p.PlayerName, name = Ui.Name(who);
                if (Theirs.TryGetValue(who, out (SavedWorld world, bool playedOn) t))
                    rows.Add(new Panel.Row
                    {
                        Key = "has " + who, Text = t.world == null ? Text.Pick($"{name} doesn't have this world yet", $"{name} ainda não tem este mundo") : Text.Pick($"{name} has it too", $"{name} também tem"),
                        Right = t.world == null ? "" : DayLabel(t.world.Day),
                    });
            }
            // Those who are not here, as of the last time.
            foreach (KeyValuePair<string, Record> r in Records)
                if (r.Key.StartsWith(here.Key + "_") && r.Value.Day > 0 && !Peers.IsHere(r.Value.Name))
                    rows.Add(new Panel.Row { Key = "had " + r.Key, Text = Text.Pick($"{Ui.Name(r.Value.Name)} had, last time you met", $"{Ui.Name(r.Value.Name)} tinha, da última vez"), Right = DayLabel(r.Value.Day) });
            if (_job != null)
                return;

            string hindrance = Hindrance();
            if (hindrance != null)
            {
                rows.Add(new Panel.Row { Key = "send", Text = Text.Pick("Send a copy", "Mandar cópia"), Detail = hindrance });
                return;
            }
            string partner = Peers.Others()[0].PlayerName, doubt = Time.unscaledTime < _warnedUntil ? Doubt(partner) : null;
            if (doubt != null)
                rows.Add(new Panel.Row
                {
                    Key = "send", Text = doubt, Detail = Text.Pick($"The two can't be joined. This one goes to a new slot, {Ui.Name(partner)} keeps the other.", $"Não dá pra juntar os dois. Este vai pra um espaço novo e o outro fica com {Ui.Name(partner)}."),
                    ConfirmLabel = Text.Pick("send anyway", "mandar mesmo assim"), Confirm = () => Begin(partner), SecondLabel = Text.Pick("leave it", "deixar"), Second = () => _warnedUntil = 0f,
                });
            else
                rows.Add(new Panel.Row
                {
                    Key = "send", Text = Text.Pick($"Send {Ui.Name(partner)} a copy", $"Mandar cópia pra {Ui.Name(partner)}"),
                    Detail = Text.Pick("Best at the end of the evening: what you play later isn't in it.", "Melhor no fim da noite: o que jogarem depois não vai junto."),
                    ConfirmLabel = Text.Pick("send", "mandar"), Confirm = () => Begin(partner),
                });
        }

        private static void AddWaiting(List<Panel.Row> rows)
        {
            if (Player.Local == null)
                return;
            _waiting ??= SavePacker.Waiting(SavePacker.Notes, Player.Local.PlayerCode);
            foreach ((string path, SavePacker.Note note) w in _waiting)
            {
                bool sure = _sure == w.path && Time.unscaledTime < _sureUntil;
                rows.Add(new Panel.Row
                {
                    Key = "wait " + w.path, Text = Text.Pick($"Copy from {Ui.Name(w.note.FromName)}, waiting", $"Cópia de {Ui.Name(w.note.FromName)}, guardada"), Right = DayLabel(w.note.Day),
                    Detail = Text.Pick("Needs a free save slot.", "Precisa de um espaço de save livre."), ConfirmLabel = Text.Pick("put it in", "colocar nos saves"), Confirm = () => PlaceWaiting(w.path, w.note),
                    ThirdLabel = sure ? Text.Pick("really delete?", "apagar mesmo?") : Text.Pick("delete", "apagar"), Third = () => DropWaiting(w.path, sure),
                });
            }
        }
    }
}
