using System;
using System.Collections.Generic;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.AI;

namespace S1CoopTalk
{
    /// <summary>
    /// A race on this PC: the marked goal, the countdown, and the time from the start until this player got there. Every
    /// PC takes its own player's time, so a slow connection costs nobody the win.
    /// </summary>
    internal static class Race
    {
        public const string Marked = "mark";
        public const float StartDistance = 15f;

        private const string Key = "race goal";
        private const float GoalDistance = 6f, GoalHeight = 12f, Shortest = 40f, GroundWithin = 20f, LookSeconds = 0.4f, GoSeconds = 1.2f;
        private const float UnknownDelay = 0.1f, MostDelay = 1f;

        // Open ground anyone can walk or drive to from the start of the game.
        private static readonly (string id, string en, string pt, Vector3 where)[] Known =
        {
            ("townhall", "the Town Hall", "a Prefeitura", new Vector3(37f, 1f, 31f)),
            ("casino", "the Casino", "o Cassino", new Vector3(22.5f, 1.4f, 89f)),
            ("pawnshop", "the Pawn Shop", "a Casa de penhores", new Vector3(-61.2f, 1f, 55.9f)),
            ("docks", "the Docks", "as Docas", new Vector3(-64.3f, -1.4f, -58.5f)),
            ("dealership", "the Car Dealer", "a Concessionária", new Vector3(35.4f, 1f, -31.4f)),
            ("church", "the Church", "a Igreja", new Vector3(132.8f, 1.2f, 50.8f)),
            (Marked, "the marked spot", "o ponto marcado", Vector3.zero),
        };

        private static Dare _race;
        private static Vector3 _goal;
        private static bool _ready, _arrived;
        private static int _readyNumber;
        private static float _goAt, _nextLook;
        private static int _shown;
        private static GameObject _board;
        private static TextMeshProUGUI _number;

        public static void Install() => DareMail.On(DareMail.Go, OnGo);

        // ---- Places ----

        public static IEnumerable<string> Places
        {
            get
            {
                foreach ((string id, string en, string pt, Vector3 where) place in Known)
                    if (place.id != Marked)
                        yield return place.id;
            }
        }

        public static bool Knows(string id) => Array.Exists(Known, p => p.id == id);

        public static Vector3 WhereIs(string id) => Array.Find(Known, p => p.id == id).where;

        /// <summary>For the middle of a sentence.</summary>
        public static string NameOf(string id)
        {
            (string id, string en, string pt, Vector3 where) place = Array.Find(Known, p => p.id == id);
            return Text.Pick(place.en, place.pt);
        }

        /// <summary>Without the article, for a button or a marker.</summary>
        public static string LabelOf(string id)
        {
            string name = NameOf(id);
            name = name.Substring(name.IndexOf(' ') + 1);
            return char.ToUpper(name[0]) + name.Substring(1);
        }

        /// <summary>The spot this player or the other one has marked, moved to ground somebody can stand on.</summary>
        public static bool FindMarked(string rival, out Vector3 where)
        {
            if (!Team.SpotOf(Net.LocalName, out where) && !Team.SpotOf(rival, out where))
                return false;
            // The game has a mesh for each kind of walker. Without one Unity takes any of them, roofs included.
            var onFoot = new NavMeshQueryFilter { agentTypeID = 0, areaMask = NavMesh.AllAreas };
            if (!NavMesh.SamplePosition(where, out NavMeshHit ground, GroundWithin, onFoot))
                return false;
            where = ground.position;
            return true;
        }

        public static bool IsFar(Vector3 where) => Player.Local != null && Distance(PlaceOf(Player.Local), where) >= Shortest;

        /// <summary>Where a player is, also when they sit in a car.</summary>
        public static Vector3 PlaceOf(Player p) => p.CurrentVehicle != null ? p.CurrentVehicle.transform.position : p.transform.position;

        /// <summary>Along the ground.</summary>
        public static float Distance(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        public static string Meters(Player p, Vector3 to) => p == null ? "?" : Mathf.RoundToInt(Distance(PlaceOf(p), to)) + " m";

        public static string Clock(float seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";

        // ---- The race ----

        public static void Begin(Dare d)
        {
            _race = d;
            _goal = new Vector3(d.X, d.Y, d.Z);
            _ready = _arrived = false;
            _readyNumber = 0;
            _goAt = -1f;
            _nextLook = 0f;
            _shown = -1;
            Team.Mark(Key, _goal, new Color(1f, 0.85f, 0.35f), "★", LabelOf(d.Goal));
        }

        public static void End()
        {
            if (_race == null)
                return;
            _race = null;
            Team.Unmark(Key);
            Hide();
        }

        private static void OnGo(string from, string body)
        {
            string[] p = body.Split('|');
            if (_race == null || p.Length != 2 || p[0] != _race.Id || _goAt >= 0f || !DareMail.TryNumber(p[1], out float seconds))
                return;
            // The first call counts. It was on its way for half a round trip, so both see the same number at the same moment.
            float trip = from == Net.LocalName ? 0f : Link.RoundTrip(from);
            _goAt = Time.unscaledTime + seconds - (trip < 0f ? UnknownDelay : Mathf.Min(trip / 2f, MostDelay));
        }

        public static void Tick()
        {
            if (_race == null || Player.Local == null)
                return;
            float now = Time.unscaledTime;
            if (_goAt < 0f)
            {
                if (now >= _nextLook)
                {
                    _nextLook = now + LookSeconds;
                    Gather();
                }
                return;
            }

            float left = _goAt - now;
            if (left > 0f && !Me.InTrouble)
                Block.Want(Block.Legs);
            if (left > -GoSeconds)
                CountDown(left);
            else
                Hide();
            if (left > 0f)
                return;

            Vector3 here = PlaceOf(Player.Local);
            if (!_arrived && Distance(here, _goal) <= GoalDistance && Mathf.Abs(here.y - _goal.y) <= GoalHeight)
            {
                _arrived = true;
                _nextLook = 0f;
                Effects.Chime();
                DareMail.TellHost(DareMail.Arrive, _race.Id + "|" + DareMail.Number(-left));
            }
            if (now < _nextLook)
                return;
            _nextLook = now + LookSeconds;
            string rival = _race.RivalOf(Net.LocalName), mine = Meters(Player.Local, _goal), theirs = Meters(Peers.Find(rival), _goal);
            Challenges.Note(_arrived ? Text.Pick("Race: you made it", "Corrida: você chegou")
                : Text.Pick($"Race: you {mine} × {theirs} {Ui.Name(rival)}", $"Corrida: você {mine} × {theirs} {Ui.Name(rival)}"));
        }

        // Both start on foot, side by side and with no menu open. Each PC tells the host about its own player.
        private static void Gather()
        {
            string rival = _race.RivalOf(Net.LocalName), goal = NameOf(_race.Goal);
            bool ready = Peers.DistanceTo(Peers.Find(rival)) <= StartDistance && Me.CanMove && !Me.InTrouble && Me.NothingOpen;
            if (ready != _ready)
            {
                _ready = ready;
                DareMail.TellHost(DareMail.Ready, $"{_race.Id}|{(ready ? 1 : 0)}|{++_readyNumber}");
            }
            Challenges.Note(ready ? Text.Pick($"Race to {goal}: waiting for {Ui.Name(rival)}", $"Corrida até {goal}: esperando {Ui.Name(rival)}")
                : Text.Pick($"Race to {goal}: stand side by side to start, no cars yet", $"Corrida até {goal}: fiquem lado a lado, a pé, pra largar"));
        }

        // ---- Countdown ----

        private static void CountDown(float left)
        {
            int n = Mathf.Max(0, Mathf.CeilToInt(left));
            if (n == _shown)
                return;
            _shown = n;
            Build();
            _board.SetActive(true);
            _number.text = n > 3 ? Text.Pick("Get ready", "Prepara") : n > 0 ? n.ToString() : Text.Pick("GO", "JÁ");
            if (n == 0)
                Effects.Chime();
            else if (n <= 3)
                Effects.Notice();
        }

        private static void Hide()
        {
            if (_board != null && _board.activeSelf)
                _board.SetActive(false);
        }

        private static void Build()
        {
            if (_board != null)
                return;
            Feed.Ensure();
            RectTransform root = Ui.Box(Feed.Root.transform, "Countdown", new Vector2(330f, 150f), Ui.Dark).At(0.5f, 0.5f, 0f, 170f);
            _board = root.gameObject;
            _number = Ui.Label(root, 96f, TextAlignmentOptions.Center);
            _number.enableAutoSizing = true;
            _number.fontSizeMin = 30f;
            _number.fontSizeMax = 96f;
            _number.fontStyle = FontStyles.Bold;
            _number.rectTransform.Fill(16f, 8f, 16f, 8f);
        }
    }
}
