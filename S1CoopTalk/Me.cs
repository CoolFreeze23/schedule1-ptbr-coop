using System;
using Il2CppScheduleOne.PlayerScripts;

namespace S1CoopTalk
{
    /// <summary>What the player on this PC is going through, for features that must not get in the way.</summary>
    public static class Me
    {
        /// <summary>The day is over: its summary opens on this PC.</summary>
        public static event Action DayEnded;

        public static void RaiseDayEnded() => Parts.Raise(DayEnded);

        public static bool IsChased
        {
            get
            {
                Player me = Player.Local;
                return me != null && me.CrimeData != null && (int)me.CrimeData.CurrentPursuitLevel != 0;
            }
        }

        /// <summary>Police, arrest, knocked out: whatever has to end a game or a menu at once.</summary>
        public static bool InTrouble
        {
            get
            {
                Player me = Player.Local;
                return me == null || me.IsArrested || me.IsUnconscious || me.IsRagdolled || IsChased;
            }
        }

        /// <summary>On foot, awake and in control of the body.</summary>
        public static bool CanMove
        {
            get
            {
                Player me = Player.Local;
                return me != null && !me.IsInVehicle && me.ActiveSkateboard == null && !me.IsArrested && !me.IsUnconscious && !me.IsRagdolled && !me.IsSleeping;
            }
        }

        /// <summary>No screen of the game or the mod is open, so something new may come up.</summary>
        public static bool NothingOpen => Wheel.PlayerIsFree && !Wheel.IsOpen && !Panel.IsOpen && !Prompt.IsOpen && !Block.LegsHeld;
    }
}
