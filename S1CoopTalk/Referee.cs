using System.Collections.Generic;
using System.Text.Json;
using Il2CppFishNet;
using Il2CppScheduleOne.PlayerScripts;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// The host's part of a challenge. Only one is on at a time, and only the host says when it starts, when it is over
    /// and who won, so both players always see the same result. Everywhere else this does nothing.
    /// </summary>
    internal static class Referee
    {
        private const string StoreKey = "dares";
        private const float AnswerSeconds = 45f, RaceSeconds = 600f, CountdownSeconds = 4f, LastWordSeconds = 25f, LookSeconds = 0.25f;
        private const float StartSlack = 4f, CallSeconds = 1.5f, LastCall = 1f, CloseCall = 30f, CloseCallSeconds = 4f, SameMoney = 0.5f, SameTime = 0.05f;

        private sealed class Contender
        {
            public string Name;
            public int Deals, ReadyNumber;
            public float Cash, Time = -1f;
            public bool Done, Ready;
        }

        private static Dare _dare;
        private static Contender _a, _b;
        private static bool _accepted, _started, _dayOver;
        private static float _endsAt, _startsAt, _nextCall, _decideAt, _nextLook;

        // Winner and loser to the number of wins. Null until the notes of this save can be read.
        private static Dictionary<string, int> _wins;

        public static void Install()
        {
            DareMail.OnHost(DareMail.Ask, OnAsk);
            DareMail.OnHost(DareMail.Reply, OnReply);
            DareMail.OnHost(DareMail.Quit, OnQuit);
            DareMail.OnHost(DareMail.Ready, OnReady);
            DareMail.OnHost(DareMail.Arrive, OnArrive);
            Peers.Arrived += OnPlayerArrived;
        }

        public static void Reset()
        {
            _dare = null;
            _wins = null;
        }

        private static Dictionary<string, int> Wins
        {
            get
            {
                if (_wins == null && Store.Ready)
                {
                    string saved = Store.Get(StoreKey);
                    _wins = (saved.Length > 0 ? DareMail.Read<Dictionary<string, int>>(saved) : null) ?? new Dictionary<string, int>();
                }
                return _wins ?? new Dictionary<string, int>();
            }
        }

        private static int WinsOf(string winner, string loser) => Wins.TryGetValue(Challenges.WinsKey(winner, loser), out int n) ? n : 0;

        // Somebody who comes back has forgotten the challenge, so it can't go on.
        private static void OnPlayerArrived(string name)
        {
            if (!InstanceFinder.IsServer)
                return;
            if (Find(name) != null)
                Cancel("left");
            string wins = JsonSerializer.Serialize(Wins);
            DareMail.Tell(name, DareMail.Wins, wins);
            DareMail.Tell(Net.LocalName, DareMail.Wins, wins);
        }

        private static bool IsOn(string id) => _dare != null && _dare.Id == id;

        private static Contender Find(string name) => _dare == null ? null : _a.Name == name ? _a : _b.Name == name ? _b : null;

        // ---- Before it starts ----

        private static void OnAsk(string from, string body)
        {
            Dare d = DareMail.Read<Dare>(body);
            if (!Challenges.IsValid(d) || d.From != from)
                return;
            string no = _dare != null ? "busy" : !Peers.IsHere(d.To) ? "left" : null;
            if (no != null)
            {
                DareMail.Tell(from, DareMail.Off, d.Id + "|" + no);
                return;
            }
            _dare = d;
            _a = new Contender { Name = d.From };
            _b = new Contender { Name = d.To };
            _accepted = _started = _dayOver = false;
            _endsAt = Time.unscaledTime + AnswerSeconds;
            DareMail.Tell(d.To, DareMail.Offer, body);
        }

        private static void OnReply(string from, string body)
        {
            string[] p = body.Split('|');
            if (p.Length != 2 || !IsOn(p[0]) || _accepted || from != _b.Name)
                return;
            if (p[1] != "yes")
            {
                Dare d = _dare;
                _dare = null;
                DareMail.Tell(d.From, DareMail.Off, d.Id + "|" + p[1]);
                return;
            }
            _accepted = true;
            _endsAt = Time.unscaledTime + RaceSeconds;
            TellBoth(DareMail.Start, JsonSerializer.Serialize(_dare));
        }

        // Taking a question back costs nothing, not even when the answer was on its way already.
        private static void OnQuit(string from, string body)
        {
            string[] p = body.Split('|');
            Contender quitter = Find(from);
            if (p.Length != 2 || !IsOn(p[0]) || quitter == null)
                return;
            if (p[1] == "lost" && _accepted)
                End(quitter == _a ? _b : _a, quitter);
            else if (quitter == _a)
                Cancel("back");
        }

        // ---- While it is on ----

        public static void Tick()
        {
            if (_dare == null || Time.unscaledTime < _nextLook)
                return;
            float now = Time.unscaledTime;
            _nextLook = now + LookSeconds;
            if (!Peers.IsHere(_a.Name) || !Peers.IsHere(_b.Name))
                Cancel("left");
            else if (!_accepted)
            {
                if (now > _endsAt)
                    Cancel("time");
            }
            else if (_dare.Kind == Dare.Race)
                WatchRace(now);
            else if (_dayOver && ((_a.Done && _b.Done) || now > _decideAt))
                Settle();
        }

        /// <summary>The numbers of one player so far. Done means the day is over for them.</summary>
        public static void OnCount(string from, string id, int deals, float cash, bool done)
        {
            Contender c = Find(from);
            if (c == null || !IsOn(id) || !_accepted)
                return;
            c.Deals = Mathf.Max(c.Deals, deals);
            c.Cash = Mathf.Max(c.Cash, cash);
            c.Done |= done;
        }

        public static void OnDayEnded()
        {
            if (_dare == null)
                return;
            if (!_accepted || _dare.Kind == Dare.Race)
            {
                Cancel("day");
                return;
            }
            // The other player's last numbers take a moment. If they never come, what is known already counts.
            _dayOver = true;
            _decideAt = Time.unscaledTime + LastWordSeconds;
        }

        private static void Settle()
        {
            float lead = _dare.Kind == Dare.MostDeals ? _a.Deals - _b.Deals : _a.Cash - _b.Cash;
            End(Mathf.Abs(lead) < SameMoney ? null : lead > 0f ? _a : _b, null);
        }

        // ---- Race ----

        private static void OnReady(string from, string body)
        {
            string[] p = body.Split('|');
            Contender c = Find(from);
            if (p.Length != 3 || c == null || !IsOn(p[0]) || !int.TryParse(p[2], out int number) || number <= c.ReadyNumber)
                return;
            c.ReadyNumber = number;
            c.Ready = p[1] == "1";
        }

        private static void WatchRace(float now)
        {
            if (!_started)
            {
                if (now > _endsAt)
                {
                    Cancel("late");
                    return;
                }
                if (!_a.Ready || !_b.Ready || Vector3.Distance(Race.PlaceOf(Peers.Find(_a.Name)), Race.PlaceOf(Peers.Find(_b.Name))) > Race.StartDistance + StartSlack)
                    return;
                _started = true;
                _startsAt = now + CountdownSeconds;
                _nextCall = now;
                _endsAt = _startsAt + RaceSeconds;
            }
            // Called out more than once, so a lost message doesn't make one of them start late.
            if (now >= _nextCall && _startsAt - now >= LastCall)
            {
                _nextCall = now + CallSeconds;
                TellBoth(DareMail.Go, _dare.Id + "|" + DareMail.Number(_startsAt - now));
            }
            if (_a.Time < 0f && _b.Time < 0f)
            {
                if (now > _endsAt)
                    Cancel("late");
                return;
            }
            if (_a.Time >= 0f && _b.Time >= 0f)
                End(Mathf.Abs(_a.Time - _b.Time) < SameTime ? null : _a.Time < _b.Time ? _a : _b, null);
            else if (now > _decideAt)
                End(_a.Time >= 0f ? _a : _b, null);
        }

        private static void OnArrive(string from, string body)
        {
            string[] p = body.Split('|');
            Contender c = Find(from);
            if (p.Length != 2 || c == null || !IsOn(p[0]) || !_started || c.Time >= 0f || !DareMail.TryNumber(p[1], out float time))
                return;
            c.Time = time;
            // Word of a faster time may still be on its way when the other one is there too or almost.
            Player other = Peers.Find(c == _a ? _b.Name : _a.Name);
            bool close = other != null && Race.Distance(Race.PlaceOf(other), new Vector3(_dare.X, _dare.Y, _dare.Z)) < CloseCall;
            _decideAt = Time.unscaledTime + (close ? CloseCallSeconds : 0f);
        }

        // ---- The end ----

        private static void TellBoth(string type, string body)
        {
            string a = _a.Name, b = _b.Name;
            DareMail.Tell(a, type, body);
            DareMail.Tell(b, type, body);
        }

        private static void Cancel(string why)
        {
            string id = _dare.Id;
            _dare = null;
            TellBoth(DareMail.Off, id + "|" + why);
        }

        private static void End(Contender winner, Contender quitter)
        {
            Dare d = _dare;
            Contender loser = winner == null ? null : winner == _a ? _b : _a;
            _dare = null;
            if (winner != null)
            {
                Dictionary<string, int> wins = Wins;
                wins[Challenges.WinsKey(winner.Name, loser.Name)] = WinsOf(winner.Name, loser.Name) + 1;
                Store.Set(StoreKey, JsonSerializer.Serialize(wins));
            }
            TellBoth(DareMail.End, JsonSerializer.Serialize(new Outcome
            {
                Id = d.Id,
                Winner = winner?.Name ?? "",
                Quitter = quitter?.Name ?? "",
                Scores = new[] { ScoreOf(d, _a), ScoreOf(d, _b) },
                Wins = new[] { WinsOf(_a.Name, _b.Name), WinsOf(_b.Name, _a.Name) },
            }));
            if (winner != null && d.Stake == Dare.Hat)
                SillyHats.Owe(winner.Name, loser.Name);
        }

        private static float ScoreOf(Dare d, Contender c) => d.Kind == Dare.MostDeals ? c.Deals : d.Kind == Dare.MostCash ? c.Cash : c.Time;
    }
}
