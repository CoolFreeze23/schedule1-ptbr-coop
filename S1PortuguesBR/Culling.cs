using System.Collections.Generic;
using Il2CppTMPro;
using UnityEngine;

namespace S1PortuguesBR
{
    /// <summary>
    /// The game stops drawing buildings you can't see, one listed renderer at a time. Our signs aren't on its list, and
    /// neither are the helper objects TextMeshPro draws accented letters with, so "É" would hang in the air where a
    /// café sign was hidden. Both copy their owner every frame.
    /// </summary>
    public static class Culling
    {
        private static readonly List<(Renderer Owner, Renderer Copy)> Signs = new List<(Renderer, Renderer)>();
        private static readonly List<(Renderer Owner, Renderer Copy)> Letters = new List<(Renderer, Renderer)>();
        private static readonly List<Transform> Texts = new List<Transform>();

        public static void Add(Renderer owner, Renderer copy)
        {
            Signs.RemoveAll(p => p.Owner == null || p.Copy == null);
            Signs.Add((owner, copy));
        }

        /// <summary>Walks the whole map, so only while it loads. What spawns later isn't on the game's list anyway.</summary>
        public static void FindTexts()
        {
            Texts.Clear();
            foreach (TextMeshPro text in Object.FindObjectsOfType<TextMeshPro>(true))
                Texts.Add(text.transform);
            FindLetters();
        }

        /// <summary>Texts gain and lose helpers when they change, so the list is made again every few seconds.</summary>
        public static void FindLetters()
        {
            Letters.Clear();
            foreach (Transform text in Texts)
            {
                if (text == null)
                    continue;
                for (int i = 0; i < text.childCount; i++)
                {
                    TMP_SubMesh sub = text.GetChild(i).GetComponent<TMP_SubMesh>();
                    if (sub != null)
                        Letters.Add((text.GetComponent<Renderer>(), sub.GetComponent<Renderer>()));
                }
            }
        }

        public static void Tick()
        {
            Follow(Signs);
            Follow(Letters);
        }

        private static void Follow(List<(Renderer Owner, Renderer Copy)> pairs)
        {
            foreach ((Renderer owner, Renderer copy) in pairs)
            {
                if (owner == null || copy == null)
                    continue;
                bool off = owner.forceRenderingOff;
                if (copy.forceRenderingOff != off)
                    copy.forceRenderingOff = off;
                var shadows = owner.shadowCastingMode;
                if (copy.shadowCastingMode != shadows)
                    copy.shadowCastingMode = shadows;
            }
        }
    }
}
