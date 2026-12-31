using System;
using System.Collections.Generic;
using Il2CppScheduleOne.PlayerScripts;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// Gestures and dances with the animations the game's characters already have. The game sends the movement itself; the
    /// mod only tells the partner about dances and high fives, so they can join in.
    /// </summary>
    public static class Emotes
    {
        private const string Dance = "em", Five = "hf";
        private const float Pause = 1.2f, JoinDistance = 9f, FiveDistance = 5f, WatchSeconds = 45f, StartGrace = 0.6f, FiveSeconds = 15f, LookSeconds = 0.5f;

        private sealed class Gesture
        {
            public string Name, En, Pt;
            public bool Stays;
        }

        private static readonly Gesture[] Gestures =
        {
            new Gesture { Name = "ThumbsUp", En = "Thumbs up", Pt = "Joinha" },
            new Gesture { Name = "Nod", En = "Yes", Pt = "Sim" },
            new Gesture { Name = "DisagreeWave", En = "No way", Pt = "Nem pensar" },
            new Gesture { Name = "HandsUp", En = "Hands up", Pt = "Mãos pro alto", Stays = true },
            new Gesture { Name = "IsPlayingGuitar", En = "Air guitar", Pt = "Guitarra", Stays = true },
        };

        private static readonly (string name, string en, string pt)[] Dances =
        {
            ("IsDancing1", "Dance 1", "Dança 1"), ("IsDancing2", "Dance 2", "Dança 2"), ("IsDancing3", "Dance 3", "Dança 3"),
        };

        private static string _playing;
        private static float _startedAt, _next, _nextLook;
        private static readonly Dictionary<string, int> Dancing = new Dictionary<string, int>();
        // Those among them whose dance has been offered to this player.
        private static readonly HashSet<string> Offered = new HashSet<string>();

        public static void Install()
        {
            Net.On(Dance, (who, a, b, body) => OnDance(who, int.TryParse(body, out int n) ? n : -1));
            Net.On(Five, OnFive);
            SelfView.Closed += Stop;
            for (int i = 0; i < Gestures.Length; i++)
            {
                Gesture g = Gestures[i];
                Menus.Add(Menus.Spot.Gestures, i, () => Text.Pick(g.En, g.Pt), () => Play(g), () => Me.CanMove);
            }
            Menus.AddPage(Menus.Spot.Say, 20, () => Text.Pick("Gestures", "Gestos"), () => Menus.Page(Menus.Spot.Gestures, Text.Pick("Gestures", "Gestos")));
            for (int i = 0; i < Dances.Length; i++)
            {
                int n = i;
                Menus.Add(Menus.Spot.Dances, n, () => Text.Pick(Dances[n].en, Dances[n].pt), () => StartDance(n), () => Me.CanMove);
            }
            Menus.AddPage(Menus.Spot.Together, 0, () => Text.Pick("Dance", "Dançar"), () => Menus.Page(Menus.Spot.Dances, Text.Pick("Dance", "Dançar")), () => Me.CanMove);
            Menus.Add(Menus.Spot.Gestures, 10, () => Text.Pick("High five!", "Toca aqui!"), AskFive, () => Me.CanMove && Peers.Nearest(FiveDistance) != null);
        }

        private static bool Ready()
        {
            if (Time.unscaledTime < _next || !Me.CanMove)
                return false;
            _next = Time.unscaledTime + Pause;
            return true;
        }

        private static void Play(Gesture g)
        {
            if (!Ready())
                return;
            Stop();
            if (g.Stays)
                Begin(g.Name);
            else
                Player.Local.SendAnimationTrigger(g.Name);
        }

        private static void Begin(string name)
        {
            _playing = name;
            _startedAt = Time.unscaledTime;
            Player.Local.SendAnimationBool(name, true);
            SelfView.Show(WatchSeconds);
        }

        private static void StartDance(int n)
        {
            if (!Ready())
                return;
            Stop();
            Begin(Dances[n].name);
            Net.Send(Dance, Net.LocalName, "", "", n.ToString());
        }

        /// <summary>Ends whatever this player is doing right now.</summary>
        public static void Stop()
        {
            if (_playing == null)
                return;
            string name = _playing;
            _playing = null;
            SelfView.Stop();
            if (Player.Local != null)
                Player.Local.SendAnimationBool(name, false);
            if (name.StartsWith("IsDancing"))
                Net.Send(Dance, Net.LocalName, "", "", "-1");
        }

        public static void Tick()
        {
            if (Dancing.Count > 0 && Time.unscaledTime >= _nextLook)
            {
                _nextLook = Time.unscaledTime + LookSeconds;
                OfferDances();
            }
            if (_playing == null)
                return;
            // Walking, getting into a car and trouble all end it, and so does closing the view.
            bool moved = Time.unscaledTime - _startedAt > StartGrace && Keys.WantsToWalk;
            if (moved || !Me.CanMove || Me.IsChased && _playing != "HandsUp")
                Stop();
        }

        public static void Reset()
        {
            _playing = null;
            Dancing.Clear();
            Offered.Clear();
        }

        // ---- With the partner ----

        private static void OnDance(string who, int n)
        {
            if (n < 0 || n >= Dances.Length)
                Forget(who);
            else
                Dancing[who] = n;
        }

        private static void Forget(string who)
        {
            Dancing.Remove(who);
            Offered.Remove(who);
            Prompt.Withdraw("dance " + who);
        }

        // Asks once for each dance, as soon as this player is close enough and has nothing else open.
        private static void OfferDances()
        {
            bool dancing = _playing != null && _playing.StartsWith("IsDancing");
            foreach (string who in new List<string>(Dancing.Keys))
            {
                Player dancer = Peers.Find(who);
                if (dancer == null)
                {
                    Forget(who);
                    continue;
                }
                if (Offered.Contains(who) || Peers.DistanceTo(dancer) > JoinDistance)
                    continue;
                // Dancing with them already. Whoever stops then has had enough and is not asked again.
                if (dancing)
                {
                    Offered.Add(who);
                    continue;
                }
                if (_playing != null || !Me.CanMove || !Wheel.PlayerIsFree)
                    continue;
                Offered.Add(who);
                Offer(who, Dancing[who]);
            }
        }

        private static void Offer(string who, int n)
        {
            Prompt.Ask("dance " + who, Text.Pick($"{Ui.Name(who)} is dancing", $"{Ui.Name(who)} tá dançando"), Text.Pick("join in", "dançar junto"), Text.Pick("not now", "agora não"), () =>
            {
                StartDance(n);
                Effects.Chime();
            }, null, 10f);
        }

        private static void AskFive()
        {
            Player partner = Peers.Nearest(FiveDistance);
            if (partner == null || !Peers.Check(partner.PlayerName) || !Ready())
                return;
            Net.Send(Five, Net.LocalName, partner.PlayerName, "ask", "");
            Feed.System(Text.Pick($"You're holding your hand up for {partner.PlayerName}", $"Você levantou a mão pra {partner.PlayerName}"));
        }

        private static void OnFive(string who, string to, string what, string body)
        {
            if (to != Net.LocalName)
                return;
            if (what == "yes")
            {
                Celebrate(who);
                return;
            }
            Prompt.Ask("five " + who, Text.Pick($"{Ui.Name(who)} wants a high five!", $"{Ui.Name(who)} quer um toca aqui!"), Text.Pick("high five!", "toca aqui!"), Text.Pick("leave them hanging", "deixar no vácuo"), () =>
            {
                if (!Me.CanMove)
                    return;
                Net.Send(Five, Net.LocalName, who, "yes", "");
                Celebrate(who);
            }, null, FiveSeconds);
        }

        // Both do it on their own PC at the moment they know the other one is in.
        private static void Celebrate(string who)
        {
            Player partner = Peers.Find(who);
            if (partner == null || !Me.CanMove)
                return;
            Stop();
            Player.Local.SendAnimationTrigger("ThumbsUp");
            Effects.ConfettiFor(partner);
            Effects.Chime();
        }
    }
}
