using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>Test builds only: two game processes on one PC have no shared Steam lobby, so they talk over loopback.</summary>
    public static class DevLink
    {
        private const int PortA = 47811, PortB = 47812;
        private const byte RawMark = 0xFF; // Never the first byte of a text.
        private static UdpClient _udp;
        private static int _peer;

        /// <summary>Pretend network for the direct connection: seconds one way, and the share of fast packets that get lost.</summary>
        public static float Delay, Loss;
        public static bool Off;
        private static readonly Queue<(float at, byte[] raw)> Later = new Queue<(float, byte[])>();

        public static void Start()
        {
            try
            {
                _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, PortA));
                _peer = PortB;
            }
            catch (SocketException)
            {
                _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, PortB));
                _peer = PortA;
            }
            _udp.Client.ReceiveBufferSize = _udp.Client.SendBufferSize = 4 << 20;
            Mod.Log.Msg("DevLink peer port " + _peer);
        }

        /// <summary>Pretend lobby trouble: the next messages of this type vanish, or arrive twice.</summary>
        public static string LoseType = "", RepeatType = "";
        public static int LoseCount, RepeatCount;

        public static void Send(string payload)
        {
            byte[] raw = Encoding.UTF8.GetBytes(payload);
            string type = payload.Split('\u001f')[1];
            if (type == LoseType && LoseCount-- > 0)
                return;
            _udp?.Send(raw, raw.Length, new IPEndPoint(IPAddress.Loopback, _peer));
            if (type == RepeatType && RepeatCount-- > 0)
                _udp?.Send(raw, raw.Length, new IPEndPoint(IPAddress.Loopback, _peer));
        }

        public static void SendRaw(byte[] data, bool safe)
        {
            if (Off || (!safe && UnityEngine.Random.value < Loss))
                return;
            var raw = new byte[data.Length + 1];
            raw[0] = RawMark;
            Buffer.BlockCopy(data, 0, raw, 1, data.Length);
            Later.Enqueue((Time.unscaledTime + Delay, raw));
        }

        public static void Tick()
        {
            while (Later.Count > 0 && Later.Peek().at <= Time.unscaledTime)
            {
                byte[] raw = Later.Dequeue().raw;
                _udp?.Send(raw, raw.Length, new IPEndPoint(IPAddress.Loopback, _peer));
            }
            while (_udp != null && _udp.Available > 0)
            {
                var from = new IPEndPoint(IPAddress.Any, 0);
                byte[] raw;
                try
                {
                    raw = _udp.Receive(ref from);
                }
                catch (SocketException)
                {
                    continue; // Nobody is listening on the other side yet.
                }
                if (raw.Length > 0 && raw[0] == RawMark)
                {
                    var data = new byte[raw.Length - 1];
                    Buffer.BlockCopy(raw, 1, data, 0, data.Length);
                    Link.DevReceive(data);
                }
                else
                {
                    Net.Deliver(Encoding.UTF8.GetString(raw));
                }
            }
        }
    }
}
