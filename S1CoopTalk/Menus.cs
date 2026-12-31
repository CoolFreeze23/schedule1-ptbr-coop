using System;
using System.Collections.Generic;

namespace S1CoopTalk
{
    /// <summary>What is on each page of the wheel and in the notebook. Features add themselves when they start.</summary>
    public static class Menus
    {
        public enum Spot { Main, Say, Gestures, Together, Dances, Give }

        private sealed class Entry
        {
            public int Order;
            public Func<string> Label;
            public Action Pick;
            public Func<Wheel.Page> Next;
            public Func<bool> When;
        }

        private static readonly Dictionary<Spot, List<Entry>> Entries = new Dictionary<Spot, List<Entry>>();
        private static readonly List<(int order, Panel.Tab tab)> Tabs = new List<(int, Panel.Tab)>();

        /// <summary>The player the page for giving was opened for. Empty when nobody is close enough.</summary>
        public static string GiveTo = "";

        public static void Add(Spot spot, int order, Func<string> label, Action pick, Func<bool> when = null) =>
            Insert(spot, new Entry { Order = order, Label = label, Pick = pick, When = when });

        public static void AddPage(Spot spot, int order, Func<string> label, Func<Wheel.Page> next, Func<bool> when = null) =>
            Insert(spot, new Entry { Order = order, Label = label, Next = next, When = when });

        private static void Insert(Spot spot, Entry e)
        {
            if (!Entries.TryGetValue(spot, out List<Entry> list))
                Entries[spot] = list = new List<Entry>();
            list.Add(e);
            list.Sort((a, b) => a.Order.CompareTo(b.Order));
        }

        public static Wheel.Page Page(Spot spot, string title)
        {
            var page = new Wheel.Page(title);
            if (Entries.TryGetValue(spot, out List<Entry> list))
                foreach (Entry e in list)
                {
                    bool on = e.When == null || e.When();
                    if (e.Next != null)
                        page.Add(e.Label(), e.Next, on);
                    else
                        page.Add(e.Label(), e.Pick, on);
                }
            return page.Slots.Count > 0 ? page : null;
        }

        // ---- Notebook ----

        public static void AddTab(int order, Panel.Tab tab)
        {
            Tabs.Add((order, tab));
            Tabs.Sort((a, b) => a.order.CompareTo(b.order));
        }

        public static void OpenNotebook(string tab = null)
        {
            var tabs = new List<Panel.Tab>();
            foreach ((int order, Panel.Tab tab) t in Tabs)
                tabs.Add(t.tab);
            Panel.Open(tabs, tab);
        }

        public static bool HasNotebook => Tabs.Count > 0;
    }
}
