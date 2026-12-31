using System;
using Il2CppFishNet;

namespace S1CoopTalk
{
    /// <summary>Requests to the player who runs the game. Messages go to names, and only the host knows who that is.</summary>
    public static class AskHost
    {
        private const string Hello = "shop.host";

        private static string _name;

        public static void Install()
        {
            Mail.On(Hello, (from, body) => _name = from);
            Peers.Arrived += who =>
            {
                if (InstanceFinder.IsServer)
                    Mail.Send(who, Hello, "");
            };
        }

        public static void Reset() => _name = null;

        public static bool Possible => !InstanceFinder.IsServer && Peers.HostReady && _name != null && Peers.IsHere(_name);

        /// <summary>For guests. False when there is nobody to ask yet.</summary>
        public static bool Send(string mail, string body, Action done = null, Action failed = null, float giveUpAfter = 600f)
        {
            if (!Possible)
                return false;
            Mail.Send(_name, mail, body, done, failed, giveUpAfter);
            return true;
        }

        public static void TellWhyNot() =>
            Feed.System(Text.Pick("The host needs the newest S1 Co-op Talk for this", "O host precisa do S1 Co-op Talk mais novo pra isso"));
    }
}
