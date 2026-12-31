using System;
using Il2CppScheduleOne.Casino;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.Quests;
using Il2CppScheduleOne.UI;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>Sounds and confetti from the game itself. Only the player on this PC hears and sees them.</summary>
    public static class Effects
    {
        private const float ConfettiSeconds = 6f;

        private static SlotMachine _machine;

        /// <summary>The short sound of a finished step.</summary>
        public static void Chime() => Try(() => NetworkSingleton<QuestManager>.Instance?.PlayCompleteQuestEntrySound());

        /// <summary>The bigger sound of a finished quest.</summary>
        public static void Fanfare() => Try(() => NetworkSingleton<QuestManager>.Instance?.PlayCompleteQuestSound());

        /// <summary>The sound of the game's own notifications.</summary>
        public static void Notice() => Try(() => Singleton<NotificationsManager>.Instance?.Sound?.Play());

        /// <summary>The confetti of the slot machines, anywhere in the world.</summary>
        public static void Confetti(Vector3 where) => Try(() =>
        {
            if (_machine == null)
                foreach (SlotMachine m in Resources.FindObjectsOfTypeAll<SlotMachine>())
                    if (m != null && m.gameObject.scene.IsValid() && m.JackpotParticles != null)
                    {
                        _machine = m;
                        break;
                    }
            if (_machine == null)
                return;
            foreach (ParticleSystem p in _machine.JackpotParticles)
            {
                if (p == null)
                    continue;
                GameObject copy = UnityEngine.Object.Instantiate(p.gameObject);
                copy.transform.position = where;
                copy.transform.localScale = Vector3.one;
                copy.SetActive(true);
                copy.GetComponent<ParticleSystem>().Play(true);
                UnityEngine.Object.Destroy(copy, ConfettiSeconds);
            }
        });

        /// <summary>Confetti where the player will see it: over the given player, or a little ahead of the camera.</summary>
        public static void ConfettiFor(Player who)
        {
            Transform cam = Camera.main != null ? Camera.main.transform : null;
            if (who != null && !who.IsLocalPlayer)
                Confetti(who.transform.position + Vector3.up * 1.9f);
            else if (cam != null)
                Confetti(cam.position + cam.forward * 2.5f + Vector3.up * 0.4f);
        }

        private static void Try(Action play)
        {
            try
            {
                play();
            }
            catch (Exception e)
            {
                Mod.Log.Warning("Effect failed: " + e.Message);
            }
        }
    }
}
