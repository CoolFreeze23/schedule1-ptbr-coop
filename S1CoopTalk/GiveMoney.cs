using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Money;
using Il2CppScheduleOne.PlayerScripts;

namespace S1CoopTalk
{
    /// <summary>The cash half: the wheel page, the chat command and payments from other features.</summary>
    public static partial class Give
    {
        private static readonly int[] Amounts = { 50, 100, 500, 1000 };
        private static readonly Regex Grouped = new Regex(@"^\d{1,3}([.,]\d{3})+$", RegexOptions.Compiled);
        private static readonly Dictionary<string, Action<bool>> _paying = new Dictionary<string, Action<bool>>();
        private static string _cashTo = "";

        /// <summary>Raised after cash from another player was added: (from, amount, id, reason).</summary>
        public static event Action<string, float, string, string> CashArrived;

        private static void InstallMoney() =>
            Menus.AddPage(Menus.Spot.Give, 3, () => Text.Pick("Give cash", "Dar grana"), () => MoneyPage(Peers.Find(_cashTo)), () => _cashTo.Length > 0 && Pocket > 0);

        /// <summary>
        /// Moves cash from this player to another one. A payment with a reason happens once per id, also after the game was
        /// loaded again. Done runs once and says whether they have it; when not, the cash is back with this player.
        /// </summary>
        public static void Cash(string to, float amount, string id, string reason, Action<bool> done = null)
        {
            int whole = (int)Math.Round(amount);
            string key = string.IsNullOrEmpty(reason) ? "" : id;
            if (key.Length > 0 && _paying.ContainsKey(key))
            {
                _paying[key] += done;
                return;
            }
            Player target = Peers.Find(to);
            if (target == null || !CanSend(to, false) || !Ledger.TakeCash(whole))
            {
                Parts.Raise(done, false);
                return;
            }
            if (key.Length > 0)
                _paying[key] = done;
            Ledger.Send(new Ledger.Parcel
            {
                Id = Ledger.NewId(), From = Net.LocalName, Source = Player.Local.PlayerCode, Target = target.PlayerCode, Amount = whole,
                Reason = reason ?? "", Key = id ?? "",
            }, took =>
            {
                Action<bool> all = done;
                if (key.Length > 0)
                    _paying.Remove(key, out all);
                Parts.Raise(all, took > 0);
            });
        }

        private static void OnCashArrived(Ledger.Parcel p, int amount)
        {
            string money = Text.Money(amount);
            if (p.IsBack)
            {
                Feed.System(Text.Pick($"{money} came back to you", $"{money} voltou pra você"));
                return;
            }
            // Whoever asked for the payment says what it was for.
            if (p.Reason.Length == 0 || CashArrived == null)
                Feed.Alert(string.Format(Text.Ui("cash_got"), Ui.Name(p.From), money));
            Parts.Raise(CashArrived, p.From, (float)amount, p.Key, p.Reason);
        }

        // ---- The page ----

        private static int Pocket => (int)(NetworkSingleton<MoneyManager>.Instance?.cashBalance ?? 0f);

        private static Wheel.Page MoneyPage(Player to)
        {
            if (to == null)
                return null;
            string name = to.PlayerName;
            int have = Pocket;
            var page = new Wheel.Page(Text.Pick("Cash for ", "Grana pra ") + Ui.Safe(name));
            foreach (int a in Amounts)
                page.Add(Text.Money(a), () => Hand(name, a), have >= a);
            page.Add(Labeled(Text.Pick("Half", "Metade"), have / 2, have > 1), () => Hand(name, have / 2), have > 1);
            page.Add(Labeled(Text.Pick("All", "Tudo"), have, have > 0), () => Hand(name, have), have > 0);
            page.Add(Text.Pick("Other amount", "Outro valor"), () => AskAmount(name), have > 0);
            return page;
        }

        private static string Labeled(string label, int cash, bool show) => show ? $"{label} ({Text.Money(cash)})" : label;

        private static void AskAmount(string name)
        {
            bool open = Write.Ask(Text.Pick("How much?", "Quanto?"), "", 12, typed =>
            {
                if (TryAmount(typed, out int amount))
                    Hand(name, amount);
                else if (typed.Trim().Length > 0)
                    Feed.System(Text.Pick("That's not an amount", "Isso não é um valor"));
            });
            if (!open)
                Feed.System(Text.Ui("cash_usage"));
        }

        private static void Hand(string to, int amount)
        {
            if (!CanSend(to, true))
                return;
            if (Pocket < amount)
            {
                Feed.System(Text.Ui("cash_short"));
                return;
            }
            Cash(to, amount, Ledger.NewId(), "", ok =>
            {
                if (ok)
                    Feed.System(string.Format(Text.Ui("cash_sent"), Ui.Name(to), Text.Money(amount)));
            });
        }

        // ---- The command ----

        /// <summary>"500", "1.500", "1,500" and "R$ 1.500" all mean what they look like. Cents are left out.</summary>
        private static bool TryAmount(string typed, out int amount)
        {
            string t = (typed ?? "").Replace("R$", "").Replace("$", "").Replace(" ", "");
            t = Grouped.IsMatch(t) ? t.Replace(".", "").Replace(",", "") : t.Replace(',', '.');
            bool ok = float.TryParse(t, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out float value) && value >= 1f && value <= 1e9f;
            amount = ok ? (int)value : 0;
            return ok;
        }

        // "/grana 500" gives to the nearest player; "/grana Name 500" picks one.
        public static void CashCommand(string[] words)
        {
            int amount = 0;
            var name = new List<string>();
            foreach (string w in words)
                if (TryAmount(w, out int parsed))
                    amount = parsed;
                else if (!w.StartsWith("/") && w != "R$" && w != "$")
                    name.Add(w);

            Player to = FindPlayer(string.Join(" ", name));
            if (amount <= 0 || to == null)
                Feed.System(Text.Ui(to == null ? "cash_nobody" : "cash_usage"));
            else
                Hand(to.PlayerName, amount);
        }

        private static Player FindPlayer(string name)
        {
            if (name.Length == 0)
                return Peers.Nearest();
            foreach (Player p in Peers.Others())
                if (p.PlayerName.StartsWith(name, StringComparison.OrdinalIgnoreCase))
                    return p;
            return null;
        }

        // Copies before 1.3 give the cash back to the sender after 15 seconds without an answer, even when only the answer
        // got lost. Not taking it and not answering is the one way nobody ends up with it twice.
        public static void ReceiveCash(string from, string to, string id, string amountText)
        {
            if (to == Net.LocalName)
                Feed.System(Text.Pick($"{Ui.Name(from)} needs the newest S1 Co-op Talk to give you cash", $"{Ui.Name(from)} precisa do S1 Co-op Talk mais novo pra te dar grana"));
        }
    }
}
