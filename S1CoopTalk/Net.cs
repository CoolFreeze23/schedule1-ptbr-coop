using System;
using System.Collections.Generic;
using System.Text;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Networking;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppSteamworks;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// Steam lobby chat transport, UTF-8 over the Steam API. The game stopped using lobby chat in 0.4.8, so this
    /// listens for the messages itself.
    /// </summary>
    public static class Net
    {
        public const string Hello = "hi", HelloBack = "hb", Line = "ln", Choice = "ch", Bubble = "bb",
            CallStart = "cs", CallLine = "cl", Sale = "sl", Arrested = "ar", Died = "di",
            ActivityEnd = "en", WantedOn = "w1", WantedOff = "w0", PingMark = "pg", Saved = "sv",
            ChatLine = "tx", CashSend = "c1", ResyncAsk = "rq",
            SupplierDone = "su", ItemBack = "ib", HelloAsk = "hq";

        private static readonly Dictionary<string, Action<string, string, string, string>> Handlers = new Dictionary<string, Action<string, string, string, string>>();

        /// <summary>What to do with a kind of message: (from, first, second, body).</summary>
        public static void On(string type, Action<string, string, string, string> handler) => Handlers[type] = handler;

        public static void Dispatch(string[] f)
        {
            if (!Handlers.TryGetValue(f[0], out Action<string, string, string, string> handler))
                return;
            try
            {
                handler(f[1], f[2], f[3], f[4]);
            }
            catch (Exception e)
            {
                Mod.Log.Error($"Message {f[0]} failed: {e}");
            }
        }

        private const string Magic = "S1CT1";
        private const char Sep = '\u001f';
        /// <summary>A packed message longer than this arrives cut off.</summary>
        public const int MaxBytes = 3900;
        private const int FieldCount = 5;

        public static string LocalName
        {
            get
            {
                try
                {
                    return Player.Local != null ? Player.Local.PlayerName : "?";
                }
                catch
                {
                    return "?";
                }
            }
        }

        /// <summary>A message exactly as it travels, for sending it another way than through the lobby.</summary>
        public static string Pack(string type, string who, string npcId, string npcName, string body) =>
            string.Join(Sep, Magic, type, who ?? "", npcId ?? "", npcName ?? "", body ?? "");

        /// <summary>Takes in a packed message.</summary>
        public static void Deliver(string payload)
        {
            string[] parts = payload.Split(Sep, FieldCount + 1);
            if (parts.Length != FieldCount + 1 || parts[0] != Magic)
                return;
            var fields = new string[FieldCount];
            Array.Copy(parts, 1, fields, 0, FieldCount);
            Mod.Receive(fields);
        }

        public static bool InLobby(ulong steamId)
        {
            ulong lobby = CurrentLobby();
            if (lobby == 0UL)
                return false;
            var id = new CSteamID(lobby);
            int count = SteamMatchmaking.GetNumLobbyMembers(id);
            for (int i = 0; i < count; i++)
                if (SteamMatchmaking.GetLobbyMemberByIndex(id, i).m_SteamID == steamId)
                    return true;
            return false;
        }

        // Lobby.LobbyID is never assigned in this build; the ID lives in the Steam service.
        private static ulong CurrentLobby()
        {
            Lobby lobby = PersistentSingleton<Lobby>.Instance;
            if (lobby == null || lobby._lobbyService == null)
                return 0UL;
            SteamLobbyService service = lobby._lobbyService.TryCast<SteamLobbyService>();
            return service != null ? service._lobbyID : 0UL;
        }

        // Steam stops delivering once the callback object is collected.
        private static Callback<LobbyChatMsg_t> _listener;
        private static bool _listenFailed;

        /// <summary>Sends what is waiting and starts listening as soon as the game has connected to Steam.</summary>
        public static void Tick()
        {
            Flush();
            if (_listener != null || _listenFailed || !global::Il2Cpp.SteamManager.Initialized)
                return;
            try
            {
                _listener = Callback<LobbyChatMsg_t>.Create(new Action<LobbyChatMsg_t>(OnChat));
                Mod.Log.Msg("Listening for messages from other players");
            }
            catch (Exception e)
            {
                _listenFailed = true;
                Mod.Log.Error("Cannot listen for lobby messages, sync is off: " + e);
            }
        }

        // Too many lobby messages at once get lost on the way, so a burst leaves spread out over a few seconds.
        private const float PerSecond = 4f, Burst = 8f, RetrySeconds = 1f;
        private const int MaxWaiting = 300, MaxTries = 5;
        private static readonly Queue<string> Waiting = new Queue<string>();
        private static float _credit = Burst, _creditAt, _retryAt;
        private static int _tries;

        public static void Send(string type, string who, string npcId, string npcName, string body)
        {
            if (Waiting.Count >= MaxWaiting)
                return;
            Waiting.Enqueue(Pack(type, who, npcId, npcName, body));
            Flush();
        }

        /// <summary>Another scene, another session: what was still waiting is for nobody now.</summary>
        public static void Reset()
        {
            Waiting.Clear();
            _tries = 0;
        }

        private static void Flush()
        {
            float now = Time.unscaledTime;
            _credit = Mathf.Min(Burst, _credit + (now - _creditAt) * PerSecond);
            _creditAt = now;
            while (Waiting.Count > 0 && _credit >= 1f && now >= _retryAt)
            {
                if (!Transmit(Waiting.Peek()) && ++_tries < MaxTries)
                {
                    _retryAt = now + RetrySeconds;
                    return;
                }
                _tries = 0;
                _credit--;
                Waiting.Dequeue();
            }
        }

        private static bool Transmit(string payload)
        {
#if DEVUDP
            DevLink.Send(payload);
#endif
            try
            {
                ulong lobby = CurrentLobby();
                if (lobby == 0UL)
                    return true; // Playing alone: nobody to tell.

                byte[] raw = Encoding.UTF8.GetBytes(payload);
                if (raw.Length > MaxBytes)
                    Mod.Log.Warning($"Message {payload.Split(Sep)[1]} is too long and arrives cut off");
                int length = Math.Min(raw.Length, MaxBytes);
                var buffer = new Il2CppStructArray<byte>(length);
                for (int i = 0; i < length; i++)
                    buffer[i] = raw[i];
                _sent++;
                return _lastSendOk = SteamMatchmaking.SendLobbyChatMsg(new CSteamID(lobby), buffer, length);
            }
            catch (Exception e)
            {
                Mod.Log.Warning("Send failed: " + e.Message);
                return true;
            }
        }

        private static bool _lastSendOk;
        private static int _sent, _received, _ours;

        /// <summary>Connection state for troubleshooting.</summary>
        public static string Diag()
        {
            ulong lobby = CurrentLobby();
            return $"lobby={lobby} sent={_sent} lastOk={_lastSendOk} received={_received} ours={_ours}";
        }

        private static void OnChat(LobbyChatMsg_t result)
        {
            _received++;
            try
            {
                var buffer = new Il2CppStructArray<byte>(4096);
                CSteamID user;
                EChatEntryType kind;
                int n = SteamMatchmaking.GetLobbyChatEntry(new CSteamID(result.m_ulSteamIDLobby), (int)result.m_iChatID, out user, buffer, buffer.Length, out kind);
                if (n < Magic.Length + 1)
                    return;

                byte[] raw = new byte[n];
                for (int i = 0; i < n; i++)
                    raw[i] = buffer[i];
                for (int i = 0; i < Magic.Length; i++)
                    if (raw[i] != Magic[i])
                        return;

                _ours++;
                bool mine = user.m_SteamID == SteamUser.GetSteamID().m_SteamID;
                if (mine && !Mod.Echo.Value)
                    return;

                Deliver(Encoding.UTF8.GetString(raw));
            }
            catch (Exception e)
            {
                Mod.Log.Warning("Receive failed: " + e.Message);
            }
        }
    }
}
