using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Persistence;
using Il2CppScheduleOne.PlayerScripts;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>One saved game on this PC: which world it is and how far it got.</summary>
    public sealed class SavedWorld
    {
        /// <summary>The same in every copy of a world, whoever hosts it.</summary>
        public string Key = "";
        public string Slot = "";
        public int Day;
        /// <summary>Seconds played in this world. Dates would depend on the clocks of two PCs.</summary>
        public double Played;
        public DateTime LastUsed;
        /// <summary>When the game wrote it to the disk.</summary>
        public DateTime Written;
    }

    /// <summary>
    /// Everything the save copy does with files. Saved games are only read. A copy is written and checked in a folder of the
    /// mod and then moved as a whole to a slot that does not exist yet, so a slot is either complete or not there. Nothing
    /// here writes to, renames or deletes anything in a slot that exists.
    /// </summary>
    public static class SavePacker
    {
        public const int MaxZip = 3 << 20;
        private const int SlotCount = 5, MaxFiles = 2000, MaxBytes = 50 << 20, MaxPath = 200, MoveAttempts = 20;
        private const string NoteName = "copy.json", SaveFolder = "save/", HostFolder = "Players/Player_0/";
        private static readonly string[] Needed = { "Metadata.json", "Game.json", "Time.json", "Money.json" };
        private static readonly Regex Reserved = new Regex(@"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Why a copy was turned down: one word that each PC puts into its own language, and for the log what it was about.</summary>
        public sealed class Refused : Exception
        {
            public readonly string Why;

            public Refused(string why, string about = "") : base($"{why} {about}".TrimEnd()) => Why = why;
        }

        /// <summary>Travels inside the copy: where it comes from, who it is for and what has to be in it.</summary>
        public sealed class Note
        {
            public string Game { get; set; }
            public string World { get; set; }
            public int Day { get; set; }
            public double Played { get; set; }
            /// <summary>The Steam IDs of the player who hosted and the player who gets the copy.</summary>
            public string From { get; set; }
            public string To { get; set; }
            public string FromName { get; set; }
            /// <summary>SHA-256 of every file.</summary>
            public Dictionary<string, string> Files { get; set; }
            /// <summary>What the mod noted about the world on the PC it comes from, in which slot, and for which moment.</summary>
            public Dictionary<string, string> Notes { get; set; }
            public string Slot { get; set; }
            public long Written { get; set; }
        }

        // ---- Folders ----

        /// <summary>Stands in for the game's data folder, for trying this out far away from real saves.</summary>
        public static string Home;

        private static string DataFolder
        {
            get
            {
#if DEVUDP
                return Home;
#else
                return Home ?? Application.persistentDataPath;
#endif
            }
        }

        public static bool Ready => DataFolder != null;

        /// <summary>The folder with the slots of whoever sits at this PC, or null while the game does not know it.</summary>
        public static string Slots
        {
            get
            {
                if (!Ready)
                    return null;
                if (Home != null)
                    return Path.Combine(Home, "Saves");
                SaveManager saves = PersistentSingleton<SaveManager>.Instance;
                if (saves == null || !saves.IsUserSavePathInitialized || Player.Local == null)
                    return null;
                // When Steam answers late the game makes do with another folder, which may be somebody else's.
                string folder = saves.UserSavePath;
                return Path.GetFileName(folder.TrimEnd('/', '\\')) == Player.Local.PlayerCode ? folder : null;
            }
        }

        /// <summary>
        /// Where copies are put together. It is on the same drive as the saves, so that the finished folder can be moved in
        /// one step, and outside of them, so that the game never lists a half one.
        /// </summary>
        public static string Workshop => Path.Combine(DataFolder, "S1CoopTalk", "incoming");

        /// <summary>The mod's own notes, and copies that wait for a free slot.</summary>
        public static string Notes => Home != null ? Path.Combine(Home, "S1CoopTalk") : Store.Folder;

        // ---- Looking at saved games ----

        /// <summary>What a saved game says about itself, or null when it is not there or not complete.</summary>
        public static SavedWorld Read(string folder)
        {
            try
            {
                SavedWorld world = Describe(name => ReadFile(Path.Combine(folder, name)));
                world.Slot = Path.GetFileName(folder.TrimEnd('/', '\\'));
                world.Written = File.GetLastWriteTimeUtc(Path.Combine(folder, "Metadata.json"));
                return world;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // The game can still write to the file while it is read here, so looking at a save never makes saving fail.
        private static byte[] ReadFile(string path)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var data = new MemoryStream();
            file.CopyTo(data);
            return data.ToArray();
        }

        private static SavedWorld Describe(Func<string, byte[]> file)
        {
            using JsonDocument game = JsonDocument.Parse(file("Game.json"));
            using JsonDocument meta = JsonDocument.Parse(file("Metadata.json"));
            using JsonDocument time = JsonDocument.Parse(file("Time.json"));
            return new SavedWorld
            {
                Key = $"{game.RootElement.GetProperty("Seed").GetInt32()}_{Date(meta.RootElement.GetProperty("CreationDate")).Ticks}",
                Day = time.RootElement.GetProperty("ElapsedDays").GetInt32() + 1,
                Played = time.RootElement.GetProperty("Playtime").GetDouble(),
                LastUsed = Date(meta.RootElement.GetProperty("LastPlayedDate")),
            };
        }

        private static DateTime Date(JsonElement e)
        {
            int Part(string name) => e.GetProperty(name).GetInt32();
            return new DateTime(Part("Year"), Part("Month"), Part("Day"), Part("Hour"), Part("Minute"), Part("Second"));
        }

        /// <summary>Every slot on this PC that holds the given world.</summary>
        public static List<SavedWorld> SlotsWith(string world)
        {
            var found = new List<SavedWorld>();
            string slots = Slots;
            for (int n = 1; slots != null && n <= SlotCount; n++)
            {
                SavedWorld w = Read(SlotPath(slots, n));
                if (w != null && w.Key == world)
                    found.Add(w);
            }
            return found;
        }

        private static string SlotPath(string slots, int number) => Path.Combine(slots, "SaveGame_" + number);

        /// <summary>The first slot that is really free, or null. An empty folder counts as taken.</summary>
        public static string FreeSlot(string slots)
        {
            for (int n = 1; n <= SlotCount; n++)
            {
                string path = SlotPath(slots, n);
                if (!Directory.Exists(path) && !File.Exists(path))
                    return path;
            }
            return null;
        }

        // ---- The PC that sends ----

        /// <summary>Reads a whole saved game into memory in one go, so that no other save can get in between.</summary>
        public static Dictionary<string, byte[]> ReadAll(string folder)
        {
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            int room = MaxBytes;
            foreach (string path in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
            {
                string name = Path.GetRelativePath(folder, path).Replace('\\', '/');
                byte[] data = ReadFile(path);
                room -= data.Length;
                // Better no copy than one that quietly lacks something.
                if (!IsPlain(name))
                    throw new Refused("files", name);
                if (room < 0 || files.Count >= MaxFiles)
                    throw new Refused("size");
                files.Add(name, data);
            }
            return files;
        }

        /// <summary>Checks the files the same way the other PC will and packs them. Needs nothing of the game, so it can run beside it.</summary>
        public static byte[] Pack(Dictionary<string, byte[]> files, Note note)
        {
            Check(files, note);
            note.Files = new Dictionary<string, string>();
            foreach (KeyValuePair<string, byte[]> f in files)
                note.Files[f.Key] = Hash(f.Value);

            using var packed = new MemoryStream();
            using (var zip = new ZipArchive(packed, ZipArchiveMode.Create, true))
            {
                Add(zip, NoteName, JsonSerializer.SerializeToUtf8Bytes(note));
                foreach (KeyValuePair<string, byte[]> f in files)
                    Add(zip, SaveFolder + f.Key, f.Value);
            }
            if (packed.Length > MaxZip)
                throw new Refused("size");
            return packed.ToArray();
        }

        private static void Add(ZipArchive zip, string name, byte[] data)
        {
            using Stream to = zip.CreateEntry(name).Open();
            to.Write(data, 0, data.Length);
        }

        public static string Hash(byte[] data)
        {
            using SHA256 sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(data));
        }

        // ---- The PC that gets it ----

        /// <summary>
        /// Unpacks a copy in memory and makes sure that every file is there and unchanged, that it is for this player and this
        /// version of the game, and that both characters are who they should be. Returns the files as they belong on this PC.
        /// </summary>
        public static Dictionary<string, byte[]> Open(byte[] packed, string me, string game, out Note note)
        {
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            note = null;
            try
            {
                using var zip = new ZipArchive(new MemoryStream(packed), ZipArchiveMode.Read);
                if (zip.Entries.Count > MaxFiles + 1)
                    throw new Refused("damaged");
                int room = MaxBytes;
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    byte[] data = Unpack(entry, ref room);
                    string name = entry.FullName;
                    if (name == NoteName)
                        note = JsonSerializer.Deserialize<Note>(data);
                    else if (name.StartsWith(SaveFolder, StringComparison.Ordinal) && IsPlain(name.Substring(SaveFolder.Length)))
                        files.Add(name.Substring(SaveFolder.Length), data);
                    else
                        throw new Refused("damaged");
                }
            }
            catch (Exception e) when (!(e is Refused))
            {
                throw new Refused("damaged");
            }

            if (note?.Files == null || note.Files.Count != files.Count)
                throw new Refused("damaged");
            foreach (KeyValuePair<string, byte[]> f in files)
                if (!note.Files.TryGetValue(f.Key, out string hash) || hash != Hash(f.Value))
                    throw new Refused("damaged", f.Key);
            if (note.Game != game)
                throw new Refused("version");
            if (note.To != me)
                throw new Refused("players");
            Check(files, note);
            return SwapPlayers(files, note);
        }

        // Counts what really comes out, because the size a zip claims can be wrong.
        private static byte[] Unpack(ZipArchiveEntry entry, ref int room)
        {
            using Stream from = entry.Open();
            using var to = new MemoryStream();
            var buffer = new byte[16384];
            int n;
            while ((n = from.Read(buffer, 0, buffer.Length)) > 0)
            {
                room -= n;
                if (room < 0)
                    throw new Refused("damaged");
                to.Write(buffer, 0, n);
            }
            return to.ToArray();
        }

        /// <summary>
        /// Writes the files to a new folder in the workshop, reads them back from the disk, and only then moves that folder to
        /// a free slot. Moving fails when the slot has appeared in the meantime, so it can't replace anything.
        /// </summary>
        /// <returns>The number of the new slot.</returns>
        public static int Place(Dictionary<string, byte[]> files, DateTime written, string slots, string workshop)
        {
            string folder = Path.Combine(workshop, Guid.NewGuid().ToString("N"));
            try
            {
                foreach (KeyValuePair<string, byte[]> f in files)
                {
                    string path = Path.Combine(folder, f.Key.Replace('/', Path.DirectorySeparatorChar));
                    if (!Path.GetFullPath(path).StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        throw new Refused("damaged", f.Key);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                    file.Write(f.Value, 0, f.Value.Length);
                    // Really on the disk, not only on its way there, or a power cut would leave a slot full of empty files.
                    file.Flush(true);
                }

                Dictionary<string, byte[]> there = ReadAll(folder);
                if (there.Count != files.Count)
                    throw new Refused("disk");
                foreach (KeyValuePair<string, byte[]> f in files)
                    if (!there.TryGetValue(f.Key, out byte[] data) || !data.AsSpan().SequenceEqual(f.Value))
                        throw new Refused("disk", f.Key);

                if (!Directory.Exists(slots))
                    throw new Refused("folder");
                for (int attempt = 1; ; attempt++)
                {
                    string slot = FreeSlot(slots);
                    if (slot == null)
                        throw new Refused("full");
                    try
                    {
                        // By this moment the mod tells which of its notes fit to a save.
                        File.SetLastWriteTimeUtc(Path.Combine(folder, "Metadata.json"), written);
                        Directory.Move(folder, slot);
                        return int.Parse(slot.Substring(slot.Length - 1));
                    }
                    catch (Exception e) when (attempt < MoveAttempts && (e is IOException || e is UnauthorizedAccessException))
                    {
                        // A virus scanner is still reading the new files, or the slot was taken in this very moment.
                        Thread.Sleep(250);
                    }
                }
            }
            finally
            {
                Discard(folder, workshop);
            }
        }

        // The only thing here that deletes a folder. It takes nothing but a folder that Place made in the workshop.
        private static void Discard(string folder, string workshop)
        {
            string full = Path.GetFullPath(folder);
            if (Path.GetDirectoryName(full) != Path.GetFullPath(workshop) || !Guid.TryParseExact(Path.GetFileName(full), "N", out _) || !Directory.Exists(full))
                return;
            try
            {
                Directory.Delete(full, true);
            }
            catch (Exception)
            {
                // It stays where the game doesn't look, and goes at the next start.
            }
        }

        /// <summary>Half-finished copies stay behind when the game closes in the middle of one.</summary>
        public static void CleanUp()
        {
            if (!Ready || !Directory.Exists(Workshop))
                return;
            foreach (string folder in Directory.GetDirectories(Workshop))
                Discard(folder, Workshop);
        }

        /// <summary>Everything from the received bytes to the new slot. Without a free slot the copy is kept for later.</summary>
        /// <returns>The number of the new slot, or 0 when the copy waits.</returns>
        public static int Receive(byte[] packed, string from, string me, string game, string slots, string workshop, string notes)
        {
            Dictionary<string, byte[]> files = Open(packed, me, game, out Note note);
            if (note.From != from)
                throw new Refused("players");
            try
            {
                return PlaceWithNotes(files, note, slots, workshop, notes);
            }
            catch (Refused r) when (r.Why == "full")
            {
                Keep(WaitingFolder(notes), note, packed);
                return 0;
            }
        }

        private static int PlaceWithNotes(Dictionary<string, byte[]> files, Note note, string slots, string workshop, string notes)
        {
            int slot = Place(files, new DateTime(note.Written, DateTimeKind.Utc), slots, workshop);
            CarryNotes(notes, NotesName(note.Slot, note.World, note.From), NotesName("SaveGame_" + slot, note.World), note.Notes);
            return slot;
        }

        // ---- Copies that wait for a free slot ----

        private static string WaitingFolder(string notes) => Path.Combine(notes, "copies");

        // A newer copy of the same world takes the place of the one that waited before.
        private static void Keep(string folder, Note note, byte[] packed)
        {
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, $"{note.To}_{note.World}.zip"), temp = path + ".tmp";
            File.WriteAllBytes(temp, packed);
            File.Move(temp, path, true);
        }

        /// <summary>The copies that wait for this player, with the path of each.</summary>
        public static List<(string path, Note note)> Waiting(string notes, string me)
        {
            var found = new List<(string, Note)>();
            if (Directory.Exists(WaitingFolder(notes)))
                foreach (string path in Directory.GetFiles(WaitingFolder(notes), me + "_*.zip"))
                {
                    Note note = NoteOf(path);
                    if (note != null)
                        found.Add((path, note));
                }
            return found;
        }

        // Null when the file can't be read.
        private static Note NoteOf(string path)
        {
            try
            {
                using ZipArchive zip = ZipFile.OpenRead(path);
                int room = 1 << 20;
                return JsonSerializer.Deserialize<Note>(Unpack(zip.GetEntry(NoteName), ref room));
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Puts a waiting copy in a free slot, after all the checks again. The waiting file goes once the slot is there.</summary>
        public static int PlaceWaiting(string path, string me, string game, string slots, string workshop, string notes)
        {
            Dictionary<string, byte[]> files = Open(File.ReadAllBytes(path), me, game, out Note note);
            int slot = PlaceWithNotes(files, note, slots, workshop, notes);
            DropWaiting(path);
            return slot;
        }

        /// <summary>Deletes the file of a waiting copy, and nothing else.</summary>
        public static void DropWaiting(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // It only stays in the list a little longer.
            }
        }

        // ---- What the mod remembers ----

        // What the host notes about the world itself. Everything else belongs to whoever noted it, like their album.
        private static readonly string[] AboutWorld = { "claims", "give.open", "give.paid", "gifts", "gifts.news", "shop", "walls", "dares", "hats" };

        public static Dictionary<string, string> WorldNotes()
        {
            var notes = new Dictionary<string, string>();
            foreach (string key in AboutWorld)
                if (Store.Get(key).Length > 0)
                    notes[key] = Store.Get(key);
            return notes;
        }

        /// <summary>The file in which Store keeps the notes of a saved game, on the PC that hosts it or on a guest's.</summary>
        public static string NotesName(string slot, string world, string host = null) =>
            (host == null ? "" : $"guest_{host}_") + $"{Path.GetFileName(slot)}_{world.Substring(world.LastIndexOf('_') + 1)}.json";

        /// <summary>
        /// A copy begins with what this player noted about the world it was made of, and with what its host noted about the
        /// world itself. All of that stays in the mod's folder. The save is whole without it.
        /// </summary>
        public static void CarryNotes(string folder, string from, string to, Dictionary<string, string> world)
        {
            try
            {
                string mine = ReadText(folder, from);
                var notes = mine.Length > 0 ? JsonSerializer.Deserialize<Dictionary<string, string>>(mine) : new Dictionary<string, string>();
                foreach (string key in AboutWorld)
                {
                    notes.Remove(key);
                    if (world != null && world.TryGetValue(key, out string about))
                        notes[key] = about;
                }
                WriteText(folder, to, JsonSerializer.Serialize(notes));
            }
            catch (Exception)
            {
                // The album or the shopping list starts empty in the copy, and nothing else is missing.
            }
        }

        public static string ReadText(string folder, string name)
        {
            string path = Path.Combine(folder, name);
            return File.Exists(path) ? File.ReadAllText(path) : "";
        }

        public static void WriteText(string folder, string name, string text)
        {
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, name), temp = path + ".tmp";
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write))
            {
                file.Write(Encoding.UTF8.GetBytes(text));
                // A power cut right after the move would otherwise leave an empty file in place of the old one.
                file.Flush(true);
            }
            File.Move(temp, path, true);
        }

        // ---- Checks ----

        private static void Check(Dictionary<string, byte[]> files, Note note)
        {
            foreach (string name in Needed)
                if (!files.ContainsKey(name))
                    throw new Refused("files", name);
            foreach (KeyValuePair<string, byte[]> f in files)
                if (!LooksWhole(f.Value))
                    throw new Refused("files", f.Key);

            // Both names become folders, so they have to be nothing but Steam IDs.
            if (!ulong.TryParse(note.From, NumberStyles.None, CultureInfo.InvariantCulture, out _) || !ulong.TryParse(note.To, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                throw new Refused("players");
            // A folder for the old host next to Player_0 means that somebody already swapped the players by hand.
            string old = FolderOf(note.From);
            foreach (string name in files.Keys)
                if (name.StartsWith(old, StringComparison.OrdinalIgnoreCase))
                    throw new Refused("players");
            if (note.From == note.To || !IsCharacterOf(files, HostFolder, note.From) || !IsCharacterOf(files, FolderOf(note.To), note.To))
                throw new Refused("players");
            try
            {
                if (Describe(name => files[name]).Key == note.World)
                    return;
            }
            catch (Exception)
            {
                // Falls through to the refusal below.
            }
            throw new Refused("files");
        }

        private static string FolderOf(string steamId) => $"Players/Player_{steamId}/";

        // Somebody who never finished the start of the game has no character yet, and would begin again from nothing.
        private static bool IsCharacterOf(Dictionary<string, byte[]> files, string folder, string steamId)
        {
            if (!files.TryGetValue(folder + "Player.json", out byte[] data) || !files.ContainsKey(folder + "Inventory.json"))
                return false;
            try
            {
                using JsonDocument player = JsonDocument.Parse(data);
                return player.RootElement.GetProperty("PlayerCode").GetString() == steamId && player.RootElement.GetProperty("IntroCompleted").GetBoolean();
            }
            catch (Exception)
            {
                return false;
            }
        }

        // The game keeps whoever hosts in Player_0 and everybody else in a folder with their Steam ID. Without the swap the
        // new host would wake up as the other person.
        private static Dictionary<string, byte[]> SwapPlayers(Dictionary<string, byte[]> files, Note note)
        {
            string old = FolderOf(note.From), mine = FolderOf(note.To);
            var swapped = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, byte[]> f in files)
                if (f.Key.StartsWith(HostFolder, StringComparison.OrdinalIgnoreCase))
                    swapped.Add(old + f.Key.Substring(HostFolder.Length), f.Value);
                else if (f.Key.StartsWith(mine, StringComparison.OrdinalIgnoreCase))
                    swapped.Add(HostFolder + f.Key.Substring(mine.Length), f.Value);
                else
                    swapped.Add(f.Key, f.Value);
            return swapped;
        }

        // Only ordinary names of save files: nothing that could lead out of the folder or that Windows reads differently.
        private static bool IsPlain(string name)
        {
            if (name.Length > MaxPath || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return false;
            foreach (string part in name.Split('/'))
                if (part.Length == 0 || part != part.Trim(' ', '.') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Reserved.IsMatch(part))
                    return false;
            return true;
        }

        // A file that a crash cut short or filled with zeros would otherwise be copied faithfully.
        private static bool LooksWhole(byte[] data)
        {
            string text = Encoding.UTF8.GetString(data).Trim('\uFEFF', ' ', '\t', '\r', '\n');
            return text.Length >= 2 && ((text[0] == '{' && text[text.Length - 1] == '}') || (text[0] == '[' && text[text.Length - 1] == ']'));
        }
    }
}
