using System;
using System.Collections.Generic;
using System.Text.Json;
using Il2CppFishNet;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Money;
using Il2CppScheduleOne.PlayerScripts;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// Small bets between two players: who makes more deals or more cash today, or who gets to a place first, for the
    /// honor, some cash or a silly hat. This is what each player sees and does, the host's part is in Referee.
    /// </summary>
    public static class Challenges
    {
        private const string Key = "dare", Bet = "bet";
        private const int SideOrder = 20;
        private const int NotPaid = -1;
        private const float AskSeconds = 20f, NoAnswerSeconds = 60f;

        private static readonly int[] Stakes = { Dare.Honor, 50, 200, 1000, Dare.Hat };

        // The challenge this player asked for or is part of, and the numbers of today.
        private static Dare _dare;
        private static bool _running;
        private static float _giveUpAsking;
        private static int _deals, _theirDeals;
        private static float _cash, _theirCash;

        // Asked by somebody else and not started yet.
        private static Dare _question;
        private static string _finished;
        private static Dictionary<string, int> _wins = new Dictionary<string, int>();

        public static void Install()
        {
            DareMail.On(DareMail.Offer, OnOffer);
            DareMail.On(DareMail.Start, OnStart);
            DareMail.On(DareMail.Off, OnOff);
            DareMail.On(DareMail.Count, OnCount);
            DareMail.On(DareMail.End, OnEnd);
            DareMail.On(DareMail.Short, OnShort);
            DareMail.On(DareMail.Wins, (from, body) => _wins = DareMail.Read<Dictionary<string, int>>(body) ?? _wins);
            Give.CashArrived += OnPaid;
            Score.Sold += OnSold;
            Me.DayEnded += OnDayEnded;
            Referee.Install();
            Race.Install();
            SillyHats.Install();
            Menus.AddPage(Menus.Spot.Together, 2, () => Text.Pick("Challenge", "Desafio"), Page, () => Peers.Nearest() != null);
        }

        public static void Tick()
        {
            // The host always answers in time, unless challenges are switched off there.
            if (_dare != null && !_running && Time.unscaledTime > _giveUpAsking)
                Drop("silent");
            Race.Tick();
            SillyHats.Tick();
            Referee.Tick();
        }

        public static void Reset()
        {
            Clear();
            _question = null;
            _finished = null;
            _wins = new Dictionary<string, int>();
            Referee.Reset();
            SillyHats.Reset();
        }

        private static void Clear()
        {
            _dare = null;
            _running = false;
            Race.End();
            Note(null);
        }

        /// <summary>The line about the challenge under the player list.</summary>
        public static void Note(string text) => Side.Set(Key, SideOrder, text);

        public static bool IsValid(Dare d) =>
            d != null && !string.IsNullOrEmpty(d.Id) && !string.IsNullOrEmpty(d.From) && !string.IsNullOrEmpty(d.To) && d.From != d.To
            && Array.IndexOf(Stakes, d.Stake) >= 0 && (d.Kind == Dare.MostDeals || d.Kind == Dare.MostCash || (d.Kind == Dare.Race && Race.Knows(d.Goal)));

        private static float Wallet
        {
            get
            {
                MoneyManager money = NetworkSingleton<MoneyManager>.Instance;
                return money != null ? money.cashBalance : 0f;
            }
        }

        // ---- Menu ----

        private static Wheel.Page Page()
        {
            Player partner = Peers.Nearest();
            if (partner == null)
                return null;
            // While one is on, the page is about that one, even when somebody else is closer.
            string rival = _dare != null ? _dare.RivalOf(Net.LocalName) : partner.PlayerName;
            bool free = _dare == null;
            Wheel.Page page = new Wheel.Page(Title(rival))
                .Add(Text.Pick("Most deals today", "Mais entregas hoje"), () => StakePage(new Dare { Kind = Dare.MostDeals, To = rival }), free)
                .Add(Text.Pick("Most cash today", "Mais grana hoje"), () => StakePage(new Dare { Kind = Dare.MostCash, To = rival }), free)
                .Add(Text.Pick("Race to a spot", "Corrida até o ponto"), () => GoalPage(rival), free);
            // One place for whatever can be done about the challenge that is already on.
            if (_dare != null && !_running)
                page.Add(Text.Pick("Take it back", "Retirar"), () => Drop("mine"));
            else if (free && SillyHats.CanChoose)
                page.Add(Text.Pick("Choose the hat", "Escolher o chapéu"), SillyHats.Page);
            else
                page.Add(Text.Pick("Give up", "Desistir"), QuitPage, _running);
            // A hat won earlier can still be chosen while the next challenge is on, or it would be gone by the evening.
            if (!free && SillyHats.CanChoose)
                page.Add(Text.Pick("Choose the hat", "Escolher o chapéu"), SillyHats.Page);
            return page;
        }

        private static string Title(string rival)
        {
            string name = Ui.Safe(rival);
            string line = WinsOf(Net.LocalName, rival) + WinsOf(rival, Net.LocalName) == 0 ? Text.Pick("with ", "com ") + name : WinsLine(rival, name);
            return $"{Text.Pick("Challenge", "Desafio")}\n<size=65%>{line}</size>";
        }

        private static Wheel.Page GoalPage(string rival)
        {
            var page = new Wheel.Page(Text.Pick("Race to where?", "Corrida até onde?"));
            bool marked = Race.FindMarked(rival, out Vector3 spot);
            Add(page, rival, Race.Marked, spot, marked && Race.IsFar(spot));
            foreach (string id in Race.Places)
            {
                Vector3 where = Race.WhereIs(id);
                Add(page, rival, id, where, Race.IsFar(where));
            }
            return page;
        }

        private static void Add(Wheel.Page page, string rival, string id, Vector3 where, bool enabled) =>
            page.Add(Race.LabelOf(id), () => StakePage(new Dare { Kind = Dare.Race, To = rival, Goal = id, X = where.x, Y = where.y, Z = where.z }), enabled);

        private static Wheel.Page StakePage(Dare d)
        {
            var page = new Wheel.Page(Text.Pick("What's at stake?", "Valendo o quê?"));
            foreach (int stake in Stakes)
            {
                string label = stake == Dare.Honor ? Text.Pick("Just for honor", "Só pela honra") : stake == Dare.Hat ? Text.Pick("Silly hat", "Chapéu ridículo") : Text.Money(stake);
                page.Add(label, () => Propose(d, stake), stake <= Wallet);
            }
            return page;
        }

        private static Wheel.Page QuitPage() =>
            new Wheel.Page($"<size=75%>{Text.Pick("Giving up counts as losing", "Desistir conta como derrota")}</size>")
                .Add(Text.Pick("I give up", "Desisto"), GiveUp)
                .Add(Text.Pick("Keep going", "Continuar"), () => { });

        // ---- Asking ----

        private static void Propose(Dare d, int stake)
        {
            if (_dare != null || !Peers.IsHere(d.To) || !Peers.Check(d.To))
                return;
            if (!Peers.HostReady)
            {
                Feed.System(Text.Pick("The host needs the newest S1 Co-op Talk for this", "O host precisa do S1 Co-op Talk mais novo pra isso"));
                return;
            }
            d.Id = Guid.NewGuid().ToString("N").Substring(0, 12);
            d.From = Net.LocalName;
            d.Stake = stake;
            _dare = d;
            _running = false;
            _giveUpAsking = Time.unscaledTime + NoAnswerSeconds;
            Feed.System(Text.Pick($"You challenged {Ui.Name(d.To)}", $"Você desafiou {Ui.Name(d.To)}"));
            DareMail.TellHost(DareMail.Ask, JsonSerializer.Serialize(d));
        }

        // Before the answer: takes the question back.
        private static void Drop(string why)
        {
            Dare d = _dare;
            if (d == null || _running)
                return;
            Clear();
            _finished = d.Id;
            DareMail.TellHost(DareMail.Quit, d.Id + "|back");
            Feed.System(Reason(why, Ui.Name(d.To)));
        }

        private static void GiveUp()
        {
            if (_running)
                DareMail.TellHost(DareMail.Quit, _dare.Id + "|lost");
        }

        private static void OnOffer(string from, string body)
        {
            Dare d = DareMail.Read<Dare>(body);
            if (!IsValid(d) || d.To != Net.LocalName || d.Id == _finished)
                return;
            if (Me.InTrouble)
            {
                Answer(d, "trouble");
                return;
            }
            if (!CanPay(d))
                return;
            _question = d;
            Effects.Notice();
            Prompt.Ask(Key, Question(d), Text.Pick("you're on", "eu topo"), Text.Pick("not now", "agora não"), () =>
            {
                if (CanPay(d))
                    Answer(d, "yes");
            }, () => Answer(d, "no"), AskSeconds);
        }

        private static bool CanPay(Dare d)
        {
            if (d.Stake <= Wallet)
                return true;
            Feed.System(Text.Pick($"{Ui.Name(d.From)} challenged you for {Text.Money(d.Stake)}, but you don't have that much cash on you",
                $"{Ui.Name(d.From)} te desafiou valendo {Text.Money(d.Stake)}, mas você não tem isso em dinheiro vivo"));
            Answer(d, "poor");
            return false;
        }

        private static void Answer(Dare d, string word)
        {
            if (word != "yes")
                _question = null;
            DareMail.TellHost(DareMail.Reply, d.Id + "|" + word);
        }

        private static string Question(Dare d)
        {
            string name = Ui.Name(d.From);
            string what = d.Kind == Dare.MostDeals ? Text.Pick("most deals today", "mais entregas hoje")
                : d.Kind == Dare.MostCash ? Text.Pick("most cash today", "mais grana hoje")
                : Text.Pick($"race to {Race.NameOf(d.Goal)}", $"corrida até {Race.NameOf(d.Goal)}") + $" ({Race.Meters(Player.Local, new Vector3(d.X, d.Y, d.Z))})";
            string stake = d.Stake == Dare.Honor ? Text.Pick("just for honor", "só pela honra")
                : d.Stake == Dare.Hat ? Text.Pick("the loser wears a silly hat", "quem perder usa um chapéu ridículo")
                : Text.Pick($"for {Text.Money(d.Stake)}", $"valendo {Text.Money(d.Stake)}");
            return Text.Pick($"{name} challenges you: {what}, {stake}", $"{name} te desafia: {what}, {stake}");
        }

        // ---- While it is on ----

        private static void OnStart(string from, string body)
        {
            Dare d = DareMail.Read<Dare>(body);
            if (!IsValid(d) || (d.From != Net.LocalName && d.To != Net.LocalName) || d.Id == _finished || (_running && _dare.Id == d.Id))
                return;
            _dare = d;
            _running = true;
            _question = null;
            _deals = _theirDeals = 0;
            _cash = _theirCash = 0f;
            Effects.Chime();
            Feed.System(d.Kind == Dare.MostDeals ? Text.Pick("It's on: whoever makes more deals before bed wins", "Tá valendo: quem fizer mais entregas até dormir ganha")
                : d.Kind == Dare.MostCash ? Text.Pick("It's on: whoever makes more cash from deals before bed wins", "Tá valendo: quem fizer mais grana com entregas até dormir ganha")
                : Text.Pick("It's on: stand side by side to start the race", "Tá valendo: fiquem lado a lado pra largar"));
            if (d.Kind == Dare.Race)
                Race.Begin(d);
            else
                ShowNumbers();
        }

        private static void OnSold(float money)
        {
            if (!_running || _dare.Kind == Dare.Race)
                return;
            _deals++;
            _cash += money;
            ShowNumbers();
            SendNumbers(false);
        }

        private static void OnDayEnded()
        {
            if (_running && _dare.Kind != Dare.Race)
                SendNumbers(true);
            Referee.OnDayEnded();
            SillyHats.OnDayEnded();
        }

        // Last means that nothing more will come from this player today.
        private static void SendNumbers(bool last)
        {
            string body = $"{_dare.Id}|{_deals}|{DareMail.Number(_cash)}|{(last ? 1 : 0)}";
            DareMail.TellHost(DareMail.Count, body);
            if (InstanceFinder.IsServer)
                DareMail.Tell(_dare.RivalOf(Net.LocalName), DareMail.Count, body);
        }

        private static void OnCount(string from, string body)
        {
            string[] p = body.Split('|');
            if (p.Length != 4 || !int.TryParse(p[1], out int deals) || deals < 0 || !DareMail.TryNumber(p[2], out float cash))
                return;
            Referee.OnCount(from, p[0], deals, cash, p[3] == "1");
            if (!_running || _dare.Id != p[0] || from == Net.LocalName || from != _dare.RivalOf(Net.LocalName))
                return;
            _theirDeals = Math.Max(_theirDeals, deals);
            _theirCash = Math.Max(_theirCash, cash);
            ShowNumbers();
        }

        private static void ShowNumbers()
        {
            string rival = Ui.Name(_dare.RivalOf(Net.LocalName));
            Note(_dare.Kind == Dare.MostDeals ? Numbers(_dare.Kind, _deals, _theirDeals, rival) : Numbers(_dare.Kind, _cash, _theirCash, rival));
        }

        private static string Numbers(string kind, float mine, float theirs, string rival) => kind == Dare.MostDeals
            ? Text.Pick($"Deals: you {mine} × {theirs} {rival}", $"Entregas: você {mine} × {theirs} {rival}")
            : Text.Pick($"Cash: you {Text.Money(mine)} × {Text.Money(theirs)} {rival}", $"Grana: você {Text.Money(mine)} × {Text.Money(theirs)} {rival}");

        // ---- The end ----

        private static void OnOff(string from, string body)
        {
            string[] p = body.Split('|');
            if (p.Length != 2)
                return;
            _finished = p[0];
            if (_question != null && _question.Id == p[0])
            {
                string asker = Ui.Name(_question.From);
                _question = null;
                Prompt.Withdraw(Key);
                if (p[1] != "time")
                    Feed.System(Reason(p[1], asker));
                return;
            }
            if (_dare == null || _dare.Id != p[0])
                return;
            string rival = Ui.Name(_dare.RivalOf(Net.LocalName));
            Clear();
            // Both asked at the same moment: the other question is on the screen already.
            if (p[1] != "busy" || _question == null)
                Feed.System(Reason(p[1], rival));
        }

        private static string Reason(string why, string rival)
        {
            switch (why)
            {
                case "mine": return Text.Pick("Challenge taken back", "Desafio retirado");
                case "back": return Text.Pick($"{rival} took the challenge back", $"{rival} retirou o desafio");
                case "no": return Text.Pick($"{rival} isn't up for it right now", $"{rival} não topou o desafio");
                case "trouble": return Text.Pick($"{rival} can't right now", $"{rival} não pode agora");
                case "poor": return Text.Pick($"{rival} doesn't have that much cash right now", $"{rival} não tem essa grana em dinheiro vivo agora");
                case "busy": return Text.Pick("There's already a challenge going on", "Já tem um desafio rolando");
                case "left": return Text.Pick($"Challenge called off, {rival} left the game", $"Desafio cancelado, {rival} saiu do jogo");
                case "day": return Text.Pick("The day is over, challenge called off", "O dia acabou, desafio cancelado");
                case "late": return Text.Pick("Time's up, nobody wins the race", "Acabou o tempo, ninguém ganhou a corrida");
                default: return Text.Pick($"{rival} didn't answer the challenge", $"{rival} não respondeu ao desafio");
            }
        }

        private static void OnEnd(string from, string body)
        {
            Outcome o = DareMail.Read<Outcome>(body);
            if (o == null || o.Scores == null || o.Scores.Length != 2 || o.Wins == null || o.Wins.Length != 2)
                return;
            _finished = o.Id;
            if (!_running || _dare.Id != o.Id)
                return;
            Dare d = _dare;
            Clear();

            string me = Net.LocalName, name = d.RivalOf(me), rival = Ui.Name(name);
            int mine = d.From == me ? 0 : 1, theirs = 1 - mine;
            bool won = o.Winner == me, lost = o.Winner == name;
            _wins[WinsKey(me, name)] = o.Wins[mine];
            _wins[WinsKey(name, me)] = o.Wins[theirs];

            var lines = new List<string>
            {
                o.Quitter == me ? Text.Pick($"You gave up, {rival} wins", $"Você desistiu, {rival} ganhou")
                    : o.Quitter == name ? Text.Pick($"{rival} gave up, you win", $"{rival} desistiu, você ganhou")
                    : won ? Text.Pick("You won!", "Você ganhou!")
                    : lost ? Text.Pick($"{rival} won", $"{rival} ganhou")
                    : Text.Pick("It's a tie", "Empatou"),
            };
            if (d.Kind != Dare.Race)
                lines.Add(Numbers(d.Kind, o.Scores[mine], o.Scores[theirs], rival));
            else if (string.IsNullOrEmpty(o.Quitter) && (won || lost))
                lines.Add(Text.Pick("Time: ", "Tempo: ") + Race.Clock(o.Scores[won ? mine : theirs]));
            if (d.Stake > 0)
                lines.Add(won ? Text.Pick($"{rival} owes you {Text.Money(d.Stake)}", $"{rival} te paga {Text.Money(d.Stake)}")
                    : lost ? Text.Pick($"You pay {Text.Money(d.Stake)}", $"Você paga {Text.Money(d.Stake)}")
                    : Text.Pick("Nobody pays", "Ninguém paga"));
            else if (d.Stake == Dare.Hat && (won || lost))
                lines.Add(won ? Text.Pick($"You choose a hat for {rival}", $"Você vai escolher um chapéu pra {rival}")
                    : Text.Pick($"{rival} chooses a hat for you", $"{rival} vai escolher um chapéu pra você"));
            lines.Add(Text.Pick("Overall: ", "Placar geral: ") + WinsLine(name, rival));
            Feed.Speech(Text.Pick("Challenge", "Desafio"), string.Join("\n", lines), "#FFD966");
            if (won)
            {
                Effects.Fanfare();
                Effects.ConfettiFor(null);
            }
            else
            {
                Effects.Notice();
            }
            if (lost && d.Stake > 0)
                Pay(d, name);
        }

        // The loser's own PC pays, and never more than what is there.
        private static void Pay(Dare d, string winner)
        {
            int amount = Mathf.Clamp(Mathf.FloorToInt(Wallet), 0, d.Stake);
            if (amount > 0)
                Give.Cash(winner, amount, d.Id, Bet, paid =>
                {
                    // Also comes when this player leaves the game, and then there is nobody to tell.
                    if (paid || !Peers.IsHere(winner))
                        return;
                    DareMail.Tell(winner, DareMail.Short, d.Id + "|" + NotPaid);
                    Feed.System(Text.Pick("The bet wasn't paid", "A aposta não foi paga"));
                });
            if (amount == d.Stake)
                return;
            DareMail.Tell(winner, DareMail.Short, d.Id + "|" + amount);
            Feed.System(amount > 0 ? Text.Pick($"You only had {Text.Money(amount)} on you", $"Você só tinha {Text.Money(amount)} em dinheiro vivo")
                : Text.Pick("You have no cash on you, so you pay nothing", "Você tá sem dinheiro vivo, então não paga nada"));
        }

        private static void OnShort(string from, string body)
        {
            string[] p = body.Split('|');
            if (p.Length != 2 || !int.TryParse(p[1], out int amount))
                return;
            string name = Ui.Name(from);
            Feed.System(amount > 0 ? Text.Pick($"{name} only had {Text.Money(amount)}", $"{name} só tinha {Text.Money(amount)}")
                : amount == 0 ? Text.Pick($"{name} has no cash, so you get nothing this time", $"{name} tá sem dinheiro vivo, dessa vez fica por isso mesmo")
                : Text.Pick($"{name} couldn't pay the bet", $"{name} não conseguiu pagar a aposta"));
        }

        private static void OnPaid(string from, float amount, string id, string reason)
        {
            if (reason == Bet)
                Feed.Alert(Text.Pick($"{Ui.Name(from)} paid you {Text.Money(amount)}", $"{Ui.Name(from)} te pagou {Text.Money(amount)}"));
        }

        // ---- Who won how often ----

        public static string WinsKey(string winner, string loser) => DareMail.CodeOf(winner) + ">" + DareMail.CodeOf(loser);

        private static int WinsOf(string winner, string loser) => _wins.TryGetValue(WinsKey(winner, loser), out int n) ? n : 0;

        private static string WinsLine(string rival, string shown) =>
            Text.Pick("you", "você") + $" {WinsOf(Net.LocalName, rival)} × {WinsOf(rival, Net.LocalName)} {shown}";
    }
}
