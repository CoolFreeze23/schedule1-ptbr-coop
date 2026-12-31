using System;
using System.Collections.Generic;
using System.Globalization;
using Il2CppFishNet;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Economy;
using Il2CppScheduleOne.GameTime;
using Il2CppScheduleOne.Messaging;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.Product;
using Il2CppScheduleOne.Quests;
using Il2CppScheduleOne.UI.Phone;
using Il2CppScheduleOne.UI.Phone.Messages;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// Customers write to everybody at once. This shows who is answering an offer, keeps two answers from getting in each
    /// other's way, and tells the others what was agreed. Nothing here ends up in the saved messages.
    /// </summary>
    public static class Replies
    {
        private const string AnsweringNow = "d2", Answered = "replies.done";
        private const string Accept = "ACCEPT_CONTRACT", Reject = "REJECT_CONTRACT";
        private const float PollSeconds = 0.25f, SlowSeconds = 1f, AliveSeconds = 3f, GoneSeconds = 10f;
        private const float AskSeconds = 5f, SecondPress = 0.4f, QuietSeconds = 6f, CrossedSeconds = 10f, SettleSeconds = 1.5f;

        private enum Kind { Accepted, Refused, Countered }

        /// <summary>What another player answered in one conversation.</summary>
        private sealed class Answer
        {
            public Kind Kind;
            public string Who, Products, Price;
            public int Start, Days, Today;
            public bool Settled;
        }

        private static readonly Dictionary<string, (string who, float until)> Holders = new Dictionary<string, (string, float)>();
        private static readonly Dictionary<string, Answer> Answers = new Dictionary<string, Answer>();
        private static readonly Dictionary<string, float> Quiet = new Dictionary<string, float>();

        // This player's own answers of the last seconds, and who turned out to be faster.
        private static readonly Dictionary<string, float> Mine = new Dictionary<string, float>();
        private static readonly Dictionary<string, (string who, float at)> Beaten = new Dictionary<string, (string, float)>();

        private static string _front = "", _told = "", _asked = "", _anyway = "";
        private static float _nextPoll, _nextSlow, _nextAlive, _askedAt, _strandedSince;

        public static void Install()
        {
            Offers.Install();
            Offers.Accepted += (who, customer, deal) => Tell(Kind.Accepted, who, customer, deal);
            Offers.Refused += (who, customer) => Tell(Kind.Refused, who, customer);
            Offers.Countered += (who, customer, agreed) => Tell(Kind.Countered, who, customer);
            Net.On(AnsweringNow, OnAnswering);
            Mail.On(Answered, (from, body) => Learn(body));
            Type self = typeof(Replies);
            Repairs.Patch(typeof(MSGConversation), nameof(MSGConversation.ResponseChosen), self, prefix: nameof(BeforeChosen));
            Repairs.Patch(typeof(Customer), nameof(Customer.PlayerAcceptedContract), self, prefix: nameof(NoteMine));
            Repairs.Patch(typeof(Customer), nameof(Customer.SendCounteroffer), self, prefix: nameof(NoteMine));
            ReadAll.Install();
        }

        public static void Reset()
        {
            Holders.Clear();
            Answers.Clear();
            Quiet.Clear();
            Mine.Clear();
            Beaten.Clear();
            _front = _told = _asked = _anyway = "";
            _nextPoll = _nextSlow = _nextAlive = _askedAt = 0f;
            _strandedSince = -1f;
            ReplyStrip.Reset();
            ReadAll.Reset();
        }

        public static void Tick()
        {
            float now = Time.unscaledTime;
            if (now < _nextPoll)
                return;
            _nextPoll = now + PollSeconds;
            MessagesApp app = PlayerSingleton<MessagesApp>.Instance;
            Phone phone = PlayerSingleton<Phone>.Instance;
            if (app == null || phone == null)
                return;
            bool looking = Peers.Others().Count > 0 && app.isOpen && phone.IsOpen;
            MSGConversation c = looking ? app.currentConversation : null;
            // The game can keep a conversation open behind the list.
            if (c != null && (!c.IsOpen || (app.homePage != null && app.homePage.activeInHierarchy)))
                c = null;

            Follow(c);
            CloseStranded(app, c);
            ReadAll.Tick(looking && c == null ? app : null);
            KeepRead();
            if (now >= _nextSlow)
            {
                _nextSlow = now + SlowSeconds;
                Forget();
            }
        }

        // ---- Who is answering ----

        private static void Follow(MSGConversation c)
        {
            float now = Time.unscaledTime;
            string id = c != null ? c.ConversationId : "";
            if (id != _front)
            {
                _front = id;
                _asked = _anyway = "";
            }
            bool open = c != null && HasOffer(c);
            string holder = open ? HolderOf(id) : "";

            string tell = open && holder.Length == 0 ? id : "";
            if (tell != _told)
            {
                if (_told.Length > 0)
                    Say(_told, false);
                _told = tell;
                _nextAlive = 0f;
            }
            if (_told.Length > 0 && now >= _nextAlive)
            {
                _nextAlive = now + AliveSeconds;
                Say(_told, true);
            }

            if (c == null)
            {
                ReplyStrip.Hide();
                return;
            }
            bool asking = holder.Length > 0 && _asked == id && now - _askedAt < AskSeconds && _anyway != id;
            string who = holder, text = "";
            if (asking)
                text = Text.Pick("Answer anyway?", "Responder mesmo assim?");
            else if (holder.Length > 0)
                text = Text.Pick($"<b>{Ui.Safe(holder)}</b> is answering", $"<b>{Ui.Safe(holder)}</b> tá respondendo");
            else if (Answers.TryGetValue(id, out Answer a))
            {
                who = a.Who;
                text = Describe(a);
            }
            ReplyStrip.Show(c, who, text, asking, holder.Length > 0 && _anyway != id);
        }

        // The host goes first when two open the same conversation at the same moment, then the alphabet decides.
        private static void Say(string id, bool on) => Net.Send(AnsweringNow, Net.LocalName, id, on ? "1" : "0", InstanceFinder.IsServer ? "host" : "");

        private static void OnAnswering(string who, string id, string on, string role)
        {
            if (on != "1")
            {
                if (Holders.TryGetValue(id, out (string who, float until) h) && h.who == who)
                    Holders.Remove(id);
                return;
            }
            bool mineCounts = _told == id && (InstanceFinder.IsServer || (role != "host" && string.CompareOrdinal(Net.LocalName, who) < 0));
            string holder = HolderOf(id);
            if (!mineCounts && (holder.Length == 0 || holder == who))
                Holders[id] = (who, Time.unscaledTime + GoneSeconds);
        }

        private static string HolderOf(string id) =>
            Holders.TryGetValue(id, out (string who, float until) h) && Time.unscaledTime < h.until && Peers.IsHere(h.who) ? h.who : "";

        /// <summary>There is a deal waiting for an answer in it. Other contacts have other buttons.</summary>
        public static bool HasOffer(MSGConversation c)
        {
            if (c.currentResponses != null)
                for (int i = 0; i < c.currentResponses.Count; i++)
                    if (c.currentResponses[i] != null && c.currentResponses[i].Label == Accept)
                        return true;
            return false;
        }

        // Every press on a reply comes through here, and once more on the other PCs without the network flag.
        private static bool BeforeChosen(MSGConversation __instance, Response __0, bool __1)
        {
            try
            {
                if (!__1)
                    return true;
                string id = __instance.ConversationId;
                float now = Time.unscaledTime;
                if (HolderOf(id).Length > 0 && _anyway != id)
                {
                    float since = now - _askedAt;
                    if (_asked != id || since >= AskSeconds)
                    {
                        _asked = id;
                        _askedAt = now;
                        _nextPoll = 0f;
                        return false;
                    }
                    if (since < SecondPress)
                        return false;
                    _anyway = id;
                    _nextPoll = 0f;
                }
                if (__0 != null && __0.Label == Reject)
                    Mine[id] = now;
            }
            catch (Exception e)
            {
                Mod.Log.Error("Reply: " + e);
            }
            return true;
        }

        private static void NoteMine(Customer __instance)
        {
            try
            {
                Mine[ConversationOf(__instance)] = Time.unscaledTime;
            }
            catch (Exception e)
            {
                Mod.Log.Error("Own answer: " + e);
            }
        }

        private static string ConversationOf(Customer customer) =>
            customer.NPC != null && customer.NPC.MSGConversation != null ? customer.NPC.MSGConversation.ConversationId : "";

        // ---- What was answered ----

        // Only the host knows who came first and what the final terms are, so only the host tells.
        private static void Tell(Kind kind, string who, Customer customer, Contract deal = null)
        {
            string id = ConversationOf(customer), products = "", price = "";
            int start = 0, days = 0;
            if (id.Length == 0)
                return;
            if (deal != null)
            {
                var list = new List<string>();
                foreach (ProductList.Entry e in deal.ProductList.entries)
                    list.Add(e.ProductID + ":" + e.Quantity.ToString(CultureInfo.InvariantCulture));
                products = string.Join(",", list);
                price = deal.Payment.ToString(CultureInfo.InvariantCulture);
                start = deal.DeliveryWindow.WindowStartTime;
                days = deal.Expiry.elapsedDays - Today;
            }
            string body = string.Join("|", ((int)kind).ToString(CultureInfo.InvariantCulture), id, products, price,
                start.ToString(CultureInfo.InvariantCulture), days.ToString(CultureInfo.InvariantCulture), who);
            bool heard = false;
            foreach (Player p in Peers.Others())
                if (Peers.Ready(p.PlayerName))
                {
                    heard = true;
                    Mail.Send(p.PlayerName, Answered, body, giveUpAfter: 60f);
                }
            if (heard)
                Learn(body);
        }

        private static void Learn(string body)
        {
            string[] f = body.Split('|', 7);
            if (f.Length != 7 || !int.TryParse(f[0], out int kind) || !Enum.IsDefined(typeof(Kind), kind)
                || !int.TryParse(f[4], out int start) || !int.TryParse(f[5], out int days))
                return;
            string id = f[1], who = f[6];
            float now = Time.unscaledTime;
            Quiet[id] = now + QuietSeconds;
            _nextPoll = 0f;
            if (who == Net.LocalName)
            {
                Mine.Remove(id);
                Beaten.Remove(id);
                Answers.Remove(id);
                return;
            }

            var a = new Answer { Kind = (Kind)kind, Who = who, Products = f[2], Price = f[3], Start = start, Days = days, Today = Today };
            Answers[id] = a;
            if (Holders.TryGetValue(id, out (string who, float until) h) && h.who == who)
                Holders.Remove(id);
            // An answer of this player can still be on its way and count too, after a counteroffer for example.
            if (Mine.TryGetValue(id, out float at) && now - at < CrossedSeconds)
                Beaten[id] = (who, now + SettleSeconds);
            if (ClosePopups(PlayerSingleton<MessagesApp>.Instance, id))
                Feed.System(Describe(a));
        }

        private static int Today => NetworkSingleton<TimeManager>.Instance != null ? NetworkSingleton<TimeManager>.Instance.ElapsedDays : 0;

        private static string Describe(Answer a)
        {
            string who = $"<b>{Ui.Safe(a.Who)}</b>";
            if (a.Kind == Kind.Refused)
                return Text.Pick($"{who} said no", $"{who} recusou");
            if (a.Kind == Kind.Countered)
                return Text.Pick($"{who} made a counteroffer", $"{who} fez uma contraproposta");
            var goods = new List<string>();
            foreach (string p in a.Products.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] item = p.Split(':');
                if (item.Length == 2)
                    goods.Add($"{item[1]}× {Bag.NameOf(item[0])}");
            }
            string what = string.Join(", ", goods), price = Text.Money(a.Price), when = When(a.Start, a.Days);
            return Text.Pick($"{who} closed the deal: {what} for {price}, {when}", $"{who} fechou: {what} por {price}, {when}");
        }

        private static string When(int start, int days)
        {
            if (start < 600)
                return Text.Pick("after midnight", "de madrugada");
            bool today = days <= 0;
            if (start < 1200)
                return today ? Text.Pick("this morning", "hoje de manhã") : Text.Pick("tomorrow morning", "amanhã de manhã");
            if (start < 1800)
                return today ? Text.Pick("this afternoon", "hoje à tarde") : Text.Pick("tomorrow afternoon", "amanhã à tarde");
            return today ? Text.Pick("tonight", "hoje à noite") : Text.Pick("tomorrow night", "amanhã à noite");
        }

        // ---- Tidying up ----

        // The same as pressing Escape in them: nothing is sent.
        private static bool ClosePopups(MessagesApp app, string id)
        {
            if (app == null || app.currentConversation == null || app.currentConversation.ConversationId != id)
                return false;
            bool closed = false;
            if (app.DealWindowSelector != null && app.DealWindowSelector.IsOpen)
            {
                app.DealWindowSelector.SetIsOpen(false);
                closed = true;
            }
            if (app.CounterofferInterface != null && app.CounterofferInterface.IsOpen)
            {
                app.CounterofferInterface.Close();
                closed = true;
            }
            return closed;
        }

        // The offer behind a popup can also run out, and the game leaves the popup standing.
        private static void CloseStranded(MessagesApp app, MSGConversation c)
        {
            bool stranded = c != null && !HasOffer(c)
                && ((app.DealWindowSelector != null && app.DealWindowSelector.IsOpen) || (app.CounterofferInterface != null && app.CounterofferInterface.IsOpen));
            if (!stranded)
                _strandedSince = -1f;
            else if (_strandedSince < 0f)
                _strandedSince = Time.unscaledTime;
            else if (Time.unscaledTime - _strandedSince > SettleSeconds && ClosePopups(app, c.ConversationId))
                Feed.System(Text.Pick("This offer is no longer open", "Essa oferta não tá mais de pé"));
        }

        // The customer's reply comes a moment after the answer. It is no news for anybody, unless there is something new to decide.
        private static void KeepRead()
        {
            if (Quiet.Count == 0)
                return;
            foreach (string id in new List<string>(Quiet.Keys))
            {
                MSGConversation c = Find(id);
                if (c != null && c.uiCreated && !c.Read && !HasOffer(c))
                    c.SetRead(true);
                if (Time.unscaledTime > Quiet[id])
                    Quiet.Remove(id);
            }
        }

        private static MSGConversation Find(string id)
        {
            MessagingManager all = NetworkSingleton<MessagingManager>.Instance;
            return all != null && all.TryGetConversation(id, out MSGConversation c) ? c : null;
        }

        private static void Forget()
        {
            float now = Time.unscaledTime;
            foreach (string id in new List<string>(Beaten.Keys))
                if (now > Beaten[id].at)
                {
                    MSGConversation c = Find(id);
                    string who = Ui.Name(Beaten[id].who), contact = c != null ? Ui.Safe(c.ContactName) : "";
                    Feed.System(Text.Pick($"{who} was faster, {contact} already has an answer", $"{who} respondeu primeiro, {contact} já tá resolvido"));
                    Beaten.Remove(id);
                    Mine.Remove(id);
                }
            foreach (string id in new List<string>(Mine.Keys))
                if (now - Mine[id] > CrossedSeconds && !Beaten.ContainsKey(id))
                    Mine.Remove(id);
            // A line stays until the customer has a new offer, at most for the day.
            foreach (string id in new List<string>(Answers.Keys))
            {
                MSGConversation c = Find(id);
                bool offer = c != null && HasOffer(c);
                Answers[id].Settled |= !offer;
                if (Answers[id].Today != Today || (offer && Answers[id].Settled))
                    Answers.Remove(id);
            }
        }
    }
}
