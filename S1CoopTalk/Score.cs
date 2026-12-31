using System;
using System.Collections.Generic;
using System.Globalization;
using Il2CppFishNet;
using Il2CppScheduleOne.Economy;
using Il2CppScheduleOne.NPCs;

namespace S1CoopTalk
{
    /// <summary>What each player sold today, with everything the customers paid, shown when the day ends.</summary>
    public static class Score
    {
        private const string Totals = "h0";
        private const float MostMoney = 1e9f;

        private sealed class Tally
        {
            public int Sales;
            public float Money;
        }

        private static readonly Dictionary<string, Tally> Today = new Dictionary<string, Tally>();

        /// <summary>Raised with the money after this player sold something. Sales by dealers don't count.</summary>
        public static event Action<float> Sold;

        public static void Install()
        {
            // The game adds the bonuses inside the handover, so only this call knows the full amount. It runs on the
            // seller's PC, once per sale.
            Repairs.Patch(typeof(Customer), "RpcWriter___Server_ProcessHandoverServerSide", typeof(Score), prefix: nameof(OnSale));
            Net.On(Totals, OnTotals);
            Peers.Arrived += TellNewcomer;
            Me.DayEnded += Show;
        }

        public static void Reset() => Today.Clear();

        private static void OnSale(Customer __instance, bool handoverByPlayer, float totalPayment)
        {
            if (!handoverByPlayer)
                return;
            try
            {
                NPC npc = __instance.NPC;
                Net.Send(Net.Sale, Net.LocalName, npc != null ? npc.ID : "", npc != null ? Text.ToEnglish(npc.LongDisplayName) : "", Number(totalPayment));
                Tally mine = Of(Net.LocalName);
                mine.Sales++;
                mine.Money += totalPayment;
                SendTotals(Net.LocalName);
                Parts.Raise(Sold, totalPayment);
            }
            catch (Exception e)
            {
                Mod.Log.Warning("A sale could not be counted: " + e.Message);
            }
        }

        /// <summary>One sale of another player. Only older copies of the mod are counted this way, the others send totals.</summary>
        public static void Count(string who, string amountText)
        {
            if (who == Net.LocalName || Peers.Ready(who))
                return;
            Tally t = Of(who);
            t.Sales++;
            if (TryNumber(amountText, out float money))
                t.Money += money;
        }

        private static Tally Of(string who)
        {
            if (!Today.TryGetValue(who, out Tally t))
                Today[who] = t = new Tally();
            return t;
        }

        private static string Number(float n) => n.ToString(CultureInfo.InvariantCulture);

        private static bool TryNumber(string text, out float n) =>
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out n) && n >= 0f && n < MostMoney;

        // Totals instead of single sales: a lost message is made up for by the next one, a repeated one changes nothing.
        private static void SendTotals(string who)
        {
            Tally t = Of(who);
            Net.Send(Totals, Net.LocalName, who, "", t.Sales.ToString(CultureInfo.InvariantCulture) + "/" + Number(t.Money));
        }

        private static void OnTotals(string from, string who, string unused, string body)
        {
            string[] p = body.Split('/');
            if (who.Length == 0 || p.Length != 2 || !int.TryParse(p[0], out int sales) || !TryNumber(p[1], out float money))
                return;
            Tally t = Of(who);
            // Everyone knows their own numbers best. What the host says about others may be a moment old.
            if (from != who && sales < t.Sales)
                return;
            t.Sales = sales;
            t.Money = money;
        }

        // Someone who comes back also gets their own numbers again.
        private static void TellNewcomer(string name)
        {
            if (!InstanceFinder.IsServer)
                return;
            foreach (string who in new List<string>(Today.Keys))
                SendTotals(who);
        }

        private static void Show()
        {
            if (Today.Count == 0)
                return;
            var rows = new List<KeyValuePair<string, Tally>>(Today);
            rows.Sort((a, b) => b.Value.Money.CompareTo(a.Value.Money));
            var parts = new List<string>();
            foreach (KeyValuePair<string, Tally> row in rows)
            {
                int n = row.Value.Sales;
                string sales = Text.Pick(n == 1 ? "1 sale" : n + " sales", n == 1 ? "1 venda" : n + " vendas");
                parts.Add($"{Ui.Name(row.Key)}: {sales}, {Text.Money(row.Value.Money)}");
            }
            Feed.Speech(Text.Ui("score_title"), string.Join("\n", parts), "#FFD966");
            Today.Clear();
        }
    }
}
