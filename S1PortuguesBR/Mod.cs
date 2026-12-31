using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using Il2CppTMPro;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;
using UnityEngine.UI;

[assembly: MelonInfo(typeof(S1PortuguesBR.Mod), "Schedule I em Portugues (Brasil)", "1.1.0", "CoolFreeze23")]
[assembly: MelonGame("TVGS", "Schedule I")]

namespace S1PortuguesBR
{
    public class Mod : MelonMod
    {
        public const string English = "en";
        public const string Portuguese = "pt-BR";

        public static string DataDir { get; private set; }
        public static MelonLogger.Instance Log { get; private set; }

        private static MelonPreferences_Entry<bool> _chosen;
        private static MelonPreferences_Entry<bool> _logMissing;
        private static readonly ConcurrentQueue<string> MissingQueue = new ConcurrentQueue<string>();
        private float _nextFlush;
        private float _nextLanguageCheck;
        private int _textureTick;

        public override void OnInitializeMelon()
        {
            Log = LoggerInstance;
            DataDir = Path.Combine(MelonEnvironment.UserDataDirectory, "S1PortuguesBR");
            Directory.CreateDirectory(DataDir);

            MelonPreferences_Category cat = MelonPreferences.CreateCategory("S1PortuguesBR");
            _chosen = cat.CreateEntry("LanguageChosen", false, "Language chosen", "Internal: the game was already switched to Portuguese once.");
            // Up to 1.0 the language was kept here. Whoever had picked English stays in English.
            MelonPreferences_Entry<string> before = cat.CreateEntry("Language", Portuguese, "Language", "Only read once, from versions before 1.1.", true, true);
            if (before.Value == English)
                _chosen.Value = true;
            _logMissing = cat.CreateEntry("LogMissing", false, "Log untranslated text", "Writes text with no translation to UserData/S1PortuguesBR/missing.txt.");

            Translator.Load();
            Translator.LogMissing = _logMissing.Value;
            LoggerInstance.Msg($"{Translator.EntryCount} strings, {Translator.TemplateCount} templates");

            Patches.Apply(HarmonyInstance);
            if (File.Exists(Path.Combine(MelonEnvironment.ModsDirectory, "Polyglot_Il2Cpp.dll")))
                LoggerInstance.Warning("Polyglot is installed too: two translation mods will fight over the same text. Remove one.");
        }

        public override void OnSceneWasLoaded(int buildIndex, string sceneName)
        {
            Fonts.EnsureCoverage();
            FollowGameLanguage(true);
        }

        public override void OnUpdate()
        {
            TextFit.Tick();
            if (Time.unscaledTime >= _nextLanguageCheck)
            {
                _nextLanguageCheck = Time.unscaledTime + 0.5f;
                FollowGameLanguage(false);
                Signs.Follow();
            }
            if (Time.unscaledTime < _nextFlush)
                return;
            _nextFlush = Time.unscaledTime + 5f;
            FlushMissing();
            Culling.FindLetters();
            if (++_textureTick % 4 == 0)
            {
                Textures.Apply(); // Props load their textures later than the scene does.
                Signs.Apply();
            }
        }

        public override void OnLateUpdate() => Culling.Tick(); // For when the game's culling is off. See Patches.BuildingsHidden.

        public static void QueueMissing(string s) => MissingQueue.Enqueue(s);

        private static void FlushMissing()
        {
            if (MissingQueue.IsEmpty)
                return;
            var lines = new List<string>();
            while (MissingQueue.TryDequeue(out string s))
                lines.Add(s.Replace("\r", "").Replace("\n", "\\n"));
            File.AppendAllLines(Path.Combine(DataDir, "missing.txt"), lines);
        }

        /// <summary>The game's Settings decide the language; this mod is active while that is Brazilian Portuguese.</summary>
        private static void FollowGameLanguage(bool newScene)
        {
            try
            {
                if (!_chosen.Value && GameTables.ChoosePortuguese())
                {
                    _chosen.Value = true;
                    MelonPreferences.Save();
                }

                bool portuguese = GameTables.GameIsPortuguese;
                bool changed = portuguese != Translator.Enabled;
                if (!changed && !newScene)
                    return;
                Translator.Enabled = portuguese;
                Translator.ClearMemo();
                if (portuguese)
                    GameTables.Apply();
                Patches.RefreshAll();
                Textures.Apply();
                Signs.Apply();
                Culling.FindTexts();
                if (changed)
                    Log.Msg("Portuguese " + (portuguese ? "on" : "off"));
            }
            catch (Exception e)
            {
                Log.Error("Language: " + e);
            }
        }
    }
}
