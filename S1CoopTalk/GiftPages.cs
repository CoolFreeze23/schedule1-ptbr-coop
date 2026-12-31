using System;
using System.Collections.Generic;
using Il2CppScheduleOne.Economy;
using Il2CppScheduleOne.ItemFramework;
using Il2CppScheduleOne.PlayerScripts;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>Hiding a gift: for whom, a clue, a few words, and then the item goes from the hand into the drop.</summary>
    public static class GiftPages
    {
        public const int MaxText = 80;
        private const float Reach = 4f, AnswerSeconds = 15f, ConfirmSeconds = 25f;

        // Ready-made texts travel as numbers, so everybody reads them in their own language. New ones go at the end.
        private static readonly (string en, string pt)[] Clues =
        {
            ("Closer than you think", "Tá mais perto do que parece"),
            ("Look where nobody looks", "Procura onde ninguém olha"),
            ("Behind something big", "Atrás de alguma coisa grande"),
            ("Close to the ground", "Rente ao chão"),
            ("In a dark corner", "Num canto escuro"),
            ("Near the street", "Perto da rua"),
            ("Behind a place you know", "Nos fundos de um lugar que você conhece"),
            ("We've walked past it before", "A gente já passou por lá"),
            ("Near the water", "Perto da água"),
            ("Far from everything", "Longe de tudo"),
        };

        private static readonly (string en, string pt)[] Notes =
        {
            ("So you don't forget me", "Pra você não esquecer de mim"),
            ("You deserve it", "Você merece"),
            ("Love you", "Te amo"),
            ("This is so you", "Achei a sua cara"),
            ("Thanks for today", "Valeu por tudo hoje"),
            ("Surprise!", "Surpresa!"),
            ("Don't spend it all at once", "Não gasta tudo de uma vez"),
            ("Handle with love", "Usa com carinho"),
        };

        private const string TellPlace = "@";

        private enum Step { Whom, Clue, Note, Sent }

        private static Step _step;
        private static string _to, _clue, _drop, _item, _asked, _placed, _refused;
        private static float _askedUntil, _placedUntil;

        public static void Install() =>
            Menus.Add(Menus.Spot.Together, 6, () => Text.Pick("Gift", "Presente"), Open, () => Peers.Others().Count > 0 || Gifts.Mine.Count > 0);

        public static void Tick()
        {
            float now = Time.unscaledTime;
            if (_asked != null && now > _askedUntil)
            {
                _asked = null;
                Feed.System(Text.Pick("That didn't work, nothing was hidden", "Não deu certo, nada foi escondido"));
            }
            if (_placed != null && now > _placedUntil)
            {
                _placed = null;
                Feed.System(Text.Pick("Couldn't tell your partner. Your item is in the drop", "Não deu pra avisar. O seu item tá no mocó"));
            }
        }

        public static void Reset() => _to = _clue = _drop = _item = _asked = _placed = _refused = null;

        private static void Open()
        {
            List<Player> others = Peers.Others();
            _to = others.Count == 1 ? others[0].PlayerName : null;
            _step = _to == null ? Step.Whom : Step.Clue;
            _clue = null;
            DeadDrop drop = Near();
            _item = Bag.Held?.ItemInstance?.ID;
            _refused = drop != null && _item != null && Gifts.FromMe == null ? Gifts.WhyNot(drop) : null;
            _drop = drop != null && _refused == null ? Gifts.IdOf(drop) : null;
            Panel.Open(new List<Panel.Tab>
            {
                new Panel.Tab { Name = "gift", Title = () => Text.Pick("Hidden gift", "Presente escondido"), Rows = Rows, Note = Note, Empty = Empty },
            });
        }

        private static DeadDrop Near()
        {
            DeadDrop best = null;
            float within = Reach;
            for (int i = 0; Player.Local != null && i < DeadDrop.DeadDrops.Count; i++)
            {
                DeadDrop drop = DeadDrop.DeadDrops[i];
                float d = drop != null && drop.Storage != null ? Vector3.Distance(drop.Storage.transform.position, Player.Local.transform.position) : float.MaxValue;
                if (d > within)
                    continue;
                within = d;
                best = drop;
            }
            return best;
        }

        // ---- The page ----

        private static bool CanHide => _drop != null && _item != null && _asked == null && _placed == null && _step != Step.Sent && Gifts.FromMe == null;

        private static string Note()
        {
            if (!CanHide)
                return "";
            string what = _to == null ? Bag.NameOf(_item) : Text.Pick($"{Bag.NameOf(_item)} for {Ui.Name(_to)}", $"{Bag.NameOf(_item)} pra {Ui.Name(_to)}");
            return $"{what} · " + (_step == Step.Whom ? Text.Pick("for whom?", "pra quem?") : _step == Step.Clue ? Text.Pick("pick a clue", "escolhe uma dica") : Text.Pick("a few words?", "quer deixar um recado?"));
        }

        private static string Empty() => _asked != null || _placed != null
            ? Text.Pick("Hiding it…", "Escondendo…")
            : _refused != null ? Reason(_refused)
            : Text.Pick("Stand at an empty dead drop with an item in your hand and open this again. One of it gets hidden, and your partner gets a clue.",
                "Para na frente de um mocó vazio com um item na mão e abre aqui de novo. Uma unidade fica escondida e a outra pessoa ganha uma dica.");

        private static List<Panel.Row> Rows()
        {
            var rows = new List<Panel.Row>();
            foreach (Gifts.Gift g in Gifts.Mine)
                rows.Add(g.To == Net.LocalName ? ForMe(g) : FromMe(g));
            if (!CanHide)
                return rows;
            if (rows.Count > 0)
                rows.Add(new Panel.Row { Key = "new", Heading = true, Text = Text.Pick("Hide something", "Esconder um presente") });
            string choose = Text.Pick("choose", "escolher"), write = Text.Pick("Write one…", "Escrever…");
            if (_step == Step.Whom)
            {
                foreach (Player p in Peers.Others())
                {
                    string name = p.PlayerName;
                    rows.Add(new Panel.Row
                    {
                        Key = "p:" + name, Text = Ui.Safe(name), Dot = Team.ColorOf(name), DotLetter = Team.LetterOf(name), ConfirmLabel = choose,
                        Confirm = () => { _to = name; _step = Step.Clue; },
                    });
                }
            }
            else if (_step == Step.Clue)
            {
                for (int i = 0; i < Clues.Length; i++)
                    rows.Add(Choice("c", "#" + i, choose, PickClue));
                rows.Add(new Panel.Row { Key = "c@", Text = Text.Pick("Just say where it is", "Contar onde é"), ConfirmLabel = choose, Confirm = () => PickClue(TellPlace) });
                rows.Add(new Panel.Row { Key = "cw", Text = write, ConfirmLabel = choose, Confirm = () => Typed(Text.Pick("Your clue", "Sua dica"), PickClue) });
            }
            else
            {
                string hide = Text.Pick("hide it", "esconder");
                rows.Add(new Panel.Row { Key = "n-", Text = Text.Pick("No message", "Sem recado"), ConfirmLabel = hide, Confirm = () => Hide("") });
                for (int i = 0; i < Notes.Length; i++)
                    rows.Add(Choice("n", "#" + i, hide, Hide));
                rows.Add(new Panel.Row { Key = "nw", Text = write, ConfirmLabel = choose, Confirm = () => Typed(Text.Pick("Your message", "Seu recado"), Hide) });
            }
            return rows;
        }

        private static Panel.Row Choice(string kind, string code, string label, Action<string> pick) => new Panel.Row
        {
            Key = kind + code, Text = kind == "c" ? ReadClue(code, null) : ReadNote(code), ConfirmLabel = label, Confirm = () => pick(code),
        };

        private static void Typed(string title, Action<string> use) => Write.Ask(title, "", MaxText, text =>
        {
            // These two signs mark the ready-made ones.
            text = text.TrimStart('#', '@', ' ');
            if (text.Length > 0)
                use(text);
        });

        private static Panel.Row ForMe(Gifts.Gift g)
        {
            bool on = GiftSearch.IsSearching(g);
            return new Panel.Row
            {
                Key = "g:" + g.Id, Dot = Team.ColorOf(g.From), DotLetter = Team.LetterOf(g.From),
                Text = Text.Pick($"From {Ui.Name(g.From)}: ", $"De {Ui.Name(g.From)}: ") + ReadClue(g.Clue, g),
                Detail = Gifts.Region(g),
                Right = on ? Text.Pick("searching", "procurando") : "",
                ConfirmLabel = on ? Text.Pick("stop", "parar") : Text.Pick("search", "procurar"),
                Confirm = () => GiftSearch.Search(on ? null : g),
            };
        }

        private static Panel.Row FromMe(Gifts.Gift g) => new Panel.Row
        {
            Key = "g:" + g.Id, Icon = Bag.IconOf(g.Item),
            Text = Text.Pick($"{Bag.NameOf(g.Item)} for {Ui.Name(g.To)}", $"{Bag.NameOf(g.Item)} pra {Ui.Name(g.To)}"),
            Detail = Text.Pick("still hidden: ", "ainda escondido: ") + Gifts.Place(g),
            ConfirmLabel = Text.Pick("cancel", "cancelar"),
            Confirm = () => Cancel(g),
        };

        private static void Cancel(Gifts.Gift g)
        {
            string line = Text.Pick($"Gift cancelled. Your {Bag.NameOf(g.Item)} is still here: {Gifts.Place(g)}", $"Presente cancelado. O item ({Bag.NameOf(g.Item)}) continua aqui: {Gifts.Place(g)}");
            if (Gifts.ToHost("cancel", g.Id))
                Feed.System(line);
            else
                AskHost.TellWhyNot();
        }

        // ---- Hiding ----

        private static void PickClue(string clue)
        {
            _clue = clue;
            _step = Step.Note;
        }

        private static void Hide(string note)
        {
            _step = Step.Sent;
            Panel.Close();
            if (!Peers.Check(_to))
                return;
            _asked = Guid.NewGuid().ToString("N").Substring(0, 10);
            _askedUntil = Time.unscaledTime + AnswerSeconds;
            if (Gifts.ToHost("hide", _asked, _to, _drop, _item, _clue, note))
                return;
            _asked = null;
            AskHost.TellWhyNot();
        }

        /// <summary>The host's answer. Only now does the item leave the hand, and in the same moment it is in the drop.</summary>
        public static void OnReply(string body)
        {
            string[] f = body.Split('\n');
            if (f.Length < 2 || f[1] != _asked)
            {
                // Too late, this player was already told that it did not work.
                if (f.Length == 2 && f[0] == "go")
                    Gifts.ToHost("cancel", f[1]);
                return;
            }
            string id = _asked;
            _asked = null;
            string why = f[0] == "go" ? Put() : f.Length > 2 ? f[2] : "";
            if (why == null)
            {
                _placed = id;
                _placedUntil = Time.unscaledTime + ConfirmSeconds;
                return;
            }
            if (f[0] == "go")
                Gifts.ToHost("cancel", id);
            Feed.System(Reason(why));
        }

        private static string Put()
        {
            DeadDrop drop = Gifts.FindDrop(_drop);
            HotbarSlot held = Bag.Held;
            if (held == null || held.ItemInstance.ID != _item)
                return "hand";
            if (drop == null || Player.Local == null || Vector3.Distance(drop.Storage.transform.position, Player.Local.transform.position) > Reach + 2f)
                return "where";
            string why = Gifts.WhyNot(drop);
            if (why != null)
                return why;
            ItemSlot slot = drop.Storage.ItemSlots[0];
            ItemInstance one = held.ItemInstance.GetCopy(1);
            if (slot.IsLocked || slot.IsAddLocked || !slot.DoesItemMatchHardFilters(one))
                return "full";
            if (Bag.Take(held, 1) != 1)
                return "hand";
            slot.SetStoredItem(one, false);
            if (slot.ItemInstance != null)
                return null;
            Bag.Put(one, 1);
            return "later";
        }

        public static void Confirmed(Gifts.Gift g)
        {
            if (g.Id != _placed)
                return;
            _placed = null;
            Effects.Chime();
            Feed.System(Text.Pick($"Hidden. {Ui.Name(g.To)} got the clue", $"Escondido. {Ui.Name(g.To)} já recebeu a dica"));
        }

        private static string Reason(string why)
        {
            switch (why)
            {
                case "story": return Text.Pick("This dead drop is part of the story. Try another one", "Esse mocó faz parte da história. Tenta outro");
                case "full": return Text.Pick("This dead drop is in use. Try another one", "Esse mocó tá ocupado. Tenta outro");
                case "one": return Text.Pick("You already have a gift hidden", "Você já tem um presente escondido");
                case "who": return Text.Pick("Your partner isn't here right now", "A outra pessoa não tá aqui agora");
                case "hand": return Text.Pick("Keep the item in your hand", "Fica com o item na mão");
                case "where": return Text.Pick("You're too far from the dead drop", "Você tá longe do mocó");
                default: return Text.Pick("Not right now, try again in a moment", "Agora não dá, tenta de novo daqui a pouco");
            }
        }

        // ---- Texts ----

        public static string ReadClue(string clue, Gifts.Gift gift)
        {
            if (clue == TellPlace && gift != null)
                return Gifts.FindDrop(gift.Drop)?.Description ?? "?";
            return Read(clue, Clues);
        }

        public static string ReadNote(string note) => Read(note, Notes);

        // A newer copy of the mod may know more texts than this one.
        private static string Read(string text, (string en, string pt)[] ready)
        {
            if (!text.StartsWith("#"))
                return Ui.Safe(text);
            return int.TryParse(text.Substring(1), out int i) && i >= 0 && i < ready.Length ? Text.Pick(ready[i].en, ready[i].pt) : "…";
        }
    }
}
