using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// Messages to one player that must arrive exactly once: every piece is confirmed, sent again when it got lost, and
    /// ignored when it shows up twice. Text of any length is cut into pieces. They travel over the direct connection when
    /// there is one and through the lobby chat when not, and switch in the middle if they have to.
    /// </summary>
    public static class Mail
    {
        private const string Piece = "ml", Confirm = "ma";
        private const char TypeEnd = '\u001e';
        private const int ChatPiece = 3000, DirectPiece = 30000, InFlight = 4, Remembered = 400, ChatBurst = 4;
        private const float ResendSeconds = 3f, DirectResendSeconds = 10f, LeftSeconds = 6f, StalePartSeconds = 60f, ChatPerSecond = 1.5f;

        private sealed class Outgoing
        {
            public string To, Id, Text;
            public bool Direct;
            public List<string> Pieces;
            public float[] SentAt;
            public bool[] Confirmed;
            public int Left;
            public float GiveUpAt, MissingSince = -1f;
            public Action Done, Failed;
            public Action<float> Progress;
        }

        private sealed class Incoming
        {
            public string[] Pieces;
            public int Left;
            public float LastAt;
        }

        private static readonly Dictionary<string, Action<string, string>> Handlers = new Dictionary<string, Action<string, string>>();
        private static readonly List<Outgoing> Out = new List<Outgoing>();
        private static readonly Dictionary<string, Incoming> Parts = new Dictionary<string, Incoming>();
        private static readonly HashSet<string> Seen = new HashSet<string>();
        private static readonly Queue<string> SeenOrder = new Queue<string>();
        private static readonly string Session = Guid.NewGuid().ToString("N").Substring(0, 6);
        private static int _next;
        private static float _chatRoom = ChatBurst, _lastTick;

        public static void Install()
        {
            Net.On(Piece, OnPiece);
            Net.On(Confirm, OnConfirm);
        }

        /// <summary>What to do with a kind of mail: (from, body).</summary>
        public static void On(string type, Action<string, string> handler) => Handlers[type] = handler;

        /// <summary>
        /// Sends to one player. Done runs once they have it. Failed runs when they left the game or the time is up, and
        /// then they may or may not have it.
        /// </summary>
        public static string Send(string to, string type, string body, Action done = null, Action failed = null, float giveUpAfter = 600f, Action<float> progress = null)
        {
            string id = Session + "-" + (++_next);
            var o = new Outgoing
            {
                To = to, Id = id, Text = type + TypeEnd + body, GiveUpAt = Time.unscaledTime + giveUpAfter, Done = done, Failed = failed, Progress = progress,
            };
            CutFor(o, Link.Good(to));
            Out.Add(o);
            return id;
        }

        private static void CutFor(Outgoing o, bool direct)
        {
            o.Direct = direct;
            o.Pieces = Cut(o.Text, direct ? DirectPiece : ChatPiece);
            o.SentAt = new float[o.Pieces.Count];
            o.Confirmed = new bool[o.Pieces.Count];
            o.Left = o.Pieces.Count;
        }

        public static void Cancel(string id) => Out.RemoveAll(o => o.Id == id);

        /// <summary>Everything still under way fails, for example because the game is being left.</summary>
        public static void Reset()
        {
            var open = new List<Outgoing>(Out);
            Out.Clear();
            Parts.Clear();
            foreach (Outgoing o in open)
                Run(o.Failed);
        }

        public static void Tick()
        {
            float now = Time.unscaledTime;
            _chatRoom = Mathf.Min(ChatBurst, _chatRoom + (now - _lastTick) * ChatPerSecond);
            _lastTick = now;
            for (int i = Out.Count - 1; i >= 0; i--)
            {
                if (i >= Out.Count)
                    continue;
                Outgoing o = Out[i];
                if (Peers.IsHere(o.To))
                    o.MissingSince = -1f;
                else if (o.MissingSince < 0f)
                    o.MissingSince = now;

                if (now > o.GiveUpAt || (o.MissingSince >= 0f && now - o.MissingSince > LeftSeconds))
                {
                    Out.RemoveAt(i);
                    Run(o.Failed);
                    continue;
                }

                bool direct = Link.Good(o.To);
                if (direct != o.Direct)
                    CutFor(o, direct);
                int open = 0;
                for (int n = 0; n < o.Pieces.Count && open < InFlight; n++)
                {
                    if (o.Confirmed[n])
                        continue;
                    open++;
                    if (o.SentAt[n] > 0f && now - o.SentAt[n] < (direct ? DirectResendSeconds : ResendSeconds))
                        continue;
                    // Long texts must not crowd out the conversations that share the lobby chat.
                    if (!direct && o.Pieces.Count > 1 && --_chatRoom < 0f)
                    {
                        _chatRoom = Mathf.Max(_chatRoom + 1f, 0f);
                        break;
                    }
                    o.SentAt[n] = now;
                    Post(o.To, Piece, $"{o.Id}/{n}/{o.Pieces.Count}", o.Pieces[n]);
                }
            }

            if (Parts.Count > 0)
                foreach (string key in new List<string>(Parts.Keys))
                    if (now - Parts[key].LastAt > StalePartSeconds)
                        Parts.Remove(key);
        }

        private static void Post(string to, string type, string address, string body)
        {
            string packed = Net.Pack(type, Net.LocalName, to, address, body);
            if (Link.Good(to) && Link.SendMessage(to, packed))
                return;
            // A piece cut for the direct connection does not fit the lobby chat. It stays unconfirmed and is sent again.
            if (Encoding.UTF8.GetByteCount(packed) <= Net.MaxBytes)
                Net.Send(type, Net.LocalName, to, address, body);
        }

        private static void OnConfirm(string who, string to, string address, string body)
        {
            if (to != Net.LocalName)
                return;
            string[] a = address.Split('/');
            if (a.Length != 3 || !int.TryParse(a[1], out int n) || !int.TryParse(a[2], out int count))
                return;
            Outgoing o = Out.Find(x => x.Id == a[0] && x.To == who);
            if (o == null || count != o.Confirmed.Length || n < 0 || n >= count || o.Confirmed[n])
                return;
            o.Confirmed[n] = true;
            o.Left--;
            if (o.Progress != null)
                Run(() => o.Progress(1f - (float)o.Left / o.Pieces.Count));
            if (o.Left > 0)
                return;
            Out.Remove(o);
            Run(o.Done);
        }

        private static void OnPiece(string who, string to, string address, string body)
        {
            if (to != Net.LocalName)
                return;
            string[] a = address.Split('/');
            if (a.Length != 3 || !int.TryParse(a[1], out int n) || !int.TryParse(a[2], out int count) || n < 0 || n >= count || count > 20000)
                return;

            Post(who, Confirm, address, "");
            string key = who + "/" + a[0];
            if (Seen.Contains(key))
                return;

            if (count > 1)
            {
                // The sender cuts the text anew when the way changes, and late pieces of the old cut still come in.
                string cut = key + "/" + count;
                if (!Parts.TryGetValue(cut, out Incoming part))
                    Parts[cut] = part = new Incoming { Pieces = new string[count], Left = count };
                part.LastAt = Time.unscaledTime;
                if (part.Pieces[n] == null)
                {
                    part.Pieces[n] = body;
                    part.Left--;
                }
                if (part.Left > 0)
                    return;
                Parts.Remove(cut);
                body = string.Concat(part.Pieces);
            }

            Seen.Add(key);
            SeenOrder.Enqueue(key);
            while (SeenOrder.Count > Remembered)
                Seen.Remove(SeenOrder.Dequeue());

            int end = body.IndexOf(TypeEnd);
            if (end > 0 && Handlers.TryGetValue(body.Substring(0, end), out Action<string, string> handler))
                Run(() => handler(who, body.Substring(end + 1)));
        }

        private static List<string> Cut(string text, int pieceBytes)
        {
            var pieces = new List<string>();
            int start = 0, bytes = 0;
            for (int i = 0; i < text.Length; i++)
            {
                bool pair = char.IsHighSurrogate(text[i]) && i + 1 < text.Length;
                int size = pair ? 4 : Encoding.UTF8.GetByteCount(text, i, 1);
                if (bytes + size > pieceBytes)
                {
                    pieces.Add(text.Substring(start, i - start));
                    start = i;
                    bytes = 0;
                }
                bytes += size;
                if (pair)
                    i++;
            }
            pieces.Add(text.Substring(start));
            return pieces;
        }

        private static void Run(Action action)
        {
            try
            {
                action?.Invoke();
            }
            catch (Exception e)
            {
                Mod.Log.Error("Handling a message failed: " + e);
            }
        }
    }
}
