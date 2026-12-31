using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppScheduleOne.Audio;
using Il2CppScheduleOne.Core.Audio;
using Il2CppScheduleOne.DevUtilities;
using UnityEngine;
using Object = UnityEngine.Object;

namespace S1CoopTalk
{
    /// <summary>What one car's radio sounds like on this PC: all around for those inside, muffled and from the car for the others.</summary>
    public sealed class CarSound
    {
        public const float Far = 35f;

        private const float Loudest = 0.4f, Near = 4f, Muffled = 1600f, Open = 22000f, FadeSeconds = 0.9f, BlendSeconds = 0.35f;
        private const float LoadSeconds = 4f, CheckSeconds = 0.5f, JumpOver = 0.35f, CloseEnough = 0.03f, MostBend = 0.01f;
        private const int Samples = 256;

        private static Il2CppStructArray<float> _samples;
        private static bool _broken, _cantListen;

        private AudioSourceController _sound;
        private AudioSource _source;
        private AudioLowPassFilter _muffle;
        private Song _song;
        private float _loudness, _inside, _askedAt, _nextCheck, _peak;

        public bool Exists => _sound != null;

        public bool IsPlaying { get; private set; }

        /// <summary>Call it every frame. False once it has faded out completely.</summary>
        /// <param name="song">None lets it fade out where it is.</param>
        public bool Tick(Transform car, Song song, float position, float loudness, bool inside)
        {
            if (_sound == null && (_broken || !Build(car, inside)))
                return false;
            float step = Time.unscaledDeltaTime;
            _inside = Mathf.MoveTowards(_inside, inside ? 1f : 0f, step / BlendSeconds);
            _loudness = Mathf.MoveTowards(_loudness, loudness, step / FadeSeconds);
            _sound.VolumeMultiplier = _loudness;
            _source.spatialBlend = 1f - _inside;
            _muffle.enabled = _inside < 1f;
            _muffle.cutoffFrequency = Mathf.Lerp(Muffled, Open, _inside * _inside);
            if (song != null)
                Follow(song, position);
            return _loudness > 0f || loudness > 0f;
        }

        private void Follow(Song song, float position)
        {
            float now = Time.unscaledTime;
            if (_song != song)
            {
                _song = song;
                _sound.Stop();
                _sound.SetClip(song.Clip);
                song.Clip.LoadAudioData();
                IsPlaying = false;
                _askedAt = now;
            }
            // The end comes by itself.
            if (position >= song.Length - 0.1f)
                return;
            if (!IsPlaying)
            {
                // Everybody starts at the same moment, which lies a little in the future when somebody picks a song.
                bool loaded = song.Clip.loadState == AudioDataLoadState.Loaded || now - _askedAt > LoadSeconds;
                if (!loaded || position < 0f || now < _askedAt)
                    return;
                _sound.PitchMultiplier = 1f;
                _sound.Play();
                _source.time = position;
                IsPlaying = true;
                _nextCheck = now + CheckSeconds;
                return;
            }
            if (now < _nextCheck)
                return;
            _nextCheck = now + CheckSeconds;
            if (!_source.isPlaying)
            {
                // Something else stopped it. Not right away again, or a PC without sound would try all the time.
                IsPlaying = false;
                _askedAt = now + CheckSeconds;
                return;
            }
            float off = position - _source.time;
            if (Mathf.Abs(off) > JumpOver)
                _source.time = position;
            // A little faster or slower until it is right again, too little to hear.
            bool right = Mathf.Abs(off) < CloseEnough || Mathf.Abs(off) > JumpOver;
            _sound.PitchMultiplier = right ? 1f : 1f + Mathf.Clamp(off * 0.1f, -MostBend, MostBend);
        }

        /// <summary>How loud the music is at this moment, from 0 to 1 of its loudest, or -1 when that can't be told.</summary>
        public float Punch()
        {
            if (_cantListen || !IsPlaying || _source == null || _loudness <= 0.01f)
                return -1f;
            try
            {
                _samples ??= new Il2CppStructArray<float>(Samples);
                _source.GetOutputData(_samples, 0);
                float sum = 0f;
                for (int i = 0; i < Samples; i += 2)
                    sum += _samples[i] * _samples[i];
                float level = Mathf.Sqrt(sum * 2f / Samples);
                _peak = Mathf.Max(level, _peak * (1f - 0.2f * Time.unscaledDeltaTime));
                return _peak > 0.0001f ? level / _peak : 0f;
            }
            catch (Exception e)
            {
                _cantListen = true;
                Mod.Log.Warning("The radio can't listen to its own music: " + e.Message);
                return -1f;
            }
        }

        private bool Build(Transform car, bool inside)
        {
            // This kind of sound follows the player's music setting.
            AudioManager audio = PersistentSingleton<AudioManager>.Instance;
            _sound = audio != null ? audio.CreateAudioSourceController(EAudioType.Music, null, Loudest, true) : null;
            if (_sound == null || _sound._audioSource == null)
            {
                _broken = true;
                Mod.Log.Warning("Car radios stay silent with this version of the game");
                return false;
            }
            _sound.ApplyMixer();
            _sound.transform.SetParent(car, false);
            _sound.transform.localPosition = Vector3.up;
            _source = _sound._audioSource;
            _source.loop = false;
            _source.dopplerLevel = 0f;
            _source.minDistance = Near;
            _source.maxDistance = Far;
            _source.rolloffMode = AudioRolloffMode.Linear;
            _source.priority = 32;
            _muffle = _sound.gameObject.AddComponent<AudioLowPassFilter>();
            _inside = inside ? 1f : 0f;
            _loudness = 0f;
            _song = null;
            IsPlaying = false;
            return true;
        }

        public void End()
        {
            if (_sound != null)
                Object.Destroy(_sound.gameObject);
            _sound = null;
            _source = null;
            _song = null;
            IsPlaying = false;
        }
    }

    /// <summary>The game's own music steps back while a radio plays, and then gets back exactly the loudness it had.</summary>
    public static class GameMusic
    {
        private static readonly List<(AudioSourceController sound, float loudness)> Sounds = new List<(AudioSourceController, float)>();
        private static float _level = 1f;

        /// <param name="level">1 is how the game wants it.</param>
        public static void SetLevel(float level)
        {
            if (level >= 1f)
            {
                Reset();
                return;
            }
            if (Mathf.Abs(level - _level) < 0.01f)
                return;
            if (Sounds.Count == 0)
                Collect();
            _level = level;
            foreach ((AudioSourceController sound, float loudness) s in Sounds)
                if (s.sound != null)
                    s.sound.SetBaseVolume(s.loudness * level);
        }

        private static void Collect()
        {
            MusicManager music = PersistentSingleton<MusicManager>.Instance;
            if (music == null || music._tracks == null)
                return;
            foreach (MusicTrack t in music._tracks)
            {
                if (t == null)
                    continue;
                Add(t._audioSource);
                Add(t.TryCast<StartLoopMusicTrack>()?.LoopSound);
                Add(t.TryCast<PursuitLoopMusicTrack>()?.LoopSound);
            }
        }

        private static void Add(AudioSourceController sound)
        {
            if (sound != null)
                Sounds.Add((sound, sound._baseVolume));
        }

        public static void Reset()
        {
            foreach ((AudioSourceController sound, float loudness) s in Sounds)
                if (s.sound != null)
                    s.sound.SetBaseVolume(s.loudness);
            Sounds.Clear();
            _level = 1f;
        }
    }
}
