using System;
using System.Collections.Generic;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Graffiti;
using Il2CppScheduleOne.PlayerScripts;
using UnityEngine;
using UnityEngine.InputSystem.LowLevel;

namespace S1CoopTalk
{
    /// <summary>
    /// One player paints a secret word on a wall with the game's own spray can, the other one guesses. The painter's game
    /// is in charge of a round: it knows the word, runs the clock and judges every answer. The other side only ever gets
    /// four words without being told which one is right.
    /// </summary>
    public static class DrawGame
    {
        private const string AskMail = "draw.ask", AnswerMail = "draw.answer", GoMail = "draw.go", GuessMail = "draw.guess", WrongMail = "draw.wrong",
            EndMail = "draw.end", TurnMail = "draw.turn", StopMail = "draw.stop";
        private const string Can = "spraypaint", WallMark = "draw wall", SideNote = "draw", InviteNote = "draw ask ", SwapNote = "draw swap", CleanNote = "draw clean";
        private const float RoundSeconds = 90f, Late = 1f, QuestionSeconds = 20f, AnswerSeconds = 32f, WaitSeconds = 180f, BetweenSeconds = 60f;
        private const float WrongPause = 3f, NearWall = 8f, SeeWall = 15f, LeftWall = 30f, PollEvery = 0.25f, ClosedFor = 0.7f, CleanCheck = 2f;
        private const int PainterPoints = 2;

        private static readonly string[] Pad = { "OpenTexts", "ViewAvatar", "OpenMap", "Holster" };
        private static readonly GamepadButton[] PadButtons = { GamepadButton.DpadLeft, GamepadButton.DpadUp, GamepadButton.DpadRight, GamepadButton.DpadDown };

        private enum Stage { Off, Asking, Waiting, Painting, Between }

        /// <summary>How a round ended. Only after the first two the players may swap.</summary>
        private enum Result { Guessed, TimeUp, Empty, Left }

        private enum Why { Done, Trouble, Nobody, Broken }

        private static Stage _stage;
        private static uint _game, _endedGame, _invitedGame;
        private static string _partner, _inviter, _invitedWall, _scoreWith;
        private static bool _iPaint, _toldCan;
        private static SpraySurfaceInteraction _open;
        private static int _round, _myPoints, _theirPoints, _word, _asked;
        private static float _stageUntil, _nextPoll, _closedSince, _freeAgainAt;
        private static int[] _choices;
        private static bool[] _wrong;
        private static string _lastGuess;
        private static WorldSpraySurface _wall;
        private static SpraySurfaceInteraction _painting;
        private static readonly HashSet<int> Used = new HashSet<int>();

        private static WorldSpraySurface _dirty;
        private static float _cleanCheckAt;
        private static int _cleanTries;

        public static bool IsOn => _stage != Stage.Off;

        private static bool IsGuessing => _stage == Stage.Painting && !_iPaint;

        /// <summary>The buttons for the four answers are in use right now.</summary>
        public static bool TakesAnswers => IsGuessing && CanAnswer;

        public static void Install()
        {
            Repairs.Patch(typeof(SpraySurfaceInteraction), "Open", typeof(DrawGame), postfix: nameof(Opened));
            Repairs.Patch(typeof(PlayerInventory), "UpdateHotbarSelection", typeof(DrawGame), prefix: nameof(NumbersFree));
            Mail.On(AskMail, OnAsk);
            Mail.On(AnswerMail, OnAnswer);
            Mail.On(GoMail, OnGo);
            Mail.On(GuessMail, OnGuess);
            Mail.On(WrongMail, OnWrong);
            Mail.On(EndMail, OnEnd);
            Mail.On(TurnMail, OnTurn);
            Mail.On(StopMail, OnStop);
            Chat.Said += OnChat;
            Me.DayEnded += () =>
            {
                if (IsOn)
                    Stop(Why.Done);
            };
            Menus.Add(Menus.Spot.Together, 3, () => IsOn ? Text.Pick("Stop drawing", "Parar o desenho") : Text.Pick("Draw and guess", "Desenho e palpite"),
                Choose, () => IsOn || Peers.Others().Count > 0);
        }

        private static void Send(string to, string mail, uint game, string more, float seconds = 30f) => Mail.Send(to, mail, game + "|" + more, giveUpAfter: seconds);

        // The parts of a message for the game that is on, or null.
        private static string[] Mine(string who, string body, int parts)
        {
            string[] p = body.Split('|');
            return IsOn && who == _partner && p.Length == parts + 1 && p[0] == _game.ToString() ? p[1..] : null;
        }

        // ---- Walls ----

        // Walls far away may be switched off for the moment, they still count.
        private static bool IsFree(WorldSpraySurface wall) => wall != null && wall.CanBeEdited(true);

        private static string IdOf(WorldSpraySurface wall) => wall != null ? wall.GUID.ToString() : "";

        private static float Distance(WorldSpraySurface wall) =>
            wall != null && Player.Local != null ? Vector3.Distance(wall.CenterPoint, Player.Local.transform.position) : float.MaxValue;

        private static WorldSpraySurface FindWall(Func<WorldSpraySurface, bool> fits)
        {
            GraffitiManager walls = NetworkSingleton<GraffitiManager>.Instance;
            WorldSpraySurface best = null;
            float nearest = float.MaxValue;
            if (walls == null || walls.WorldSpraySurfaces == null)
                return null;
            for (int i = 0; i < walls.WorldSpraySurfaces.Count; i++)
            {
                WorldSpraySurface wall = walls.WorldSpraySurfaces[i];
                float d = Distance(wall);
                if (d >= nearest || !fits(wall))
                    continue;
                nearest = d;
                best = wall;
            }
            return best;
        }

        private static void MarkWall(WorldSpraySurface wall, float seconds)
        {
            if (wall != null)
                Team.Mark(WallMark, wall.CenterPoint, new Color(1f, 0.55f, 0.85f), "●", Text.Pick("Wall", "Muro"), seconds);
        }

        /// <summary>The player has a can and stands at a free wall. Says what is missing when not.</summary>
        private static bool ReadyToPaint(out WorldSpraySurface wall)
        {
            wall = FindWall(IsFree);
            if (PlayerSingleton<PlayerInventory>.Instance.GetAmountOfItem(Can) == 0)
            {
                Feed.System(Text.Pick("You need a can of spray paint to draw", "Pra desenhar precisa de uma lata de spray"));
                return false;
            }
            if (wall == null)
            {
                Feed.System(Text.Pick("There is no free wall left", "Não sobrou nenhum muro livre"));
                return false;
            }
            if (Distance(wall) <= NearWall)
                return true;
            MarkWall(wall, 120f);
            Feed.System(Text.Pick("No free wall here. The nearest one is marked", "Nenhum muro livre aqui. Marquei o mais perto"));
            return false;
        }

        // ---- Asking ----

        private static void Choose()
        {
            if (IsOn)
            {
                Stop(Why.Done);
                return;
            }
            if (Me.InTrouble)
            {
                Feed.System(Text.Pick("Not now, you're in trouble", "Agora não dá, você tá em apuros"));
                return;
            }
            Player nearest = Peers.Nearest();
            // Their invitation could not come up while the menu was open. Asking back would make both fail.
            if (_inviter != null && nearest != null && nearest.PlayerName == _inviter)
            {
                Prompt.Withdraw(InviteNote + _inviter);
                _inviter = null;
                Accept(nearest.PlayerName, _invitedGame, _invitedWall);
                return;
            }
            if (Pong.IsOn || nearest == null || !Peers.Check(nearest.PlayerName) || !ReadyToPaint(out WorldSpraySurface wall))
                return;
            _partner = nearest.PlayerName;
            _game = (uint)UnityEngine.Random.Range(1, int.MaxValue);
            Enter(Stage.Asking, AnswerSeconds);
            Send(_partner, AskMail, _game, $"{DrawWords.Stamp}|{IdOf(wall)}", AnswerSeconds);
            Feed.System(Text.Pick($"Asked {Ui.Name(_partner)} to guess your drawing", $"Chamei {Ui.Name(_partner)} pra adivinhar"));
        }

        private static void OnAsk(string who, string body)
        {
            string[] p = body.Split('|');
            if (p.Length != 3 || !uint.TryParse(p[0], out uint game) || game == _endedGame)
                return;
            if (p[1] != DrawWords.Stamp.ToString())
            {
                Send(who, AnswerMail, game, "old");
                return;
            }
            if (_stage == Stage.Asking && who == _partner)
            {
                // Both asked at the same moment. The same question has to win on both sides.
                if (string.CompareOrdinal(Net.LocalName, who) < 0)
                    return;
                Clear();
                Accept(who, game, p[2]);
                return;
            }
            if (IsOn || _inviter != null || Pong.IsOn || Me.InTrouble)
            {
                Send(who, AnswerMail, game, "busy");
                return;
            }
            _inviter = who;
            _invitedGame = game;
            _invitedWall = p[2];
            Prompt.Ask(InviteNote + who, Text.Pick($"{Ui.Name(who)} wants to draw for you to guess", $"{Ui.Name(who)} quer desenhar pra você adivinhar"), Text.Pick("let's go", "bora"), Text.Pick("not now", "agora não"),
                () =>
                {
                    _inviter = null;
                    Accept(who, game, p[2]);
                },
                () =>
                {
                    _inviter = null;
                    Send(who, AnswerMail, game, "no");
                }, QuestionSeconds);
        }

        private static void Accept(string who, uint game, string wallId)
        {
            if (IsOn || Pong.IsOn || Me.InTrouble)
            {
                Send(who, AnswerMail, game, "busy");
                return;
            }
            Send(who, AnswerMail, game, "yes");
            _partner = who;
            _game = game;
            WaitForPainter(FindWall(w => IdOf(w) == wallId));
        }

        private static void OnAnswer(string who, string body)
        {
            string[] p = Mine(who, body, 1);
            if (p == null || _stage != Stage.Asking)
            {
                // Too late, or the question was taken back.
                string[] old = body.Split('|');
                if (p == null && old.Length == 2 && old[1] == "yes" && uint.TryParse(old[0], out uint game))
                    Send(who, StopMail, game, ((int)Why.Done).ToString());
                return;
            }
            if (p[0] == "yes")
            {
                WaitForWall(FindWall(IsFree));
                return;
            }
            Clear();
            Feed.System(p[0] == "old"
                ? Text.Pick($"{Ui.Name(who)} has another version of the mod, this needs the same one", $"{Ui.Name(who)} tá com outra versão do mod, aqui precisa ser igual")
                : Text.Pick($"{Ui.Name(who)} can't right now", $"{Ui.Name(who)} não pode agora"));
        }

        // ---- A round ----

        private static void Enter(Stage stage, float seconds)
        {
            _stage = stage;
            _stageUntil = Time.unscaledTime + seconds;
            _nextPoll = 0f;
            DrawCards.Hide();
        }

        // The wall is marked even when it is close: it may be behind the one the player is looking at.
        private static void WaitForWall(WorldSpraySurface wall)
        {
            _iPaint = true;
            _painting = null;
            Enter(Stage.Waiting, WaitSeconds);
            ShowScore();
            MarkWall(wall, WaitSeconds);
            if (!_toldCan)
            {
                _toldCan = true;
                Feed.System(Text.Pick("Each round uses up one can of spray paint", "Cada rodada gasta uma lata de spray"));
            }
            // The painter may have opened a wall while the other one was still thinking about it.
            if (_open == null || !_open.IsOpen)
                return;
            if (_open.SpraySurface != null && _open.SpraySurface.DrawingStrokeCount > 0)
            {
                Feed.System(Text.Pick("Close this wall and open a free one, then you get your word", "Fecha esse muro e abre um livre, aí você recebe a palavra"));
                return;
            }
            Opened(_open);
            Effects.Notice();
        }

        private static void WaitForPainter(WorldSpraySurface wall)
        {
            _iPaint = false;
            Enter(Stage.Waiting, WaitSeconds + RoundSeconds);
            ShowScore();
            MarkWall(wall, WaitSeconds);
            Feed.System(Text.Pick($"{Ui.Name(_partner)} is about to draw, go to the wall", $"{Ui.Name(_partner)} vai desenhar, chega perto do muro"));
        }

        // Runs on the painter's side for every wall that opens.
        private static void Opened(SpraySurfaceInteraction __instance)
        {
            try
            {
                _open = __instance;
                if (_stage != Stage.Waiting || !_iPaint || __instance == null || __instance.SpraySurface == null)
                    return;
                WorldSpraySurface wall = __instance.SpraySurface.TryCast<WorldSpraySurface>();
                if (wall == null || wall.DrawingStrokeCount > 0)
                    return;
                _painting = __instance;
                _wall = wall;
                _word = DrawWords.Choose(Used, out _choices);
                _round++;
                _closedSince = -1f;
                _lastGuess = null;
                Team.Unmark(WallMark);
                Enter(Stage.Painting, RoundSeconds);
                Send(_partner, GoMail, _game, $"{_round}|{IdOf(wall)}|{string.Join(",", _choices)}");
            }
            catch (Exception e)
            {
                Mod.Log.Error("Drawing round could not start: " + e);
            }
        }

        private static void OnGo(string who, string body)
        {
            string[] p = Mine(who, body, 3);
            // The other one may start painting before the message that they paint next has arrived.
            if (p == null || (_iPaint && _stage != Stage.Between) || !int.TryParse(p[0], out int round) || round <= _round)
                return;
            string[] words = p[2].Split(',');
            var choices = new int[4];
            if (words.Length != choices.Length)
                return;
            for (int i = 0; i < choices.Length; i++)
                if (!int.TryParse(words[i], out choices[i]) || !DrawWords.Has(choices[i]))
                    return;
            WorldSpraySurface wall = FindWall(w => IdOf(w) == p[1]);
            if (wall == null)
            {
                Stop(Why.Broken);
                return;
            }
            _iPaint = false;
            _round = round;
            _wall = wall;
            _choices = choices;
            _wrong = new bool[4];
            _asked = -1;
            _freeAgainAt = 0f;
            Enter(Stage.Painting, RoundSeconds);
            MarkWall(wall, RoundSeconds);
            Effects.Notice();
        }

        private static void Pick(int i)
        {
            if (i < 0 || _wrong[i] || _asked >= 0 || Time.unscaledTime < _freeAgainAt)
                return;
            _asked = i;
            Mail.Send(_partner, GuessMail, $"{_game}|{_round}|{_choices[i]}", failed: () => _asked = -1, giveUpAfter: 10f);
        }

        private static void OnGuess(string who, string body)
        {
            string[] p = Mine(who, body, 2);
            if (p == null || !_iPaint || _stage != Stage.Painting || p[0] != _round.ToString() || !int.TryParse(p[1], out int word))
                return;
            if (word == _word)
            {
                EndRound(Result.Guessed);
                return;
            }
            _lastGuess = DrawWords.Show(word);
            Send(who, WrongMail, _game, $"{_round}|{word}");
        }

        // The word may also simply be said in the chat. Only this side knows whether it was right.
        private static void OnChat(string who, string line)
        {
            if (_iPaint && _stage == Stage.Painting && who == _partner && DrawWords.Names(line, _word))
                EndRound(Result.Guessed);
        }

        private static void OnWrong(string who, string body)
        {
            string[] p = Mine(who, body, 2);
            if (p == null || !IsGuessing || p[0] != _round.ToString() || !int.TryParse(p[1], out int word))
                return;
            int i = Array.IndexOf(_choices, word);
            if (i < 0)
                return;
            _wrong[i] = true;
            _asked = -1;
            _freeAgainAt = Time.unscaledTime + WrongPause;
        }

        private static void EndRound(Result result)
        {
            float left = _stageUntil - Time.unscaledTime;
            int theirs = result != Result.Guessed ? 0 : left >= 60f ? 3 : left >= 30f ? 2 : 1, mine = result == Result.Guessed ? PainterPoints : 0;
            Send(_partner, EndMail, _game, $"{_round}|{(int)result}|{_word}|{theirs}|{mine}|{_theirPoints + theirs}|{_myPoints + mine}");
            _dirty = _wall;
            _cleanTries = 0;
            _cleanCheckAt = 0f;
            ShowEnd(result, _word, mine, theirs);
        }

        private static void OnEnd(string who, string body)
        {
            string[] p = Mine(who, body, 7);
            if (p == null || _iPaint || !int.TryParse(p[0], out int round) || round < _round || !int.TryParse(p[1], out int result) || !int.TryParse(p[2], out int word)
                || !int.TryParse(p[3], out int mine) || !int.TryParse(p[4], out int theirs) || !DrawWords.Has(word) || mine < 0 || mine > 3 || theirs < 0 || theirs > PainterPoints
                || !int.TryParse(p[5], out int myTotal) || !int.TryParse(p[6], out int theirTotal))
                return;
            // Already over here. It may also have been faster than the start of its round.
            if (_stage == Stage.Between && round == _round)
                return;
            _round = round;
            // Whoever left the game in between starts counting at zero. The higher number is the right one.
            _myPoints = Math.Max(_myPoints, myTotal - mine);
            _theirPoints = Math.Max(_theirPoints, theirTotal - theirs);
            ShowEnd((Result)result, word, mine, theirs);
        }

        private static void ShowEnd(Result result, int word, int mine, int theirs)
        {
            Used.Add(word);
            _myPoints += mine;
            _theirPoints += theirs;
            string shown = $"<b>{DrawWords.Show(word)}</b>", name = Ui.Name(_partner);
            Team.Unmark(WallMark);
            Enter(Stage.Between, BetweenSeconds);
            if (result == Result.Guessed)
            {
                Feed.System(Text.Pick($"It was {shown}! +{mine} for you, +{theirs} for {name}", $"Era {shown}! +{mine} pra você, +{theirs} pra {name}"));
                Effects.Chime();
                if (_wall != null)
                    Effects.Confetti(_wall.CenterPoint + Vector3.up);
            }
            else if (result == Result.TimeUp)
            {
                Feed.System(Text.Pick($"Time's up, it was {shown}", $"Acabou o tempo, era {shown}"));
                Effects.Notice();
            }
            else
            {
                Feed.System(result == Result.Empty ? Text.Pick("No drawing, no round", "Sem desenho, sem rodada") : Text.Pick($"The round is off, it was {shown}", $"A rodada parou, era {shown}"));
                Clear();
                return;
            }
            ShowScore();
            if (!_iPaint)
                Prompt.Ask(SwapNote, Text.Pick("Swap? Now you draw", "Trocar? Agora você desenha"), Text.Pick("I'll draw", "eu desenho"), Text.Pick("enough", "chega"), Swap, () => Stop(Why.Done), QuestionSeconds);
        }

        // The one who guessed paints next.
        private static void Swap()
        {
            if (_stage != Stage.Between || _iPaint)
                return;
            if (PlayerSingleton<PlayerInventory>.Instance.GetAmountOfItem(Can) == 0)
            {
                Feed.System(Text.Pick("You have no can of spray paint left", "Você tá sem lata de spray"));
                Stop(Why.Done);
                return;
            }
            WorldSpraySurface wall = FindWall(IsFree);
            Send(_partner, TurnMail, _game, $"{_round}|{IdOf(wall)}");
            WaitForWall(wall);
        }

        private static void OnTurn(string who, string body)
        {
            string[] p = Mine(who, body, 2);
            if (p != null && _stage == Stage.Between && _iPaint && p[0] == _round.ToString())
                WaitForPainter(FindWall(w => IdOf(w) == p[1]));
        }

        private static void ShowScore()
        {
            if (_scoreWith != _partner)
                _myPoints = _theirPoints = 0;
            _scoreWith = _partner;
            Side.Set(SideNote, 30, Text.Pick("Drawing", "Desenho") + $": {Text.Pick("you", "você")} {_myPoints} · {Ui.Name(_partner)} {_theirPoints}");
        }

        // ---- While it runs ----

        public static void Tick()
        {
            float now = Time.unscaledTime;
            if (_dirty != null)
                Clean(now);
            if (_inviter != null && !Peers.IsHere(_inviter))
            {
                Prompt.Withdraw(InviteNote + _inviter);
                _inviter = null;
            }
            if (!IsOn)
                return;
            if (IsGuessing)
                ReadAnswer(now);
            if (now < _nextPoll)
                return;
            _nextPoll = now + PollEvery;
            if (!Peers.IsHere(_partner))
            {
                PartnerGone();
                return;
            }
            if (Me.InTrouble)
            {
                Stop(Why.Trouble);
                return;
            }
            switch (_stage)
            {
                case Stage.Asking:
                    if (now > _stageUntil)
                    {
                        Feed.System(Text.Pick($"{Ui.Name(_partner)} didn't answer", $"{Ui.Name(_partner)} não respondeu"));
                        Send(_partner, StopMail, _game, ((int)Why.Done).ToString());
                        Clear();
                    }
                    break;
                case Stage.Waiting:
                    if (now > _stageUntil)
                        Stop(Why.Nobody);
                    else if (_iPaint && Wheel.PlayerIsFree && !Photos.CountShown)
                        DrawCards.Word(Text.Pick("Your turn to draw", "Sua vez de desenhar"), Text.Pick("Open the marked wall with the spray can in hand", "Abre o muro marcado com o spray na mão"), -1f, null);
                    else if (_iPaint)
                        DrawCards.Hide();
                    break;
                case Stage.Painting:
                    if (_iPaint)
                        WatchPainting(now);
                    else
                        ShowAnswers(now);
                    break;
                case Stage.Between:
                    // The other one is still being asked, or the answer got lost.
                    if (now > _stageUntil)
                        Stop(Why.Done);
                    break;
            }
        }

        private static void WatchPainting(float now)
        {
            if (_wall == null || _painting == null)
            {
                Stop(Why.Broken);
                return;
            }
            // An answer given in the last moment is still on its way.
            if (now > _stageUntil + Late)
            {
                EndRound(Result.TimeUp);
                return;
            }
            bool open = _painting.IsOpen;
            if (open)
                _closedSince = -1f;
            else if (_closedSince < 0f)
                _closedSince = now;
            // The last stroke counts only a moment after the wall was closed. A finished drawing can still be guessed.
            if (!open && now - _closedSince > ClosedFor)
            {
                if (_wall.DrawingStrokeCount == 0)
                {
                    EndRound(Result.Empty);
                    return;
                }
                if (Distance(_wall) > LeftWall)
                {
                    EndRound(Result.Left);
                    return;
                }
            }
            string name = Ui.Name(_partner);
            string line = _lastGuess != null ? Text.Pick($"{name} guessed: {_lastGuess}", $"{name} chutou: {_lastGuess}")
                : open ? Text.Pick($"Short strokes: {name} sees one when you let go", $"Traços curtos: {name} só vê quando você solta") : Text.Pick($"{name} is still guessing", $"{name} ainda tá adivinhando");
            DrawCards.Word(open ? Text.Pick("Draw: ", "Desenha: ") + $"<b>{DrawWords.Show(_word)}</b>" : Text.Pick("Done drawing", "Desenho pronto"), line, Mathf.Max(0f, _stageUntil - now) / RoundSeconds, _wall);
        }

        // ---- Answers ----

        private static bool CanAnswer => Wheel.PlayerIsFree && !Wheel.IsOpen && !Panel.IsOpen && !Viewer.IsOpen && !Photos.IsAiming && Distance(_wall) <= SeeWall;

        private static void ShowAnswers(float now)
        {
            // The painter's side ends a round. If it stays silent, something is wrong there.
            if (now > _stageUntil + 15f)
            {
                Stop(Why.Broken);
                return;
            }
            float away = Distance(_wall);
            if (away <= SeeWall)
                Team.Unmark(WallMark);
            string state = away > SeeWall ? Text.Pick($"Get closer to the wall, {Mathf.RoundToInt(away)} m", $"Chega mais perto do muro, {Mathf.RoundToInt(away)} m")
                : now < _freeAgainAt ? Text.Pick("Wrong! Wait a moment", "Errou! Peraí um pouco")
                : Text.Pick($"What is {Ui.Name(_partner)} drawing?", $"O que {Ui.Name(_partner)} tá desenhando?");
            DrawCards.Guess(_choices, _wrong, away <= SeeWall && now >= _freeAgainAt && _asked < 0, state, Mathf.Max(0f, _stageUntil - now) / RoundSeconds);
        }

        private static void ReadAnswer(float now)
        {
            if (!CanAnswer)
                return;
            if (Keys.OnPad)
            {
                Block.Want(Pad);
                for (int i = 0; i < PadButtons.Length; i++)
                    if (Keys.PadDown(PadButtons[i]))
                        Pick(i);
            }
            Pick(NumberDown());
        }

        private static int NumberDown()
        {
            for (int i = 0; i < 4; i++)
                if (Keys.Down("Digit" + (i + 1)) || Keys.Down("Numpad" + (i + 1)))
                    return i;
            return -1;
        }

        // The keys 1 to 4 would also take something else in hand.
        private static bool NumbersFree()
        {
            try
            {
                if (!TakesAnswers)
                    return true;
                // The game asks Windows and not the input system. Both may see the same press a frame apart.
                for (KeyCode k = KeyCode.Alpha1; k <= KeyCode.Alpha4; k++)
                    if (Input.GetKeyDown(k))
                        return false;
                return NumberDown() < 0;
            }
            catch (Exception e)
            {
                Mod.Log.Warning("Number keys: " + e.Message);
                return true;
            }
        }

        // ---- Cleaning up the wall ----

        // Asked once the wall is closed. A drawing stays unless its painter wants it gone.
        private static void Clean(float now)
        {
            if (now < _cleanCheckAt || Me.InTrouble)
                return;
            _cleanCheckAt = now + PollEvery;
            WorldSpraySurface wall = _dirty;
            if (wall.CurrentEditor != null || (_painting != null && _painting.IsOpen && _painting.SpraySurface == wall))
                return;
            if (wall.DrawingStrokeCount == 0)
            {
                _dirty = null;
                return;
            }
            if (_cleanTries == 0)
            {
                _dirty = null;
                Prompt.Ask(CleanNote, Text.Pick("Wipe the drawing off the wall?", "Limpar o desenho do muro?"), Text.Pick("wipe it", "limpar"), Text.Pick("leave it", "deixar"), () =>
                {
                    if (wall == null || wall.CurrentEditor != null || wall.ContainsCartelGraffiti)
                        return;
                    _dirty = wall;
                    Wipe(wall);
                }, null, QuestionSeconds);
                return;
            }
            if (_cleanTries == 1)
            {
                Wipe(wall);
                return;
            }
            _dirty = null;
            Feed.System(Text.Pick("The wall could not be wiped", "Não deu pra limpar o muro"));
        }

        private static void Wipe(WorldSpraySurface wall)
        {
            _cleanTries++;
            _cleanCheckAt = Time.unscaledTime + CleanCheck;
            // Not the cleaner's way, which pays out experience.
            wall.ClearDrawing();
        }

        // ---- The end ----

        private static void PartnerGone()
        {
            Feed.System(Text.Pick($"{Ui.Name(_partner)} left, the drawing game is over", $"{Ui.Name(_partner)} saiu, acabou o jogo de desenho"));
            // Half a picture is left behind and its painter can't be asked any more.
            if (_stage == Stage.Painting && _wall != null)
            {
                _dirty = _wall;
                _cleanTries = 0;
                _cleanCheckAt = Time.unscaledTime + CleanCheck;
            }
            Clear();
        }

        private static void Stop(Why why)
        {
            Send(_partner, StopMail, _game, ((int)why).ToString());
            Finish(why, true);
        }

        private static void OnStop(string who, string body)
        {
            string[] p = body.Split('|');
            if (p.Length != 2 || !uint.TryParse(p[0], out uint game) || !int.TryParse(p[1], out int why))
                return;
            _endedGame = game;
            if (who == _inviter && game == _invitedGame)
            {
                Prompt.Withdraw(InviteNote + who);
                _inviter = null;
            }
            else if (IsOn && who == _partner && game == _game)
            {
                Finish((Why)why, false);
            }
        }

        private static void Finish(Why why, bool mine)
        {
            string name = Ui.Name(_partner);
            if (_stage == Stage.Painting && _iPaint)
            {
                _dirty = _wall;
                _cleanTries = 0;
                _cleanCheckAt = 0f;
            }
            if (why == Why.Trouble)
                Feed.System(mine ? Text.Pick("Trouble! The drawing game is over", "Deu ruim! Acabou o jogo de desenho") : Text.Pick($"{name} is in trouble, the drawing game is over", $"{name} tá em apuros, acabou o jogo de desenho"));
            else if (why == Why.Nobody)
                Feed.System(Text.Pick("Nobody started drawing, the game is over", "Ninguém começou a desenhar, acabou o jogo"));
            else if (why == Why.Broken)
                Feed.System(Text.Pick("The drawing game lost its thread, please start again", "O jogo de desenho se perdeu, começa de novo"));
            else if (_stage != Stage.Asking)
                Feed.System(Text.Pick($"Drawing game over: you {_myPoints}, {name} {_theirPoints}", $"Fim do desenho: você {_myPoints}, {name} {_theirPoints}"));
            Clear();
        }

        // Takes everything of the game off this screen. The score and the words of this evening stay.
        private static void Clear()
        {
            _stage = Stage.Off;
            _partner = null;
            _painting = null;
            _wall = null;
            _round = 0;
            _iPaint = false;
            DrawCards.Hide();
            Team.Unmark(WallMark);
            Side.Remove(SideNote);
            Prompt.Withdraw(SwapNote);
        }

        public static void Reset()
        {
            Clear();
            Prompt.Withdraw(CleanNote);
            _dirty = null;
            _inviter = null;
            _endedGame = 0;
            _scoreWith = null;
            _toldCan = false;
            _open = null;
            Used.Clear();
        }
    }
}
