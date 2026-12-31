using System;
using System.Collections.Generic;
using Il2CppScheduleOne.NPCs;
using Il2CppScheduleOne.PlayerScripts;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>The first page of the wheel and the short messages. They travel as numbers, so each player reads their own language.</summary>
    public static class QuickMenu
    {
        private const string Phrase = "qp";
        private const float Pause = 1.2f;

        private static readonly (string en, string pt)[] Phrases =
        {
            ("On my way!", "Tô indo!"),
            ("Police here!", "Polícia aqui!"),
            ("I need cash", "Preciso de grana"),
            ("Come here", "Vem cá"),
            ("Hold on", "Peraí"),
            ("I got this", "Deixa comigo"),
            ("Thanks!", "Valeu!"),
            ("My bad", "Foi mal"),
            ("Love you", "Te amo"),
        };

        private static bool _on;
        private static float _nextPhrase;

        public static void Install()
        {
            _on = true;
            Net.On(Phrase, (who, a, b, body) =>
            {
                if (int.TryParse(body, out int i) && i >= 0 && i < Phrases.Length)
                    Show(who, i);
            });

            Menus.Add(Menus.Spot.Main, 0, () => Text.Pick("On my way", "Tô indo"), () => Say(0));
            Menus.Add(Menus.Spot.Main, 1, () => Text.Pick("Police here!", "Polícia aqui!"), () => Say(1));
            Menus.Add(Menus.Spot.Main, 2, () => Text.Pick("Mark a spot", "Marcar ponto"), () => Team.SendPing(false));
            Menus.Add(Menus.Spot.Main, 4, () => Text.Pick("Notebook", "Caderno"), () => Menus.OpenNotebook(), () => Menus.HasNotebook);
            Menus.AddPage(Menus.Spot.Main, 5, () => Text.Pick("Together", "Juntos"), () => Menus.Page(Menus.Spot.Together, Text.Pick("Together", "Juntos")));
            Menus.AddPage(Menus.Spot.Main, 6, () => Text.Pick("Say", "Falar"), () => Menus.Page(Menus.Spot.Say, Text.Pick("Say", "Falar")));
            Menus.Add(Menus.Spot.Main, 7, () => Text.Pick("I need help!", "Preciso de ajuda!"), () => Team.SendPing(true));
            for (int i = 2; i < Phrases.Length; i++)
            {
                int n = i;
                Menus.Add(Menus.Spot.Say, i, () => Text.Pick(Phrases[n].en, Phrases[n].pt), () => Say(n));
            }
        }

        public static void Tick()
        {
            if (_on && Keys.WheelDown && !Wheel.IsOpen && !Panel.IsOpen && !Prompt.IsOpen && Wheel.PlayerIsFree)
                Wheel.Open(Menus.Page(Menus.Spot.Main, Text.Pick("Quick menu", "Menu rápido")), true);
        }

        private static void Say(int phrase)
        {
            if (Time.unscaledTime < _nextPhrase)
                return;
            _nextPhrase = Time.unscaledTime + Pause;
            Net.Send(Phrase, Net.LocalName, "", "", phrase.ToString());
            if (!Mod.Echo.Value)
                Show(Net.LocalName, phrase);
        }

        private static void Show(string who, int phrase)
        {
            string text = Text.Pick(Phrases[phrase].en, Phrases[phrase].pt);
            Feed.Speech(who, text, Team.HexOf(who));
        }
    }
}
