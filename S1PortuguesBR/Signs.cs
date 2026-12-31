using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace S1PortuguesBR
{
    /// <summary>
    /// Shop signs whose English lettering is solid geometry. Each gets a Portuguese twin in the same place, built by
    /// tools/build_signs.py, and the original is hidden while Portuguese is on.
    /// </summary>
    public static class Signs
    {
        private sealed class Shape
        {
            public string Resource;
            public bool Local; // Rides on a vehicle, so it's a child of the original instead of standing in the world.
            public Mesh Mesh;
        }

        private sealed class Sign
        {
            public Shape Shape;
            public string Path;
            public string[] Hide;
            public Renderer Original;
            public bool WasOn; // What the game wants, while the original is hidden.
            public bool Hidden;
            public readonly List<Renderer> LowDetail = new List<Renderer>();
            public GameObject Twin;
            public MeshRenderer TwinRenderer;
        }

        private static List<Sign> _signs;

        private static void Load()
        {
            _signs = new List<Sign>();
            foreach (string res in Assembly.GetExecutingAssembly().GetManifestResourceNames().Where(r => r.StartsWith("signs.")))
            {
                using JsonDocument doc = Read(res);
                var shape = new Shape { Resource = res, Local = doc.RootElement.GetProperty("local").GetBoolean() };
                foreach (JsonElement at in doc.RootElement.GetProperty("at").EnumerateArray())
                    _signs.Add(new Sign
                    {
                        Shape = shape,
                        Path = at.GetProperty("path").GetString(),
                        Hide = at.GetProperty("hide").EnumerateArray().Select(e => e.GetString()).ToArray()
                    });
            }
        }

        private static JsonDocument Read(string resource)
        {
            using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource);
            using var unzipped = new GZipStream(s, CompressionMode.Decompress);
            return JsonDocument.Parse(unzipped);
        }

        private static Mesh Build(string resource)
        {
            using JsonDocument doc = Read(resource);
            JsonElement root = doc.RootElement;
            JsonElement verts = root.GetProperty("verts"), normals = root.GetProperty("normals"), uvs = root.GetProperty("uvs");
            int n = verts.GetArrayLength(), i = 0;
            var v = new Il2CppStructArray<Vector3>(n);
            var no = new Il2CppStructArray<Vector3>(n);
            var uv = new Il2CppStructArray<Vector2>(n);
            foreach (JsonElement e in verts.EnumerateArray())
                v[i++] = new Vector3(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());
            i = 0;
            foreach (JsonElement e in normals.EnumerateArray())
                no[i++] = new Vector3(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());
            i = 0;
            foreach (JsonElement e in uvs.EnumerateArray())
                uv[i++] = new Vector2(e[0].GetSingle(), e[1].GetSingle());

            var mesh = new Mesh { name = resource, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.vertices = v;
            mesh.normals = no;
            mesh.uv = uv;
            JsonElement subs = root.GetProperty("subs");
            mesh.subMeshCount = subs.GetArrayLength();
            int index = 0;
            foreach (JsonElement sub in subs.EnumerateArray())
            {
                var tris = new Il2CppStructArray<int>(sub.GetArrayLength());
                int k = 0;
                foreach (JsonElement t in sub.EnumerateArray())
                    tris[k++] = t.GetInt32();
                mesh.SetTriangles(tris, index++);
            }
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            mesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return mesh;
        }

        /// <summary>Every renderer at a path. Several objects can share a name, so all branches are followed.</summary>
        private static List<Renderer> Find(string path)
        {
            string[] names = path.Split('/');
            var at = new List<Transform>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded)
                    continue;
                foreach (GameObject root in scene.GetRootGameObjects())
                    if (root.name == names[0])
                        at.Add(root.transform);
            }
            for (int depth = 1; depth < names.Length && at.Count > 0; depth++)
            {
                var next = new List<Transform>();
                foreach (Transform t in at)
                    for (int c = 0; c < t.childCount; c++)
                        if (t.GetChild(c).name == names[depth])
                            next.Add(t.GetChild(c));
                at = next;
            }
            return at.Select(t => t.GetComponent<Renderer>()).Where(r => r != null).ToList();
        }

        public static void Apply()
        {
            if (_signs == null)
                Load();
            foreach (Sign sign in _signs)
            {
                try
                {
                    if (sign.Original == null || sign.Twin == null)
                        Place(sign);
                }
                catch (Exception e)
                {
                    Mod.Log.Warning($"Sign {sign.Path}: {e.Message}");
                }
            }
            Follow();
        }

        private static void Place(Sign sign)
        {
            sign.Original = null;
            sign.Hidden = false;
            sign.LowDetail.Clear();
            List<Renderer> found = Find(sign.Path);
            if (found.Count == 0)
                return; // Another map is loaded.
            Shape shape = sign.Shape;
            if (shape.Mesh == null)
                shape.Mesh = Build(shape.Resource);
            Vector3 center = shape.Mesh.bounds.center;
            Renderer original = found.OrderBy(r => (r.bounds.center - center).sqrMagnitude).First();
            if (!shape.Local && (original.bounds.center - center).magnitude > 1.5f)
            {
                Mod.Log.Warning($"Sign {sign.Path}: the game moved it, left as it is.");
                return;
            }
            var go = new GameObject("S1 Sign " + original.name) { layer = original.gameObject.layer };
            if (shape.Local)
                go.transform.SetParent(original.transform, false);
            else
                SceneManager.MoveGameObjectToScene(go, original.gameObject.scene);
            go.AddComponent<MeshFilter>().sharedMesh = shape.Mesh;
            sign.TwinRenderer = go.AddComponent<MeshRenderer>();
            sign.TwinRenderer.receiveShadows = original.receiveShadows;
            sign.TwinRenderer.sharedMaterials = original.sharedMaterials;
            sign.Twin = go;
            sign.Original = original;
            Culling.Add(original, sign.TwinRenderer);
            foreach (string low in sign.Hide)
                sign.LowDetail.AddRange(Find(low));
        }

        /// <summary>Shops switch their signs on at night and hide with their building: the twins follow.</summary>
        public static void Follow()
        {
            if (_signs == null)
                return;
            foreach (Sign sign in _signs)
            {
                if (sign.Original == null || sign.Twin == null)
                    continue;
                bool on = Translator.Enabled;
                if (on)
                {
                    if (!sign.Hidden)
                        sign.WasOn = sign.Original.enabled;
                    else if (sign.Original.enabled)
                        sign.WasOn = true;
                    sign.Original.enabled = false;
                }
                else if (sign.Hidden)
                {
                    sign.Original.enabled = sign.WasOn;
                }
                if (sign.Hidden != on)
                    foreach (Renderer low in sign.LowDetail)
                        if (low != null)
                            low.enabled = !on;
                sign.Hidden = on;
                bool show = on && sign.WasOn && sign.Original.gameObject.activeInHierarchy;
                if (sign.Twin.activeSelf != show)
                    sign.Twin.SetActive(show);
                if (show)
                    sign.TwinRenderer.sharedMaterials = sign.Original.sharedMaterials;
            }
        }
    }
}
