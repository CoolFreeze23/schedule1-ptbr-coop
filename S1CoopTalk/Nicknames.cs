using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using Il2CppFishNet;
using Il2CppScheduleOne.PlayerScripts;

namespace S1CoopTalk
{
    /// <summary>
    /// Nicknames the players gave their mixes. Only the mod shows them, next to the name the game has, and they are kept
    /// with the notes of this save.
    /// </summary>
    public static class Nicknames
    {
        private const string One = "taste.name", All = "taste.names", StoreKey = "mixnames", Key = "mix name";
        private const int MaxLength = 24;

        private static readonly (string en, string pt)[] Ideas =
        {
            ("Rocket", "Foguete"), ("Good vibes", "Brisa boa"), ("Crazy aunt", "Tia maluca"), ("Knockout", "Nocaute"), ("Mystery flavor", "Sabor mistério"),
            ("Love potion", "Poção do amor"), ("Never again", "Nunca mais"),
        };

        // By product id. Null until the notes of this save can be read, and always when the tasting is switched off.
        private static Dictionary<string, string> _names;
        private static bool _on;

        // The mix this player wants to name as soon as no other screen is open and nobody is after them.
        private static string _toName;

        public static void Install()
        {
            _on = true;
            Mail.On(One, (from, body) =>
            {
                foreach (KeyValuePair<string, string> n in Read(body))
                    if (Keep(n.Key, n.Value))
                        Feed.System(Text.Pick($"{Ui.Name(from)} calls {NameInGame(n.Key)} “{Of(n.Key)}” now", $"{Ui.Name(from)} deu um apelido pra {NameInGame(n.Key)}: “{Of(n.Key)}”"));
            });
            Mail.On(All, (from, body) =>
            {
                foreach (KeyValuePair<string, string> n in Read(body))
                    Keep(n.Key, n.Value);
            });
            Peers.Arrived += name =>
            {
                if (InstanceFinder.IsServer && Load() && _names.Count > 0)
                    Mail.Send(name, All, JsonSerializer.Serialize(_names));
            };
        }

        public static void Tick()
        {
            if (_toName == null || !Me.NothingOpen || Me.InTrouble)
                return;
            string product = _toName;
            _toName = null;
            Wheel.Open(Page(product), false);
        }

        public static void Reset()
        {
            _names = null;
            _toName = null;
        }

        private static bool Load()
        {
            if (_names == null && _on && Store.Ready)
                _names = Read(Store.Get(StoreKey));
            return _names != null;
        }

        // Nothing when it can't be read.
        private static Dictionary<string, string> Read(string body)
        {
            try
            {
                return (body.Length > 0 ? JsonSerializer.Deserialize<Dictionary<string, string>>(body) : null) ?? new Dictionary<string, string>();
            }
            catch (JsonException)
            {
                return new Dictionary<string, string>();
            }
        }

        /// <summary>The nickname of a product, or nothing.</summary>
        public static string Of(string product) => Load() && _names.TryGetValue(product, out string n) ? n : "";

        private static string NameInGame(string product)
        {
            string nickname = Of(product), name = Bag.NameOf(product);
            return nickname.Length > 0 ? name.Replace($" “{nickname}”", "") : name;
        }

        /// <summary>Lets this player give a nickname, when they like.</summary>
        public static void Offer(string product)
        {
            string old = Of(product), name = Bag.NameOf(product);
            Prompt.Ask(Key, old.Length > 0 ? Text.Pick($"New nickname for {name}?", $"Trocar o apelido de {name}?") : Text.Pick($"Give {name} a nickname?", $"Dar um apelido pra {name}?"),
                Text.Pick("let's hear it", "bora"), Text.Pick("no need", "deixa pra lá"), () => _toName = product);
        }

        private static Wheel.Page Page(string product)
        {
            var page = new Wheel.Page(Text.Pick("Nickname", "Apelido"));
            foreach ((string en, string pt) idea in Ideas)
                page.Add(Text.Pick(idea.en, idea.pt), () => Give(product, Text.Pick(idea.en, idea.pt)));
            page.Add(Text.Pick("Write one", "Escrever"), () => Write.Ask(Text.Pick("Nickname for the mix", "Apelido da mistura"), Of(product), MaxLength, typed => Give(product, typed)));
            return page;
        }

        private static void Give(string product, string name)
        {
            if (!Keep(product, name))
                return;
            Feed.System(Text.Pick($"The mix is called “{Of(product)}” now", $"Agora a mistura se chama “{Of(product)}”"));
            string body = JsonSerializer.Serialize(new Dictionary<string, string> { [product] = Of(product) });
            foreach (Player p in Peers.Others())
                if (Peers.Ready(p.PlayerName))
                    Mail.Send(p.PlayerName, One, body);
        }

        private static bool Keep(string product, string name)
        {
            name = Clean(name);
            if (name.Length == 0 || string.IsNullOrEmpty(product) || !Load() || Of(product) == name)
                return false;
            _names[product] = name;
            Store.Set(StoreKey, JsonSerializer.Serialize(_names));
            return true;
        }

        // It ends up in the middle of other texts, so nothing in it may change how they look.
        private static string Clean(string typed)
        {
            var kept = new StringBuilder();
            foreach (char c in typed ?? "")
                if (c != '<' && c != '>' && !char.IsControl(c) && kept.Length < MaxLength)
                    kept.Append(c);
            return kept.ToString().Trim();
        }
    }
}
