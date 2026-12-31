using System;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.Vehicles;
using UnityEngine;
using UnityEngine.InputSystem.LowLevel;

namespace S1CoopTalk
{
    /// <summary>Pong for two, from anywhere: the invitation, the match on the screen and everything that ends it.</summary>
    public static class Pong
    {
        private const string AskMail = "pong.ask", AnswerMail = "pong.answer", EndMail = "pong.end", Lobby = "p0", Note = "pong ";
        private const byte Packet = 32;
        private const float QuestionSeconds = 20f, AnswerSeconds = 32f, TitleSeconds = 4f, CountSeconds = 3f, SilenceSeconds = 10f;
        private const float StopSeconds = 3f, CardPause = 0.8f, OtherScreenSeconds = 0.6f, SlowKmh = 5f;

        private enum End { Left, Trouble, Hurt, Busy, Silent }

        private static uint _askedGame, _invitedGame, _endedGame;
        private static string _asked, _inviter, _partner;
        private static float _askedUntil;

        private static PongCourt _court;
        private static PongPost _post;
        private static PongBot _bot;
        private static float _health, _stopUntil, _overSince, _notFreeSince;
        private static int _counted;

        /// <summary>A match is on this screen.</summary>
        public static bool IsOn => _court != null;

        public static void Install()
        {
            Mail.On(AskMail, OnAsk);
            Mail.On(AnswerMail, OnAnswer);
            Mail.On(EndMail, OnEnd);
            Link.On(Packet, (from, raw) => Hear(from, raw, true));
            Net.On(Lobby, (from, to, b, body) =>
            {
                var raw = new byte[64];
                if (to == Net.LocalName && Convert.TryFromBase64String(body, raw, out int size))
                    Hear(from, raw.AsSpan(0, size).ToArray(), false);
            });
            Me.DayEnded += () =>
            {
                if (IsOn)
                    Stop(End.Busy);
            };
            Menus.Add(Menus.Spot.Together, 4, () => Text.Pick("Pong for two", "Pong pra dois"), Choose);
        }

        // ---- Finding someone to play with ----

        private static void Choose()
        {
            if (IsOn || !CanPlay(true))
                return;
            if (_asked != null)
            {
                Feed.System(Text.Pick($"Already asked {Ui.Name(_asked)}", $"Já chamei {Ui.Name(_asked)}"));
                return;
            }
            Player nearest = Peers.Nearest();
            if (nearest == null)
            {
                Practice();
                return;
            }
            string who = nearest.PlayerName;
            // Their invitation waits already. Asking back would leave both waiting for each other.
            if (who == _inviter)
            {
                Prompt.Withdraw(Note + who);
                _inviter = null;
                Accept(who, _invitedGame);
                return;
            }
            if (!Peers.Check(who))
                return;
            _asked = who;
            _askedGame = NewGame();
            _askedUntil = Time.unscaledTime + AnswerSeconds;
            Mail.Send(who, AskMail, _askedGame + "|" + Tally.For(who).Pack(), giveUpAfter: AnswerSeconds);
            Feed.System(Text.Pick($"Asked {Ui.Name(who)} to play Pong", $"Chamei {Ui.Name(who)} pro Pong"));
        }

        private static uint NewGame() => (uint)UnityEngine.Random.Range(1, int.MaxValue);

        private static bool CanPlay(bool tell)
        {
            LandVehicle car = Wheel.Vehicle;
            string why = null;
            if (Me.InTrouble)
                why = Text.Pick("Not now, you're in trouble", "Agora não dá, você tá em apuros");
            else if (Player.Local.ActiveSkateboard != null)
                why = Text.Pick("Get off the skateboard first", "Desce do skate primeiro");
            else if (car != null && car.LocalPlayerIsDriver && car.AbsoluteSpeed_Kmh > SlowKmh)
                why = Text.Pick("Stop the car first", "Para o carro primeiro");
            else if (DrawGame.IsOn)
                why = Text.Pick("Finish the drawing game first", "Termina o jogo de desenho primeiro");
            if (why != null && tell)
                Feed.System(why);
            return why == null;
        }

        // The answer may come while the phone or a shop is open.
        private static bool CanStart()
        {
            if (!CanPlay(true))
                return false;
            if (Wheel.PlayerIsFree)
                return true;
            Feed.System(Text.Pick("Close the open screen first, then ask again", "Fecha a tela aberta e chama de novo"));
            return false;
        }

        private static void OnAsk(string who, string body)
        {
            string[] p = body.Split('|');
            if (p.Length != 2 || !uint.TryParse(p[0], out uint game) || game == _endedGame)
                return;
            Tally.Merge(who, p[1]);
            if (who == _asked)
            {
                // Both asked at the same moment. The same invitation has to win on both sides.
                if (string.CompareOrdinal(Net.LocalName, who) < 0)
                    return;
                _asked = null;
                Accept(who, game);
                return;
            }
            if (IsOn || _asked != null || _inviter != null || !CanPlay(false))
            {
                Answer(who, game, "busy");
                return;
            }
            _inviter = who;
            _invitedGame = game;
            Prompt.Ask(Note + who, Text.Pick($"{Ui.Name(who)} wants to play Pong with you", $"{Ui.Name(who)} te chamou pro Pong"), Text.Pick("let's go", "bora"), Text.Pick("not now", "agora não"),
                () =>
                {
                    _inviter = null;
                    Accept(who, game);
                },
                () =>
                {
                    _inviter = null;
                    Answer(who, game, "no");
                }, QuestionSeconds);
        }

        private static void Accept(string who, uint game)
        {
            if (IsOn || !CanStart())
            {
                Answer(who, game, "busy");
                return;
            }
            Answer(who, game, "yes");
            Start(who, game, false);
        }

        private static void Answer(string who, uint game, string what) => Mail.Send(who, AnswerMail, $"{game}|{what}|{Tally.For(who).Pack()}", giveUpAfter: SilenceSeconds);

        private static void OnAnswer(string who, string body)
        {
            string[] p = body.Split('|');
            if (p.Length != 3 || !uint.TryParse(p[0], out uint game))
                return;
            Tally.Merge(who, p[2]);
            if (who != _asked || game != _askedGame)
            {
                // Too late, or the question was taken back.
                if (p[1] == "yes" && !(IsOn && _court.Game == game))
                    Mail.Send(who, EndMail, $"{game}|{(int)End.Busy}", giveUpAfter: SilenceSeconds);
                return;
            }
            _asked = null;
            if (p[1] != "yes")
                OfferPractice(who);
            else if (!IsOn && CanStart())
                Start(who, game, true);
            else
                Mail.Send(who, EndMail, $"{game}|{(int)End.Busy}", giveUpAfter: SilenceSeconds);
        }

        private static void OfferPractice(string who) =>
            Prompt.Ask(Note, Text.Pick($"{Ui.Name(who)} can't right now. Practice against the computer?", $"{Ui.Name(who)} não pode agora. Treinar contra a máquina?"),
                Text.Pick("practice", "treinar"), Text.Pick("leave it", "deixar"), Practice);

        // ---- The match ----

        private static void Start(string who, uint game, bool iServe)
        {
            // Both may have asked, and only one of the two questions led here.
            _asked = null;
            Prompt.Withdraw(Note + _inviter);
            if (_inviter != null && _inviter != who)
                Answer(_inviter, _invitedGame, "busy");
            _inviter = null;
            float trip = Link.RoundTrip(who);
            _partner = who;
            _post = new PongPost(Time.unscaledTime);
            Begin(game, iServe, trip >= 0f ? trip : 0.6f, Ui.Name(who), Team.ColorOf(who));
        }

        private static void Practice()
        {
            if (IsOn || !CanStart())
                return;
            uint game = NewGame();
            _bot = new PongBot(new PongCourt(game, false, TitleSeconds + CountSeconds, 0f, (int)game + 1), (int)game + 2);
            Begin(game, true, 0f, Text.Pick("Computer", "Máquina"), new Color(0.7f, 0.72f, 0.76f));
        }

        private static void Begin(uint game, bool iServe, float delay, string name, Color color)
        {
            Prompt.Withdraw(Note);
            Emotes.Stop();
            // They read the same buttons.
            Panel.Close();
            Viewer.Close();
            Photos.StopAiming();
            _court = new PongCourt(game, iServe, TitleSeconds + CountSeconds, delay, (int)game) { Sound = PongScreen.Play };
            _counted = 0;
            _stopUntil = _overSince = 0f;
            _notFreeSince = -1f;
            _health = Player.Local.Health.CurrentHealth;
            PongScreen.Open(Ui.Name(Net.LocalName), name, Team.ColorOf(Net.LocalName), color);
        }

        private static void Hear(string from, byte[] raw, bool direct)
        {
            if (!IsOn || from != _partner || !PongCourt.News.Read(raw, out PongCourt.News news) || news.Game != _court.Game)
                return;
            _post.Heard(direct, Time.unscaledTime);
            _court.Hear(news);
        }

        public static void Tick()
        {
            float now = Time.unscaledTime;
            if (_asked != null && (now > _askedUntil || !Peers.IsHere(_asked) || Me.InTrouble))
                TakeBack();
            if (_inviter != null && !Peers.IsHere(_inviter))
            {
                Prompt.Withdraw(Note + _inviter);
                _inviter = null;
            }
            if (!IsOn)
                return;
            if (!StillFine(now))
                return;

            Block.Want(Block.Hands);
            Block.Want(Block.Legs);
            // Its button has nothing to do here.
            Wheel.Close();
            bool leaving = Keys.Down("Escape") || Keys.PadDown(GamepadButton.East);
            if (leaving && (_court.IsOver || now < _stopUntil))
            {
                Stop(End.Left);
                return;
            }
            if (leaving)
                _stopUntil = now + StopSeconds;

            _court.Step(Time.unscaledDeltaTime, Move(), Keys.Typing ? 0f : Keys.MouseMove.y * PongCourt.Height / (Mathf.Max(Screen.height, 1) * 0.35f));
            if (_bot != null)
            {
                _bot.Step(Time.unscaledDeltaTime);
                _court.Hear(_bot.Court.Tell());
                _bot.Court.Hear(_court.Tell());
            }
            else
            {
                _post.Step(_court, now, Link.Good(_partner), raw => Link.Send(_partner, Packet, raw, false),
                    raw => Net.Send(Lobby, Net.LocalName, _partner, "", Convert.ToBase64String(raw)));
            }
            if (_court.IsOver)
                Finish(now);
            Draw(now);
        }

        private static float Move()
        {
            if (Keys.Typing)
                return 0f;
            float move = Keys.MoveStick.y;
            if (Mathf.Abs(move) < 0.15f)
                move = 0f;
            if (Keys.Held("W") || Keys.Held("UpArrow") || Keys.PadHeld(GamepadButton.DpadUp))
                move += 1f;
            if (Keys.Held("S") || Keys.Held("DownArrow") || Keys.PadHeld(GamepadButton.DpadDown))
                move -= 1f;
            return move;
        }

        private static bool StillFine(float now)
        {
            if (_partner != null && !Peers.IsHere(_partner))
            {
                Feed.System(Text.Pick($"{Ui.Name(_partner)} left, Pong is over", $"{Ui.Name(_partner)} saiu, acabou o Pong"));
                Close();
                return false;
            }
            float health = Player.Local != null ? Player.Local.Health.CurrentHealth : 0f;
            bool hurt = health < _health - 0.01f;
            _health = health;
            // Another screen of the game has the player now. Steam's overlay flickers past here too, so not at once.
            if (Wheel.PlayerIsFree || Keys.Typing)
                _notFreeSince = -1f;
            else if (_notFreeSince < 0f)
                _notFreeSince = now;

            if (Me.InTrouble)
                Stop(End.Trouble);
            else if (hurt)
                Stop(End.Hurt);
            else if (_notFreeSince >= 0f && now - _notFreeSince > OtherScreenSeconds)
                Stop(End.Busy);
            else if (_post != null && _post.Silence(now) > SilenceSeconds)
                Stop(End.Silent);
            return IsOn;
        }

        // The end card, and the result once for each match.
        private static void Finish(float now)
        {
            if (_counted != _court.Match)
            {
                _counted = _court.Match;
                _overSince = now;
                if (_partner != null)
                    Tally.Count(_partner, _court.Won);
                if (_court.Won)
                    PongScreen.PlayWin();
            }
            if (now - _overSince > CardPause && Keys.Confirm)
                _court.PlayAgain();
        }

        private static void Draw(float now)
        {
            string note = _partner != null && !Link.Good(_partner)
                ? Text.Pick("No direct connection, it may stutter", "Sem conexão direta, pode dar umas travadas") : "";
            var leave = new Hint(Keys.BackPath, now < _stopUntil ? Text.Pick("again to stop", "de novo pra parar") : Text.Pick("stop", "parar"));
            if (_court.IsOver)
            {
                string winner = _court.Won ? Ui.Name(Net.LocalName) : _partner != null ? Ui.Name(_partner) : Text.Pick("The computer", "A máquina");
                string card = $"<size=150%>{Text.Pick($"{winner} won", $"{winner} venceu")}</size>\n\n{Standing()}";
                if (_partner != null && _court.TheyWantMore)
                    card += "\n" + Text.Pick($"{Ui.Name(_partner)} wants a rematch", $"{Ui.Name(_partner)} quer revanche");
                else if (_court.IWantMore)
                    card += "\n" + Text.Pick("Waiting for the other side", "Esperando o outro lado");
                PongScreen.Draw(_court, false, card, note, new Hint(Keys.ConfirmPath, Text.Pick("rematch", "revanche")), new Hint(Keys.BackPath, Text.Pick("leave", "sair")));
            }
            else if (_court.Countdown > CountSeconds)
            {
                string card = Standing() + "\n\n" + Text.Pick($"First to {PongCourt.WinScore}", $"Quem fizer {PongCourt.WinScore} ganha") 
                    + "\n<size=80%>" + Text.Pick("The world keeps going out there", "O mundo lá fora continua") + "</size>";
                PongScreen.Draw(_court, true, card, note, MoveHint(), leave);
            }
            else if (_court.Countdown > 0f)
            {
                PongScreen.Draw(_court, false, null, note, MoveHint(), leave);
            }
            else
            {
                PongScreen.Draw(_court, false, null, note, leave);
            }
        }

        private static Hint MoveHint() => Keys.OnPad
            ? new Hint("<Gamepad>/dpad/up|<Gamepad>/dpad/down", Text.Pick("or left stick", "ou analógico"))
            : new Hint("<Keyboard>/w|<Keyboard>/s", Text.Pick("or mouse", "ou mouse"));

        private static string Standing()
        {
            if (_partner == null)
                return Text.Pick("Practice", "Treino");
            Tally t = Tally.For(_partner);
            string line = $"{Ui.Name(Net.LocalName)}  {t.Mine} × {t.Theirs}  {Ui.Name(_partner)}";
            if (t.Champion != 0)
                line += "\n" + Text.Pick("Champion: ", "Campeão: ") + Ui.Name(t.Champion == 1 ? Net.LocalName : _partner);
            return line;
        }

        // ---- The end ----

        private static void Stop(End why)
        {
            string partner = _partner;
            if (partner != null)
                Mail.Send(partner, EndMail, $"{_court.Game}|{(int)why}", giveUpAfter: SilenceSeconds);
            Close();
            switch (why)
            {
                case End.Hurt:
                    Feed.Alert(Text.Pick("You got hurt, Pong is over", "Você se machucou, acabou o Pong"));
                    break;
                case End.Trouble:
                    Feed.Alert(Text.Pick("Trouble! Pong is over", "Deu ruim! Acabou o Pong"));
                    break;
                case End.Silent:
                    Feed.System(Text.Pick($"No sign of {Ui.Name(partner)}, Pong is over", $"{Ui.Name(partner)} sumiu, acabou o Pong"));
                    break;
            }
        }

        private static void OnEnd(string who, string body)
        {
            string[] p = body.Split('|');
            if (p.Length != 2 || !uint.TryParse(p[0], out uint game) || !int.TryParse(p[1], out int why))
                return;
            _endedGame = game;
            if (who == _inviter && game == _invitedGame)
            {
                Prompt.Withdraw(Note + who);
                _inviter = null;
                return;
            }
            if (!IsOn || who != _partner || game != _court.Game)
                return;
            Close();
            string name = Ui.Name(who);
            if (why == (int)End.Hurt || why == (int)End.Trouble)
                Feed.Alert(Text.Pick($"{name} is in trouble, Pong is over", $"{name} tá em apuros, acabou o Pong"));
            else
                Feed.System(Text.Pick($"{name} left Pong", $"{name} saiu do Pong"));
        }

        private static void TakeBack()
        {
            string who = _asked;
            _asked = null;
            if (!Peers.IsHere(who))
                return;
            Mail.Send(who, EndMail, $"{_askedGame}|{(int)End.Left}", giveUpAfter: SilenceSeconds);
            if (!Me.InTrouble)
                OfferPractice(who);
        }

        private static void Close()
        {
            _court = null;
            _post = null;
            _bot = null;
            _partner = null;
            PongScreen.Close();
        }

        public static void Reset()
        {
            Close();
            _asked = _inviter = null;
            _endedGame = 0;
        }

        // ---- Who won how often ----

        /// <summary>
        /// Matches won in this saved game, for each pair of players. Both sides keep it and compare it before a match. The
        /// numbers only grow, so the higher one is right.
        /// </summary>
        private struct Tally
        {
            private const int Most = 99999;

            public int Mine, Theirs;

            /// <summary>1 is the player here, 2 the other one, 0 nobody yet.</summary>
            public int Champion;

            private static string Key(string who) => "pong." + who;

            public static Tally For(string who) => Read(Store.Get(Key(who)), out Tally t) ? t : default;

            public string Pack() => $"{Mine};{Theirs};{Champion}";

            private static bool Read(string text, out Tally t)
            {
                t = default;
                string[] p = text.Split(';');
                return p.Length == 3 && int.TryParse(p[0], out t.Mine) && int.TryParse(p[1], out t.Theirs) && int.TryParse(p[2], out t.Champion)
                    && t.Mine >= 0 && t.Theirs >= 0 && t.Mine <= Most && t.Theirs <= Most && t.Champion >= 0 && t.Champion <= 2;
            }

            public static void Count(string who, bool won)
            {
                Tally t = For(who);
                if (won)
                    t.Mine++;
                else
                    t.Theirs++;
                t.Champion = won ? 1 : 2;
                Store.Set(Key(who), t.Pack());
            }

            /// <param name="theirs">The same numbers as the other side sees them.</param>
            public static void Merge(string who, string theirs)
            {
                if (!Read(theirs, out Tally n))
                    return;
                Tally t = For(who);
                if (n.Mine + n.Theirs > t.Mine + t.Theirs && n.Champion != 0)
                    t.Champion = 3 - n.Champion;
                t.Mine = Math.Max(t.Mine, n.Theirs);
                t.Theirs = Math.Max(t.Theirs, n.Mine);
                Store.Set(Key(who), t.Pack());
            }
        }
    }
}
