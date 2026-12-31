using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace S1CoopTalk
{
    /// <summary>
    /// Lays out a page with the game's own text and picture parts where nobody sees it, and turns it into one picture.
    /// Pages are made one after the other and take a few frames each.
    /// </summary>
    public static class Press
    {
        private const int SettleFrames = 2;
        private const float WaitForPaper = 20f;
        private static readonly Vector3 Away = new Vector3(0f, -4000f, 0f);

        private sealed class Job
        {
            public int Width, Height, Frames;
            public float Since = -1f;
            public Func<bool> Ready;
            public Action<RectTransform> Lay;
            public Action<Texture2D> Done;
            public GameObject Root;
        }

        private static readonly List<Job> Jobs = new List<Job>();
        private static readonly Dictionary<string, Task<byte[]>> Underway = new Dictionary<string, Task<byte[]>>();
        private static readonly Dictionary<string, Texture2D> Drawn = new Dictionary<string, Texture2D>();
        private static TMP_FontAsset _hand;

        /// <param name="ready">Checked every frame until the parts the page needs are there.</param>
        /// <param name="lay">Fills the page. Its size in units is its size in pixels.</param>
        /// <param name="done">Gets the picture, or null when it could not be made. The caller owns it.</param>
        public static void Make(int width, int height, Func<bool> ready, Action<RectTransform> lay, Action<Texture2D> done) =>
            Jobs.Add(new Job { Width = width, Height = height, Ready = ready, Lay = lay, Done = done });

        public static void Tick()
        {
            if (Jobs.Count == 0)
                return;
            Job job = Jobs[0];
            if (job.Root == null)
            {
                if (job.Since < 0f)
                    job.Since = Time.unscaledTime;
                if (!job.Ready() && Time.unscaledTime - job.Since < WaitForPaper)
                    return;
                try
                {
                    Lay(job);
                }
                catch (Exception e)
                {
                    Mod.Log.Warning("A page could not be laid out: " + e.Message);
                    Finish(job, null);
                }
                return;
            }
            // Text and pictures need a frame before they have their final shape.
            if (++job.Frames < SettleFrames)
                return;
            Texture2D picture = null;
            try
            {
                picture = Snapshot.Page(Away, job.Width, job.Height);
            }
            catch (Exception e)
            {
                Mod.Log.Warning("A page could not be made: " + e.Message);
            }
            Finish(job, picture);
        }

        private static void Lay(Job job)
        {
            job.Root = new GameObject("S1 Page");
            UnityEngine.Object.DontDestroyOnLoad(job.Root);
            Canvas canvas = job.Root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            RectTransform root = job.Root.GetComponent<RectTransform>();
            root.sizeDelta = new Vector2(job.Width, job.Height);
            root.position = Away;
            root.localScale = Vector3.one * Snapshot.PageScale;
            job.Lay(root);
            Snapshot.SetLayer(job.Root.transform, Snapshot.StudioLayer);
        }

        private static void Finish(Job job, Texture2D picture)
        {
            Jobs.Remove(job);
            if (job.Root != null)
                UnityEngine.Object.Destroy(job.Root);
            job.Done(picture);
        }

        public static void Reset()
        {
            foreach (Job job in Jobs)
                if (job.Root != null)
                    UnityEngine.Object.Destroy(job.Root);
            Jobs.Clear();
        }

        // ---- Parts for pages ----

        /// <summary>A drawing that is worked out once, beside the game. Null until it is finished.</summary>
        public static Texture2D Drawing(string key, int width, int height, Func<byte[]> draw)
        {
            if (Drawn.TryGetValue(key, out Texture2D texture) && texture != null)
                return texture;
            if (!Underway.TryGetValue(key, out Task<byte[]> task))
            {
                Underway[key] = Task.Run(draw);
                return null;
            }
            if (!task.IsCompleted)
                return null;
            Underway.Remove(key);
            return Drawn[key] = Texture(task.Result, width, height, false);
        }

        public static Texture2D Texture(byte[] rgba, int width, int height, bool forWorld)
        {
            var pixels = new Color32[width * height];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = new Color32(rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]);
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, forWorld) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
            if (forWorld)
                texture.anisoLevel = 4;
            texture.SetPixels32(pixels);
            texture.Apply(forWorld, true);
            return texture;
        }

        public static RawImage Picture(Transform parent, Texture texture, float width, float height, Color? tint = null)
        {
            RawImage image = Ui.Box(parent, "Picture", new Vector2(width, height)).gameObject.AddComponent<RawImage>();
            image.texture = texture;
            image.color = tint ?? Color.white;
            image.raycastTarget = false;
            return image;
        }

        public static RectTransform Bar(Transform parent, float width, float height, Color color)
        {
            RectTransform bar = Ui.Box(parent, "Bar", new Vector2(width, height));
            Image image = bar.gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            return bar;
        }

        /// <summary>Puts a part where a ruler would: from the top left corner of its parent.</summary>
        public static RectTransform From(this RectTransform part, float left, float top)
        {
            part.anchorMin = part.anchorMax = new Vector2(0f, 1f);
            part.pivot = new Vector2(0f, 1f);
            part.anchoredPosition = new Vector2(left, -top);
            return part;
        }

        /// <summary>One line that shrinks when it is too long.</summary>
        public static TextMeshProUGUI Line(Transform parent, string text, float size, float left, float top, float width, float height, Color color, TextAlignmentOptions align = TextAlignmentOptions.Left)
        {
            TextMeshProUGUI label = Ui.Label(parent, size, align);
            label.enableAutoSizing = true;
            label.fontSizeMax = size;
            label.fontSizeMin = size * 0.45f;
            label.color = color;
            label.text = text;
            label.rectTransform.sizeDelta = new Vector2(width, height);
            label.rectTransform.From(left, top);
            return label;
        }

        /// <summary>Gives a label the game's handwriting, as far as it has the letters.</summary>
        public static TextMeshProUGUI ByHand(this TextMeshProUGUI label)
        {
            TMP_FontAsset hand = Hand();
            if (hand != null && (hand.atlasPopulationMode == AtlasPopulationMode.Dynamic ? hand.TryAddCharacters(label.text) : hand.HasCharacters(label.text)))
                label.font = hand;
            else
                label.fontStyle = FontStyles.Italic;
            return label;
        }

        private static TMP_FontAsset Hand()
        {
            if (_hand != null)
                return _hand;
            foreach (TMP_FontAsset f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
                if (f != null && (f.name.StartsWith("Caveat") || f.name.StartsWith("Handlee") && _hand == null))
                    _hand = f;
            return _hand;
        }
    }
}
