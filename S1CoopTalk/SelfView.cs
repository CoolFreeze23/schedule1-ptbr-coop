using System;
using Il2CppScheduleOne;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.PlayerScripts;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// Shows the player their own character for a few seconds, with the camera the game uses while its "view avatar"
    /// button is held. The back button always ends it.
    /// </summary>
    public static class SelfView
    {
        private static float _until;

        /// <summary>The player closed the view with the back button.</summary>
        public static event Action Closed;

        public static bool IsOn => Time.unscaledTime < _until;

        public static void Install()
        {
            Repairs.Patch(typeof(PlayerCamera), nameof(PlayerCamera.StopViewingAvatar), typeof(SelfView), prefix: nameof(MayStop));
            Repairs.Patch(typeof(PlayerCamera), nameof(PlayerCamera.Exit), typeof(SelfView), prefix: nameof(Back));
        }

        public static bool Show(float seconds)
        {
            PlayerCamera cam = PlayerSingleton<PlayerCamera>.Instance;
            if (cam == null || cam.ViewingAvatar || cam.ActiveUIElementCount != 0 || !cam.CanLook || GameInput.IsTyping || !Wheel.PlayerIsFree)
                return false;
            _until = Time.unscaledTime + seconds;
            cam.ViewAvatar();
            return true;
        }

        /// <summary>The game closes the view by itself in the next frame.</summary>
        public static void Stop() => _until = 0f;

        private static bool MayStop() => !IsOn;

        private static void Back()
        {
            if (!IsOn)
                return;
            Stop();
            Parts.Raise(Closed);
        }

        public static void Tick()
        {
            Player me = Player.Local;
            if (IsOn && (me == null || me.IsArrested || me.IsUnconscious || me.IsInVehicle || (int)me.CrimeData.CurrentPursuitLevel != 0))
                Stop();
        }
    }
}
