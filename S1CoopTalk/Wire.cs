using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppFishNet;
using Il2CppScheduleOne.PlayerScripts;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// Messages on the game's own connection, for everything that moves items or money. They arrive once, in order, and
    /// after every inventory change made before them, which the lobby and the direct link cannot promise. They travel as
    /// values of the player, a message the game already has; copies without this mod only note an unknown name in their log.
    /// </summary>
    public static class Wire
    {
        /// <summary>The address of whoever hosts.</summary>
        public const string Host = "";

        private const string Mark = "s1ct.", Hello = "hi";
        private const float HelloEvery = 2f, StillHereEvery = 10f;

        private static readonly Dictionary<string, Action<string, string>> Handlers = new Dictionary<string, Action<string, string>>();
        private static readonly HashSet<string> Listening = new HashSet<string>();
        private static bool _hostAnswered;
        private static float _nextHello;

        public static void Install()
        {
            // The short version is the one both sides really call after unpacking a message.
            Repairs.PatchMethod(AccessTools.Method(typeof(Player), nameof(Player.ReceiveValue), new[] { typeof(string), typeof(string) }),
                typeof(Wire), prefix: nameof(Receive));
            Lifecycle.Leaving += p => Listening.Remove(p.PlayerName);
            On(Hello, (from, body) =>
            {
                if (!InstanceFinder.IsServer)
                {
                    _hostAnswered = true;
                    return;
                }
                Listening.Add(from);
                Send(from, Hello, "");
            });
        }

        public static void Reset()
        {
            Listening.Clear();
            _hostAnswered = false;
            _nextHello = 0f;
        }

        public static void Tick()
        {
            if (InstanceFinder.IsServer || Time.unscaledTime < _nextHello || !Peers.WorldReady || !Peers.HostReady)
                return;
            // Also after the answer: after a quick return the host may only now notice that the old connection is gone, and
            // forgets the name with it.
            _nextHello = Time.unscaledTime + (_hostAnswered ? StillHereEvery : HelloEvery);
            Send(Host, Hello, "");
        }

        public static void On(string type, Action<string, string> handler) => Handlers[type] = handler;

        /// <summary>Messages to this player arrive. Takes a moment after joining.</summary>
        public static bool Ready(string who) =>
            who == Net.LocalName || (InstanceFinder.IsServer ? Listening.Contains(who) : _hostAnswered && (who == Host || Peers.Ready(who)));

        public static void Send(string to, string type, string body)
        {
            if (to == Net.LocalName || (to == Host && InstanceFinder.IsServer))
                Handle(Net.LocalName, type, body);
            else if (InstanceFinder.IsServer)
                Deliver(to, type, Net.LocalName, body);
            else if (Player.Local != null)
                Player.Local.RpcWriter___Server_SendValue_3589193952(Mark + type, to + "\n" + body, false);
        }

        private static void Deliver(string to, string type, string from, string body)
        {
            Player p = Peers.Find(to);
            if (p != null && p.Owner != null && p.Owner.IsActive)
                p.RpcWriter___Target_ReceiveValue_3895153758(p.Owner, Mark + type, from + "\n" + body);
        }

        private static bool Receive(Player __instance, string __0, string __1)
        {
            if (__0 == null || !__0.StartsWith(Mark, StringComparison.Ordinal))
                return true;
            try
            {
                string type = __0.Substring(Mark.Length);
                int cut = __1.IndexOf('\n');
                string name = __1.Substring(0, cut), body = __1.Substring(cut + 1);
                if (!InstanceFinder.IsServer)
                    Handle(name, type, body);
                else if (name == Host || name == Net.LocalName)
                    Handle(__instance.PlayerName, type, body);
                else
                    Deliver(name, type, __instance.PlayerName, body);
            }
            catch (Exception e)
            {
                Mod.Log.Error($"A message could not be read ({__0}): {e}");
            }
            return false;
        }

        private static void Handle(string from, string type, string body)
        {
            if (!Handlers.TryGetValue(type, out Action<string, string> handler))
                return;
            try
            {
                handler(from, body);
            }
            catch (Exception e)
            {
                Mod.Log.Error($"{type} from {from}: {e}");
            }
        }
    }
}
