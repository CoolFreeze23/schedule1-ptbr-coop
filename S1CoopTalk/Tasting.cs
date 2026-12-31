using System;
using System.Collections.Generic;
using System.Text.Json;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Effects;
using Il2CppScheduleOne.ItemFramework;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.Product;
using UnityEngine;
using Random = UnityEngine.Random;

namespace S1CoopTalk
{
    /// <summary>What the one who tries a mix gets. The list says nothing about which effects are the right ones.</summary>
    public sealed class Plate
    {
        public string Id { get; set; }
        public string Item { get; set; }
        public List<string> List { get; set; }
        public int Right { get; set; }
    }

    /// <summary>
    /// One player offers a mix without saying what it does. The partner uses it, looks at their own character for a few
    /// seconds and picks the effects from a list. The dose leaves the hotbar only after the partner has really used it,
    /// so nothing gets lost on the way.
    /// </summary>
    public static class Tasting
    {
        private const string Ask = "taste.ask", No = "taste.no", Yes = "taste.yes", Serve = "taste.serve", Used = "taste.used", Guess = "taste.guess", Over = "taste.over",
            Clear = "taste.clear";
        private const string Key = "taste", ClearKey = "taste clear";
        private const int SideOrder = 21, FewestToSee = 2, MostRight = 3, ListLength = 6;
        private const float AskWithin = 4f, ServeWithin = 10f, AskSeconds = 15f, AnswerSeconds = 45f, ServeSeconds = 30f, UsedSeconds = 120f, WatchSeconds = 12f, GuessSeconds = 90f;
        private const float LookSeconds = 0.25f, StillSeconds = 1f;

        // What a player can see on their own character. Only these are asked for.
        private static readonly HashSet<string> Visible = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "antigravity", "balding", "brighteyed", "caloriedense", "cyclopean", "electrifying", "foggy", "gingeritis", "giraffying", "glowie", "jennerising",
            "laxative", "shrinking", "smelly", "spicy", "thoughtprovoking", "toxic", "zombifying",
        };

        // Fine to have in the mix as well. Whatever is in neither list hurts, or is new to the mod, and rules a mix out.
        private static readonly HashSet<string> Harmless = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "athletic", "calming", "energizing", "euphoric", "focused", "munchies", "paranoia", "refreshing", "sedating", "slippery", "sneaky", "tropicthunder",
        };

        private sealed class Offer
        {
            public string Id, To, Product, Item;
            public List<string> Effects, Right;
            public bool Served, Used;
            public float Until;
        }

        private enum Step { Asked, Waiting, Watching, Guessing }

        private sealed class Meal
        {
            public string Id, From, Product;
            public Step Step;
            public float Until, Since;
            public List<string> List, Effects;
            public int Right;
            public bool Shown;
            public readonly HashSet<string> Picked = new HashSet<string>();
        }

        private static readonly Dictionary<string, Effect> Known = new Dictionary<string, Effect>(StringComparer.OrdinalIgnoreCase);

        // What this player offered, and what this player is trying.
        private static Offer _offer;
        private static Meal _meal;
        private static float _nextLook;
        private static List<Panel.Tab> _tabs;

        public static void Install()
        {
            Mail.On(Ask, OnAsk);
            Mail.On(No, OnNo);
            Mail.On(Yes, OnYes);
            Mail.On(Serve, OnServe);
            Mail.On(Used, OnUsed);
            Mail.On(Guess, OnGuess);
            Mail.On(Over, OnOver);
            Mail.On(Clear, (from, product) => ClearFrom(Peers.Find(from), product));
            Nicknames.Install();
            Menus.Add(Menus.Spot.Give, 10, () => Text.Pick("Mystery mix", "Mistura surpresa"), Propose, () => _offer == null && _meal == null && Partner != null && Suits(Bag.Held));
        }

        public static void Reset()
        {
            _offer = null;
            _meal = null;
            Known.Clear();
            Nicknames.Reset();
        }

        public static void Tick()
        {
            Nicknames.Tick();
            float now = Time.unscaledTime;
            if ((_offer == null && _meal == null) || now < _nextLook)
                return;
            _nextLook = now + LookSeconds;
            if (_offer != null)
                WatchOffer(now);
            if (_meal != null)
                WatchMeal(now);
        }

        // ---- Effects ----

        private static List<string> EffectsOf(ItemInstance item)
        {
            var ids = new List<string>();
            ProductDefinition product = item.Definition != null ? item.Definition.TryCast<ProductDefinition>() : null;
            for (int i = 0; product != null && product.Properties != null && i < product.Properties.Count; i++)
                if (product.Properties[i] != null)
                    ids.Add(product.Properties[i].ID);
            return ids;
        }

        private static Effect Find(string id)
        {
            ProductManager products = NetworkSingleton<ProductManager>.Instance;
            if (Known.Count == 0 && products != null && products._allEffects != null)
                foreach (Effect e in products._allEffects)
                    if (e != null)
                        Known[e.ID] = e;
            return Known.TryGetValue(id, out Effect found) ? found : null;
        }

        private static string NameOf(string id)
        {
            Effect e = Find(id);
            return e != null ? Ui.Hex(Ui.Readable(e.LabelColor), e.Name) : id;
        }

        private static string NamesOf(List<string> ids)
        {
            List<string> names = ids.ConvertAll(NameOf);
            if (names.Count < 2)
                return string.Concat(names);
            string last = names[names.Count - 1];
            names.RemoveAt(names.Count - 1);
            return string.Join(", ", names) + Text.Pick(" and ", " e ") + last;
        }

        private static void Shuffle(List<string> list)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int other = Random.Range(0, i + 1);
                (list[i], list[other]) = (list[other], list[i]);
            }
        }

        // ---- The one who offers ----

        // Whoever the page for giving is about, and that is not always the nearest one.
        private static Player Partner
        {
            get
            {
                Player p = Peers.Find(Menus.GiveTo) ?? Peers.Nearest(AskWithin);
                return p != null && !p.IsInVehicle && Peers.DistanceTo(p) <= AskWithin ? p : null;
            }
        }

        // A single dose, like the game itself wants it, with enough to look at and nothing that hurts.
        private static bool Suits(ItemSlot slot)
        {
            ProductItemInstance item = slot?.ItemInstance?.TryCast<ProductItemInstance>();
            if (item == null || item.Amount != 1)
                return false;
            List<string> effects = EffectsOf(item);
            return effects.FindAll(Visible.Contains).Count >= FewestToSee && effects.TrueForAll(e => Visible.Contains(e) || Harmless.Contains(e));
        }

        private static void Propose()
        {
            Player partner = Partner;
            HotbarSlot held = Bag.Held;
            if (_offer != null || _meal != null || partner == null || !Suits(held) || !Peers.Check(partner.PlayerName))
                return;
            _offer = new Offer
            {
                Id = Guid.NewGuid().ToString("N").Substring(0, 12), To = partner.PlayerName, Product = held.ItemInstance.ID, Item = Bag.ToText(held.ItemInstance, 1),
                Effects = EffectsOf(held.ItemInstance), Until = Time.unscaledTime + AnswerSeconds,
            };
            Feed.System(Text.Pick($"You offered {Ui.Name(_offer.To)} a mystery mix", $"Você ofereceu uma mistura surpresa pra {Ui.Name(_offer.To)}"));
            Mail.Send(_offer.To, Ask, _offer.Id);
        }

        private static bool IsMine(string from, string id) => _offer != null && _offer.Id == id && _offer.To == from;

        // It may have moved to another slot since it was offered.
        private static HotbarSlot FindDose()
        {
            HotbarSlot held = Bag.Held;
            if (IsDose(held))
                return held;
            PlayerInventory inventory = PlayerSingleton<PlayerInventory>.Instance;
            for (int i = 0; inventory != null && i < inventory.hotbarSlots.Count; i++)
                if (IsDose(inventory.hotbarSlots[i]))
                    return inventory.hotbarSlots[i];
            return null;
        }

        private static bool IsDose(HotbarSlot slot) => Bag.CanGive(slot) && slot.ItemInstance.ID == _offer.Product && Bag.ToText(slot.ItemInstance, 1) == _offer.Item;

        private static void OnNo(string from, string body)
        {
            string[] p = body.Split('|');
            if (p.Length != 2 || !IsMine(from, p[0]) || _offer.Used)
                return;
            _offer = null;
            Feed.System(p[1] == "no" ? Text.Pick($"{Ui.Name(from)} didn't want to try it", $"{Ui.Name(from)} não quis provar")
                : Text.Pick($"{Ui.Name(from)} can't try anything right now", $"{Ui.Name(from)} não pode provar nada agora"));
        }

        private static void OnYes(string from, string id)
        {
            if (!IsMine(from, id) || _offer.Served)
                return;
            if (FindDose() == null || Peers.DistanceTo(Peers.Find(from)) > ServeWithin)
            {
                _offer = null;
                Mail.Send(from, Over, id + "|later");
                Feed.System(Text.Pick("The mix has to wait", "A mistura fica pra depois"));
                return;
            }

            List<string> right = _offer.Effects.FindAll(Visible.Contains), list = new List<string>();
            Shuffle(right);
            if (right.Count > MostRight)
                right.RemoveRange(MostRight, right.Count - MostRight);
            foreach (string e in Visible)
                if (Find(e) != null && !_offer.Effects.Exists(x => string.Equals(x, e, StringComparison.OrdinalIgnoreCase)))
                    list.Add(e);
            Shuffle(list);
            if (list.Count > ListLength - right.Count)
                list.RemoveRange(ListLength - right.Count, list.Count - (ListLength - right.Count));
            list.AddRange(right);
            Shuffle(list);

            _offer.Right = right;
            _offer.Served = true;
            _offer.Until = Time.unscaledTime + UsedSeconds;
            Mail.Send(from, Serve, JsonSerializer.Serialize(new Plate { Id = id, Item = _offer.Item, List = list, Right = right.Count }));
        }

        private static void OnUsed(string from, string id)
        {
            if (!IsMine(from, id) || !_offer.Served || _offer.Used)
                return;
            HotbarSlot dose = FindDose();
            if (dose != null)
                Bag.Take(dose, 1);
            _offer.Used = true;
            _offer.Until = Time.unscaledTime + WatchSeconds + GuessSeconds + ServeSeconds;
            Feed.System(Text.Pick($"{Ui.Name(from)} tried it. Keep an eye on them", $"{Ui.Name(from)} provou. Fica de olho no que acontece"));
        }

        private static void OnGuess(string from, string body)
        {
            string[] p = body.Split('|');
            if (p.Length != 2 || !IsMine(from, p[0]) || !_offer.Used)
                return;
            Offer o = _offer;
            _offer = null;
            int hits = p[1].Length == 0 ? -1 : o.Right.FindAll(r => Array.Exists(p[1].Split(','), g => string.Equals(g, r, StringComparison.OrdinalIgnoreCase))).Count;
            string name = Ui.Name(from);
            Feed.Speech(Title, hits < 0 ? Text.Pick($"{name} didn't guess", $"{name} não deu palpite")
                : Text.Pick($"{name} got {hits} of {o.Right.Count}", $"{name} acertou {hits} de {o.Right.Count}"), Feed.NpcColor);
            // Whoever knows the mix best gives it its nickname.
            if (hits < o.Right.Count)
                Nicknames.Offer(o.Product);
        }

        private static void WatchOffer(float now)
        {
            string name = Ui.Name(_offer.To);
            if (!Peers.IsHere(_offer.To))
                Feed.System(Text.Pick($"{name} left, the tasting is over", $"{name} saiu, a prova acabou"));
            else if (now < _offer.Until)
                return;
            else
            {
                Mail.Send(_offer.To, Over, _offer.Id + "|later");
                if (!_offer.Used)
                    Feed.System(Text.Pick($"{name} didn't answer", $"{name} não respondeu"));
            }
            _offer = null;
        }

        // ---- The one who tries ----

        private static string Title => Text.Pick("Mystery mix", "Mistura surpresa");

        // A list is closed again soon, so the question waits for that. A game on the screen takes longer.
        private static bool CanTry => Me.CanMove && !Me.InTrouble && (Panel.IsOpen || !Block.LegsHeld) && Player.Local.ConsumedProduct == null;

        // Stumbling is no reason to stop, some effects lead to that.
        private static bool MustStop
        {
            get
            {
                Player me = Player.Local;
                return me == null || me.IsArrested || me.IsUnconscious || me.IsSleeping || Me.IsChased;
            }
        }

        private static void OnAsk(string from, string id)
        {
            if (_offer != null || _meal != null || !CanTry)
            {
                Mail.Send(from, No, id + "|busy");
                return;
            }
            _meal = new Meal { Id = id, From = from, Step = Step.Asked, Until = Time.unscaledTime + AnswerSeconds };
            Effects.Notice();
            Prompt.Ask(Key, Text.Pick($"{Ui.Name(from)} wants you to try a mystery mix", $"{Ui.Name(from)} quer que você prove uma mistura surpresa"),
                Text.Pick("try it", "provar"), Text.Pick("not now", "agora não"), () =>
                {
                    if (_meal == null || _meal.Id != id)
                        return;
                    if (!CanTry)
                    {
                        Refuse("busy");
                        return;
                    }
                    _meal.Step = Step.Waiting;
                    _meal.Until = Time.unscaledTime + ServeSeconds;
                    Mail.Send(from, Yes, id);
                }, () =>
                {
                    if (_meal != null && _meal.Id == id)
                        Refuse("no");
                }, AskSeconds);
        }

        private static void Refuse(string why)
        {
            Mail.Send(_meal.From, No, _meal.Id + "|" + why);
            _meal = null;
            if (why == "busy")
                Feed.System(Text.Pick("You can't try anything right now", "Agora não dá pra provar nada"));
        }

        private static Plate ReadPlate(string body)
        {
            try
            {
                return JsonSerializer.Deserialize<Plate>(body);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static void OnServe(string from, string body)
        {
            Plate plate = ReadPlate(body);
            if (plate == null)
                return;
            if (_meal == null || _meal.Id != plate.Id || _meal.From != from || _meal.Step != Step.Waiting)
            {
                Mail.Send(from, No, plate.Id + "|busy");
                return;
            }
            ItemInstance item = CanTry ? Bag.FromText(plate.Item) : null;
            ProductItemInstance dose = item != null ? item.TryCast<ProductItemInstance>() : null;
            if (dose == null || plate.List == null || plate.Right < 1 || plate.Right > plate.List.Count)
            {
                Refuse("busy");
                return;
            }

            // The game shows it to everybody. Nothing here says what it is.
            Player.Local.SendAnimationTrigger("Eat");
            Player.Local.ConsumeProduct(dose);
            Mail.Send(from, Used, _meal.Id);
            _meal.Product = dose.ID;
            _meal.Effects = EffectsOf(dose);
            _meal.List = plate.List;
            _meal.Right = plate.Right;
            _meal.Step = Step.Watching;
            _meal.Since = Time.unscaledTime;
            _meal.Until = _meal.Since + WatchSeconds;
            Side.Set(Key, SideOrder, Text.Pick("Take a good look: what changed about you?", "Repara bem: o que mudou em você?"));
        }

        private static bool IsUnderIt(Player p, string product) => p != null && p.ConsumedProduct != null && p.ConsumedProduct.ID == product;

        private static void WatchMeal(float now)
        {
            if (_meal.Step == Step.Asked || _meal.Step == Step.Waiting)
            {
                if (now < _meal.Until && Peers.IsHere(_meal.From))
                    return;
                Prompt.Withdraw(Key);
                _meal = null;
                return;
            }

            if (MustStop || !Peers.IsHere(_meal.From))
            {
                Feed.System(Text.Pick("The tasting is over and the mix wore off", "A prova acabou, o efeito da mistura passou"));
                Mail.Send(_meal.From, Over, _meal.Id + "|stopped");
                StopMeal(true);
                return;
            }

            if (_meal.Step == Step.Watching)
            {
                if (!_meal.Shown)
                    _meal.Shown = SelfView.Show(_meal.Until - now);
                else if (now - _meal.Since > StillSeconds && Keys.WantsToWalk)
                    SelfView.Stop();
                if (now < _meal.Until)
                    return;
                SelfView.Stop();
                Side.Remove(Key);
                _meal.Step = Step.Guessing;
                _meal.Until = now + GuessSeconds;
                _meal.Shown = false;
                return;
            }

            if (now > _meal.Until || (_meal.Shown && !IsListOpen))
            {
                Finish(false);
            }
            else if (!_meal.Shown && Me.CanMove && Me.NothingOpen)
            {
                OpenList();
                _meal.Shown = IsListOpen;
            }
        }

        // ---- Guessing ----

        private static bool IsListOpen => Panel.IsOpen && Panel.OpenTab == Key;

        private static void OpenList()
        {
            _tabs ??= new List<Panel.Tab>
            {
                new Panel.Tab
                {
                    Name = Key,
                    Title = () => Title,
                    Note = () => _meal == null ? "" : Text.Pick($"Which {_meal.Right} of these did it have?", $"Quais {_meal.Right} destes efeitos ela tinha?") + $"  ({_meal.Picked.Count}/{_meal.Right})",
                    Rows = Rows,
                },
            };
            Panel.Open(_tabs, Key);
        }

        private static List<Panel.Row> Rows()
        {
            var rows = new List<Panel.Row>();
            if (_meal == null)
                return rows;
            bool full = _meal.Picked.Count == _meal.Right;
            foreach (string id in _meal.List)
            {
                bool picked = _meal.Picked.Contains(id);
                rows.Add(new Panel.Row
                {
                    Key = id,
                    Text = NameOf(id),
                    Right = picked ? "✓" : "",
                    ConfirmLabel = picked ? Text.Pick("unmark", "desmarcar") : Text.Pick("mark", "marcar"),
                    Confirm = !picked && full ? null : () =>
                    {
                        if (_meal != null && !_meal.Picked.Remove(id))
                            _meal.Picked.Add(id);
                    },
                    SecondLabel = Text.Pick("that's it", "é isso"),
                    Second = full ? () => Finish(true) : null,
                });
            }
            return rows;
        }

        private static void Finish(bool guessed)
        {
            Meal m = _meal;
            if (m == null)
                return;
            // Leaving the list with everything marked is an answer too.
            guessed |= m.Picked.Count == m.Right;
            StopMeal(false);
            Mail.Send(m.From, Guess, m.Id + "|" + (guessed ? string.Join(",", m.Picked) : ""));

            var had = new HashSet<string>(m.Effects, StringComparer.OrdinalIgnoreCase);
            int hits = 0;
            foreach (string id in m.Picked)
                if (had.Contains(id))
                    hits++;
            bool all = guessed && hits == m.Right;
            string was = Text.Pick($"It was {Bag.NameOf(m.Product)}: {NamesOf(m.Effects)}", $"Era {Bag.NameOf(m.Product)}: {NamesOf(m.Effects)}");
            Feed.Speech(Title, guessed ? Text.Pick($"You got {hits} of {m.Right}", $"Você acertou {hits} de {m.Right}") + "\n" + was : was, Feed.NpcColor);
            if (all)
                Effects.Fanfare();
            else if (guessed && hits > 0)
                Effects.Chime();

            Action name = () =>
            {
                if (all)
                    Nicknames.Offer(m.Product);
            };
            if (!IsUnderIt(Player.Local, m.Product))
            {
                name();
                return;
            }
            Prompt.Ask(ClearKey, Text.Pick("Take the effect away now?", "Quer tirar o efeito agora?"), Text.Pick("take it away", "tirar"), Text.Pick("leave it", "deixar"), () =>
            {
                ClearEverywhere(m.Product);
                name();
            }, name);
        }

        private static void StopMeal(bool clear)
        {
            Meal m = _meal;
            _meal = null;
            if (m == null)
                return;
            Side.Remove(Key);
            SelfView.Stop();
            if (Panel.IsOpen && Panel.OpenTab == Key)
                Panel.Close();
            if (clear)
                ClearEverywhere(m.Product);
        }

        // The game takes effects off on one PC only, so every PC does it for this player.
        private static void ClearEverywhere(string product)
        {
            if (!IsUnderIt(Player.Local, product))
                return;
            ClearFrom(Player.Local, product);
            foreach (Player p in Peers.Others())
                if (Peers.Ready(p.PlayerName))
                    Mail.Send(p.PlayerName, Clear, product);
        }

        private static void ClearFrom(Player p, string product)
        {
            if (IsUnderIt(p, product))
                p.ClearProduct();
        }

        // ---- Both ----

        private static void OnOver(string from, string body)
        {
            string[] p = body.Split('|');
            if (p.Length != 2)
                return;
            if (IsMine(from, p[0]))
            {
                _offer = null;
                Feed.System(Text.Pick($"{Ui.Name(from)} had to stop", $"{Ui.Name(from)} teve que parar a prova"));
                return;
            }
            if (_meal == null || _meal.Id != p[0] || _meal.From != from || _meal.Step == Step.Watching || _meal.Step == Step.Guessing)
                return;
            Prompt.Withdraw(Key);
            _meal = null;
            Feed.System(Text.Pick("The mix has to wait", "A mistura fica pra depois"));
        }
    }
}
