using System;
using System.Collections.Generic;

namespace S1CoopTalk
{
    /// <summary>
    /// The shopping list itself and what can happen to it. The host's copy counts. A guest carries out the same requests on
    /// a copy, so a press shows at once instead of after the way to the host and back.
    /// </summary>
    public sealed class ShoppingList
    {
        public const string Add = "add", Write = "note", Less = "less", Off = "off", Bought = "bought", Ordered = "ordered", Arrived = "arrived";
        public const int MaxLines = 40, MaxAmount = 999, MaxText = 40;
        private const int MaxRecent = 10;

        public sealed class Line
        {
            public int Id { get; set; }
            /// <summary>The game's id of the item, or empty for a line somebody typed.</summary>
            public string Item { get; set; } = "";
            public string Note { get; set; } = "";
            public int Want { get; set; }
            public int Got { get; set; }
            /// <summary>Ordered, but not here yet.</summary>
            public int Coming { get; set; }

            public int Missing => Math.Max(0, Want - Got);
        }

        /// <summary>Something the other players want to hear about.</summary>
        public sealed class News
        {
            public string Who { get; set; } = "";
            public string What { get; set; } = "";
            public string Item { get; set; } = "";
            public string Note { get; set; } = "";
            public int Amount { get; set; }
        }

        public int LastId { get; set; }
        public List<Line> Lines { get; set; } = new List<Line>();
        /// <summary>Items bought or crossed off lately, newest first.</summary>
        public List<string> Recent { get; set; } = new List<string>();

        public Line Find(int id) => Lines.Find(l => l.Id == id);

        public ShoppingList Copy()
        {
            var copy = new ShoppingList { LastId = LastId, Recent = new List<string>(Recent) };
            foreach (Line l in Lines)
                copy.Lines.Add(new Line { Id = l.Id, Item = l.Item, Note = l.Note, Want = l.Want, Got = l.Got, Coming = l.Coming });
            return copy;
        }

        /// <summary>
        /// Carries out one request and returns what is worth telling. Requests are relative ("ten more"), so two players
        /// changing one line at the same moment both get what they asked for.
        /// </summary>
        public List<News> Do(string who, string what, string first, string second)
        {
            var news = new List<News>();
            switch (what)
            {
                case Add:
                    if (first.Length > 0 && int.TryParse(second, out int add) && add > 0)
                        Raise(who, first, add, news);
                    break;
                case Write:
                    if (first.Length > 0 && Lines.Count < MaxLines && !Lines.Exists(l => l.Note == first))
                    {
                        Lines.Add(new Line { Id = ++LastId, Note = first });
                        news.Add(new News { Who = who, What = Add, Note = first });
                    }
                    break;
                case Less:
                    // Down to nothing is what crossing it off is for.
                    if (int.TryParse(first, out int id) && Find(id) is Line line && line.Item.Length > 0 && int.TryParse(second, out int less) && less > 0)
                        line.Want = Math.Max(line.Got + 1, line.Want - Math.Min(MaxAmount, less));
                    break;
                case Off:
                    Line done = int.TryParse(first, out int gone) ? Find(gone) : null;
                    if (done == null)
                        break;
                    Lines.Remove(done);
                    Remember(done.Item);
                    news.Add(new News { Who = who, What = Off, Item = done.Item, Note = done.Note });
                    break;
                case Bought:
                case Ordered:
                    foreach (KeyValuePair<string, int> thing in ReadAmounts(first))
                        TakeOff(who, what, thing.Key, thing.Value, news);
                    break;
                case Arrived:
                    foreach (Line l in Lines.FindAll(l => l.Item == first && l.Coming > 0))
                    {
                        l.Got += l.Coming;
                        news.Add(new News { What = Arrived, Item = l.Item, Amount = l.Coming });
                        l.Coming = 0;
                        if (l.Missing == 0)
                            Lines.Remove(l);
                    }
                    break;
            }
            return news;
        }

        private void Raise(string who, string item, int amount, List<News> news)
        {
            Line line = Lines.Find(l => l.Item == item);
            if (line == null)
            {
                if (Lines.Count >= MaxLines)
                    return;
                Lines.Add(line = new Line { Id = ++LastId, Item = item });
            }
            int before = line.Want;
            line.Want = Math.Min(MaxAmount, before + Math.Min(MaxAmount, amount));
            if (line.Want > before)
                news.Add(new News { Who = who, What = Add, Item = item, Amount = line.Want - before });
        }

        private void TakeOff(string who, string how, string item, int amount, List<News> news)
        {
            Remember(item);
            Line line = Lines.Find(l => l.Item == item);
            if (line == null || amount <= 0)
                return;
            // Something from the counter is here now and beats what is still on its way.
            int used = Math.Min(amount, how == Bought ? line.Missing : line.Missing - line.Coming);
            if (used <= 0)
                return;
            if (how == Bought)
            {
                line.Got += used;
                line.Coming = Math.Min(line.Coming, line.Missing);
                if (line.Missing == 0)
                    Lines.Remove(line);
            }
            else
            {
                line.Coming += used;
            }
            news.Add(new News { Who = who, What = how, Item = item, Amount = used });
        }

        private void Remember(string item)
        {
            if (item.Length == 0)
                return;
            Recent.Remove(item);
            Recent.Insert(0, item);
            if (Recent.Count > MaxRecent)
                Recent.RemoveAt(MaxRecent);
        }

        public static string WriteAmounts(Dictionary<string, int> amounts)
        {
            var parts = new List<string>();
            foreach (KeyValuePair<string, int> a in amounts)
                parts.Add(a.Key + "*" + a.Value);
            return string.Join(",", parts);
        }

        private static IEnumerable<KeyValuePair<string, int>> ReadAmounts(string text)
        {
            foreach (string part in text.Split(','))
            {
                int star = part.LastIndexOf('*');
                if (star > 0 && int.TryParse(part.Substring(star + 1), out int amount))
                    yield return new KeyValuePair<string, int>(part.Substring(0, star), amount);
            }
        }
    }
}
