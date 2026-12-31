using System;
using System.Collections.Generic;
using System.Globalization;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.GameTime;
using Il2CppScheduleOne.Levelling;
using Il2CppScheduleOne.Map;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.Quests;
using Il2CppScheduleOne.SpecialCustomers.UI;
using Il2CppScheduleOne.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace S1CoopTalk
{
    /// <summary>
    /// "Be right back": the others can sleep without this player. The character falls asleep once everybody else is in
    /// bed, the morning screens do not open, and the first button, key or stick that is touched ends it.
    /// </summary>
    public static class Away
    {
        // How it is going, as a number, so everybody reads it in their own language.
        private const int Back = 0, Fine = 1, NotNow = 2, InCar = 3, Busy = 4, Down = 5, Danger = 6, Stuck = 7;

        private const string StateMail = "night.away", OwnNote = "away", NoteOf = "away ";
        private const float CheckSeconds = 0.25f, NotesSeconds = 1f, GraceSeconds = 1.5f, WarnSeconds = 4f, GiveUpSeconds = 15f, ScreensSeconds = 4f, MailSeconds = 120f;
        private const float StickOn = 0.35f, MouseOn = 45f, MouseFades = 60f, HealthDrop = 0.5f;
        private const int SideOrder = 36, ScreensPhase = 2;

        private static readonly GamepadButton[] Buttons =
        {
            GamepadButton.South, GamepadButton.East, GamepadButton.West, GamepadButton.North, GamepadButton.LeftShoulder, GamepadButton.RightShoulder,
            GamepadButton.LeftTrigger, GamepadButton.RightTrigger, GamepadButton.LeftStick, GamepadButton.RightStick, GamepadButton.Start, GamepadButton.Select,
            GamepadButton.DpadUp, GamepadButton.DpadDown, GamepadButton.DpadLeft, GamepadButton.DpadRight,
        };

        // Going to another window starts with one of these. That is somebody leaving, not coming back.
        private static readonly Key[] LeavingKeys = { Key.LeftAlt, Key.RightAlt, Key.LeftMeta, Key.RightMeta };

        // The others who will be right back, and when each of them last said something, on their own clock. A message that
        // was sent again can come in after a newer one.
        private static readonly Dictionary<string, int> Others = new Dictionary<string, int>();
        private static readonly Dictionary<string, long> Heard = new Dictionary<string, long>();

        // Who still counted as asleep when the last night ended here. They have to get up before they count again.
        private static readonly HashSet<string> StillAsleep = new HashSet<string>();
        private static readonly HashSet<string> LostDeals = new HashSet<string>();
        private static readonly List<string> News = new List<string>();

        private static int _told, _nights, _rank;
        private static float _since, _nextCheck, _nextNotes, _sleepAt, _readyAt, _asleepSince, _mouse, _health, _earned;
        private static bool _wasAsleep, _touched, _skipped, _sticksRest, _broken, _patched;

        public static bool IsOn { get; private set; }

        /// <summary>False when a new version of the game does not let the morning screens be skipped.</summary>
        public static bool Works => _patched && !_broken;

        public static bool IsAway(string name) => Others.ContainsKey(name);

        public static void Install()
        {
            Mail.On(StateMail, OnState);
            Peers.Arrived += who =>
            {
                if (IsOn)
                    Mail.Send(who, StateMail, Body(_told), null, null, MailSeconds);
            };
            _patched = Repairs.Find(typeof(SleepController), nameof(SleepController.RunSleepEvents)).Count > 0;
            Repairs.Patch(typeof(SleepController), nameof(SleepController.RunSleepEvents), typeof(Away), prefix: nameof(SkipScreens));
            Repairs.Patch(typeof(Contract), nameof(Contract.Expire), typeof(Away), prefix: nameof(OnExpire));
            Repairs.Patch(typeof(PauseMenu), nameof(PauseMenu.OnGameLoseFocus), typeof(Away), prefix: nameof(MayPause));
        }

        public static void Reset()
        {
            IsOn = false;
            Side.Remove(OwnNote);
            foreach (string name in Others.Keys)
                Side.Remove(NoteOf + name);
            Others.Clear();
            Heard.Clear();
            StillAsleep.Clear();
        }

        // ---- Going and coming back ----

        public static void Start()
        {
            Player me = Player.Local;
            if (IsOn || me == null)
                return;
            if (Wheel.Vehicle != null || me.ActiveSkateboard != null)
            {
                Feed.System(me.ActiveSkateboard != null ? Text.Pick("Get off the skateboard first", "Desce do skate primeiro") : Text.Pick("Get out of the car first", "Sai do carro primeiro"));
                return;
            }
            if (Me.InTrouble)
            {
                Feed.System(Text.Pick("Not while you're in trouble", "Agora não dá, resolve isso primeiro"));
                return;
            }

            IsOn = true;
            _since = Time.unscaledTime;
            _sleepAt = _readyAt = -1f;
            _wasAsleep = _touched = _skipped = _sticksRest = false;
            _health = me.Health.CurrentHealth;
            _nights = 0;
            _earned = 0f;
            _rank = RankNumber();
            LostDeals.Clear();
            News.Clear();
            Tell(Fine);
            Feed.System(Text.Pick("Go ahead. If the others sleep, you sleep along", "Pode ir. Se os outros dormirem, você dorme junto"));
        }

        private static void End(int state)
        {
            IsOn = false;
            Player me = Player.Local;
            if (me.IsReadyToSleep && !Night.Asleep)
                me.SetReadyToSleep(false);
            Tell(state);
            if (state == Danger)
                Feed.Alert(Text.Pick("'Be right back' is off, watch out", "O 'Volto já' desligou, cuidado"));
            Report();
        }

        private static void Tell(int state)
        {
            _told = state;
            foreach (Player p in Peers.Others())
                if (Peers.Ready(p.PlayerName))
                    Mail.Send(p.PlayerName, StateMail, Body(state), null, null, MailSeconds);
            ShowNotes();
        }

        private static string Body(int state) => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) + "|" + state;

        private static void OnState(string from, string body)
        {
            string[] f = body.Split('|');
            if (f.Length != 2 || !long.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long at)
                || !int.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int state) || state < Back || state > Stuck
                || (Heard.TryGetValue(from, out long last) && at <= last))
                return;
            Heard[from] = at;
            string who = Ui.Name(from);
            bool known = Others.ContainsKey(from);
            if (state == Back || state == Danger)
            {
                Others.Remove(from);
                Side.Remove(NoteOf + from);
                if (state == Danger)
                    Feed.Alert(Text.Pick($"{who} is in danger and not at the controls", $"{who} tá em perigo e longe do controle"));
                else if (known)
                    Feed.System(Text.Pick($"{who} is back", $"{who} voltou"));
                return;
            }
            Others[from] = state;
            if (!known)
                Feed.System(Text.Pick($"{who} will be right back. You can sleep anyway", $"{who} já volta. Dá pra dormir mesmo assim"));
            if (state == Stuck)
                Feed.Alert(Text.Pick($"The game of {who} stopped at a morning screen. Somebody has to press a button there", $"O jogo de {who} parou numa tela da manhã. Alguém precisa apertar um botão lá"));
            ShowNotes();
        }

        private static void ShowNotes()
        {
            foreach (string name in new List<string>(Others.Keys))
                if (Peers.IsHere(name))
                    Side.Set(NoteOf + name, SideOrder, Text.Pick($"{Ui.Name(name)} will be right back", $"{Ui.Name(name)} volta já") + Reason(Others[name]));
                else
                {
                    Others.Remove(name);
                    Side.Remove(NoteOf + name);
                }
            if (IsOn)
                Side.Set(OwnNote, SideOrder, Text.Pick("You'll be right back", "Você volta já") + Reason(_told));
            else
                Side.Remove(OwnNote);
        }

        private static string Reason(int state)
        {
            switch (state)
            {
                case NotNow: return Text.Pick(" (too early to sleep)", " (ainda é cedo pra dormir)");
                case InCar: return Text.Pick(" (can't sleep in the car)", " (no carro não dá pra dormir)");
                case Busy: return Text.Pick(" (a screen is open there)", " (tem uma tela aberta lá)");
                case Down: return Text.Pick(" (can't sleep right now)", " (agora não dá pra dormir)");
                default: return "";
            }
        }

        // ---- While away ----

        public static void Tick()
        {
            float now = Time.unscaledTime;
            if (now >= _nextNotes)
            {
                _nextNotes = now + NotesSeconds;
                if (IsOn || Others.Count > 0)
                    ShowNotes();
            }
            if (!IsOn || Player.Local == null)
                return;

            // The first touch only brings the player back and does nothing else in the game.
            if (!_touched && !_broken)
                Block.Want(Block.Hands);
            bool touched = SomebodyIsThere(), asleep = Night.Asleep;
            if (now - _since < GraceSeconds)
                _mouse = 0f;
            else if (touched && !asleep)
            {
                End(Back);
                return;
            }
            else
                _touched |= touched;
            if (now < _nextCheck)
                return;
            _nextCheck = now + CheckSeconds;

            if (asleep)
                WatchNight(now);
            else if (_wasAsleep)
                WakeUp();
            else if (InDanger())
                End(Danger);
            else
                FallAsleep(now);
        }

        private static void FallAsleep(float now)
        {
            Player me = Player.Local;
            bool waited = OthersAreInBed();
            int state = waited ? WhyNot() : Fine;
            if (state != _told)
                Tell(state);
            if (!waited || state != Fine)
            {
                _sleepAt = -1f;
                if (me.IsReadyToSleep)
                    me.SetReadyToSleep(false);
                return;
            }
            if (me.IsReadyToSleep)
            {
                // Something holds the night up. All that can be done from here is to try again a little later.
                if (now - _readyAt > GiveUpSeconds)
                {
                    me.SetReadyToSleep(false);
                    _sleepAt = now + GiveUpSeconds;
                }
                return;
            }
            if (_sleepAt < 0f)
            {
                _sleepAt = now + WarnSeconds;
                Feed.Alert(Text.Pick("Everybody is in bed, going to sleep. Any button stops it", "Todo mundo na cama, indo dormir. Qualquer botão cancela"));
            }
            if (now >= _sleepAt)
            {
                _readyAt = now;
                me.SetReadyToSleep(true);
            }
        }

        private static bool OthersAreInBed()
        {
            bool any = false, all = true;
            foreach (Player p in Peers.Others())
            {
                string name = p.PlayerName;
                if (IsAway(name))
                    continue;
                if (!p.IsReadyToSleep)
                    StillAsleep.Remove(name);
                if (!p.IsReadyToSleep || StillAsleep.Contains(name))
                    all = false;
                any = true;
            }
            return any && all;
        }

        // The game itself only checks these at the bed, so they are checked here all the time until the night begins.
        private static int WhyNot()
        {
            Player me = Player.Local;
            if (!Night.BedTime)
                return NotNow;
            if (!me.Health.IsAlive || me.IsUnconscious || me.IsArrested || me.IsTased || me.IsRagdolled)
                return Down;
            if (me.IsInVehicle || me.IsSkating || me.ActiveSkateboard != null)
                return InCar;
            return Wheel.PlayerIsFree && !PlayerSingleton<PlayerCamera>.Instance.transformOverriden ? Fine : Busy;
        }

        private static bool InDanger()
        {
            Player me = Player.Local;
            float health = me.Health.CurrentHealth;
            bool hurt = health < _health - HealthDrop;
            _health = health;
            return hurt || Me.InTrouble || me.CrimeData.BodySearchPending;
        }

        // Whoever comes back during the night gets the game back when it is over.
        private static void WatchNight(float now)
        {
            if (!_wasAsleep)
            {
                _wasAsleep = true;
                _asleepSince = now;
            }
            if (_skipped || _touched || _broken || now - _asleepSince < ScreensSeconds || (int)NetworkSingleton<SleepController>.Instance.CurrentPhase != ScreensPhase)
                return;
            // The game has changed and the screens are open after all.
            _broken = true;
            Tell(Stuck);
            Feed.Alert(Text.Pick("The morning screens have to be closed by hand here", "As telas da manhã precisam ser fechadas aqui no botão"));
        }

        private static void WakeUp()
        {
            _wasAsleep = _skipped = false;
            _sleepAt = _readyAt = -1f;
            _health = Player.Local.Health.CurrentHealth;
            StillAsleep.Clear();
            foreach (Player p in Peers.Others())
                if (p.IsReadyToSleep)
                    StillAsleep.Add(p.PlayerName);
            if (_touched || _broken)
                End(Back);
        }

        // The game can open its pause menu when another window comes to the front. The open menu would keep the character awake.
        private static bool MayPause() => !IsOn;

        // ---- Is somebody there? ----

        private static bool SomebodyIsThere()
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && keyboard.anyKey.wasPressedThisFrame && !IsLeaving(keyboard))
                return true;
            Mouse mouse = Mouse.current;
            if (mouse != null)
            {
                if (mouse.leftButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame || mouse.middleButton.wasPressedThisFrame)
                    return true;
                // A bumped table is not a person.
                _mouse = Mathf.Max(0f, _mouse - MouseFades * Time.unscaledDeltaTime) + Keys.MouseMove.magnitude;
                if (_mouse > MouseOn)
                    return true;
            }
            for (int i = 0; i < Gamepad.all.Count; i++)
                foreach (GamepadButton button in Buttons)
                    if (Gamepad.all[i][button].wasPressedThisFrame)
                        return true;
            bool sticks = Keys.MoveStick.magnitude > StickOn || Keys.AimStick.magnitude > StickOn;
            // The stick that chose the menu line may still be held.
            _sticksRest |= !sticks;
            return sticks && _sticksRest;
        }

        private static bool IsLeaving(Keyboard keyboard)
        {
            foreach (Key key in LeavingKeys)
                if (keyboard[key].isPressed)
                    return true;
            return false;
        }

        // ---- The night without a person ----

        // The morning screens wait for a button that nobody here would press, and those of the host hold up everybody. So
        // they are taken off the list right before the game goes through it. What they would have shown is told later.
        private static void SkipScreens(SleepController __instance, Il2CppSystem.Collections.Generic.List<ISleepEvent> __0)
        {
            if (!IsOn || _touched)
                return;
            try
            {
                // The second list, after the night, only holds scenes that end by themselves.
                if (__instance.sleepEventQueue == null || __0.Pointer != __instance.sleepEventQueue.Pointer)
                    return;
                var screens = new List<ISleepEvent>();
                for (int i = 0; i < __0.Count; i++)
                    screens.Add(__0[i]);
                __0.Clear();
                _skipped = true;
                _nights++;
                Me.RaiseDayEnded();
                Remember(screens);
            }
            catch (Exception e)
            {
                Mod.Log.Warning("Skipping the morning screens: " + e.Message);
            }
        }

        private static void Remember(List<ISleepEvent> screens)
        {
            if (NetworkSingleton<DailySummary>.InstanceExists)
                _earned += NetworkSingleton<DailySummary>.Instance.moneyEarnedByPlayer + NetworkSingleton<DailySummary>.Instance.moneyEarnedByDealers;
            foreach (ISleepEvent screen in screens)
            {
                RegionUnlockedCanvas region = screen?.TryCast<RegionUnlockedCanvas>();
                if (region != null && Singleton<Map>.InstanceExists)
                    News.Add(Text.Pick("New region: ", "Região nova: ") + Text.Display(Singleton<Map>.Instance.GetRegionData(region.region).Name) + ".");
                IncomingSpecialCustomerInfoPopup visit = screen?.TryCast<IncomingSpecialCustomerInfoPopup>();
                if (visit != null && visit._incomingGroupData != null)
                {
                    string name = Text.Display(visit._incomingGroupData.GroupName);
                    int days = visit._daysUntilArrival;
                    News.Add(Text.Pick($"{name}: here in {days} {(days == 1 ? "day" : "days")}.", $"{name}: chegada em {days} {(days == 1 ? "dia" : "dias")}."));
                }
            }
        }

        // Runs twice on some PCs, once for the game and once for the message about it.
        private static void OnExpire(Contract __instance)
        {
            try
            {
                if (IsOn && __instance != null && __instance.State == EQuestState.Active && __instance.Dealer == null)
                    LostDeals.Add(__instance.GUID.ToString());
            }
            catch (Exception e)
            {
                Sync.Note("Expired deal: " + e.Message);
            }
        }

        private static int RankNumber() =>
            NetworkSingleton<LevelManager>.InstanceExists ? (int)NetworkSingleton<LevelManager>.Instance.Rank * 100 + NetworkSingleton<LevelManager>.Instance.Tier : 0;

        private static void Report()
        {
            if (_nights == 0 || !NetworkSingleton<TimeManager>.InstanceExists)
                return;
            TimeManager time = NetworkSingleton<TimeManager>.Instance;
            string day = Text.Display(TimeManagerExtensions.GetName(time.CurrentDay));
            int number = time.ElapsedDays + 1, lost = LostDeals.Count;
            var lines = new List<string> { Text.Pick($"It's {day}, day {number}.", $"Já é {day.ToLowerInvariant()}, dia {number}.") };
            if (_earned > 0f)
                lines.Add(Text.Pick($"You made {Text.Money(_earned)} together.", $"Vocês fizeram {Text.Money(_earned)}."));
            if (lost > 0)
                lines.Add(lost == 1 ? Text.Pick("1 deal ran out.", "1 entrega passou do prazo.") : Text.Pick($"{lost} deals ran out.", $"{lost} entregas passaram do prazo."));
            if (RankNumber() > _rank)
                lines.Add(Text.Pick("New rank: ", "Novo nível: ") + Text.Display(FullRank.GetString(NetworkSingleton<LevelManager>.Instance.GetFullRank())) + ".");
            lines.AddRange(News);
            Feed.Speech(Text.Pick("While you were away", "Enquanto isso"), string.Join(" ", lines), Team.HexOf(Net.LocalName));
        }
    }
}
