using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Il2CppFishNet;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Persistence;
using Il2CppScheduleOne.PlayerScripts;
using MelonLoader.Utils;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// Small values the mod remembers for one saved game, in its own folder. The game's saves are never touched. A guest
    /// has notes too, filed under the name the host gives their save.
    /// </summary>
    public static class Store
    {
        private const float WriteDelay = 2f, RetryAfter = 1f;

        private static Dictionary<string, string> _values = new Dictionary<string, string>();
        private static string _path, _hostKey = "";
        private static float _writeAt = -1f, _retryAt;

        public static string Folder
        {
            get
            {
                string dir = Path.Combine(MelonEnvironment.UserDataDirectory, "S1CoopTalk");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string Get(string key) => Open() && _values.TryGetValue(key, out string v) ? v : "";

        public static void Set(string key, string value)
        {
            if (!Open() || Get(key) == value)
                return;
            if (string.IsNullOrEmpty(value))
                _values.Remove(key);
            else
                _values[key] = value;
            if (_writeAt < 0f)
                _writeAt = Time.unscaledTime + WriteDelay;
        }

        public static void Tick()
        {
            if (_writeAt >= 0f && Time.unscaledTime >= _writeAt)
                Write();
        }

        public static void Reset()
        {
            Write();
            _path = null;
            _hostKey = "";
            _retryAt = 0f;
            _values = new Dictionary<string, string>();
        }

        /// <summary>One file per saved game. The creation date keeps a new game in an old slot from reading its notes.</summary>
        public static string FileFor(SaveInfo save) => Path.Combine(Folder, KeyFor(save) + ".json");

        private static string KeyFor(SaveInfo save) => $"{Path.GetFileName(save.SavePath.TrimEnd('/', '\\'))}_{save.DateCreated.Ticks}";

        private static SaveInfo OwnSave
        {
            get
            {
                LoadManager loads = PersistentSingleton<LoadManager>.Instance;
                SaveInfo save = loads != null ? loads.ActiveSaveInfo : null;
                return save != null && !string.IsNullOrEmpty(save.SavePath) ? save : null;
            }
        }

        /// <summary>What the host calls this saved game, sent along when players meet. Empty on a guest.</summary>
        public static string HostKey => InstanceFinder.IsServer && OwnSave != null ? $"{Player.Local?.PlayerCode}_{KeyFor(OwnSave)}" : "";

        public static void NoteHost(string mark, string key)
        {
            if (mark == "host" && !InstanceFinder.IsServer && !string.IsNullOrEmpty(key))
                _hostKey = key;
        }

        /// <summary>Notes can be read and written. On a guest that takes until the host has said hello.</summary>
        public static bool Ready => Open();

        private static bool Open()
        {
            if (_path != null)
                return true;
            if (Time.unscaledTime < _retryAt)
                return false;
            if (InstanceFinder.IsServer)
            {
                if (OwnSave == null)
                    return false;
                _path = FileFor(OwnSave);
            }
            else
            {
                if (_hostKey.Length == 0)
                    return false;
                string safe = string.Concat(_hostKey.Split(Path.GetInvalidFileNameChars()));
                _path = Path.Combine(Folder, $"guest_{safe}.json");
            }
            try
            {
                if (!InstanceFinder.IsServer && !File.Exists(_path))
                    CarryOver();
                if (File.Exists(_path))
                    _values = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_path)) ?? _values;
            }
            catch (Exception e)
            {
                // Another program can hold the file for a moment. Anything else means that it is damaged.
                if (e is IOException || e is UnauthorizedAccessException || !PutAside())
                {
                    if (_retryAt == 0f)
                        Mod.Log.Warning("Notes for this save can't be read yet: " + e.Message);
                    _retryAt = Time.unscaledTime + RetryAfter;
                    _path = null;
                    return false;
                }
                Mod.Log.Warning("Notes for this save could not be read, starting fresh. The old ones are kept as .bad: " + e.Message);
            }
            return true;
        }

        private static bool PutAside()
        {
            try
            {
                File.Move(_path, _path + ".bad", true);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // The first time in a copy of a world this player knows, it begins with what they noted there. The creation date at
        // the end of the name is the same in every copy.
        private static void CarryOver()
        {
            string name = Path.GetFileName(_path);
            FileInfo[] known = new DirectoryInfo(Folder).GetFiles("*" + name.Substring(name.LastIndexOf('_')));
            if (known.Length == 0)
                return;
            Array.Sort(known, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
            // Fails while another program holds the file, and then all of this is tried again a moment later.
            known[0].OpenRead().Dispose();
            SavePacker.CarryNotes(Folder, known[0].Name, name, null);
        }

        /// <summary>The notes about all other saved games in which this text appears.</summary>
        public static string OthersWith(string text)
        {
            string found = "";
            foreach (string file in Directory.GetFiles(Folder, "*.json"))
            {
                string notes = Path.GetFileName(file) == Path.GetFileName(_path) ? "" : File.ReadAllText(file);
                if (notes.Contains(text))
                    found += notes;
            }
            return found;
        }

        /// <summary>Writes what is pending now instead of a moment later.</summary>
        public static void Write()
        {
            if (_writeAt < 0f || _path == null)
                return;
            _writeAt = -1f;
            try
            {
                SavePacker.WriteText(Folder, Path.GetFileName(_path), JsonSerializer.Serialize(_values));
            }
            catch (Exception e)
            {
                Mod.Log.Warning("Notes for this save could not be written: " + e.Message);
            }
        }
    }
}
