using System;
using System.Collections.Generic;
using System.Text;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppSteamworks;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// A direct Steam connection to the other players, for what the lobby chat is too slow or too small for: pictures,
    /// copies of a save and fast games. It may not come up at all, so everything that uses it asks Good first.
    /// </summary>
    public static class Link
    {
        public const int MaxFast = 1100, MaxSafe = 60000;

        private const int Channel = 47, HeadBytes = 5, MaxErrors = 3, PacketsPerFrame = 40;
        private const byte Ping = 1, Pong = 2, Message = 3;
        private const float FirstPings = 1f, LaterPings = 4f, LostAfter = 13f, TrySeconds = 25f, RestSeconds = 60f, ShortRest = 8f, GoneSeconds = 10f;
        private static readonly byte[] Magic = { (byte)'S', (byte)'1', (byte)'L', 1 };

        private sealed class Partner
        {
            public ulong Id;
            public float TryUntil, NextPing, HeardAt = -999f, RoundTrip = -1f, MissingSince = -1f;
        }

        private static readonly Dictionary<string, Partner> Partners = new Dictionary<string, Partner>();
        private static readonly Dictionary<byte, Action<string, byte[]>> Handlers = new Dictionary<byte, Action<string, byte[]>>();
        private static int _errors;

        /// <summary>What to do with a kind of packet: (from, content). Kinds below 16 belong to the link itself.</summary>
        public static void On(byte kind, Action<string, byte[]> handler) => Handlers[kind] = handler;

        public static void Install()
        {
            Peers.Arrived += Begin;
            Handlers[Ping] = OnPing;
            Handlers[Pong] = OnPong;
            Handlers[Message] = (from, data) => Net.Deliver(Encoding.UTF8.GetString(data));
        }

        /// <summary>The other side answered over the direct connection a moment ago.</summary>
        public static bool Good(string who) => Partners.TryGetValue(who, out Partner p) && Time.unscaledTime - p.HeardAt < LostAfter;

        /// <summary>Seconds for a message to go there and come back, or -1 when unknown.</summary>
        public static float RoundTrip(string who) => Good(who) ? Partners[who].RoundTrip : -1f;

        /// <summary>
        /// Safe packets arrive in order, up to MaxSafe bytes. Fast ones may get lost, up to MaxFast bytes. False means it
        /// was not sent.
        /// </summary>
        public static bool Send(string to, byte kind, byte[] data, bool safe)
        {
            if (!Good(to) || data.Length > (safe ? MaxSafe : MaxFast))
                return false;
            return Deliver(to, kind, data, safe);
        }

        /// <summary>One of the mod's normal messages, over the direct connection.</summary>
        public static bool SendMessage(string to, string payload) => Send(to, Message, Encoding.UTF8.GetBytes(payload), true);

        private static void Begin(string who)
        {
            ulong id = Peers.SteamId(who);
            if (id != 0UL)
                Partners[who] = new Partner { Id = id, TryUntil = Time.unscaledTime + TrySeconds };
        }

        private static void OnPing(string from, byte[] data)
        {
            Deliver(from, Pong, data, false);
            // They get through to here, so it is worth trying the other way now.
            if (Good(from) || !Partners.TryGetValue(from, out Partner p))
                return;
            p.NextPing = Mathf.Min(p.NextPing, Time.unscaledTime + FirstPings);
            p.TryUntil = Mathf.Max(p.TryUntil, Time.unscaledTime + TrySeconds);
        }

        private static void OnPong(string from, byte[] data)
        {
            if (data.Length != 4 || !Partners.TryGetValue(from, out Partner p))
                return;
            float took = Time.unscaledTime - BitConverter.ToSingle(data, 0);
            if (took < 0f || took > LostAfter)
                return;
            if (!Good(from))
                Mod.Log.Msg($"Direct connection is up, {Mathf.RoundToInt(took * 1000f)} ms");
            p.HeardAt = Time.unscaledTime;
            p.RoundTrip = p.RoundTrip < 0f ? took : Mathf.Lerp(p.RoundTrip, took, 0.3f);
        }

        public static void Tick()
        {
            if (_errors >= MaxErrors)
                return;
            try
            {
                Listen();
                float now = Time.unscaledTime;
                foreach (string who in new List<string>(Partners.Keys))
                {
                    Partner p = Partners[who];
                    p.MissingSince = Peers.IsHere(who) ? -1f : p.MissingSince < 0f ? now : p.MissingSince;
                    if (p.MissingSince >= 0f && now - p.MissingSince > GoneSeconds)
                    {
                        Partners.Remove(who);
                        Close(p.Id);
                        continue;
                    }
                    bool good = Good(who);
                    // A connection that breaks later gets the full time to come back too.
                    if (good)
                        p.TryUntil = now + TrySeconds;
                    if (now < p.NextPing)
                        continue;
                    // When nothing answers, try for a while and then again every minute, or sooner if it has worked before.
                    if (!good && now > p.TryUntil)
                    {
                        p.NextPing = now + (p.RoundTrip < 0f ? RestSeconds : ShortRest);
                        p.TryUntil = p.NextPing + TrySeconds;
                        continue;
                    }
                    p.NextPing = now + (good ? LaterPings : FirstPings);
                    // Steam throws fast packets away until the connection exists, so the first ones go the safe way.
                    Deliver(who, Ping, BitConverter.GetBytes(now), !good);
                }
            }
            catch (Exception e)
            {
                Fail(e);
            }
        }

        public static void Reset()
        {
            foreach (Partner p in Partners.Values)
                Close(p.Id);
            Partners.Clear();
            _errors = 0;
        }

        private static void Fail(Exception e)
        {
            if (++_errors <= MaxErrors)
                Mod.Log.Warning($"Direct connection{(_errors == MaxErrors ? " is off until the next session" : "")}: {e.Message}");
        }

        private static void Take(string from, byte[] raw)
        {
            if (raw.Length < HeadBytes)
                return;
            for (int i = 0; i < Magic.Length; i++)
                if (raw[i] != Magic[i])
                    return;
            if (!Handlers.TryGetValue(raw[Magic.Length], out Action<string, byte[]> handler))
                return;
            var data = new byte[raw.Length - HeadBytes];
            Buffer.BlockCopy(raw, HeadBytes, data, 0, data.Length);
            try
            {
                handler(from, data);
            }
            catch (Exception e)
            {
                Mod.Log.Error($"Packet {raw[Magic.Length]} failed: {e}");
            }
        }

        private static byte[] Pack(byte kind, byte[] data)
        {
            var raw = new byte[HeadBytes + data.Length];
            Buffer.BlockCopy(Magic, 0, raw, 0, Magic.Length);
            raw[Magic.Length] = kind;
            Buffer.BlockCopy(data, 0, raw, HeadBytes, data.Length);
            return raw;
        }

#if DEVUDP
        public static void DevReceive(byte[] raw)
        {
            Player other = Peers.Others().Count > 0 ? Peers.Others()[0] : null;
            if (other != null)
                Take(other.PlayerName, raw);
        }

        private static bool Deliver(string to, byte kind, byte[] data, bool safe)
        {
            DevLink.SendRaw(Pack(kind, data), safe);
            return true;
        }

        private static void Listen() { }
        private static void Close(ulong id) { }
#else
        // Steam stops calling once the object is collected.
        private static Callback<P2PSessionRequest_t> _requests;

        private static bool Deliver(string to, byte kind, byte[] data, bool safe)
        {
            if (_errors >= MaxErrors || !Partners.TryGetValue(to, out Partner p))
                return false;
            try
            {
                byte[] raw = Pack(kind, data);
                return SteamNetworking.SendP2PPacket(new CSteamID(p.Id), new Il2CppStructArray<byte>(raw), (uint)raw.Length,
                    safe ? EP2PSend.k_EP2PSendReliable : EP2PSend.k_EP2PSendUnreliableNoDelay, Channel);
            }
            catch (Exception e)
            {
                Fail(e);
                return false;
            }
        }

        private static void Listen()
        {
            if (!global::Il2Cpp.SteamManager.Initialized)
                return;
            if (_requests == null)
            {
                _requests = Callback<P2PSessionRequest_t>.Create(new Action<P2PSessionRequest_t>(OnRequest));
                SteamNetworking.AllowP2PPacketRelay(true);
            }
            for (int i = 0; i < PacketsPerFrame && SteamNetworking.IsP2PPacketAvailable(out uint size, Channel); i++)
            {
                var buffer = new Il2CppStructArray<byte>((int)size);
                if (!SteamNetworking.ReadP2PPacket(buffer, size, out uint got, out CSteamID from, Channel))
                    return;
                foreach (KeyValuePair<string, Partner> p in Partners)
                    if (p.Value.Id == from.m_SteamID)
                    {
                        byte[] raw = buffer;
                        if (got < raw.Length)
                            Array.Resize(ref raw, (int)got);
                        Take(p.Key, raw);
                        break;
                    }
            }
        }

        // Only people in the same lobby may connect.
        private static void OnRequest(P2PSessionRequest_t request)
        {
            try
            {
                if (Net.InLobby(request.m_steamIDRemote.m_SteamID))
                    SteamNetworking.AcceptP2PSessionWithUser(request.m_steamIDRemote);
            }
            catch (Exception e)
            {
                Fail(e);
            }
        }

        private static void Close(ulong id)
        {
            try
            {
                SteamNetworking.CloseP2PChannelWithUser(new CSteamID(id), Channel);
            }
            catch (Exception e)
            {
                Fail(e);
            }
        }
#endif
    }
}
