using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace S1PortuguesBR
{
    /// <summary>Swaps signs, product labels and graffiti for the Portuguese versions.</summary>
    public static class Textures
    {
        private sealed class Entry
        {
            public string File;
            public int[] Avg;
        }

        private static readonly Dictionary<string, List<Entry>> ByName = new Dictionary<string, List<Entry>>();
        private static readonly HashSet<int> Done = new HashSet<int>();
        private static readonly Dictionary<int, Texture2D> Swapped = new Dictionary<int, Texture2D>();
        private static string OriginalsRoot => Path.Combine(Mod.DataDir, "originals");
        private static string OriginalsDir => Path.Combine(OriginalsRoot, Application.version);

        // The game streams the detail levels of some textures from disk and writes them over anything put
        // in their place. Those stay untouched; the materials are pointed at a Portuguese copy instead.
        private static readonly Dictionary<string, Texture2D> Copies = new Dictionary<string, Texture2D>();
        private static readonly Dictionary<int, Texture2D> CopyOf = new Dictionary<int, Texture2D>();
        private static readonly Dictionary<int, Texture2D> OriginalOf = new Dictionary<int, Texture2D>();
        private static readonly int[] MainTextures = { Shader.PropertyToID("_BaseMap"), Shader.PropertyToID("_MainTex"), Shader.PropertyToID("Base_Map") };
        private static bool _loaded;

        private static void Load()
        {
            _loaded = true;
            Assembly asm = Assembly.GetExecutingAssembly();
            using Stream s = asm.GetManifestResourceStream("textures.manifest.json");
            if (s == null)
                return;
            using JsonDocument doc = JsonDocument.Parse(s);
            foreach (JsonElement e in doc.RootElement.EnumerateArray())
            {
                string name = e.GetProperty("name").GetString();
                if (!ByName.TryGetValue(name, out List<Entry> list))
                    ByName[name] = list = new List<Entry>();
                JsonElement avg = e.GetProperty("avg");
                list.Add(new Entry
                {
                    File = e.GetProperty("file").GetString(),
                    Avg = avg.ValueKind == JsonValueKind.Array ? avg.EnumerateArray().Select(x => x.GetInt32()).ToArray() : null
                });

                // Originals kept by earlier versions of the mod belong to an older version of the game.
                string old = list[list.Count - 1].File == null ? null : Path.Combine(OriginalsRoot, list[list.Count - 1].File);
                if (old != null && File.Exists(old))
                    File.Delete(old);
            }
        }

        /// <summary>Replaces any listed texture that has been loaded since the last call.</summary>
        public static void Apply()
        {
            if (!Translator.Enabled)
            {
                Restore();
                return;
            }
            if (!_loaded)
                Load();

            foreach (Texture2D tex in Resources.FindObjectsOfTypeAll<Texture2D>())
            {
                if (tex == null || !ByName.TryGetValue(tex.name, out List<Entry> options) || !Done.Add(tex.GetInstanceID()))
                    continue;
                try
                {
                    Entry entry = Pick(tex, options);
                    if (entry.File == null)
                        continue; // Shares its name with a listed texture but has nothing to translate.
                    if (tex.streamingMipmaps)
                    {
                        Copy(tex, entry);
                        continue;
                    }
                    KeepOriginal(tex, entry);
                    Replace(tex, entry);
                    Swapped[tex.GetInstanceID()] = tex;
                }
                catch (Exception e)
                {
                    Mod.Log.Warning($"Texture {tex.name}: {e.Message}");
                }
            }
            PointMaterials(CopyOf);
        }

        private static void Copy(Texture2D tex, Entry entry)
        {
            if (!Copies.TryGetValue(entry.File, out Texture2D copy) || copy == null)
            {
                copy = new Texture2D(4, 4, tex.format, true)
                {
                    name = tex.name,
                    wrapModeU = tex.wrapModeU,
                    wrapModeV = tex.wrapModeV,
                    filterMode = tex.filterMode,
                    anisoLevel = tex.anisoLevel,
                    mipMapBias = tex.mipMapBias,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                Replace(copy, entry);
                Copies[entry.File] = copy;
                Done.Add(copy.GetInstanceID());
            }
            tex.hideFlags |= HideFlags.DontUnloadUnusedAsset; // Still needed for switching back.
            CopyOf[tex.GetInstanceID()] = copy;
            OriginalOf[copy.GetInstanceID()] = tex;
        }

        private static void PointMaterials(Dictionary<int, Texture2D> to)
        {
            if (to.Count == 0)
                return;
            foreach (Material m in Resources.FindObjectsOfTypeAll<Material>())
            {
                if (m == null)
                    continue;
                foreach (int property in MainTextures)
                {
                    if (!m.HasTexture(property))
                        continue;
                    Texture now = m.GetTexture(property);
                    if (now != null && to.TryGetValue(now.GetInstanceID(), out Texture2D other) && other != null)
                        m.SetTexture(property, other);
                }
            }
        }

        // The first time a texture is swapped its original is written out, so switching back to English
        // works without restarting. Later runs find the file already there and skip the work.
        private static string OriginalPath(Entry entry) => Path.Combine(OriginalsDir, entry.File);

        private static readonly Dictionary<int, string> SwappedFile = new Dictionary<int, string>();

        private static void KeepOriginal(Texture2D tex, Entry entry)
        {
            string path = OriginalPath(entry);
            SwappedFile[tex.GetInstanceID()] = path;
            if (File.Exists(path))
                return;
            Directory.CreateDirectory(OriginalsDir);

            RenderTexture rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            RenderTexture previous = RenderTexture.active;
            Graphics.Blit(tex, rt);
            RenderTexture.active = rt;
            var read = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false);
            read.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0);
            read.Apply();
            File.WriteAllBytes(path, ImageConversion.EncodeToPNG(read).ToArray());
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);
            UnityEngine.Object.Destroy(read);
        }

        private static void Restore()
        {
            foreach (KeyValuePair<int, Texture2D> pair in Swapped)
            {
                if (pair.Value == null || !SwappedFile.TryGetValue(pair.Key, out string path) || !File.Exists(path))
                    continue;
                ImageConversion.LoadImage(pair.Value, new Il2CppStructArray<byte>(File.ReadAllBytes(path)), false);
                Done.Remove(pair.Key);
            }
            Swapped.Clear();
            PointMaterials(OriginalOf);
        }

        // A few textures share a name; the one meant is told apart by its average color.
        private static Entry Pick(Texture2D tex, List<Entry> options)
        {
            if (options.Count == 1)
                return options[0];

            Color32 avg = Average(tex);
            return options.OrderBy(o => o.Avg == null ? int.MaxValue
                : Math.Abs(o.Avg[0] - avg.r) + Math.Abs(o.Avg[1] - avg.g) + Math.Abs(o.Avg[2] - avg.b)).First();
        }

        private static Color32 Average(Texture2D tex)
        {
            const int size = 64; // A single pixel would only see the center of a texture without mip levels.
            RenderTexture rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            RenderTexture previous = RenderTexture.active;
            Graphics.Blit(tex, rt);
            RenderTexture.active = rt;
            var read = new Texture2D(size, size, TextureFormat.RGBA32, false);
            read.ReadPixels(new Rect(0, 0, size, size), 0, 0);
            read.Apply();
            long r = 0, g = 0, b = 0;
            Il2CppStructArray<Color32> pixels = read.GetPixels32();
            foreach (Color32 p in pixels)
            {
                r += p.r;
                g += p.g;
                b += p.b;
            }
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);
            UnityEngine.Object.Destroy(read);
            int n = pixels.Length;
            return new Color32((byte)(r / n), (byte)(g / n), (byte)(b / n), 255);
        }

        private static void Replace(Texture2D tex, Entry entry)
        {
            using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("textures." + entry.File);
            if (s == null)
                return;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            byte[] raw = ms.ToArray();
            ImageConversion.LoadImage(tex, new Il2CppStructArray<byte>(raw), false);
        }
    }
}
