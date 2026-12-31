using System;
using Il2CppFishNet;
using Il2CppFishNet.Connection;
using Il2CppScheduleOne.Economy;
using Il2CppScheduleOne.Messaging;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.Quests;

namespace S1CoopTalk
{
    /// <summary>
    /// Who answered a customer's offer. Only the host can tell for sure: every answer runs through their game, together
    /// with the connection it came from.
    /// </summary>
    public static class Offers
    {
        private static bool _installed;
        private static NetworkConnection _sender;

        /// <summary>On the host, after an offer was accepted: (player, customer, deal).</summary>
        public static event Action<string, Customer, Contract> Accepted;

        /// <summary>On the host, after a counteroffer was judged: (player, customer, whether the customer agreed).</summary>
        public static event Action<string, Customer, bool> Countered;

        /// <summary>On the host, after an offer was turned down: (player, customer).</summary>
        public static event Action<string, Customer> Refused;

        /// <summary>More than one feature builds on this, so it can be asked for twice.</summary>
        public static void Install()
        {
            if (_installed)
                return;
            _installed = true;
            Type self = typeof(Offers);
            Repairs.Patch(typeof(Customer), "RpcReader___Server_SendContractAccepted", self, prefix: nameof(NoteSender), finalizer: nameof(ForgetSender));
            Repairs.Patch(typeof(Customer), "RpcReader___Server_ProcessCounterOfferServerSide", self, prefix: nameof(NoteSender), finalizer: nameof(ForgetSender));
            Repairs.Patch(typeof(MessagingManager), "RpcReader___Server_SendResponse_Server", self, prefix: nameof(NoteSender), finalizer: nameof(ForgetSender));
            Repairs.Patch(typeof(Customer), nameof(Customer.ContractAccepted), self, postfix: nameof(AfterAccepted));
            Repairs.Patch(typeof(Customer), "RpcLogic___ProcessCounterOfferServerSide", self, prefix: nameof(BeforeCounter), postfix: nameof(AfterCounter));
            Repairs.Patch(typeof(Customer), nameof(Customer.ContractRejected), self, prefix: nameof(BeforeRefused), postfix: nameof(AfterRefused));
        }

        private static void NoteSender(NetworkConnection __2) => _sender = __2;

        private static Exception ForgetSender(Exception __exception)
        {
            _sender = null;
            return __exception;
        }

        private static string NameOf(NetworkConnection conn)
        {
            if (conn != null && Player.PlayerList != null)
                foreach (Player p in Player.PlayerList)
                    if (p != null && p.Owner != null && p.Owner.ClientId == conn.ClientId)
                        return p.PlayerName;
            return "";
        }

        // Without a deal the offer was gone already, for example because the other player was faster. Dealers accept
        // through the same method.
        private static void AfterAccepted(Customer __instance, Contract __result, Dealer __2)
        {
            try
            {
                string who = NameOf(_sender);
                if (who.Length > 0 && __result != null && __2 == null)
                    Parts.Raise(Accepted, who, __instance, __result);
            }
            catch (Exception e)
            {
                Mod.Log.Error("Accepted offer: " + e);
            }
        }

        // The game only looks at the product here. A counteroffer that comes too late would run into an offer that is
        // gone, or have an agreed one judged again and thrown away.
        private static bool BeforeCounter(Customer __instance, out bool __state)
        {
            __state = __instance.OfferedContractInfo != null && !__instance.OfferedContractInfo.IsCounterOffer;
            return __state;
        }

        private static void AfterCounter(Customer __instance, bool __state)
        {
            try
            {
                ContractInfo now = __instance.OfferedContractInfo;
                string who = NameOf(_sender);
                if (__state && who.Length > 0 && (now == null || now.IsCounterOffer))
                    Parts.Raise(Countered, who, __instance, now != null);
            }
            catch (Exception e)
            {
                Mod.Log.Error("Counteroffer: " + e);
            }
        }

        private static void BeforeRefused(Customer __instance, out bool __state) =>
            __state = InstanceFinder.IsServer && __instance.OfferedContractInfo != null;

        // The host's own answer does not come over the network, so then there is no connection.
        private static void AfterRefused(Customer __instance, bool __state)
        {
            try
            {
                string who = _sender != null ? NameOf(_sender) : Net.LocalName;
                if (__state && who.Length > 0)
                    Parts.Raise(Refused, who, __instance);
            }
            catch (Exception e)
            {
                Mod.Log.Error("Refused offer: " + e);
            }
        }
    }
}
