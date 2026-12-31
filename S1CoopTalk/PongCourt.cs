using System;
using System.IO;

namespace S1CoopTalk
{
    public enum PongSound { Paddle, Wall, Point }

    /// <summary>
    /// The rules of Pong as one of the two players sees them: the own paddle is on the left on both screens. Nothing in
    /// here touches the game, so the rules can run and be checked on their own.
    ///
    /// Everything that happens to the ball or the score is a numbered turn, and at any time only one side may write the
    /// next one: the side the ball flies to, because only there the paddle really is where it is seen. It hits and sends
    /// the ball back, or it misses, counts the point for the other side and serves. So there is never a second opinion.
    /// The other screen lets the ball travel a little slower and keeps it in front of the far paddle until the answer is
    /// there.
    /// </summary>
    public sealed class PongCourt
    {
        public const float Width = 160f, Height = 90f, PaddleHalf = 8.5f, BallHalf = 1.5f;
        public const int WinScore = 7;

        // The middle of the ball turns around on these lines.
        public const float Near = 10f, Far = Width - Near;
        private const float Reach = PaddleHalf + BallHalf, Middle = Height / 2f;

        // Speeds are across the court, so how long a flight takes does not depend on its slope.
        private const float ServeSpeed = 95f, TopSpeed = 200f, FasterByHit = 1.05f, SteepestHit = 1f, SteepestServe = 0.55f;
        private const float KeySpeed = 115f, MouseSpeed = 260f, GhostSpeed = 75f, OtherSpeed = 300f;
        private const float ServePause = 1.2f, LostSeconds = 0.3f, LongestStep = 0.05f;

        // The outgoing ball is timed to be just short of the far paddle when the answer usually comes, and stops there.
        private const float AimAt = 0.96f, StopAt = 0.99f, BrakeSeconds = 0.04f, Hurry = 1.4f, LongestHurry = 0.16f, LongestDelay = 2.5f;
        private const float PaddlePull = 0.045f, StalePaddle = 0.6f;

        private enum Ball { Held, Coming, Going, Lost, None }

        /// <summary>
        /// What one side tells the other. Every packet carries everything, so it does no harm when some get lost, come
        /// twice or in the wrong order.
        /// </summary>
        public struct News
        {
            private const byte Format = 1;
            private const int Size = 36;

            public uint Game;
            public int Number, Match, Ready, Turn, Heard, Mine, Yours;
            public bool Flying;
            public float From, Rise, Speed, PaddleThen, Paddle;

            public byte[] Pack()
            {
                var raw = new byte[Size];
                using var w = new BinaryWriter(new MemoryStream(raw));
                w.Write(Format);
                w.Write(Game);
                w.Write((ushort)Number);
                w.Write((byte)Match);
                w.Write((byte)Ready);
                w.Write((ushort)Turn);
                w.Write((ushort)Heard);
                w.Write((byte)Mine);
                w.Write((byte)Yours);
                w.Write(Flying);
                w.Write(From);
                w.Write(Rise);
                w.Write(Speed);
                w.Write(PaddleThen);
                w.Write(Paddle);
                return raw;
            }

            /// <summary>False for anything that cannot come from a game like this one.</summary>
            public static bool Read(byte[] raw, out News n)
            {
                n = default;
                if (raw == null || raw.Length != Size || raw[0] != Format)
                    return false;
                using var r = new BinaryReader(new MemoryStream(raw));
                r.ReadByte();
                n.Game = r.ReadUInt32();
                n.Number = r.ReadUInt16();
                n.Match = r.ReadByte();
                n.Ready = r.ReadByte();
                n.Turn = r.ReadUInt16();
                n.Heard = r.ReadUInt16();
                n.Mine = r.ReadByte();
                n.Yours = r.ReadByte();
                n.Flying = r.ReadBoolean();
                n.From = r.ReadSingle();
                n.Rise = r.ReadSingle();
                n.Speed = r.ReadSingle();
                n.PaddleThen = r.ReadSingle();
                n.Paddle = r.ReadSingle();
                // Written so that a number that is not one fails too.
                return n.Mine <= WinScore && n.Yours <= WinScore && OnCourt(n.From) && OnCourt(n.PaddleThen) && OnCourt(n.Paddle)
                    && Math.Abs(n.Rise) <= 2f * TopSpeed && (!n.Flying || (n.Speed >= ServeSpeed / 4f && n.Speed <= 2f * TopSpeed));
            }

            private static bool OnCourt(float y) => y >= 0f && y <= Height;
        }

        public readonly uint Game;
        private readonly Random _random;

        private Ball _ball;
        private bool _mineHeld, _mineLost, _myTurn, _hasNext;
        private float _from, _rise, _speed, _length, _t, _pause, _hurry;
        private int _wall, _heard, _confirmed, _theirReady, _theirNumber, _number;
        private News _said, _next;
        private float _delay, _sinceSaid, _paddleBefore, _step, _otherSeen, _otherAge;

        public PongCourt(uint game, bool iServe, float countdown, float delay, int seed)
        {
            Game = game;
            _delay = Math.Clamp(delay, 0f, LongestDelay);
            _random = new Random(seed);
            Begin(1, iServe, countdown);
        }

        public int Match { get; private set; }
        public int Ready { get; private set; }
        public int Mine { get; private set; }
        public int Yours { get; private set; }

        /// <summary>The last turn on show here.</summary>
        public int Turn { get; private set; }

        /// <summary>The middle of the own and of the other paddle.</summary>
        public float Paddle { get; private set; } = Middle;
        public float Other { get; private set; } = Middle;

        /// <summary>Something new the other side should hear at once.</summary>
        public bool HasNews { get; private set; }

        /// <summary>The other side has not confirmed the last turn from here.</summary>
        public bool Unheard => _confirmed < _said.Turn;

        /// <summary>What happens on the court, for the sounds.</summary>
        public Action<PongSound> Sound;

        public bool IsOver => _ball == Ball.None;
        public bool Won => Mine >= WinScore;
        public bool TheyWantMore => _theirReady > Match;
        public bool IWantMore => Ready > Match;

        /// <summary>Seconds until the first ball of a match, 0 later on.</summary>
        public float Countdown => Turn == 0 ? Math.Max(_pause, 0f) : 0f;

        /// <summary>The ball flies to the own paddle, and where it will arrive.</summary>
        public bool IsComing => _ball == Ball.Coming;
        public float Landing => At(_length);
        public float Speed => _speed;

        public bool BallVisible => _ball != Ball.None && BallX > -BallHalf && BallX < Width + BallHalf;
        public float BallY => _ball == Ball.Held ? (_mineHeld ? Paddle : Other) : At(_t);

        public float BallX
        {
            get
            {
                if (_ball == Ball.Held)
                    return _mineHeld ? Near : Far;
                return _ball == Ball.Coming || (_ball == Ball.Lost && _mineLost) ? Far - _speed * _t : Near + _speed * _t;
            }
        }

        private void Begin(int match, bool iServe, float countdown)
        {
            Match = match;
            Ready = match;
            Mine = Yours = Turn = 0;
            _heard = _confirmed = 0;
            _said = default;
            _said.PaddleThen = Middle;
            _hasNext = false;
            _ball = Ball.Held;
            _mineHeld = _myTurn = iServe;
            _pause = countdown;
            HasNews = true;
        }

        /// <summary>Wants another match. It starts once the other side does too, and the loser serves.</summary>
        public void PlayAgain()
        {
            if (!IsOver || IWantMore || Match >= byte.MaxValue)
                return;
            Ready = Match + 1;
            HasNews = true;
        }

        // ---- Talking to the other side ----

        public News Tell()
        {
            News n = _said;
            n.Game = Game;
            n.Number = ++_number & 0xFFFF;
            n.Match = Match;
            n.Ready = Ready;
            n.Heard = _heard;
            n.Paddle = Paddle;
            HasNews = false;
            return n;
        }

        public void Hear(News n)
        {
            if (n.Game != Game)
                return;
            _theirReady = Math.Max(_theirReady, n.Ready);
            if (n.Match != Match)
                return;
            _confirmed = Math.Max(_confirmed, n.Heard);
            // A late packet knows an older place of the paddle. The numbers start over after 65535.
            if ((short)(n.Number - _theirNumber) > 0 || _otherAge > StalePaddle)
            {
                _theirNumber = n.Number;
                _otherSeen = n.Paddle;
                _otherAge = 0f;
            }
            // They may have missed and served since, so up to two turns can be new.
            if (_myTurn || n.Turn <= Math.Max(Turn, _heard) || n.Turn > Turn + 2)
                return;
            if (!_hasNext && _ball == Ball.Going)
                Learn(_sinceSaid - _length);
            _heard = n.Turn;
            _next = n;
            _hasNext = true;
        }

        // How much longer than the flight itself an answer takes. Follows a slower connection faster than a better one.
        private void Learn(float delay)
        {
            delay = Math.Clamp(delay, 0f, LongestDelay);
            _delay += (delay - _delay) * (delay > _delay ? 0.6f : 0.3f);
        }

        private void Say(bool flying, float paddle)
        {
            Turn++;
            _said = new News { Turn = Turn, Flying = flying, Mine = Mine, Yours = Yours, From = _from, Rise = _rise, Speed = _speed, PaddleThen = paddle };
            _myTurn = !flying;
            _sinceSaid = 0f;
            HasNews = true;
        }

        // ---- One frame ----

        /// <param name="move">-1 to 1 from keys or a stick.</param>
        /// <param name="push">How far the mouse moves the paddle right now.</param>
        public void Step(float seconds, float move, float push)
        {
            if (IsOver && IWantMore && TheyWantMore)
                Begin(Match + 1, !Won, 3f);

            // After a hiccup the ball goes on where it was, instead of having passed the paddle unseen.
            _step = Math.Clamp(seconds, 0f, LongestStep);
            _sinceSaid += seconds;
            _paddleBefore = Paddle;
            float way = Math.Clamp(move, -1f, 1f) * KeySpeed * _step + Math.Clamp(push, -MouseSpeed * _step, MouseSpeed * _step);
            Paddle = Math.Clamp(Paddle + way, PaddleHalf, Height - PaddleHalf);
            MoveOther();

            float left = _step;
            for (int i = 0; i < 4 && left > 0f; i++)
                left = Advance(left);
        }

        /// <summary>Lets the ball go on until something happens to it and returns the time that is left after that.</summary>
        private float Advance(float left)
        {
            switch (_ball)
            {
                case Ball.Held:
                    return Hold(left);
                case Ball.Coming:
                    return Come(left);
                case Ball.Going:
                    return Go(left);
                case Ball.Lost:
                    return Leave(left);
                default:
                    return 0f;
            }
        }

        private float Hold(float left)
        {
            _pause -= left;
            if (_pause > 0f)
                return 0f;
            float rest = Math.Min(-_pause, left);
            if (_mineHeld)
            {
                Send(Paddle, Paddle, ((float)_random.NextDouble() * 2f - 1f) * SteepestServe, ServeSpeed);
                return rest;
            }
            if (!_hasNext)
                return 0f;
            Take();
            return rest;
        }

        private float Come(float left)
        {
            Fly(left);
            if (_t < _length)
                return 0f;
            float rest = Math.Min(_t - _length, left);
            // Where the paddle was at that moment, not at the end of the frame.
            float y = At(_length), paddle = Paddle + (_paddleBefore - Paddle) * (_step > 0f ? rest / _step : 0f);
            if (Math.Abs(y - paddle) <= Reach)
            {
                Send(y, paddle, (y - paddle) / Reach * SteepestHit, Math.Min(_speed * FasterByHit, TopSpeed));
                return rest;
            }
            Yours++;
            Say(false, paddle);
            Lose(true);
            return rest;
        }

        private float Go(float left)
        {
            if (!_hasNext)
            {
                float brake = (StopAt * _length - _t) * (1f - MathF.Exp(-left / BrakeSeconds));
                Fly(Math.Min(left * AimAt * _length / (_length + _delay), brake));
                return 0f;
            }
            if (_hurry <= 0f)
                _hurry = Math.Max(Hurry, (_length - _t) / LongestHurry);
            Fly(left * _hurry);
            if (_t < _length)
                return 0f;
            float rest = Math.Min((_t - _length) / _hurry, left);
            _t = _length;
            if (_next.Yours > Mine)
            {
                Mine = _next.Yours;
                Lose(false);
            }
            else
            {
                Take();
            }
            return rest;
        }

        private float Leave(float left)
        {
            Fly(left);
            if (_t < _length + LostSeconds)
                return 0f;
            if (Mine >= WinScore || Yours >= WinScore)
            {
                _ball = Ball.None;
                return 0f;
            }
            _ball = Ball.Held;
            _mineHeld = _mineLost;
            _pause = _mineLost ? ServePause - LostSeconds : 0f;
            return 0f;
        }

        // ---- What can happen to the ball ----

        private void Send(float from, float paddle, float slope, float speed)
        {
            Start(from, slope * speed, speed);
            _ball = Ball.Going;
            Say(true, paddle);
            Sound?.Invoke(PongSound.Paddle);
        }

        // Shows the turn the other side wrote.
        private void Take()
        {
            _hasNext = false;
            Turn = _next.Turn;
            Mine = _next.Yours;
            Yours = _next.Mine;
            _myTurn = _next.Flying;
            if (!_next.Flying)
            {
                _ball = Ball.Held;
                _mineHeld = false;
                _pause = 0f;
                return;
            }
            Start(_next.From, _next.Rise, _next.Speed);
            _ball = Ball.Coming;
            // The other paddle is shown a little late, but it must not send the ball back without touching it.
            Other = Math.Clamp(Other, _from - Reach, _from + Reach);
            Sound?.Invoke(PongSound.Paddle);
        }

        private void Start(float from, float rise, float speed)
        {
            _from = from;
            _rise = rise;
            _speed = speed;
            _length = (Far - Near) / speed;
            _t = _hurry = 0f;
            _wall = Side(0f);
        }

        private void Lose(bool mine)
        {
            _ball = Ball.Lost;
            _mineLost = mine;
            Sound?.Invoke(PongSound.Point);
        }

        private void Fly(float time)
        {
            _t += time;
            int wall = Side(Math.Min(_t, _length));
            if (wall != _wall)
                Sound?.Invoke(PongSound.Wall);
            _wall = wall;
        }

        // The path is a straight line folded at the upper and lower wall, so it does not depend on the frame rate.
        private int Side(float t) => (int)MathF.Floor((_from + _rise * t - BallHalf) / (Height - 2f * BallHalf));

        private float At(float t)
        {
            const float span = Height - 2f * BallHalf;
            int side = Side(t);
            float along = _from + _rise * t - BallHalf - side * span;
            return BallHalf + ((side & 1) == 0 ? along : span - along);
        }

        private void MoveOther()
        {
            _otherAge += _step;
            float way, most = OtherSpeed * _step;
            if (_hasNext && _ball == Ball.Going)
            {
                way = (_next.PaddleThen - Other) * (1f - MathF.Exp(-_step / (PaddlePull / 2f)));
            }
            else if (_otherAge < StalePaddle)
            {
                way = (_otherSeen - Other) * (1f - MathF.Exp(-_step / PaddlePull));
            }
            else
            {
                // Nobody says where it is, so it goes where a player would.
                way = _ball == Ball.Going ? At(_length) - Other : 0f;
                most = GhostSpeed * _step;
            }
            Other += Math.Clamp(way, -most, most);
        }
    }

    /// <summary>
    /// When to tell the other side something, and which way. The direct connection carries everything all the time. The
    /// lobby chat is slow and shared, so it only gets the turns, and only while the direct connection is not there or
    /// silent.
    /// </summary>
    public sealed class PongPost
    {
        private const float DirectEvery = 1f / 30f, DoubtAfter = 1.2f, RepeatEvery = 2.5f, SignEvery = 4f;

        private float _directAt, _lobbyAt, _directHeard, _heard, _openSince = -1f;

        public PongPost(float now) => _directHeard = _heard = now;

        /// <summary>Seconds without any sign of the other side.</summary>
        public float Silence(float now) => now - _heard;

        public void Heard(bool direct, float now)
        {
            _heard = now;
            if (direct)
                _directHeard = now;
        }

        /// <param name="good">There should be a direct connection.</param>
        public void Step(PongCourt court, float now, bool good, Action<byte[]> direct, Action<byte[]> lobby)
        {
            bool news = court.HasNews;
            if (good && (news || now >= _directAt))
            {
                _directAt = now + DirectEvery;
                direct(court.Tell().Pack());
            }
            bool open = court.Unheard || (court.IWantMore && !court.TheyWantMore);
            _openSince = !open ? -1f : _openSince < 0f ? now : _openSince;
            bool silent = !good || now - _directHeard > DoubtAfter;
            if (!silent && !(open && now - _openSince > DoubtAfter))
                return;
            if ((news && silent) || now - _lobbyAt > (open ? RepeatEvery : SignEvery))
            {
                _lobbyAt = now;
                lobby(court.Tell().Pack());
            }
        }
    }

    /// <summary>The computer as the other player. It reacts late and aims a little wrong, so it can be beaten.</summary>
    public sealed class PongBot
    {
        private const float Reaction = 0.28f, Pace = 0.75f;

        private readonly Random _random;
        private int _turn;
        private float _wait, _aim;

        public readonly PongCourt Court;

        public PongBot(PongCourt court, int seed)
        {
            Court = court;
            _random = new Random(seed);
        }

        public void Step(float seconds)
        {
            if (Court.IsComing && Court.Turn != _turn)
            {
                _turn = Court.Turn;
                _wait = Reaction;
                float wrong = (float)(_random.NextDouble() + _random.NextDouble() - 1.0) * (8f + Court.Speed / 16f);
                _aim = Court.Landing + wrong;
            }
            _wait -= seconds;
            float goal = Court.IsComing && _wait <= 0f ? _aim : Court.IsComing ? Court.Paddle : PongCourt.Height / 2f;
            Court.Step(seconds, Math.Clamp((goal - Court.Paddle) / 5f, -1f, 1f) * Pace, 0f);
            if (Court.IsOver)
                Court.PlayAgain();
        }
    }
}
