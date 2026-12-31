using System;
using System.Collections.Generic;
using System.Text.Json;
using Il2CppFishNet;
using Il2CppScheduleOne;
using Il2CppScheduleOne.Cartel;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Economy;
using Il2CppScheduleOne.GameTime;
using Il2CppScheduleOne.ItemFramework;
using Il2CppScheduleOne.Persistence;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.Quests;
using Il2CppScheduleOne.Storage;
using Il2CppScheduleOne.Variables;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// One item hidden in a dead drop for another player, with a clue. The item is an ordinary item in an ordinary drop, so
    /// nothing is lost when the mod goes away. The host remembers who hid what for whom.
    /// </summary>
    public static class Gifts
    {
        private const string Ask = "gift.ask", Reply = "gift.answer", Answer = "gift.state", StoreKey = "gifts", NewsKey = "gifts.news";
        private const float ReserveSeconds = 30f, GoneSeconds = 6f, CheckSeconds = 0.5f;
        private const int Days = 7;

        public sealed class Gift
        {
            public string Id { get; set; } = "";
            public string From { get; set; } = "";
            public string To { get; set; } = "";
            /// <summary>The dead drop's GUID, the same on every PC.</summary>
            public string Drop { get; set; } = "";
            public string Item { get; set; } = "";
            public string Clue { get; set; } = "";
            public string Note { get; set; } = "";
            public int Day { get; set; }

            // Only the host uses these. Fields stay on this PC, only properties travel.
            public bool Placed;
            public float Until, MissingSince = -1f;
            public string LastInside = "";
        }

        /// <summary>How a gift ended, for a player who has not heard of it yet.</summary>
        public sealed class News
        {
            public string What { get; set; } = "";
            public Gift Gift { get; set; } = new Gift();
        }

        private sealed class State
        {
            public int Number { get; set; }
            public List<Gift> Gifts { get; set; } = new List<Gift>();
            public List<News> News { get; set; } = new List<News>();
        }

        // The host's side.
        private static readonly Dictionary<string, List<News>> Untold = new Dictionary<string, List<News>>();
        private static List<Gift> _all = new List<Gift>();
        private static float _nextCheck;
        private static int _number;
        private static bool _loaded;

        // Every PC.
        private static readonly HashSet<string> Quiet = new HashSet<string>();
        private static readonly Dictionary<string, DeadDrop> Drops = new Dictionary<string, DeadDrop>();
        private static List<Gift> _mine = new List<Gift>();
        private static int _seen;

        /// <summary>Hidden gifts from or for this player.</summary>
        public static List<Gift> Mine => _mine;
        public static Gift FromMe => _mine.Find(g => g.From == Net.LocalName);

        public static void Install()
        {
            Repairs.Patch(typeof(StealDeadDrop), nameof(StealDeadDrop.GetRandomDropToStealFrom), typeof(Gifts), postfix: nameof(LeaveGifts));
            Mail.On(Ask, (from, body) =>
            {
                if (InstanceFinder.IsServer)
                    OnAsk(from, body);
            });
            Mail.On(Reply, (from, body) => GiftPages.OnReply(body));
            Mail.On(Answer, (from, body) =>
            {
                if (!InstanceFinder.IsServer)
                    OnState(JsonSerializer.Deserialize<State>(body));
            });
            Peers.Arrived += who =>
            {
                if (!InstanceFinder.IsServer)
                    return;
                Load();
                Tell(who);
            };
            GiftPages.Install();
            GiftSearch.Install();
        }

        public static void Tick()
        {
            if (Time.unscaledTime >= _nextCheck)
            {
                _nextCheck = Time.unscaledTime + CheckSeconds;
                if (InstanceFinder.IsServer)
                {
                    Load();
                    Check();
                }
                if (Quiet.Count > 0)
                    Quiet.RemoveWhere(drop => IsEmpty(FindDrop(drop)));
            }
            GiftPages.Tick();
            GiftSearch.Tick();
        }

        public static void Reset()
        {
            Untold.Clear();
            Quiet.Clear();
            Drops.Clear();
            _all = new List<Gift>();
            _mine = new List<Gift>();
            _loaded = false;
            _number = _seen = 0;
            GiftPages.Reset();
            GiftSearch.Reset();
        }

        /// <summary>True while a storage's history would give a surprise away, also until a found gift has been taken out.</summary>
        public static bool Hides(StorageEntity storage)
        {
            if (_all.Count == 0 && _mine.Count == 0 && Quiet.Count == 0)
                return false;
            DeadDrop drop = DropOf(storage);
            if (drop == null)
                return false;
            string id = IdOf(drop);
            return Quiet.Contains(id) || _all.Exists(g => g.Drop == id) || _mine.Exists(g => g.Drop == id);
        }

        // ---- Dead drops ----

        public static string IdOf(DeadDrop drop) => drop.GUID.ToString();

        public static DeadDrop FindDrop(string id)
        {
            if (Drops.TryGetValue(id, out DeadDrop known) && known != null)
                return known;
            for (int i = 0; i < DeadDrop.DeadDrops.Count; i++)
                if (DeadDrop.DeadDrops[i] != null && IdOf(DeadDrop.DeadDrops[i]) == id)
                    return Drops[id] = DeadDrop.DeadDrops[i];
            return null;
        }

        private static DeadDrop DropOf(StorageEntity storage)
        {
            for (int i = 0; i < DeadDrop.DeadDrops.Count; i++)
                if (DeadDrop.DeadDrops[i] != null && DeadDrop.DeadDrops[i].Storage == storage)
                    return DeadDrop.DeadDrops[i];
            return null;
        }

        public static bool IsEmpty(DeadDrop drop) => drop == null || drop.Storage == null || !Has(drop, null);

        /// <summary>Whether that item lies in the drop, or anything at all.</summary>
        public static bool Has(DeadDrop drop, string item)
        {
            for (int i = 0; drop != null && drop.Storage != null && i < drop.Storage.ItemSlots.Count; i++)
            {
                ItemInstance inside = drop.Storage.ItemSlots[i].ItemInstance;
                if (inside != null && inside.Quantity > 0 && (item == null || inside.ID == item))
                    return true;
            }
            return false;
        }

        /// <summary>Why nothing can be hidden here, as a word for the texts. Null when it can.</summary>
        public static string WhyNot(DeadDrop drop)
        {
            if (drop == null || drop.Storage == null)
                return "where";
            // The story counts what lies in some drops, and its first errand points at any drop with something in it.
            if (!string.IsNullOrEmpty(drop.ItemCountVariable) || !IsStoryPast())
                return "story";
            for (int i = 0; i < DeaddropQuest.DeaddropQuests.Count; i++)
            {
                DeaddropQuest q = DeaddropQuest.DeaddropQuests[i];
                if (q != null && q.State == EQuestState.Active && q.Drop == drop)
                    return "full";
            }
            return IsEmpty(drop) ? null : "full";
        }

        private static bool IsStoryPast()
        {
            Quest_GearingUp first = UnityEngine.Object.FindObjectOfType<Quest_GearingUp>(true);
            if (first == null || first.State == EQuestState.Completed)
                return true;
            // Games that started without the introduction never begin this errand.
            BaseVariable ordered = NetworkSingleton<VariableDatabase>.Instance?.GetVariable("Deaddrops_Ordered");
            return first.State == EQuestState.Inactive && ordered != null
                && float.TryParse(ordered.GetValue()?.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float count) && count > 0f;
        }

        // A single item is worth too little for the cartel anyway. This keeps it that way.
        private static void LeaveGifts(ref DeadDrop __result)
        {
            if (__result != null && Hides(__result.Storage))
                __result = null;
        }

        // ---- Host ----

        /// <summary>Hands a request to the host, who may be this player. False when there is no host to ask.</summary>
        public static bool ToHost(params string[] parts)
        {
            string body = string.Join("\n", parts);
            if (!InstanceFinder.IsServer)
                return AskHost.Send(Ask, body);
            OnAsk(Net.LocalName, body);
            return true;
        }

        private static void OnAsk(string from, string body)
        {
            string[] f = body.Split('\n');
            if (!_loaded)
            {
                if (f[0] == "hide" && f.Length > 1)
                    Respond(from, "no\n" + f[1] + "\nlater");
                return;
            }
            if (f[0] == "hide" && f.Length == 7)
            {
                string why = _all.Exists(g => g.From == from) ? "one"
                    : f[2] == from || !Peers.IsHere(f[2]) || f[2] != Net.LocalName && !Peers.Ready(f[2]) ? "who"
                    : _all.Exists(g => g.Drop == f[3]) ? "full"
                    : PersistentSingleton<SaveManager>.Instance?.IsSaving == true ? "later"
                    : !Registry.ItemExists(f[4]) ? "later" : WhyNot(FindDrop(f[3]));
                if (why == null)
                    _all.Add(new Gift { Id = f[1], From = from, To = f[2], Drop = f[3], Item = f[4], Clue = Cut(f[5]), Note = Cut(f[6]), Until = Time.unscaledTime + ReserveSeconds });
                Respond(from, why == null ? "go\n" + f[1] : "no\n" + f[1] + "\n" + why);
            }
            else if (f[0] == "cancel" && f.Length == 2 && _all.Find(g => g.Id == f[1] && g.From == from) is Gift taken)
            {
                bool placed = taken.Placed;
                End(taken);
                if (placed)
                    AddNews(taken.To, "back", taken);
                TellBoth(taken);
            }
            else if (f[0] == "found" && f.Length == 2 && _all.Find(g => g.Id == f[1] && g.To == from) is Gift found)
            {
                End(found);
                AddNews(found.From, "found", found);
                TellBoth(found);
            }
        }

        private static string Cut(string text) => text.Length > GiftPages.MaxText ? text.Substring(0, GiftPages.MaxText) : text;

        private static void Respond(string to, string body)
        {
            if (to == Net.LocalName)
                GiftPages.OnReply(body);
            else
                Mail.Send(to, Reply, body);
        }

        private static int Today => NetworkSingleton<TimeManager>.Instance?.ElapsedDays ?? 0;

        private static void Load()
        {
            if (_loaded || !Store.Ready || !Peers.WorldReady)
                return;
            _loaded = true;
            try
            {
                string gifts = Store.Get(StoreKey), news = Store.Get(NewsKey);
                if (news.Length > 0)
                    foreach (KeyValuePair<string, List<News>> n in JsonSerializer.Deserialize<Dictionary<string, List<News>>>(news))
                        Untold[n.Key] = n.Value;
                if (gifts.Length > 0)
                    foreach (Gift g in JsonSerializer.Deserialize<List<Gift>>(gifts))
                        // An older save may not have the item in there yet, or not any more.
                        if (Has(FindDrop(g.Drop), g.Item))
                        {
                            g.Placed = true;
                            _all.Add(g);
                        }
            }
            catch (JsonException e)
            {
                Mod.Log.Warning("The hidden gifts could not be read: " + e.Message);
            }
            Remember();
            Tell(Net.LocalName);
        }

        private static void Remember()
        {
            List<Gift> placed = _all.FindAll(g => g.Placed);
            Store.Set(StoreKey, placed.Count > 0 ? JsonSerializer.Serialize(placed) : "");
            Store.Set(NewsKey, Untold.Count > 0 ? JsonSerializer.Serialize(Untold) : "");
        }

        private static void Check()
        {
            if (!_loaded)
                return;
            float now = Time.unscaledTime;
            foreach (Gift g in _all.ToArray())
            {
                DeadDrop drop = FindDrop(g.Drop);
                if (!Has(drop, g.Item))
                {
                    if (!g.Placed)
                    {
                        if (now > g.Until)
                            _all.Remove(g);
                        continue;
                    }
                    if (g.MissingSince < 0f)
                        g.MissingSince = now;
                    // The finder's own word usually arrives in this time.
                    if (now - g.MissingSince >= GoneSeconds)
                        Miss(g);
                    continue;
                }
                g.MissingSince = -1f;
                if (drop.Storage.CurrentPlayerAccessor != null)
                    g.LastInside = drop.Storage.CurrentPlayerAccessor.PlayerName;
                if (!g.Placed)
                {
                    g.Placed = true;
                    g.Day = Today;
                    g.LastInside = "";
                    TellBoth(g);
                }
                else if (Today - g.Day >= Days)
                {
                    End(g);
                    AddNews(g.From, "late", g);
                    AddNews(g.To, "late", g);
                    TellBoth(g);
                }
            }
        }

        private static void Miss(Gift g)
        {
            End(g);
            if (g.LastInside == g.To)
            {
                AddNews(g.From, "found", g);
            }
            else if (g.LastInside == g.From)
            {
                AddNews(g.To, "back", g);
            }
            else
            {
                AddNews(g.From, "gone", g);
                AddNews(g.To, "gone", g);
            }
            TellBoth(g);
        }

        private static void End(Gift g)
        {
            _all.Remove(g);
            Quiet.Add(g.Drop);
        }

        private static void AddNews(string who, string what, Gift gift)
        {
            if (!Untold.TryGetValue(who, out List<News> list))
                Untold[who] = list = new List<News>();
            list.Add(new News { What = what, Gift = gift });
        }

        private static void TellBoth(Gift g)
        {
            Remember();
            Tell(g.From);
            Tell(g.To);
        }

        private static void Tell(string who)
        {
            if (!_loaded)
                return;
            var state = new State { Number = ++_number, Gifts = _all.FindAll(g => g.Placed && (g.From == who || g.To == who)) };
            if (Untold.TryGetValue(who, out List<News> news))
                state.News = new List<News>(news);
            if (who == Net.LocalName)
            {
                Untold.Remove(who);
                Remember();
                OnState(state);
            }
            else if (Peers.Ready(who) && Peers.IsHere(who))
            {
                // Taken off the pile for now, so a second message does not say it again, and put back if it never arrives.
                Untold.Remove(who);
                Mail.Send(who, Answer, JsonSerializer.Serialize(state), Remember, () =>
                {
                    if (!_loaded || state.News.Count == 0)
                        return;
                    if (Untold.TryGetValue(who, out List<News> since))
                        state.News.AddRange(since);
                    Untold[who] = state.News;
                    Remember();
                });
            }
        }

        // ---- Everybody ----

        private static void OnState(State state)
        {
            if (state == null)
                return;
            if (state.Number > _seen)
            {
                _seen = state.Number;
                List<Gift> before = _mine;
                _mine = state.Gifts;
                foreach (Gift g in before)
                    if (!_mine.Exists(m => m.Id == g.Id))
                    {
                        Quiet.Add(g.Drop);
                        GiftSearch.Ended(g);
                    }
                foreach (Gift g in _mine)
                    if (g.To == Net.LocalName)
                        GiftSearch.Announce(g);
                    else
                        GiftPages.Confirmed(g);
            }
            foreach (News n in state.News)
                Say(n.What, n.Gift);
            Panel.Refresh();
        }

        private static void Say(string what, Gift g)
        {
            bool mine = g.From == Net.LocalName;
            string from = Ui.Name(g.From), to = Ui.Name(g.To), item = Bag.NameOf(g.Item), where = Place(g);
            switch (what)
            {
                case "found":
                    Feed.System(Text.Pick($"{to} found your gift ♥", $"{to} achou o seu presente ♥"));
                    Effects.Fanfare();
                    Effects.ConfettiFor(Player.Local);
                    break;
                case "back" when !GiftSearch.WasOpened(g):
                    Feed.System(Text.Pick($"{from}'s gift is not hidden any more", $"O presente de {from} não tá mais escondido"));
                    break;
                case "gone":
                    Feed.System(mine
                        ? Text.Pick($"Somebody got to your gift for {to} first. It was: {item}", $"Alguém pegou antes o seu presente pra {to}. Era: {item}")
                        : Text.Pick($"Somebody was faster. {from} had left you: {item}", $"Alguém foi mais rápido. {from} tinha deixado pra você: {item}"));
                    break;
                case "late":
                    Feed.System(mine
                        ? Text.Pick($"{to} never found your gift. The {item} is still here: {where}", $"{to} não achou o seu presente. Ainda tá lá ({item}): {where}")
                        : Text.Pick($"The gift from {from} is still waiting here: {where}", $"O presente de {from} ainda tá te esperando aqui: {where}"));
                    break;
            }
        }

        /// <summary>The drop's name and what the game says about where it is.</summary>
        public static string Place(Gift g)
        {
            DeadDrop drop = FindDrop(g.Drop);
            return drop == null ? "?" : $"{drop.Name} ({drop.Description})";
        }

        public static string Region(Gift g)
        {
            DeadDrop drop = FindDrop(g.Drop);
            Il2CppScheduleOne.Map.MapRegionData region = drop != null ? Singleton<Il2CppScheduleOne.Map.Map>.Instance?.GetRegionData(drop.Region) : null;
            return region != null ? region.Name : "";
        }
    }
}
