using System;
using System.Collections.Generic;
using System.Globalization;
using Il2CppScheduleOne;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.UI;
using Il2CppScheduleOne.UI.Phone;
using Il2CppScheduleOne.Vehicles;
using UnityEngine;
using Random = UnityEngine.Random;

namespace S1CoopTalk
{
    /// <summary>
    /// A radio in every car the players own, with the songs of the game's jukebox. The passenger picks the music, somebody
    /// alone in the car does it too. Every PC plays the song itself; only what is on and how far it is travels between them.
    /// </summary>
    public static class Radio
    {
        private const string Playing = "r0", Bouncing = "r1", Line = "radio";
        private const int Volumes = 5;
        private const float LookSeconds = 0.25f, HintIn = 6f, HintAfter = 4f, CalmSeconds = 5f, GameMusicSeconds = 1.5f, CrossSeconds = 1f;
        // Everybody starts a new song at the same moment, a little after it was picked.
        private const float LeadIn = 0.5f, SameSong = 0.5f, ChatDelay = 0.1f, MostDelay = 0.15f, PreloadBefore = 10f;
        private const float BurstSeconds = 0.3f, AgainSeconds = 2f, RepeatSeconds = 20f;
        private const float HearFrom = 45f, ForgetFrom = 55f, Outside = 0.6f, WhileTalking = 0.25f;
        private const float BounceFrom = 30f, StandsStill = 1f, DrivesOff = 2.5f, HoldRepeat = 3f, HoldLasts = 7f;

        private sealed class Car
        {
            public LandVehicle Body;
            public int Id;

            public Song Song;
            public bool On;
            /// <summary>It was playing when the last one got out.</summary>
            public bool LeftOn;
            public int Volume = 3;
            /// <summary>0 plays the songs in their order, anything else mixes them, the same way on every PC.</summary>
            public int Mix;
            /// <summary>The moment the song was at its beginning, on this PC's clock. While off, Position counts.</summary>
            public float Since, Position;

            // The last word: who said it, their count, and what is left to say.
            public string By = "";
            public int Number;
            public float SaidAt = -RepeatSeconds;
            public bool Changed, SayAgain;

            // What this PC sees, looked at a few times a second.
            public bool Occupied, Near;
            public float Distance, CalmAt;
            public bool NextIsLoaded;

            public string BounceBy = "";
            public float BounceUntil;

            public readonly CarSound Sound = new CarSound();
            public readonly CarBounce Bounce = new CarBounce();

            public float At => On ? Time.unscaledTime - Since : Position;
        }

        private static readonly List<Car> Cars = new List<Car>();
        private static Car _mine;
        private static bool _driving, _dj, _talking;
        private static float _nextLook, _calmAt, _gameMusic = 1f;

        private static bool _held, _saidHeld, _releaseAgain;
        private static float _heldSaidAt;

        private static RectTransform _box;
        private static HintLine _hints;
        private static float _hintUntil;

        public static void Install()
        {
            Net.On(Playing, OnPlaying);
            Net.On(Bouncing, OnBouncing);
            Peers.Arrived += OnArrived;
            Menus.AddPage(Menus.Spot.Together, 5, () => Text.Pick("Radio", "Rádio"), Page, () => _mine != null);
        }

        /// <summary>Everything goes silent and back to how the game had it.</summary>
        public static void Reset()
        {
            foreach (Car c in Cars)
                Drop(c);
            Cars.Clear();
            _mine = null;
            _driving = _dj = _talking = _held = _saidHeld = _releaseAgain = false;
            _nextLook = _calmAt = _hintUntil = 0f;
            _gameMusic = 1f;
            GameMusic.Reset();
            Songs.Reset();
            Side.Remove(Line);
            if (_box != null)
                _box.gameObject.SetActive(false);
        }

        private static void Drop(Car c)
        {
            c.Sound.End();
            c.Bounce.End();
        }

        public static void Tick()
        {
            try
            {
                Run(Time.unscaledTime);
            }
            catch (Exception)
            {
                Reset();
                throw;
            }
        }

        private static void Run(float now)
        {
            if (now >= _nextLook)
            {
                _nextLook = now + LookSeconds;
                Look(now);
            }
            PauseMenu pause = Singleton<PauseMenu>.Instance;
            bool paused = pause != null && pause.IsPaused;
            float gameMusic = 1f;
            for (int i = Cars.Count - 1; i >= 0; i--)
            {
                Car c = Cars[i];
                if (c.Body == null)
                {
                    Drop(c);
                    Cars.RemoveAt(i);
                    if (c == _mine)
                        _mine = null;
                    continue;
                }
                // Alone in the game, the pause menu stops the world.
                if (Time.timeScale <= 0f)
                    c.Since += Time.unscaledDeltaTime;
                MoveOn(c);
                Speak(c, now);

                bool inside = c == _mine;
                float loudness = LoudnessOf(c, inside, now);
                if (loudness > 0f)
                    gameMusic = Mathf.Min(gameMusic, inside ? 0f : Mathf.Lerp(0.4f, 1f, c.Distance / CarSound.Far));
                // The game pauses its sounds together with its menu.
                if (!paused && (loudness > 0f || c.Sound.Exists) && !c.Sound.Tick(c.Body.transform, c.On ? c.Song : null, c.At, loudness, inside))
                    c.Sound.End();

                bool bounces = c.On && now < c.BounceUntil && now >= c.CalmAt && c.Distance < BounceFrom && StandsNow(c);
                if (bounces || c.Bounce.IsMoving)
                    c.Bounce.Tick(c.Body, bounces, c.Song, c.At, c.Song.Tempo > 0f ? -1f : c.Sound.Punch());
            }
            _gameMusic = Mathf.MoveTowards(_gameMusic, gameMusic, Time.unscaledDeltaTime / GameMusicSeconds);
            GameMusic.SetLevel(_gameMusic);
            Buttons(now);
            DrawHints(now);
        }

        private static float LoudnessOf(Car c, bool inside, float now)
        {
            if (!c.On || !c.Near || now < c.CalmAt || now < _calmAt)
                return 0f;
            return Mathf.Pow((float)c.Volume / Volumes, 1.5f) * (inside ? 1f : Outside) * (_talking ? WhileTalking : 1f);
        }

        private static bool StandsNow(Car c) => c.Body.AbsoluteSpeed_Kmh < (c.Bounce.IsMoving ? DrivesOff : StandsStill);

        // ---- Who is where ----

        private static void Look(float now)
        {
            LandVehicle body = Wheel.Vehicle;
            Car before = _mine;
            _mine = body != null && body.IsPlayerOwned && Songs.All.Count > 0 ? Of(body) : null;
            _driving = _mine != null && body.LocalPlayerIsDriver;
            Player dj = _mine != null ? DjOf(body) : null;
            _dj = dj != null && dj.IsLocalPlayer;

            DialogueCanvas dialogue = Singleton<DialogueCanvas>.Instance;
            CallInterface call = Singleton<CallInterface>.Instance;
            _talking = (dialogue != null && dialogue.IsOpen) || (call != null && call.IsOpen);
            if (Me.IsChased)
                _calmAt = now + CalmSeconds;

            foreach (Car c in Cars)
                if (c.Body != null)
                    LookAt(c, now);

            if (_mine != null && _mine != before)
            {
                if (_dj && _mine.LeftOn)
                    Play(_mine, _mine.Song, _mine.Position);
                if (!_driving)
                    _hintUntil = now + HintIn;
            }
            bool heard = _mine != null && LoudnessOf(_mine, true, now) > 0f;
            Side.Set(Line, 60, heard ? "♪ " + Ui.Safe(_mine.Song.Name) : "");
        }

        private static void LookAt(Car c, float now)
        {
            bool bouncer = false;
            c.Occupied = false;
            for (int i = 0; i < c.Body.Seats.Length; i++)
            {
                Player p = c.Body.Seats[i] != null ? c.Body.Seats[i].Occupant : null;
                if (p == null)
                    continue;
                c.Occupied = true;
                bouncer |= i > 0 && p.PlayerName == c.BounceBy;
                if (p.CrimeData != null && (int)p.CrimeData.CurrentPursuitLevel != 0)
                    c.CalmAt = now + CalmSeconds;
            }
            if (!bouncer)
                c.BounceUntil = 0f;
            if (c.On && !c.Occupied)
            {
                Stop(c);
                c.LeftOn = true;
            }
            PlayerCamera eyes = PlayerSingleton<PlayerCamera>.Instance;
            c.Distance = c == _mine ? 0f : eyes != null ? Vector3.Distance(eyes.transform.position, c.Body.transform.position) : float.MaxValue;
            c.Near = c.Distance < (c.Near ? ForgetFrom : HearFrom);
        }

        /// <summary>The first one who isn't driving, or the driver when there is nobody else.</summary>
        private static Player DjOf(LandVehicle body)
        {
            for (int i = 1; i < body.Seats.Length; i++)
                if (body.Seats[i] != null && body.Seats[i].Occupant != null)
                    return body.Seats[i].Occupant;
            return body.Seats.Length > 0 && body.Seats[0] != null ? body.Seats[0].Occupant : null;
        }

        private static Car Of(LandVehicle body)
        {
            Car c = Cars.Find(x => x.Body == body);
            if (c == null)
                Cars.Add(c = new Car { Body = body, Id = body.ObjectId });
            return c;
        }

        // The cars' own ids are made up by every PC for itself, the network's are the same everywhere.
        private static LandVehicle Find(int id)
        {
            VehicleManager vehicles = NetworkSingleton<VehicleManager>.Instance;
            if (vehicles != null && vehicles.AllVehicles != null)
                foreach (LandVehicle v in vehicles.AllVehicles)
                    if (v != null && v.ObjectId == id)
                        return v;
            return null;
        }

        // ---- What plays ----

        private static void Play(Car c, Song song, float position)
        {
            c.Song = song;
            c.Since = Time.unscaledTime - position;
            c.On = true;
            c.LeftOn = c.NextIsLoaded = false;
            MarkChanged(c);
        }

        private static void Stop(Car c)
        {
            c.Position = c.At;
            c.On = false;
            c.LeftOn = false;
            c.BounceUntil = 0f;
        }

        private static void MarkChanged(Car c)
        {
            c.By = Net.LocalName;
            c.Number++;
            c.Changed = true;
        }

        private static void Toggle(Car c)
        {
            if (!c.On)
            {
                Play(c, c.Song ?? Songs.All[Random.Range(0, Songs.All.Count)], c.Song != null ? c.Position : -LeadIn);
                return;
            }
            Stop(c);
            MarkChanged(c);
        }

        private static void Skip(Car c, int step)
        {
            if (c.On)
                Play(c, Songs.After(c.Song, step, c.Mix), -LeadIn);
            else
                Toggle(c);
        }

        private static void Louder(Car c, int step)
        {
            c.Volume = Mathf.Clamp(c.Volume + step, 1, Volumes);
            MarkChanged(c);
        }

        private static void Shuffle(Car c)
        {
            c.Mix = c.Mix != 0 ? 0 : Random.Range(1, 1000000);
            c.NextIsLoaded = false;
            MarkChanged(c);
        }

        // At the end every PC goes to the next song by itself. All of them know which one that is.
        private static void MoveOn(Car c)
        {
            if (!c.On)
                return;
            while (c.At >= c.Song.Length)
            {
                c.Since += c.Song.Length;
                c.Song = Songs.After(c.Song, 1, c.Mix);
                c.NextIsLoaded = false;
            }
            if (c.NextIsLoaded || !c.Near || c.At < c.Song.Length - PreloadBefore)
                return;
            c.NextIsLoaded = true;
            Songs.After(c.Song, 1, c.Mix).Clip.LoadAudioData();
        }

        // ---- Between the players ----

        // Every message holds everything, so only the last one counts and a lost one does no harm.
        private static void Speak(Car c, float now)
        {
            bool mayRepeat = c == _mine && _dj && c.On;
            float wait = c.Changed ? BurstSeconds : c.SayAgain ? AgainSeconds : mayRepeat ? RepeatSeconds : float.MaxValue;
            if (now < c.SaidAt + wait)
                return;
            c.SayAgain = c.Changed;
            c.Changed = false;
            c.SaidAt = now;
            if (c.Song != null)
                Tell(Playing, c, string.Format(CultureInfo.InvariantCulture, "{0}|{1}|{2:0.000}|{3}|{4}", c.Number, c.On || c.LeftOn ? 1 : 0, c.At, c.Volume, c.Mix), c.Song.Name);
        }

        private static void Tell(string type, Car c, string what, string body)
        {
            string me = Net.LocalName, car = c.Id.ToString(CultureInfo.InvariantCulture);
            bool everybody = true;
            foreach (Player p in Peers.Others())
                everybody &= Link.SendMessage(p.PlayerName, Net.Pack(type, me, car, what, body));
            if (!everybody)
                Net.Send(type, me, car, what, body);
        }

        private static void OnPlaying(string who, string car, string what, string name)
        {
            string[] f = what.Split('|');
            if (who == Net.LocalName || f.Length != 5 || !int.TryParse(car, out int id) || !int.TryParse(f[0], out int number)
                || !float.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float position)
                || !int.TryParse(f[3], out int volume) || !int.TryParse(f[4], out int mix))
                return;
            Song song = Songs.Find(name);
            LandVehicle body = Find(id);
            if (song == null || body == null || !(position >= -LeadIn && position <= song.Length + 1f))
                return;
            Car c = Of(body);
            // Messages take two different ways and can overtake each other.
            if (who == c.By && number < c.Number)
                return;
            float now = Time.unscaledTime;
            // Two at the same moment, and each PC would switch to the other's song. The one who picks says theirs again.
            if (c == _mine && _dj && c.By == Net.LocalName && (c.Changed || now < c.SaidAt + CrossSeconds))
            {
                c.SayAgain = true;
                return;
            }
            c.By = who;
            c.Number = number;
            c.SaidAt = now;
            c.Changed = c.SayAgain = false;
            c.Volume = Mathf.Clamp(volume, 1, Volumes);
            c.Mix = mix;

            // A car nobody sits in stays silent. Whoever gets in next switches it on again.
            LookAt(c, now);
            bool on = f[1] == "1";
            float since = now - position - DelayFrom(who);
            // Messages can only be late, never early, so the earliest start is the best guess.
            if (c.On && on && c.Song == song && Mathf.Abs(since - c.Since) < SameSong)
                since = Mathf.Min(since, c.Since);
            c.Song = song;
            c.Since = since;
            c.Position = position;
            c.On = on && c.Occupied;
            c.LeftOn = on && !c.Occupied;
            c.NextIsLoaded = false;
        }

        private static float DelayFrom(string who)
        {
            float there = Link.RoundTrip(who) / 2f;
            return there >= 0f ? Mathf.Min(there, MostDelay) : ChatDelay;
        }

        // They know nothing yet, and their own count starts over.
        private static void OnArrived(string who)
        {
            foreach (Car c in Cars)
            {
                if (c.By == who)
                    c.By = "";
                if (c.By == Net.LocalName || (c == _mine && _dj))
                    c.Changed = true;
            }
        }

        // ---- Bouncing ----

        private static void Buttons(float now)
        {
            bool free = _mine != null && Free;
            if (free && _dj)
            {
                int step = Keys.Down("X") || GameInput.GetButtonDown(GameInput.ButtonCode.InventoryRight) ? 1
                    : Keys.Down("Z") || GameInput.GetButtonDown(GameInput.ButtonCode.InventoryLeft) ? -1 : 0;
                if (step != 0)
                {
                    Skip(_mine, step);
                    _hintUntil = now + HintAfter;
                }
            }
            _held = free && !_driving && _mine.On && GameInput.GetButton(GameInput.ButtonCode.VehicleHandbrake);
            if (_held)
            {
                _mine.BounceBy = Net.LocalName;
                _mine.BounceUntil = now + LookSeconds;
            }
            if (_mine == null)
            {
                _saidHeld = _releaseAgain = false;
                return;
            }
            float wait = _held != _saidHeld ? BurstSeconds : _held ? HoldRepeat : _releaseAgain ? 1f : float.MaxValue;
            if (now < _heldSaidAt + wait)
                return;
            _releaseAgain = _saidHeld && !_held;
            _saidHeld = _held;
            _heldSaidAt = now;
            Tell(Bouncing, _mine, _held ? "1" : "0", "");
        }

        private static void OnBouncing(string who, string car, string what, string body)
        {
            LandVehicle found = who != Net.LocalName && int.TryParse(car, out int id) ? Find(id) : null;
            if (found == null)
                return;
            Car c = Of(found);
            if (what == "1")
            {
                c.BounceBy = who;
                c.BounceUntil = Time.unscaledTime + HoldLasts;
            }
            else if (c.BounceBy == who)
            {
                c.BounceUntil = 0f;
            }
        }

        // ---- Menu and hints ----

        private static bool Free => !Wheel.IsOpen && !Panel.IsOpen && Wheel.PlayerIsFree;

        private static Wheel.Page Page()
        {
            Car c = _mine;
            if (c == null)
                return null;
            if (!_dj)
            {
                Player dj = DjOf(c.Body);
                if (dj != null)
                    Feed.System(Text.Pick($"{Ui.Name(dj.PlayerName)} picks the music", $"{Ui.Name(dj.PlayerName)} cuida da música"));
                Wheel.Close();
                return null;
            }
            // The menu comes back after every choice, so the volume can be turned step by step.
            Action Then(Action<Car> change) => () =>
            {
                if (_mine != c || !_dj)
                    return;
                change(c);
                _hintUntil = Time.unscaledTime + HintAfter;
                Wheel.Open(Page(), false);
            };
            var page = new Wheel.Page($"{Text.Pick("Radio", "Rádio")}\n<size=70%>volume {c.Volume}/{Volumes}</size>");
            page.Add(c.On ? Text.Pick("Pause", "Pausar") : Text.Pick("Play", "Tocar"), Then(Toggle));
            page.Add(Text.Pick("Next", "Próxima"), Then(x => Skip(x, 1)));
            page.Add(Text.Pick("Louder", "Mais alto"), Then(x => Louder(x, 1)), c.Volume < Volumes);
            page.Add(Text.Pick("Shuffle", "Aleatório") + (c.Mix != 0 ? "\n✓" : ""), Then(Shuffle));
            page.Add(Text.Pick("Quieter", "Mais baixo"), Then(x => Louder(x, -1)), c.Volume > 1);
            page.Add(Text.Pick("Previous", "Anterior"), Then(x => Skip(x, -1)));
            return page;
        }

        private static string SongPath =>
            Keys.OnPad ? Keys.GamePath("InventoryLeft") + "|" + Keys.GamePath("InventoryRight") : "<Keyboard>/z|<Keyboard>/x";

        private static void DrawHints(float now)
        {
            bool song = _dj, bounce = _mine != null && !_driving && _mine.On && StandsNow(_mine);
            bool show = _mine != null && now < _hintUntil && (song || bounce) && !Prompt.IsOpen && Free;
            if (!show)
            {
                if (_box != null)
                    _box.gameObject.SetActive(false);
                return;
            }
            if (_box == null)
            {
                Feed.Ensure();
                _box = Ui.Box(Feed.Root.transform, "Radio", Vector2.zero, Ui.Dark).At(0.5f, 0f, 0f, 190f);
                _hints = new HintLine(_box, 19f, true, 46f);
            }
            _box.gameObject.SetActive(true);
            var pick = new Hint(SongPath, _mine.On ? Text.Pick("change the song", "trocar a música") : Text.Pick("turn on the radio", "ligar o rádio"));
            var hold = new Hint(Keys.GamePath("VehicleHandbrake"), Text.Pick("bounce the car", "balançar o carro"), Text.Pick("hold", "segura"));
            if (song && bounce)
                _hints.Set(pick, hold);
            else
                _hints.Set(song ? pick : hold);
            _box.sizeDelta = new Vector2(_hints.Width + 48f, 58f);
        }
    }
}
