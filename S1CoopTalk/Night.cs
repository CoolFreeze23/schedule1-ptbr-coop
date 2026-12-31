using System;
using System.Collections.Generic;
using System.Globalization;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Economy;
using Il2CppScheduleOne.GameTime;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.Quests;
using Il2CppScheduleOne.UI;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// "Shall we sleep?": what the night costs, the question to the others, and who is still missing in bed. The answer
    /// goes to everybody, so all PCs agree on who is coming.
    /// </summary>
    public static class Night
    {
        private const string AskMail = "night.ask", AnswerMail = "night.answer", OffMail = "night.off", Question = "night", SideNote = "night", Page = "Night";
        private const string Yes = "y", FiveMinutes = "5", AfterDeal = "d", DealDone = "t", No = "n", Silence = "0";
        private const float TickSeconds = 0.5f, CostSeconds = 1f, ScanSeconds = 5f, QuestionSeconds = 30f, SecondQuestionSeconds = 12f;
        private const float MailSeconds = 60f, AnswerSeconds = 90f, PlanSeconds = 600f, FiveMinutesSeconds = 300f, AfterDealSeconds = 3f, SameMoment = 10f;
        private const int BedFrom = 1800, BedUntil = 400, DayMinutes = 1440, DealsShown = 3, SideOrder = 35, MaxCount = 999;

        /// <summary>What is lost or stands still when everybody sleeps now.</summary>
        private sealed class Cost
        {
            public readonly List<Deal> Deals = new List<Deal>();
            public List<string> Unpaid = new List<string>();
            public int Mixers, Racks, Dry, DryAlready;

            public bool Nothing => Deals.Count + Unpaid.Count + Mixers + Racks + Dry == 0;
        }

        private sealed class Deal
        {
            public string Key, Customer;
            public Sprite Icon;
            public float Payment;
            public int Minutes;
        }

        private sealed class Plan
        {
            public string Id, By;
            public float At;
            public readonly HashSet<string> Coming = new HashSet<string>();

            /// <summary>Asked and silent so far. Only the PC that asked knows.</summary>
            public readonly HashSet<string> Open = new HashSet<string>();

            /// <summary>Who wants to come later, and when their time is up. A deal has no time.</summary>
            public readonly Dictionary<string, float> Later = new Dictionary<string, float>();

            public bool Agreed => Coming.Count > 1 && Coming.Contains(Net.LocalName);
        }

        private static Plan _plan;
        private static Cost _cost = new Cost();
        private static string _calledOff = "";
        private static float _nextTick, _nextCost, _againAt = -1f, _dealAt = -1f;
        private static bool _choosing, _afterDeal, _complained;

        public static void Install()
        {
            Menus.Add(Menus.Spot.Together, 7, () => Text.Pick("Shall we sleep?", "Bora dormir?"), OpenPage, () => Peers.Others().Count > 0);
            Mail.On(AskMail, OnAsk);
            Mail.On(AnswerMail, OnAnswer);
            Mail.On(OffMail, OnOff);
            Repairs.Patch(typeof(Customer), nameof(Customer.ProcessHandover), typeof(Night), prefix: nameof(OnHandover));
            Repairs.Patch(typeof(SleepMenu), nameof(SleepMenu.OnMenuClosed), typeof(Night), postfix: nameof(OnLeftBed));
            Away.Install();
        }

        public static void Reset()
        {
            Drop();
            _calledOff = "";
            Away.Reset();
        }

        private static void Drop()
        {
            _plan = null;
            _againAt = _dealAt = -1f;
            _choosing = _afterDeal = false;
            Prompt.Withdraw(Question);
            Side.Remove(SideNote);
        }

        public static bool Asleep => NetworkSingleton<SleepController>.InstanceExists && NetworkSingleton<SleepController>.Instance.IsSleepInProgress;

        /// <summary>The hours in which the game lets somebody go to bed.</summary>
        public static bool BedTime
        {
            get
            {
                if (!NetworkSingleton<TimeManager>.InstanceExists)
                    return false;
                int time = NetworkSingleton<TimeManager>.Instance.CurrentTime;
                return time >= BedFrom || time <= BedUntil;
            }
        }

        // In the game somebody who pressed sleep and got up again still counts as ready, and the night starts on its own
        // as soon as the partner lies down.
        private static void OnLeftBed()
        {
            try
            {
                Player me = Player.Local;
                if (me != null && me.IsReadyToSleep && !Away.IsOn && !Asleep)
                    me.SetReadyToSleep(false);
            }
            catch (Exception e)
            {
                Sync.Note("Leaving the bed: " + e.Message);
            }
        }

        private static void OnHandover(Contract contract, bool handoverByPlayer)
        {
            if (handoverByPlayer && contract != null && _afterDeal)
                _dealAt = Time.unscaledTime;
        }

        // ---- The page ----

        private static void OpenPage()
        {
            _nextCost = 0f;
            JobScan.Hurry();
            Panel.Open(new List<Panel.Tab>
            {
                new Panel.Tab { Name = Page, Title = () => Text.Pick("Shall we sleep?", "Bora dormir?"), Rows = Rows, Note = Note },
            });
        }

        private static string Note()
        {
            if (!BedTime)
                return Text.Pick("Beds work from 6 PM to 4 AM", "Só dá pra dormir das 18h às 4h");
            if (JobScan.DoneAt < 0f)
                return Text.Pick("Taking a look…", "Dando uma olhada…");
            return _cost.Nothing ? Text.Pick("Nothing gets lost tonight", "Nada se perde essa noite") : Text.Pick("If we sleep now:", "Se a gente dormir agora:");
        }

        private static List<Panel.Row> Rows()
        {
            var rows = new List<Panel.Row>();
            try
            {
                if (Time.unscaledTime >= _nextCost)
                {
                    _nextCost = Time.unscaledTime + CostSeconds;
                    _cost = CostNow();
                }
                if (BedTime)
                    rows.AddRange(CostRows(_cost));
                AddActions(rows);
            }
            catch (Exception e)
            {
                // The page must not stop the rest of the mod.
                if (!_complained)
                    Mod.Log.Warning("Sleep page: " + e.Message);
                _complained = true;
            }
            return rows;
        }

        private static void AddActions(List<Panel.Row> rows)
        {
            Plan plan = _plan;
            bool mine = plan != null && plan.By == Net.LocalName;
            List<string> awake = Missing(false);
            if (plan != null && plan.Agreed)
                rows.Add(new Panel.Row { Heading = true, Key = "state", Text = Text.Pick("It's a deal. Still missing in bed: ", "Combinado. Falta na cama: ") + Names(Missing(true)) });
            else if (mine && plan.Open.Count > 0)
                rows.Add(new Panel.Row { Heading = true, Key = "state", Text = Text.Pick("Waiting for an answer from ", "Esperando a resposta de ") + Names(plan.Open) });
            else if (plan != null && !mine && BedTime)
                rows.Add(new Panel.Row
                {
                    Key = "yes", Text = Text.Pick("I'm coming", "Tô indo"), Detail = Text.Pick($"{Ui.Safe(plan.By)} asked", $"{Ui.Safe(plan.By)} chamou"),
                    Confirm = () => { Panel.Close(); Prompt.Withdraw(Question); Say(Yes); }, ConfirmLabel = Text.Pick("okay", "bora"),
                });
            else if (BedTime && awake.Count > 0)
                rows.Add(new Panel.Row
                {
                    Key = "ask", Text = awake.Count == 1 ? Text.Pick("Call ", "Chamar ") + Ui.Name(awake[0]) : Text.Pick("Call everybody", "Chamar todo mundo"),
                    Confirm = Ask, ConfirmLabel = Text.Pick("call", "chamar"),
                });
            else if (BedTime)
                rows.Add(new Panel.Row { Heading = true, Key = "state", Text = Text.Pick("Only you are missing in bed", "Só falta você na cama") });

            if (Away.Works)
                rows.Add(new Panel.Row
                {
                    Key = "away", Text = Text.Pick("Be right back", "Volto já"),
                    Detail = Text.Pick("You can sleep without me. Any button brings me back", "Pode dormir sem mim. Qualquer botão me traz de volta"),
                    Confirm = () => { Panel.Close(); Away.Start(); }, ConfirmLabel = Text.Pick("turn on", "ligar"),
                });
            if (BedTime || plan != null)
                rows.Add(new Panel.Row
                {
                    Key = "later", Text = Text.Pick("Leave it for later", "Deixa pra depois"),
                    Confirm = () => { Panel.Close(); if (_plan != null && (_plan.Agreed || _plan.By == Net.LocalName)) CallOff(); }, ConfirmLabel = "ok",
                });
        }

        private static List<Panel.Row> CostRows(Cost cost)
        {
            var rows = new List<Panel.Row>();
            for (int i = 0; i < cost.Deals.Count && i < DealsShown; i++)
            {
                Deal d = cost.Deals[i];
                string owner = Claims.OwnerOf(d.Key), time = Hours(d.Minutes);
                var row = new Panel.Row
                {
                    Heading = true, Key = d.Key, Icon = d.Icon, Right = Text.Money(d.Payment),
                    Text = Text.Pick($"Deal with {Ui.Safe(d.Customer)}, ends in {time}", $"Entrega pra {Ui.Safe(d.Customer)}, acaba em {time}"),
                };
                if (owner.Length > 0)
                {
                    row.Dot = Team.ColorOf(owner);
                    row.DotLetter = Team.LetterOf(owner);
                }
                rows.Add(row);
            }
            int more = cost.Deals.Count - DealsShown;
            if (more > 0)
                rows.Add(Line("deals", null, Count(more, "1 more deal ends", $"{more} more deals end", "mais 1 entrega acaba", $"mais {more} entregas acabam")));
            var empty = new List<string>();
            if (cost.Mixers > 0)
                empty.Add(Count(cost.Mixers, "1 mixing station", $"{cost.Mixers} mixing stations", "1 estação de mistura", $"{cost.Mixers} estações de mistura"));
            if (cost.Racks > 0)
                empty.Add(Count(cost.Racks, "1 drying rack", $"{cost.Racks} drying racks", "1 varal", $"{cost.Racks} varais"));
            if (empty.Count > 0)
                rows.Add(Line("empty", cost.Mixers > 0 ? "mixingstation" : "dryingrack", Text.Pick("Empty all night: ", "Sem nada a noite toda: ") + string.Join(", ", empty)));
            if (cost.Unpaid.Count > 0)
            {
                Panel.Row row = Line("wages", "cash", Count(cost.Unpaid.Count, $"{Ui.Safe(cost.Unpaid[0])} has no wage for tomorrow", $"{cost.Unpaid.Count} employees have no wage for tomorrow",
                    $"{Ui.Safe(cost.Unpaid[0])} tá sem salário pra amanhã", $"{cost.Unpaid.Count} funcionários sem salário pra amanhã"));
                if (cost.Unpaid.Count > 1)
                    row.Detail = Ui.Safe(string.Join(", ", cost.Unpaid));
                rows.Add(row);
            }
            if (cost.Dry > 0)
            {
                Panel.Row row = Line("dry", "wateringcan", Count(cost.Dry, "1 plant will be dry by morning", $"{cost.Dry} plants will be dry by morning", "1 planta vai amanhecer seca", $"{cost.Dry} plantas vão amanhecer secas"));
                if (cost.DryAlready > 0)
                    row.Detail = Count(cost.DryAlready, "1 is dry already and won't grow tonight", $"{cost.DryAlready} are dry already and won't grow tonight",
                        "1 já tá seca e não cresce de noite", $"{cost.DryAlready} já tão secas e não crescem de noite");
                rows.Add(row);
            }
            return rows;
        }

        private static Panel.Row Line(string key, string icon, string text) => new Panel.Row { Heading = true, Key = key, Icon = icon != null ? Bag.IconOf(icon) : null, Text = text };

        private static string Count(int n, string one, string many, string um, string varios) => n == 1 ? Text.Pick(one, um) : Text.Pick(many, varios);

        private static string Hours(int minutes) => minutes < 60 ? $"{Mathf.Max(0, minutes)} min" : $"{minutes / 60} h" + (minutes % 60 > 0 ? $" {minutes % 60} min" : "");

        // ---- What the night costs ----

        private static Cost CostNow()
        {
            var cost = new Cost { Mixers = JobScan.EmptyMixers, Racks = JobScan.EmptyRacks, Unpaid = JobScan.Unpaid };
            if (!NetworkSingleton<TimeManager>.InstanceExists)
                return cost;
            int now = TimeManager.GetMinSumFrom24HourTime(NetworkSingleton<TimeManager>.Instance.CurrentTime);
            int wake = TimeManager.GetMinSumFrom24HourTime(SleepController.WakeTime);
            int left = (wake - now + DayMinutes) % DayMinutes;
            foreach (Contract c in PlayerDeals())
            {
                int minutes = c.GetMinsUntilExpiry();
                if (!c.Expires || minutes > left)
                    continue;
                Customer customer = c.Customer != null ? c.Customer.GetComponent<Customer>() : null;
                bool known = customer != null && customer.NPC != null;
                cost.Deals.Add(new Deal
                {
                    Key = "d:" + c.GUID.ToString(), Customer = known ? customer.NPC.FirstName : "?", Icon = known ? customer.NPC.MugshotSprite : null,
                    Payment = c.Payment, Minutes = minutes,
                });
            }
            cost.Deals.Sort((a, b) => a.Minutes.CompareTo(b.Minutes));

            // The game moves plants on by the difference between the two times of day, whichever comes first.
            int drained = Mathf.Abs(wake - now);
            foreach (float minutes in JobScan.DryIn)
            {
                if (minutes <= drained)
                    cost.Dry++;
                if (minutes <= 0f)
                    cost.DryAlready++;
            }
            return cost;
        }

        private static List<Contract> PlayerDeals()
        {
            var deals = new List<Contract>();
            Il2CppSystem.Collections.Generic.List<Contract> all = Contract.Contracts;
            for (int i = 0; all != null && i < all.Count; i++)
                if (all[i] != null && all[i].State == EQuestState.Active && all[i].Dealer == null)
                    deals.Add(all[i]);
            return deals;
        }

        // The numbers travel, so whoever is asked reads them in their own language.
        private static string Numbers(Cost cost)
        {
            float money = 0f;
            foreach (Deal d in cost.Deals)
                money += d.Payment;
            return string.Join("|", cost.Deals.Count, Mathf.RoundToInt(money).ToString(CultureInfo.InvariantCulture), cost.Dry, cost.Unpaid.Count, cost.Mixers + cost.Racks);
        }

        private static string Summary(int deals, int money, int dry, int unpaid, int empty)
        {
            var parts = new List<string>();
            if (deals > 0)
                parts.Add(Count(deals, "1 deal ends", $"{deals} deals end", "1 entrega acaba", $"{deals} entregas acabam") + $" ({Text.Money(money)})");
            if (dry > 0)
                parts.Add(Count(dry, "1 dry plant", $"{dry} dry plants", "1 planta seca", $"{dry} plantas secas"));
            if (unpaid > 0)
                parts.Add(Text.Pick($"{unpaid} unpaid", $"{unpaid} sem salário"));
            if (empty > 0)
                parts.Add(Count(empty, "1 empty station", $"{empty} empty stations", "1 estação vazia", $"{empty} estações vazias"));
            return parts.Count > 0 ? string.Join(" · ", parts) : Text.Pick("Nothing gets lost tonight", "Nada se perde essa noite");
        }

        // ---- Asking ----

        private static void Ask()
        {
            Panel.Close();
            var plan = new Plan { Id = Guid.NewGuid().ToString("N").Substring(0, 8), By = Net.LocalName, At = Time.unscaledTime };
            plan.Coming.Add(plan.By);
            foreach (string name in Missing(false))
                if (Peers.Check(name))
                    plan.Open.Add(name);
            if (plan.Open.Count == 0)
                return;
            Drop();
            _plan = plan;
            foreach (string name in plan.Open)
            {
                string who = name;
                Mail.Send(who, AskMail, plan.Id + "|" + Numbers(_cost), null, () => Heard(who, plan.Id, Silence), MailSeconds);
            }
            Feed.System(Text.Pick("You called ", "Você chamou ") + Names(plan.Open));
        }

        private static void OnAsk(string from, string body)
        {
            string[] f = body.Split('|');
            var n = new int[5];
            for (int i = 0; i < n.Length; i++)
                if (f.Length != n.Length + 1 || !int.TryParse(f[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i]) || n[i] < 0 || (i != 1 && n[i] > MaxCount))
                    return;
            string id = f[0];
            if (Asleep || id == _calledOff || (_plan != null && _plan.Id == id) || Player.Local == null)
                return;

            // Two asked at the same moment: the question with the smaller number stays, on every PC.
            Plan old = _plan;
            bool mine = old != null && old.By == Net.LocalName;
            bool both = old != null && old.By != from && (!mine || old.Open.Contains(from)) && Time.unscaledTime - old.At < SameMoment;
            if (both && string.CompareOrdinal(old.Id, id) < 0)
                return;
            bool coming = Player.Local.IsReadyToSleep || (both && mine) || (old != null && old.Agreed);
            Drop();
            _plan = new Plan { Id = id, By = from, At = Time.unscaledTime };
            _plan.Coming.Add(from);
            if (coming)
                Say(Yes);
            else
                ShowQuestion(Text.Pick("shall we sleep?", "bora dormir?"), Summary(n[0], n[1], n[2], n[3], n[4]));
        }

        private static void ShowQuestion(string text, string small = "")
        {
            Prompt.Ask(Question, $"{Ui.Name(_plan.By)}: {text}" + (small.Length > 0 ? $"\n<size=80%>{Ui.Hex(Ui.Muted, small)}</size>" : ""),
                Text.Pick("I'm coming", "tô indo"), Text.Pick("something else", "outra resposta"), () => Say(Yes), OtherAnswers, QuestionSeconds);
        }

        // Holding the button brings all answers. It is still down here, so pointing and letting go picks one.
        private static void OtherAnswers()
        {
            if (!Keys.WheelHeld)
                Say(Silence);
            else if (Wheel.PlayerIsFree)
            {
                _choosing = true;
                Wheel.Open(new Wheel.Page(Text.Pick("Shall we sleep?", "Bora dormir?"))
                    .Add(Text.Pick("I'm coming", "Tô indo"), () => Say(Yes))
                    .Add(Text.Pick("5 more minutes", "Mais 5 minutos"), () => Say(FiveMinutes))
                    .Add(Text.Pick("After this deal", "Depois dessa entrega"), () => Say(AfterDeal), PlayerDeals().Count > 0)
                    .Add(Text.Pick("Not now", "Agora não"), () => Say(No)), true);
            }
            else
                // At a station or on the phone there is no room for the wheel.
                Prompt.Ask(Question, $"{Ui.Name(_plan.By)}: {Text.Pick("in 5 minutes then?", "daqui a 5 minutos, então?")}", Text.Pick("5 more minutes", "mais 5 minutos"), Text.Pick("not now", "agora não"),
                    () => Say(FiveMinutes), () => Say(Keys.WheelHeld ? No : Silence), SecondQuestionSeconds);
        }

        private static void Say(string answer)
        {
            Plan plan = _plan;
            _choosing = _afterDeal = false;
            _againAt = _dealAt = -1f;
            if (plan == null || plan.By == Net.LocalName)
                return;
            if (answer == Yes)
                plan.Coming.Add(Net.LocalName);
            else if (answer == FiveMinutes)
                _againAt = Time.unscaledTime + FiveMinutesSeconds;
            else if (answer == AfterDeal)
                _afterDeal = true;
            else if (answer == No)
                _plan = null;
            Tell(plan, answer);
        }

        // Everybody has to know who is coming. The rest only matters to the one who asked.
        private static void Tell(Plan plan, string answer)
        {
            plan.At = Time.unscaledTime;
            foreach (Player p in Peers.Others())
                if ((answer == Yes || p.PlayerName == plan.By) && Peers.Ready(p.PlayerName))
                    Mail.Send(p.PlayerName, AnswerMail, plan.Id + "|" + answer, null, null, MailSeconds);
        }

        private static void OnAnswer(string from, string body)
        {
            string[] f = body.Split('|');
            if (f.Length == 2)
                Heard(from, f[0], f[1]);
        }

        private static void Heard(string from, string id, string answer)
        {
            // Whoever said yes is coming. Anything else from them now is an older answer that took longer.
            Plan plan = _plan;
            if (plan == null || plan.Id != id || plan.Coming.Contains(from) || (answer == Silence && !plan.Open.Contains(from)))
                return;
            plan.Open.Remove(from);
            plan.Later.Remove(from);
            plan.At = Time.unscaledTime;
            if (!Peers.IsHere(from))
                return;
            string who = Ui.Name(from);
            switch (answer)
            {
                case Yes:
                    plan.Coming.Add(from);
                    if (plan.Agreed)
                        Feed.Alert(Text.Pick($"{who} is on the way to bed", $"{who} tá indo pra cama"));
                    break;
                case FiveMinutes:
                    plan.Later[from] = Time.unscaledTime + FiveMinutesSeconds;
                    Feed.System(Text.Pick($"{who}: 5 more minutes", $"{who}: mais 5 minutos"));
                    break;
                case AfterDeal:
                    plan.Later[from] = float.MaxValue;
                    Feed.System(Text.Pick($"{who}: after this deal", $"{who}: depois dessa entrega"));
                    break;
                case DealDone:
                    Feed.System(Text.Pick($"{who} is done with the deal", $"{who} terminou a entrega"));
                    break;
                case No:
                    Feed.System(Text.Pick($"{who}: not now", $"{who}: agora não"));
                    break;
                case Silence:
                    Feed.System(Text.Pick($"No answer from {who}", $"{who} não respondeu"));
                    break;
            }
        }

        private static void CallOff()
        {
            foreach (Player p in Peers.Others())
                if (Peers.Ready(p.PlayerName))
                    Mail.Send(p.PlayerName, OffMail, _plan.Id, null, null, MailSeconds);
            Drop();
        }

        private static void OnOff(string from, string id)
        {
            _calledOff = id;
            if (_plan == null || _plan.Id != id)
                return;
            Drop();
            Feed.System(Text.Pick($"{Ui.Name(from)} wants to sleep later", $"{Ui.Name(from)} deixou pra dormir depois"));
        }

        // ---- Running ----

        public static void Tick()
        {
            Away.Tick();
            if (Panel.IsOpen && Panel.OpenTab == Page)
                JobScan.Keep(ScanSeconds);
            if (Time.unscaledTime < _nextTick)
                return;
            _nextTick = Time.unscaledTime + TickSeconds;
            if (_plan == null)
                return;
            if (Asleep || !Peers.IsHere(_plan.By))
            {
                Drop();
                return;
            }
            WatchPlan(_plan);
            RemindMe();
            ShowMissing();
        }

        private static void WatchPlan(Plan plan)
        {
            float now = Time.unscaledTime;
            plan.Coming.RemoveWhere(name => !Peers.IsHere(name));
            plan.Open.RemoveWhere(name => !Peers.IsHere(name));
            if (plan.Open.Count > 0 && now - plan.At > AnswerSeconds)
                foreach (string name in new List<string>(plan.Open))
                    Heard(name, plan.Id, Silence);
            foreach (string name in new List<string>(plan.Later.Keys))
                if (!Peers.IsHere(name))
                    plan.Later.Remove(name);
                else if (now > plan.Later[name])
                {
                    plan.Later.Remove(name);
                    plan.At = now;
                    Feed.System(Text.Pick($"The 5 minutes of {Ui.Name(name)} are over", $"Acabaram os 5 minutos de {Ui.Name(name)}"));
                }
            if (plan.Later.Count == 0 && _againAt < 0f && !_afterDeal && now - plan.At > PlanSeconds)
                Drop();
        }

        // Whoever wanted to come later is asked again when it is time.
        private static void RemindMe()
        {
            float now = Time.unscaledTime;
            if (_plan == null || Player.Local == null)
                return;
            if (Player.Local.IsReadyToSleep && !_plan.Coming.Contains(Net.LocalName))
            {
                // Lying down says it all.
                Prompt.Withdraw(Question);
                Say(Yes);
            }
            else if (_choosing && !Wheel.IsOpen)
                Say(Silence);
            else if (_againAt >= 0f && now >= _againAt)
            {
                _againAt = -1f;
                _plan.At = now;
                ShowQuestion(Text.Pick("5 minutes are over, shall we sleep?", "já deu 5 minutos, bora dormir?"));
            }
            else if (_afterDeal && (_dealAt >= 0f ? now - _dealAt > AfterDealSeconds : PlayerDeals().Count == 0))
            {
                bool done = _dealAt >= 0f;
                _afterDeal = false;
                _dealAt = -1f;
                if (done)
                    Tell(_plan, DealDone);
                ShowQuestion(done ? Text.Pick("the deal is done, shall we sleep?", "entrega feita, bora dormir?") : Text.Pick("shall we sleep now?", "bora dormir agora?"));
            }
        }

        private static void ShowMissing()
        {
            List<string> missing = _plan != null && _plan.Agreed ? Missing(true) : null;
            if (missing == null || missing.Count == 0)
                Side.Remove(SideNote);
            else
                Side.Set(SideNote, SideOrder, Text.Pick("Off to bed, still missing: ", "Bora dormir: falta ") + Names(missing));
        }

        /// <summary>Who is not in bed. Players who will be right back do not hold anybody up.</summary>
        private static List<string> Missing(bool withMe)
        {
            var names = new List<string>();
            if (Player.PlayerList != null)
                foreach (Player p in Player.PlayerList)
                    if (p != null && !p.IsReadyToSleep && (p.IsLocalPlayer ? withMe && !Away.IsOn : !Away.IsAway(p.PlayerName)))
                        names.Add(p.PlayerName);
            return names;
        }

        private static string Names(ICollection<string> names)
        {
            var line = new System.Text.StringBuilder();
            int i = 0;
            foreach (string name in names)
            {
                if (i > 0)
                    line.Append(i == names.Count - 1 ? Text.Pick(" and ", " e ") : ", ");
                line.Append(name == Net.LocalName ? Text.Pick("you", "você") : Ui.Name(name));
                i++;
            }
            return line.ToString();
        }
    }
}
