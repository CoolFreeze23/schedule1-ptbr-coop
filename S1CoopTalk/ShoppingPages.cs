using System;
using System.Collections.Generic;
using Il2CppScheduleOne;
using Il2CppScheduleOne.ItemFramework;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>The list in the notebook, with a page to add things and one to change an amount.</summary>
    public static class ShoppingPages
    {
        private const string AddPage = "shop add", AmountPage = "shop amount";

        private static readonly int[] Steps = { 1, 5, 10, 20 };
        private static Action _back;
        private static bool _wasInside;

        public static void Install() => Menus.AddTab(1, new Panel.Tab
        {
            Name = "shop",
            Title = () => Text.Pick("Shopping", "Compras"),
            Rows = Rows,
            Note = () => Shopping.List.Lines.Count == 0 ? Text.Pick("Nothing on the list", "Nada na lista") : "",
        });

        // The notebook closes on "back". From one of the pages inside, that leads to the list first.
        public static void Tick()
        {
            if (_wasInside && !Panel.IsOpen && Keys.Back)
                _back?.Invoke();
            _wasInside = Panel.OpenTab == AddPage || Panel.OpenTab == AmountPage;
        }

        public static void Reset()
        {
            _back = null;
            _wasInside = false;
        }

        private static void OpenInside(Panel.Tab tab)
        {
            _back = Panel.Pause();
            tab.Back = () => Text.Pick("back", "voltar");
            Panel.Open(new List<Panel.Tab> { tab });
        }

        // ---- The list ----

        private static List<Panel.Row> Rows()
        {
            var rows = new List<Panel.Row>
            {
                new Panel.Row
                {
                    Key = "add",
                    Text = "+  " + Text.Pick("Add", "Adicionar"),
                    ConfirmLabel = Text.Pick("choose", "escolher"),
                    Confirm = () => OpenInside(new Panel.Tab { Name = AddPage, Title = () => Text.Pick("Add to the list", "Botar na lista"), Rows = AddRows }),
                },
            };
            foreach (ShoppingList.Line line in Shopping.List.Lines)
            {
                if (line.Item.Length > 0 && !Registry.ItemExists(line.Item))
                    continue;
                string owner = Shopping.OwnerOf(line), item = line.Item;
                bool mine = owner == Net.LocalName, known = line.Id > 0;
                var row = new Panel.Row
                {
                    Key = item.Length > 0 ? "i:" + item : "n:" + line.Note,
                    Icon = item.Length > 0 ? Bag.IconOf(item) : null,
                    Dot = owner.Length > 0 ? Team.ColorOf(owner) : (Color?)null,
                    DotLetter = owner.Length > 0 ? Team.LetterOf(owner) : null,
                    Text = Shopping.NameOf(item, line.Note, 0),
                    Detail = Detail(line, owner),
                    Right = item.Length == 0 ? "" : line.Got > 0 ? Text.Pick($"{line.Got} of {line.Want}", $"{line.Got} de {line.Want}") : "×" + line.Want,
                };
                // A line the host has not confirmed yet has no number to talk about.
                if (known)
                {
                    row.ConfirmLabel = mine ? Text.Pick("never mind", "deixa pra lá") : Text.Pick("I'll get it", "deixa comigo");
                    row.Confirm = () => Shopping.Claim(line, mine ? "" : Net.LocalName);
                    row.ThirdLabel = Text.Pick("done", "feito");
                    row.Third = () => Shopping.Remove(line.Id);
                }
                if (item.Length > 0)
                {
                    row.SecondLabel = Text.Pick("amount", "quantidade");
                    row.Second = () => OpenInside(new Panel.Tab { Name = AmountPage, Title = () => Bag.NameOf(item), Rows = () => AmountRows(item), Note = () => AmountNote(item) });
                }
                rows.Add(row);
            }
            return rows;
        }

        private static string Detail(ShoppingList.Line line, string owner)
        {
            string who = owner.Length == 0 ? "" : owner == Net.LocalName ? Text.Pick("on you", "fica com você") : Text.Pick($"{Ui.Name(owner)} will get it", $"{Ui.Name(owner)} traz");
            string way = line.Coming > 0 ? Text.Pick($"{line.Coming} on the way", $"{line.Coming} a caminho") : "";
            return who.Length > 0 && way.Length > 0 ? $"{who} · {way}" : who + way;
        }

        // ---- Adding ----

        private static List<Panel.Row> AddRows()
        {
            var rows = new List<Panel.Row>();
            var used = new HashSet<string>();
            string held = Bag.Held?.ItemInstance?.ID;
            AddRow(rows, used, held, Text.Pick("in your hand", "na sua mão"));
            AddRow(rows, used, ShoppingBar.LastPointed, Text.Pick("from the shelf", "da prateleira"));
            AddRow(rows, used, ShoppingBar.SoilForPot(Shopping.List.Recent), Text.Pick("for the empty pot", "pro vaso vazio"));
            int now = rows.Count;
            foreach (string id in Shopping.List.Recent)
                AddRow(rows, used, id, null);
            if (rows.Count > now)
                rows.Insert(now, new Panel.Row { Key = "recent", Heading = true, Text = Text.Pick("Bought lately", "Comprado há pouco") });
            rows.Add(new Panel.Row
            {
                Key = "other",
                Text = Text.Pick("Something else…", "Outra coisa…"),
                ConfirmLabel = Text.Pick("write", "escrever"),
                Confirm = () => Write.Ask(Text.Pick("What do you need?", "O que tá faltando?"), "", ShoppingList.MaxText, typed =>
                {
                    if (typed.Length > 0)
                        Shopping.AddNote(typed);
                }),
            });
            return rows;
        }

        private static void AddRow(List<Panel.Row> rows, HashSet<string> used, string id, string why)
        {
            if (string.IsNullOrEmpty(id) || !Registry.ItemExists(id) || !used.Add(id))
                return;
            ShoppingList.Line line = Shopping.List.Lines.Find(l => l.Item == id);
            int stack = StackOf(id);
            var row = new Panel.Row
            {
                Key = id,
                Icon = Bag.IconOf(id),
                Text = Bag.NameOf(id),
                Detail = why,
                Right = line != null ? Text.Pick($"×{line.Missing} on the list", $"×{line.Missing} na lista") : "",
                ConfirmLabel = "+1",
                Confirm = () => Shopping.Add(id, 1),
                SecondLabel = "+10",
                Second = () => Shopping.Add(id, 10),
            };
            if (stack > 1 && stack != 10)
            {
                row.ThirdLabel = "+" + stack;
                row.Third = () => Shopping.Add(id, stack);
            }
            rows.Add(row);
        }

        private static int StackOf(string id)
        {
            ItemDefinition item = Registry.ItemExists(id) ? Registry.GetItem(id) : null;
            return item != null ? item.StackLimit : 1;
        }

        // ---- Amount ----

        private static string AmountNote(string item)
        {
            ShoppingList.Line line = Shopping.List.Lines.Find(l => l.Item == item);
            if (line == null)
                return Text.Pick("not on the list", "fora da lista");
            return Text.Pick($"wanted: {line.Want}", $"quero: {line.Want}") + (line.Got > 0 ? Text.Pick($" · bought: {line.Got}", $" · já tem: {line.Got}") : "");
        }

        private static List<Panel.Row> AmountRows(string item)
        {
            var rows = new List<Panel.Row>();
            foreach (int n in Steps)
                rows.Add(More(item, n, ""));
            int stack = StackOf(item);
            if (stack > 1 && Array.IndexOf(Steps, stack) < 0)
                rows.Add(More(item, stack, Text.Pick("one stack", "uma pilha")));
            ShoppingList.Line line = Shopping.List.Lines.Find(l => l.Item == item);
            foreach (int n in new[] { 1, 10 })
                if (line != null && line.Id > 0 && line.Missing > n)
                    rows.Add(new Panel.Row { Key = "-" + n, Text = "−" + n, ConfirmLabel = Text.Pick("take off", "tirar"), Confirm = () => Shopping.Less(line.Id, n) });
            return rows;
        }

        private static Panel.Row More(string item, int n, string right) =>
            new Panel.Row { Key = "+" + n, Text = "+" + n, Right = right, ConfirmLabel = Text.Pick("add", "botar"), Confirm = () => Shopping.Add(item, n) };
    }
}
