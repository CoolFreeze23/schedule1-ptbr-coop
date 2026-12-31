using System;
using System.Collections.Generic;
using System.Text.Json;
using Il2CppFishNet;
using Il2CppScheduleOne.EntityFramework;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.Property;
using Il2CppTMPro;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// Photos and posters in the wall artworks the players own. Only the look changes, on every PC for itself, so the
    /// saved game still holds a normal artwork. The host keeps the list of what hangs where.
    /// </summary>
    public static class WallPictures
    {
        private const string HangMail = "photo.hang", OneMail = "photo.wall", AllMail = "photo.walls", StoreKey = "walls", LookName = "s1ct photo";
        private const int Pixels = 768, MaxHung = 200;
        private const float CheckEvery = 2f, NextHang = 0.1f, GoneAfter = 20f, LookDistance = 7f, LookEvery = 0.1f;

        private static readonly HashSet<string> Artworks = new HashSet<string>
        {
            "artworkbeachday", "artworklines", "artworkmenace", "artworkmillie", "artworkoffer", "artworkrapscallion",
        };

        // Looking around and walking stay free. The buttons that answer must not do something else as well.
        private static readonly string[] Buttons =
        {
            "PrimaryClick", "SecondaryClick", "Jump", "Interact", "PrimaryExit", "SecondaryExit", "TogglePause", "Crouch", "Submit", "UIBack", "UISelect",
        };

        private static readonly string[] TextureNames = { "_BaseMap", "_MainTex", "Base_Map" };

        // One artwork that shows a picture on this PC, with what is needed to give its own one back.
        private sealed class Frame
        {
            public string Picture;
            public BuildableItem Item;
            public Renderer Renderer;
            public int Index;
            public Material Before, Own;
            public Texture2D Texture;
        }

        private static readonly Dictionary<string, Frame> Shown = new Dictionary<string, Frame>();
        private static readonly Dictionary<string, float> MissingSince = new Dictionary<string, float>();
        private static Dictionary<string, string> _hung = new Dictionary<string, string>();
        private static bool _loaded;
        private static float _nextCheck;

        // Looking for the right frame.
        private static string _choosing, _target;
        private static List<BuildableItem> _near = new List<BuildableItem>();
        private static float _nextLook;
        private static int _choosingSince;
        private static GameObject _bar;
        private static TextMeshProUGUI _barText;
        private static HintLine _barHints;

        public static void Install()
        {
            Mail.On(HangMail, (from, body) =>
            {
                if (InstanceFinder.IsServer && Split(body, out string guid, out string id))
                    Decide(guid, id);
            });
            Mail.On(OneMail, (from, body) =>
            {
                if (!InstanceFinder.IsServer && Split(body, out string guid, out string id))
                    Note(guid, id);
            });
            Mail.On(AllMail, OnAll);
            Peers.Arrived += who =>
            {
                if (InstanceFinder.IsServer)
                    Mail.Send(who, AllMail, JsonSerializer.Serialize(_hung));
            };
        }

        public static bool IsHanging(string id) => _hung.ContainsValue(id);

        public static bool IsChoosing => _choosing != null;

        public static void Tick()
        {
            if (!Peers.WorldReady)
                return;
            if (!_loaded && InstanceFinder.IsServer && Store.Ready)
                Load();
            if (_choosing != null)
                Look();
            if (Time.unscaledTime < _nextCheck || _hung.Count == 0 && Shown.Count == 0)
                return;
            _nextCheck = Time.unscaledTime + CheckEvery;
            Check();
        }

        public static void Reset()
        {
            StopLooking(false);
            foreach (string guid in new List<string>(Shown.Keys))
                TakeDown(guid);
            _hung = new Dictionary<string, string>();
            MissingSince.Clear();
            _loaded = false;
            _nextCheck = 0f;
        }

        // ---- The list ----

        private static bool Split(string body, out string guid, out string id)
        {
            string[] parts = body.Split('|');
            guid = parts[0];
            id = parts.Length > 1 ? parts[1] : "";
            return parts.Length == 2 && IsGuid(guid) && (id.Length == 0 || IsPicture(id));
        }

        private static bool IsGuid(string s) => Guid.TryParse(s, out _) && s.Length == 36;

        private static bool IsPicture(string s)
        {
            foreach (char c in s)
                if (!Uri.IsHexDigit(c))
                    return false;
            return s.Length == 16;
        }

        private static void Load()
        {
            _loaded = true;
            string saved = Store.Get(StoreKey);
            if (saved.Length > 0)
                _hung = Read(saved);
        }

        private static Dictionary<string, string> Read(string json)
        {
            var good = new Dictionary<string, string>();
            try
            {
                foreach (KeyValuePair<string, string> e in JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? good)
                    if (IsGuid(e.Key) && e.Value != null && IsPicture(e.Value) && good.Count < MaxHung)
                        good[e.Key] = e.Value;
            }
            catch (JsonException e)
            {
                Mod.Log.Warning("The list of hung pictures could not be read: " + e.Message);
            }
            return good;
        }

        private static void OnAll(string from, string body)
        {
            if (InstanceFinder.IsServer)
                return;
            _hung = Read(body);
            _nextCheck = 0f;
        }

        /// <summary>Hangs a picture, or takes it down when there is no id. The host has the last word.</summary>
        private static void Ask(string guid, string id)
        {
            if (InstanceFinder.IsServer)
            {
                Decide(guid, id);
                return;
            }
            // Time for the host's answer before anything on the wall changes back.
            _nextCheck = Time.unscaledTime + CheckEvery;
            foreach (Player p in Peers.Others())
                if (Peers.Ready(p.PlayerName))
                    Mail.Send(p.PlayerName, HangMail, guid + "|" + id);
        }

        private static void Decide(string guid, string id)
        {
            if (!Peers.WorldReady || !Store.Ready)
                return;
            if (id.Length > 0 && (_hung.Count >= MaxHung && !_hung.ContainsKey(guid) || Placed().Find(i => IdOf(i) == guid) == null))
                return;
            Note(guid, id);
            Store.Set(StoreKey, _hung.Count > 0 ? JsonSerializer.Serialize(_hung) : "");
            foreach (Player p in Peers.Others())
                if (Peers.Ready(p.PlayerName))
                    Mail.Send(p.PlayerName, OneMail, guid + "|" + id);
        }

        private static void Note(string guid, string id)
        {
            if (id.Length == 0)
                _hung.Remove(guid);
            else
                _hung[guid] = id;
            _nextCheck = 0f;
        }

        // ---- What hangs ----

        private static string IdOf(BuildableItem item) => item.GUID.ToString();

        /// <summary>Every artwork on the walls of places the players own.</summary>
        private static List<BuildableItem> Placed()
        {
            var found = new List<BuildableItem>();
            if (Property.OwnedProperties != null)
                foreach (Property p in Property.OwnedProperties)
                    AddFrom(p, found);
            if (Business.OwnedBusinesses != null)
                foreach (Business b in Business.OwnedBusinesses)
                    AddFrom(b, found);
            return found;
        }

        private static void AddFrom(Property p, List<BuildableItem> found)
        {
            if (p == null || p.BuildableItems == null)
                return;
            foreach (BuildableItem item in p.BuildableItems)
                if (item != null && !item.IsDestroyed && !item.isGhost && item.ItemInstance != null && Artworks.Contains(item.ItemInstance.ID.ToLowerInvariant())
                    && !found.Exists(o => o.Pointer == item.Pointer))
                    found.Add(item);
        }

        private static void Check()
        {
            foreach (string guid in new List<string>(Shown.Keys))
            {
                Frame f = Shown[guid];
                bool there = f.Item != null && !f.Item.IsDestroyed && f.Renderer != null;
                bool trying = guid == _target;
                if (!there || !trying && (!_hung.TryGetValue(guid, out string id) || id != f.Picture))
                    TakeDown(guid);
            }

            List<BuildableItem> placed = null;
            List<string> gone = null;
            foreach (KeyValuePair<string, string> e in _hung)
            {
                if (Shown.ContainsKey(e.Key))
                {
                    MissingSince.Remove(e.Key);
                    continue;
                }
                placed ??= Placed();
                BuildableItem item = placed.Find(i => IdOf(i) == e.Key);
                if (item != null)
                {
                    MissingSince.Remove(e.Key);
                    if (Hang(e.Key, item, e.Value))
                    {
                        // Each one takes a moment to draw, so after loading they come one by one.
                        _nextCheck = Time.unscaledTime + NextHang;
                        break;
                    }
                    continue;
                }
                // Only the host forgets, and only once it is certain that the artwork is not just slow to load.
                if (!MissingSince.TryGetValue(e.Key, out float since))
                    MissingSince[e.Key] = Time.unscaledTime;
                else if (InstanceFinder.IsServer && Time.unscaledTime - since > GoneAfter)
                    (gone ??= new List<string>()).Add(e.Key);
            }
            if (gone != null)
                foreach (string guid in gone)
                {
                    MissingSince.Remove(guid);
                    Decide(guid, "");
                }
        }

        private static bool Hang(string guid, BuildableItem item, string picture)
        {
            byte[] jpg = Album.Read(picture);
            if (jpg == null)
            {
                Album.AskFor(picture);
                return false;
            }
            Frame f = FindFrame(item);
            if (f == null)
                return false;
            f.Texture = OnMat(jpg, WidthToHeight(f.Renderer));
            if (f.Texture == null)
                return false;
            f.Picture = picture;
            f.Own = new Material(f.Before) { name = LookName, hideFlags = HideFlags.DontUnloadUnusedAsset };
            foreach (string name in TextureNames)
                if (f.Own.HasProperty(name))
                    f.Own.SetTexture(name, f.Texture);
            Put(f, f.Own);
            Shown[guid] = f;
            return true;
        }

        private static void TakeDown(string guid)
        {
            Frame f = Shown[guid];
            Shown.Remove(guid);
            if (f.Renderer != null)
                Put(f, f.Before);
            if (f.Own != null)
                UnityEngine.Object.Destroy(f.Own);
            if (f.Texture != null)
                UnityEngine.Object.Destroy(f.Texture);
        }

        // The array has to be handed back, and the shared material must stay as it is: every copy of the artwork uses it.
        private static void Put(Frame f, Material material)
        {
            var all = f.Renderer.sharedMaterials;
            if (f.Index >= all.Length)
                return;
            all[f.Index] = material;
            f.Renderer.sharedMaterials = all;
        }

        private static Frame FindFrame(BuildableItem item)
        {
            foreach (Renderer r in item.GetComponentsInChildren<Renderer>(true))
            {
                var all = r.sharedMaterials;
                for (int i = 0; i < all.Length; i++)
                    if (all[i] != null)
                        foreach (string name in TextureNames)
                        {
                            Texture t = all[i].HasProperty(name) ? all[i].GetTexture(name) : null;
                            if (t != null && t.name.EndsWith(" art", StringComparison.OrdinalIgnoreCase))
                                return new Frame { Item = item, Renderer = r, Index = i, Before = all[i] };
                        }
            }
            return null;
        }

        // The artwork stretches a square picture over its canvas, so ours has to be drawn the other way around.
        private static float WidthToHeight(Renderer r)
        {
            Transform t = r.transform;
            Bounds b = r.localBounds;
            float up = 0f, across = 0f;
            foreach (Vector3 axis in new[] { Vector3.right, Vector3.up, Vector3.forward })
            {
                Vector3 side = t.TransformVector(Vector3.Scale(axis, b.size));
                if (Mathf.Abs(side.normalized.y) > 0.7f)
                    up = Mathf.Max(up, side.magnitude);
                else
                    across = Mathf.Max(across, side.magnitude);
            }
            return up > 0.01f && across > 0.01f ? Mathf.Clamp(across / up, 0.4f, 2.5f) : 1f;
        }

        /// <summary>The whole picture on white cardboard, the way a framed photo looks, so nobody is cut off.</summary>
        private static Texture2D OnMat(byte[] jpg, float widthToHeight)
        {
            Texture2D picture = Snapshot.FromJpg(jpg, true);
            if (picture == null)
                return null;
            byte[] rgba = Paper.OnMat(Colors(picture), picture.width, picture.height, Pixels, widthToHeight);
            UnityEngine.Object.Destroy(picture);
            Texture2D texture = Press.Texture(rgba, Pixels, Pixels, true);
            texture.name = LookName;
            return texture;
        }

        private static byte[] Colors(Texture2D picture)
        {
            Color32[] from = picture.GetPixels32();
            var to = new byte[from.Length * 3];
            for (int i = 0; i < from.Length; i++)
            {
                to[i * 3] = from[i].r;
                to[i * 3 + 1] = from[i].g;
                to[i * 3 + 2] = from[i].b;
            }
            return to;
        }

        // ---- Choosing a frame ----

        /// <summary>Opens the list of artworks to hang a picture in.</summary>
        public static void Choose(string picture)
        {
            Panel.Close();
            if (Placed().Count == 0)
            {
                Feed.System(Text.Pick("Hang one of the game's wall artworks first, the photo goes into its frame", "Pendura primeiro um quadro do jogo na parede, a foto entra na moldura dele"));
                return;
            }
            Panel.Open(new List<Panel.Tab>
            {
                new Panel.Tab { Name = "frames", Title = () => Text.Pick("Where to?", "Onde?"), Rows = () => Frames(picture), Empty = () => "" },
            });
        }

        private static List<Panel.Row> Frames(string picture)
        {
            var rows = new List<Panel.Row>
            {
                new Panel.Row
                {
                    Key = "look", Text = Text.Pick("Choose by looking", "Escolher olhando"), Detail = Text.Pick("Walk up to an artwork and try it out", "Chega perto de um quadro e vê como fica"),
                    Picture = () => Album.TextureOf(picture), ConfirmLabel = Text.Pick("choose", "escolher"), Confirm = () => StartLooking(picture),
                },
            };
            Player me = Player.Local;
            if (me == null)
                return rows;
            Vector3 here = me.transform.position;
            List<BuildableItem> placed = Placed();
            placed.Sort((a, b) => (a.transform.position - here).sqrMagnitude.CompareTo((b.transform.position - here).sqrMagnitude));
            foreach (BuildableItem item in placed)
            {
                string guid = IdOf(item);
                bool taken = _hung.TryGetValue(guid, out string now);
                rows.Add(new Panel.Row
                {
                    Key = guid,
                    Text = Bag.NameOf(item.ItemInstance.ID),
                    Detail = (item.ParentProperty != null ? Text.Display(item.ParentProperty.PropertyName) : "") + (taken ? Text.Pick("  •  has a photo", "  •  já tem foto") : ""),
                    Right = Mathf.RoundToInt(Vector3.Distance(item.transform.position, here)) + " m",
                    Picture = () => Album.TextureOf(taken ? now : picture),
                    ConfirmLabel = taken ? Text.Pick("swap", "trocar") : Text.Pick("hang here", "pendurar aqui"),
                    Confirm = () =>
                    {
                        Ask(guid, picture);
                        Panel.Close();
                        Feed.System(Text.Pick("On the wall", "Pronto, tá na parede"));
                    },
                    SecondLabel = Text.Pick("take photo down", "tirar a foto"),
                    Second = taken ? () => Ask(guid, "") : (Action)null,
                });
            }
            return rows;
        }

        private static void StartLooking(string picture)
        {
            Panel.Close();
            _choosing = picture;
            _choosingSince = Time.frameCount;
            _near = Placed();
            _nextLook = 0f;
        }

        private static void StopLooking(bool keep)
        {
            _choosing = null;
            Aim(null, keep);
            if (_bar != null)
                _bar.SetActive(false);
        }

        // Shows the picture in the frame the player looks at, on this PC only, until they decide.
        private static void Look()
        {
            if (Keys.Typing)
                return;
            if (!Wheel.PlayerIsFree || Wheel.IsOpen || Panel.IsOpen || Viewer.IsOpen || Pong.IsOn || Me.InTrouble || !Me.CanMove)
            {
                StopLooking(false);
                return;
            }
            Block.Want(Buttons);
            if (Time.unscaledTime >= _nextLook)
            {
                _nextLook = Time.unscaledTime + LookEvery;
                Aim(LookedAt(), false);
            }
            DrawBar();
            if (Time.frameCount <= _choosingSince + 1)
                return;
            if (Keys.Back)
                StopLooking(false);
            else if (Keys.Confirm && _target != null)
            {
                Ask(_target, _choosing);
                StopLooking(true);
                Effects.Chime();
            }
        }

        private static BuildableItem LookedAt()
        {
            Camera cam = Camera.main;
            if (cam == null)
                return null;
            var ray = new Ray(cam.transform.position, cam.transform.forward);
            BuildableItem best = null;
            float nearest = LookDistance;
            foreach (BuildableItem item in _near)
            {
                if (item == null || item.IsDestroyed || (item.transform.position - ray.origin).sqrMagnitude > LookDistance * LookDistance * 1.5f)
                    continue;
                Renderer r = item.GetComponentInChildren<Renderer>();
                if (r != null && r.bounds.IntersectRay(ray, out float distance) && distance < nearest)
                {
                    nearest = distance;
                    best = item;
                }
            }
            return best;
        }

        private static void Aim(BuildableItem item, bool keep)
        {
            string guid = item != null ? IdOf(item) : null;
            if (guid == _target)
                return;
            if (_target != null && !keep && Shown.ContainsKey(_target))
            {
                TakeDown(_target);
                // Whatever hung there comes back at once.
                _nextCheck = 0f;
            }
            _target = guid;
            if (item == null)
                return;
            if (Shown.ContainsKey(guid))
                TakeDown(guid);
            if (!Hang(guid, item, _choosing))
                _target = null;
        }

        private static void DrawBar()
        {
            if (_bar == null)
            {
                Feed.Ensure();
                RectTransform root = Ui.Box(Feed.Root.transform, "Frame Choice", new Vector2(560f, 92f), Ui.Dark).At(0.5f, 0f, 0f, 190f);
                _bar = root.gameObject;
                _barText = Ui.Label(root, 21f, TextAlignmentOptions.Top);
                _barText.rectTransform.Fill(16f, 44f, 16f, 12f);
                _barHints = new HintLine(root, 19f, true, 40f);
                _barHints.Root.At(0.5f, 0f, 0f, 10f);
            }
            _bar.SetActive(true);
            // A question from the mod comes up in the same place.
            _bar.transform.Cast<RectTransform>().anchoredPosition = new Vector2(0f, Prompt.IsOpen ? 345f : 190f);
            Ui.Set(_barText, _target != null ? Text.Pick("Here?", "Aqui?") : Text.Pick("Look at an artwork up close", "Olha pra um quadro de perto"));
            var stop = new Hint(Keys.BackPath, Text.Pick("cancel", "cancelar"));
            if (_target != null)
                _barHints.Set(new Hint(Keys.ConfirmPath, Text.Pick("hang it here", "pendurar aqui")), stop);
            else
                _barHints.Set(stop);
        }
    }
}
