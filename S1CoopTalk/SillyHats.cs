using System;
using System.Collections.Generic;
using System.Text.Json;
using Il2CppFishNet;
using Il2CppScheduleOne.Avatar;
using Il2CppScheduleOne.Clothing;
using Il2CppScheduleOne.ItemFramework;
using Il2CppScheduleOne.PlayerScripts;
using UnityEngine;
using AvatarObject = Il2CppScheduleOne.Core.Avatar.AvatarObject;

namespace S1CoopTalk
{
    /// <summary>
    /// The hat the loser of a challenge wears until the next morning. Every PC only puts it on the character it draws.
    /// It is never a piece of clothing, so the game does not save it and nobody keeps it.
    /// </summary>
    internal static class SillyHats
    {
        private const string StoreKey = "hats", Key = "hat";
        private const float LookSeconds = 0.5f, FreeSeconds = 2f, ShowSeconds = 5f, ShowWithin = 60f;
        private const int MaxTries = 3;

        private static readonly (string id, string en, string pt)[] Known =
        {
            ("saucepan", "Saucepan", "Panela"),
            ("trashcrown", "Trash crown", "Coroa de lixo"),
            ("mushroomhat", "Mushroom hat", "Chapéu de cogumelo"),
            ("beerhat", "Beer hat", "Chapéu de cerveja"),
            ("santahat", "Santa hat", "Gorro de Papai Noel"),
            ("tacoticklerscap", "Taco Ticklers cap", "Boné Cosquinha no Taco"),
        };

        /// <summary>What one character has on its head on this PC.</summary>
        private sealed class Head
        {
            public string Hat;
            public int Tries;
        }

        // Player codes and the hats they should wear. The host's list counts.
        private static Dictionary<string, string> _worn = new Dictionary<string, string>();
        private static bool _loaded;

        // Only on the host: who may choose for whom. Both can have won a hat on the same day.
        private static readonly Dictionary<string, string> Owed = new Dictionary<string, string>();

        // On the winner's PC: whose hat there is to choose.
        private static string _chooseFor;
        private static bool _asked;
        private static float _busyAt;

        private static readonly Dictionary<string, Head> Heads = new Dictionary<string, Head>();
        private static float _nextLook, _showUntil;
        private static bool _showing;

        public static void Install()
        {
            DareMail.On(DareMail.HatDue, (from, loser) =>
            {
                _chooseFor = loser;
                _asked = false;
                _busyAt = Time.unscaledTime;
            });
            DareMail.OnHost(DareMail.HatPick, OnPick);
            DareMail.On(DareMail.Hats, (from, body) =>
            {
                // The list comes from the host, who has it already.
                if (!InstanceFinder.IsServer)
                    Wear(DareMail.Read<Dictionary<string, string>>(body));
            });
            Peers.Arrived += TellNewcomer;
        }

        public static void Reset()
        {
            _worn = new Dictionary<string, string>();
            Owed.Clear();
            _chooseFor = null;
            _loaded = false;
            _showUntil = 0f;
            _showing = false;
            Heads.Clear();
        }

        public static void Tick()
        {
            float now = Time.unscaledTime;
            if (now < _nextLook)
                return;
            _nextLook = now + LookSeconds;
            if (!_loaded)
                Load();
            if (_chooseFor != null && !_asked)
                AskWinner(now);
            if (_worn.Count > 0 || Heads.Count > 0)
                Dress();
            ShowMine(now);
        }

        // A short look at the new hat, as soon as the player stands still. Walking on ends it.
        private static void ShowMine(float now)
        {
            _showing &= SelfView.IsOn;
            if (_showing && Keys.WantsToWalk)
            {
                _showing = false;
                SelfView.Stop();
            }
            if (now >= _showUntil || !Me.CanMove || Me.InTrouble || !Me.NothingOpen || Keys.WantsToWalk || !SelfView.Show(ShowSeconds))
                return;
            _showing = true;
            _showUntil = 0f;
        }

        // ---- Choosing ----

        /// <summary>On the host: this winner may choose a hat for this loser.</summary>
        public static void Owe(string winner, string loser)
        {
            Owed[winner] = loser;
            DareMail.Tell(winner, DareMail.HatDue, loser);
        }

        public static bool CanChoose => _chooseFor != null && Peers.IsHere(_chooseFor);

        // The day's challenge ends on the sleep screens, so the question waits until the player is up and about.
        private static void AskWinner(float now)
        {
            if (!Me.NothingOpen)
                _busyAt = now;
            if (now - _busyAt < FreeSeconds)
                return;
            _asked = true;
            if (!CanChoose)
                return;
            string name = Ui.Name(_chooseFor);
            Prompt.Ask(Key, Text.Pick($"Which hat does {name} wear until tomorrow?", $"Que chapéu {name} vai usar até amanhã?"), Text.Pick("choose", "escolher"), Text.Pick("later", "depois"), () =>
            {
                if (!CanChoose)
                    return;
                if (Me.NothingOpen)
                    Wheel.Open(Page(), false);
                else
                    Feed.System(Text.Pick("You can still choose the hat under Together → Challenge", "Dá pra escolher o chapéu depois em Juntos → Desafio"));
            });
        }

        public static Wheel.Page Page()
        {
            var page = new Wheel.Page(Text.Pick("Which hat?", "Que chapéu?"));
            foreach ((string id, string en, string pt) hat in Known)
                page.Add(Text.Pick(hat.en, hat.pt), () =>
                {
                    _chooseFor = null;
                    Prompt.Withdraw(Key);
                    DareMail.TellHost(DareMail.HatPick, hat.id);
                });
            return page;
        }

        private static void OnPick(string from, string hat)
        {
            if (!Array.Exists(Known, k => k.id == hat) || !Owed.Remove(from, out string loser))
                return;
            var worn = new Dictionary<string, string>(_worn) { [DareMail.CodeOf(loser)] = hat };
            Share(worn);
        }

        // ---- The list ----

        private static void Load()
        {
            if (!InstanceFinder.IsServer || !Peers.WorldReady || !Store.Ready)
                return;
            _loaded = true;
            string saved = Store.Get(StoreKey);
            if (saved.Length > 0)
                Wear(DareMail.Read<Dictionary<string, string>>(saved));
        }

        private static void Share(Dictionary<string, string> worn)
        {
            string body = JsonSerializer.Serialize(worn);
            Store.Set(StoreKey, worn.Count > 0 ? body : "");
            DareMail.TellOthers(DareMail.Hats, body);
            Wear(worn);
        }

        private static void TellNewcomer(string name)
        {
            if (!InstanceFinder.IsServer)
                return;
            if (_worn.Count > 0)
                DareMail.Tell(name, DareMail.Hats, JsonSerializer.Serialize(_worn));
            if (Owed.TryGetValue(name, out string loser))
                Owe(name, loser);
        }

        /// <summary>A new morning: hats off, and what was not chosen by now is forgotten.</summary>
        public static void OnDayEnded()
        {
            _chooseFor = null;
            Owed.Clear();
            Prompt.Withdraw(Key);
            if (InstanceFinder.IsServer && _worn.Count > 0)
                Share(new Dictionary<string, string>());
        }

        private static void Wear(Dictionary<string, string> worn)
        {
            if (worn == null)
                return;
            string me = DareMail.CodeOf(Player.Local) ?? "";
            _worn.TryGetValue(me, out string before);
            _worn = worn;
            if (!worn.TryGetValue(me, out string mine) || mine == before)
                return;
            (string id, string en, string pt) hat = Array.Find(Known, k => k.id == mine);
            if (hat.id == null)
                return;
            Feed.System(Text.Pick($"Your hat until tomorrow: {hat.en}", $"Seu chapéu até amanhã: {hat.pt}"));
            _showUntil = Time.unscaledTime + ShowWithin;
        }

        // ---- On the characters ----

        // Whenever a player changes clothes the game dresses the character from scratch, so this keeps looking.
        private static void Dress()
        {
            if (Player.PlayerList == null)
                return;
            foreach (Player p in Player.PlayerList)
            {
                string code = DareMail.CodeOf(p);
                AvatarAppearance look = p != null && p.Clothing != null && p.Avatar != null ? p.Avatar.Appearance : null;
                if (code == null || look == null)
                    continue;
                _worn.TryGetValue(code, out string hat);
                if (Heads.TryGetValue(code, out Head head) && head.Hat != hat)
                {
                    Heads.Remove(code);
                    p.Clothing.RefreshAppearance();
                }
                else if (hat != null)
                {
                    PutOn(p, look, code, hat);
                }
            }
        }

        private static void PutOn(Player p, AvatarAppearance look, string code, string hat)
        {
            if (!Heads.TryGetValue(code, out Head head))
                Heads[code] = head = new Head { Hat = hat };
            if (look.IsAvatarObjectApplied(hat))
            {
                head.Tries = 0;
                return;
            }
            if (head.Tries >= MaxTries)
                return;
            head.Tries++;
            if (!AvatarObjectLibrary.TryGetAvatarObjectById(hat, out AvatarObject found) || found == null)
                return;
            TakeOffOwn(p, look);
            look.ApplyWornObject(found.Serialize(), true);
            // Or the player would look at the inside of the hat.
            p.ApplyThirdPersonMeshVisibility();
        }

        // Two hats on one head look broken. The real one is back as soon as the game dresses the character again.
        private static void TakeOffOwn(Player p, AvatarAppearance look)
        {
            ItemSlot slot = p.Clothing.GetClothingSlot(EClothingSlot.Head);
            ClothingDefinition own = slot?.ItemInstance?.Definition?.TryCast<ClothingDefinition>();
            string id = own?.ClothingAvatarObject?.Id;
            for (int i = look._wornObjects.Count - 1; id != null && i >= 0; i--)
                if (look._wornObjects[i] != null && look._wornObjects[i].Id == id)
                    look.RemoveWornObject(look._wornObjects[i], false);
        }
    }
}
