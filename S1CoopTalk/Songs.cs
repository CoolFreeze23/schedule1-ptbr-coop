using System.Collections.Generic;
using Il2CppScheduleOne;
using Il2CppScheduleOne.ItemFramework;
using Il2CppScheduleOne.ObjectScripts;
using UnityEngine;

namespace S1CoopTalk
{
    public sealed class Song
    {
        public string Name;
        public AudioClip Clip;
        public float Length;
        /// <summary>Beats per minute and seconds until the first beat, or 0 for songs without a steady beat.</summary>
        public float Tempo, FirstBeat;
    }

    /// <summary>The songs of the game's own jukebox. They are read from the item, so nobody has to own one.</summary>
    public static class Songs
    {
        // The game doesn't say how fast its songs are, so this was measured from the recordings.
        private static readonly Dictionary<string, (float tempo, float firstBeat)> Beats = new Dictionary<string, (float, float)>
        {
            ["that sinking feeling"] = (125f, 0.015f), ["uncle nelson"] = (75f, 0.008f), ["adventures in grassland"] = (70f, 0.437f),
            ["unaltered"] = (106f, 0.018f), ["that afternoon glow"] = (95f, 0.007f), ["that longing feeling"] = (95f, 0.033f),
            ["hazy concentration"] = (93f, 0.02f), ["snuck"] = (115f, 0.005f), ["a big open area with big shiny equipment"] = (115f, 0.005f),
            ["rusted pruning blade"] = (70f, 0.009f), ["intermissio."] = (120f, 0.276f), ["mustard seed"] = (90f, 0.007f),
            ["something\u2019s gone wrong"] = (130f, 0.014f), ["everything\u2019s gone wrong"] = (130f, 0.014f), ["the life i deserve"] = (105f, 0.018f),
            ["the life i got"] = (110f, 0.006f), ["violently high"] = (100f, 0.381f), ["that benji feeling"] = (90f, 0.021f),
            ["that abandoned feeling"] = (116f, 0.264f), ["royalty in loyalty"] = (72.5f, 0.009f), ["ON YOUR FEET, SAMURAI!"] = (135f, 0.014f),
            ["forecast"] = (105f, 0.018f), ["curiosity and distance"] = (136f, 0.437f), ["blue turf"] = (90f, 0.188f),
        };

        private const float ShortestSong = 5f;

        private static List<Song> _all;

        /// <summary>Empty when the game keeps its songs somewhere else after an update.</summary>
        public static List<Song> All
        {
            get
            {
                if (_all != null)
                    return _all;
                _all = new List<Song>();
                BuildableItemDefinition item = Registry.ItemExists("jukebox") ? Registry.GetItem("jukebox").TryCast<BuildableItemDefinition>() : null;
                // Only looked at. A second one in the world would be saved and seen by everybody.
                Jukebox box = item != null && item.BuiltItem != null ? item.BuiltItem.TryCast<Jukebox>() : null;
                if (box == null || box.TrackList == null)
                    return _all;
                foreach (Jukebox.Track t in box.TrackList)
                    if (t != null && t.Clip != null && t.Clip.length > ShortestSong && !string.IsNullOrEmpty(t.TrackName))
                    {
                        Beats.TryGetValue(t.TrackName, out (float tempo, float firstBeat) beat);
                        _all.Add(new Song { Name = t.TrackName, Clip = t.Clip, Length = t.Clip.length, Tempo = beat.tempo, FirstBeat = beat.firstBeat });
                    }
                return _all;
            }
        }

        public static Song Find(string name) => All.Find(s => s.Name == name);

        /// <summary>The song that many steps on. With the same number for mix, everybody gets the same mixed order.</summary>
        public static Song After(Song song, int steps, int mix)
        {
            var order = new List<Song>(All);
            var dice = new System.Random(mix);
            for (int i = order.Count - 1; i > 0 && mix != 0; i--)
            {
                int j = dice.Next(i + 1);
                (order[i], order[j]) = (order[j], order[i]);
            }
            return order[(order.IndexOf(song) + steps + order.Count) % order.Count];
        }

        /// <summary>The game can let go of its songs between two scenes, so they are looked up again.</summary>
        public static void Reset() => _all = null;
    }
}
