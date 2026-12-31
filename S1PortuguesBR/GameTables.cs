using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Localization;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.Localization.Tables;

namespace S1PortuguesBR
{
    /// <summary>
    /// Since 0.4.8 the game reads its text from one table per language. This mod's lines are written into the game's own
    /// Brazilian Portuguese tables, matched by their English source, so a line the game rewrites or adds shows the
    /// official translation until this mod has its own.
    /// </summary>
    public static class GameTables
    {
        private const string NameTable = "RandomProductNames", FirstPhrase = "RandomFirstPhrase.", SecondPhrase = "RandomSecondPhrase.";
        private const char Hole = '\u0001';

        // Names people chose for themselves: never a word to translate.
        private static readonly HashSet<string> Untouched = new HashSet<string> { "RandomEmployeeNames" };

        private static readonly Regex GameHole = new Regex(@"\{[^{}]+\}", RegexOptions.Compiled);
        private static readonly Regex AnyHole = new Regex(@"\{[^{}]+\}|<[A-Z][A-Z0-9_]*>", RegexOptions.Compiled);

        // Official wording brought in line with this mod's glossary, so one thing never has two names.
        private static readonly (Regex, string)[] Terms =
        {
            (new Regex("Banzas"), "Benzies"), (new Regex(@"\bEXP\b"), "XP"),
            (new Regex("Aviãozinho"), "Vapor"), (new Regex("aviãozinho"), "vapor"),
            (new Regex("Aviõezinhos"), "Vapores"), (new Regex("aviõezinhos"), "vapores"),
            (new Regex("[Ee]stação de empacotamento"), "Estação de Embalagem"),
            (new Regex("prancheta(s?) de gerenciamento"), "Prancheta$1 de Gerência"),
            (new Regex("guarda-volumes"), "armário"), (new Regex("forno laboratorial"), "Forno de Laboratório"),
            (new Regex("estação química"), "Estação de Química"), (new Regex(@"\btina\b"), "meta"),
            (new Regex("Gas-Mart"), "Posto-Mart"),
            (new Regex("[Bb]agulhos ocultos"), "mocós"), (new Regex("[Bb]agulho oculto"), "mocó"),
            (new Regex("o ranque"), "a patente"), (new Regex("[Rr]anque"), "patente"),
        };

        private static string[] _names;
        private static readonly Dictionary<string, IntPtr> Patched = new Dictionary<string, IntPtr>();

        public static bool GameIsPortuguese
        {
            get
            {
                Locale current = LocalizationSettings.SelectedLocale;
                return current != null && current.Identifier.Code == Mod.Portuguese;
            }
        }

        /// <summary>Switches the game's own language and units settings, the same as picking them in the menu.</summary>
        public static bool ChoosePortuguese()
        {
            if (!Singleton<Settings>.InstanceExists)
                return false;
            Settings settings = Singleton<Settings>.Instance;
            DisplaySettings display = settings.ReadDisplaySettings();
            display.LocaleID = Mod.Portuguese;
            display.UnitType = settings.UnitType = Settings.EUnitType.Metric;
            settings.WriteDisplaySettings(display);
            settings.DisplaySettings = display;
            settings.UnappliedDisplaySettings = display;
            LocalizationSettings.SelectedLocale = LocalizationUtility.GetLocaleByID(Mod.Portuguese);
            return true;
        }

        /// <summary>Writes this mod's lines into any Portuguese table that does not have them yet.</summary>
        public static void Apply()
        {
            _names ??= ReadNames();
            Locale pt = LocalizationUtility.GetLocaleByID(Mod.Portuguese), en = LocalizationUtility.GetLocaleByID(Mod.English);
            LocalizedStringDatabase db = LocalizationSettings.StringDatabase;
            if (pt == null || en == null || db == null)
                return;

            var rows = new List<(string table, string key, StringTableEntry entry, string en, string official)>();
            int broken = 0;
            foreach (string name in _names)
            {
                try
                {
                    StringTable target = db.GetTable(name, pt);
                    if (target == null || Patched.TryGetValue(name, out IntPtr known) && known == target.Pointer)
                        continue;
                    StringTable source = db.GetTable(name, en);
                    if (source == null)
                        continue;
                    Patched[name] = target.Pointer;
                    foreach (TableEntryData data in source.m_TableData)
                    {
                        StringTableEntry entry = target.GetEntry(data.Id);
                        if (entry != null && !string.IsNullOrEmpty(data.Localized))
                            rows.Add((name, entry.Key, entry, data.Localized, entry.Value ?? ""));
                    }
                }
                catch (Exception e)
                {
                    if (broken++ == 0)
                        Mod.Log.Warning($"Text table {name}: {e.Message}");
                }
            }
            if (rows.Count == 0)
                return;

            // One English word can need several Portuguese ones ("Black" the shirt, "Black" the bet). The game's
            // tables know which is which and this mod's list does not.
            var depends = new HashSet<string>(rows.GroupBy(r => r.en.Trim())
                .Where(g => g.Select(r => r.official.Trim(' ', '.', '!', '?', '…', '\t').ToLowerInvariant()).Distinct().Count() > 1)
                .Select(g => g.Key));

            int ours = 0;
            foreach (var r in rows)
            {
                string text = r.table == NameTable ? ProductName(r.key)
                    : Untouched.Contains(r.table) || depends.Contains(r.en.Trim()) ? null
                    : Own(r.en);
                if (text != null)
                    ours++;
                else
                    text = Terms.Aggregate(r.official, (s, t) => t.Item1.Replace(s, t.Item2));
                text = Translator.Localize(text);
                if (text != r.official)
                    r.entry.Value = text;
                if (r.table != NameTable && !GameHole.IsMatch(text))
                    Translator.Learn(r.en, text, !depends.Contains(r.en.Trim()));
            }
            Mod.Log.Msg($"Game text: {ours} lines from this mod, {rows.Count - ours} official" + (broken > 0 ? $", {broken} tables could not be read" : ""));

            // Tells everything already on screen to read its text again.
            LocalizationSettings.Instance.InvokeSelectedLocaleChanged(LocalizationSettings.SelectedLocale);
        }

        private static string[] ReadNames()
        {
            using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("tables.txt");
            using var reader = new StreamReader(s);
            return reader.ReadToEnd().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private static string ProductName(string key)
        {
            if (key.StartsWith(FirstPhrase) && int.TryParse(key.Substring(FirstPhrase.Length), out int i))
                return MixNames.Nouns[i % MixNames.Nouns.Length];
            if (key.StartsWith(SecondPhrase) && int.TryParse(key.Substring(SecondPhrase.Length), out i))
                return MixNames.Qualifiers[i % MixNames.Qualifiers.Length];
            return null;
        }

        private static Dictionary<string, (string[] holes, string pt)> _byShape;

        /// <summary>This mod's line for a source line, with its numbered holes renamed to the ones the game fills in.</summary>
        private static string Own(string en)
        {
            if (Translator.TryLine(en, out string exact))
                return exact;

            if (_byShape == null)
            {
                _byShape = new Dictionary<string, (string[], string)>(StringComparer.OrdinalIgnoreCase);
                foreach ((string source, string pt) in Translator.Entries.Where(e => AnyHole.IsMatch(e.en)))
                    _byShape[Shape(source)] = (Holes(source, AnyHole), pt);
            }
            string[] names = Holes(en, GameHole);
            if (names.Length == 0 || !_byShape.TryGetValue(Shape(en), out var own) || own.holes.Length != names.Length)
                return null;

            string text = own.pt;
            for (int i = 0; i < names.Length; i++)
                text = text.Replace(own.holes[i], Hole + i.ToString() + Hole);
            for (int i = 0; i < names.Length; i++)
                text = text.Replace(Hole + i.ToString() + Hole, names[i]);
            // Every value the game supplies has to appear, or a player would miss a name or a price.
            return names.All(text.Contains) ? text : null;
        }

        private static string Shape(string s) => AnyHole.Replace(s.Trim(), Hole.ToString());

        private static string[] Holes(string s, Regex pattern) => pattern.Matches(s).Select(m => m.Value).ToArray();
    }
}
