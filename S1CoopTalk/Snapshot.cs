using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.PlayerScripts;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Avatar = Il2CppScheduleOne.AvatarFramework.Avatar;

namespace S1CoopTalk
{
    /// <summary>
    /// Takes pictures with a camera of the mod's own. Whatever has to look different for a picture is changed right
    /// before it and put back right after, so nobody ever sees it on screen.
    /// </summary>
    public static class Snapshot
    {
        public const int PhotoWidth = 800, PhotoHeight = 600;
        public const float PageScale = 0.01f;
        private const int Quality = 82;
        private const float InPicture = 30f;

        /// <summary>The wall behind a police photo.</summary>
        public static readonly Color32 Wall = new Color32(214, 206, 190, 255);

        private static Camera _camera;
        private static RenderTexture _preview;

        /// <summary>The layer the game renders its own item icons on.</summary>
        public static int StudioLayer
        {
            get
            {
                int layer = LayerMask.NameToLayer("RuntimePreviewGeneration");
                return layer >= 0 ? layer : 31;
            }
        }

        private static Camera Eye()
        {
            if (_camera == null)
            {
                var go = new GameObject("S1 Photo Camera");
                UnityEngine.Object.DontDestroyOnLoad(go);
                _camera = go.AddComponent<Camera>();
                _camera.enabled = false;
            }
            return _camera;
        }

        public static void SetLayer(Transform root, int layer)
        {
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                t.gameObject.layer = layer;
        }

        // ---- Photos of the world ----

        /// <summary>Everything solid that is not a person.</summary>
        public static int Walls
        {
            get
            {
                int mask = ~0;
                foreach (string name in new[] { "Player", "Invisible", "UI", "Ignore Raycast", "NPC", "Viewmodel" })
                {
                    int layer = LayerMask.NameToLayer(name);
                    if (layer >= 0)
                        mask &= ~(1 << layer);
                }
                return mask;
            }
        }

        /// <summary>What the photo would show right now. The same texture is used every time.</summary>
        public static Texture Preview(Vector3 position, Quaternion rotation, float fov, bool withMe)
        {
            if (_preview == null)
                _preview = new RenderTexture(PhotoWidth, PhotoHeight, 24) { hideFlags = HideFlags.HideAndDontSave };
            World(position, rotation, fov, _preview, withMe);
            return _preview;
        }

        /// <summary>Takes the photo and lists the players on it. Null when the game has no camera.</summary>
        public static byte[] Photo(Vector3 position, Quaternion rotation, float fov, List<string> who)
        {
            // Twice the size and then half of it again gives smooth edges on every graphics setting.
            RenderTexture large = RenderTexture.GetTemporary(PhotoWidth * 2, PhotoHeight * 2, 24);
            RenderTexture small = RenderTexture.GetTemporary(PhotoWidth, PhotoHeight, 0);
            try
            {
                if (!World(position, rotation, fov, large, true))
                    return null;
                Graphics.Blit(large, small);
                foreach (Player p in Player.PlayerList)
                {
                    if (p == null || p.Avatar == null)
                        continue;
                    Vector3 at = Eye().WorldToViewportPoint(p.Avatar.CenterPoint);
                    if (at.z > 0f && at.z < InPicture && at.x > 0.02f && at.x < 0.98f && at.y > -0.1f && at.y < 1.05f && (Sees(position, p.Avatar.CenterPoint, p) || Sees(position, p.EyePosition, p)))
                        who.Add(p.PlayerName);
                }
                Texture2D read = Read(small, TextureFormat.RGB24);
                byte[] pixels = read.GetRawTextureData();
                Paper.Brighten(pixels, 3);
                read.LoadRawTextureData(pixels);
                return ToJpg(read);
            }
            finally
            {
                RenderTexture.ReleaseTemporary(large);
                RenderTexture.ReleaseTemporary(small);
            }
        }

        // Reaching the player's own body counts as seeing them.
        private static bool Sees(Vector3 from, Vector3 to, Player who) =>
            !Physics.Linecast(from, to, out RaycastHit hit, Walls, QueryTriggerInteraction.Ignore) || hit.collider != null && hit.collider.transform.IsChildOf(who.transform);

        private static bool World(Vector3 position, Quaternion rotation, float fov, RenderTexture target, bool withMe)
        {
            Camera main = Camera.main;
            Player me = Player.Local;
            if (main == null || me == null)
                return false;
            Camera eye = Eye();
            eye.CopyFrom(main);
            eye.enabled = false;
            eye.transform.SetPositionAndRotation(position, rotation);
            eye.fieldOfView = fov;
            eye.nearClipPlane = 0.05f;
            LookLike(eye, main);

            bool wasVisible = me.ThirdPersonMeshesVisibleToLocalPlayer;
            var hidden = new List<Canvas>();
            var culled = new List<Avatar>();
            try
            {
                if (withMe != wasVisible)
                    me.SetThirdPersonMeshesVisibility(withMe);
                foreach (Player p in Player.PlayerList)
                {
                    if (p == null)
                        continue;
                    foreach (var label in new[] { p.NameLabel, p.WorldspaceDialogue })
                        if (label != null && label.Canvas != null && label.Canvas.enabled)
                        {
                            label.Canvas.enabled = false;
                            hidden.Add(label.Canvas);
                        }
                    // The game hides bodies by the distance to its own camera, not to this one.
                    Avatar body = p.Avatar;
                    if (body != null && body.IsCulled && !p.IsInVehicle && Vector3.Distance(body.CenterPoint, position) < InPicture)
                    {
                        body.BodyContainer.gameObject.SetActive(true);
                        if (body._impostor != null)
                            body._impostor.gameObject.SetActive(false);
                        culled.Add(body);
                    }
                }
                Render(eye, target);
                return true;
            }
            finally
            {
                foreach (Canvas c in hidden)
                    c.enabled = true;
                foreach (Avatar body in culled)
                {
                    body.BodyContainer.gameObject.SetActive(false);
                    if (body._impostor != null)
                        body._impostor.gameObject.SetActive(true);
                }
                if (withMe != wasVisible)
                    me.SetThirdPersonMeshesVisibility(wasVisible);
            }
        }

        // The render pipeline keeps some settings outside the camera itself, and copying a camera leaves them behind.
        private static void LookLike(Camera eye, Camera main)
        {
            UniversalAdditionalCameraData from = main.GetComponent<UniversalAdditionalCameraData>();
            if (from == null)
                return;
            UniversalAdditionalCameraData to = Settings(eye);
            to.m_RendererIndex = from.m_RendererIndex;
            to.renderPostProcessing = from.renderPostProcessing;
            to.renderShadows = from.renderShadows;
            to.volumeLayerMask = from.volumeLayerMask;
            to.volumeTrigger = from.volumeTrigger;
            to.requiresColorTexture = from.requiresColorTexture;
            to.requiresDepthTexture = from.requiresDepthTexture;
        }

        private static UniversalAdditionalCameraData Settings(Camera eye)
        {
            UniversalAdditionalCameraData data = eye.GetComponent<UniversalAdditionalCameraData>();
            return data != null ? data : eye.gameObject.AddComponent<UniversalAdditionalCameraData>();
        }

        private static void Render(Camera eye, RenderTexture target)
        {
            eye.targetTexture = target;
            eye.aspect = (float)target.width / target.height;
            try
            {
                eye.Render();
            }
            finally
            {
                eye.targetTexture = null;
            }
        }

        // ---- Studio pictures: only one thing in front of one color ----

        /// <summary>Head and shoulders of a player in front of the wall. Null when nothing of them could be seen.</summary>
        public static byte[] Portrait(Player who, int size)
        {
            Avatar body = who != null ? who.Avatar : null;
            if (body == null || body.BodyContainer == null || body._headCollider == null)
                return null;
            Transform[] parts = body.GetComponentsInChildren<Transform>(true);
            var layers = new int[parts.Length];
            GameObject container = body.BodyContainer.gameObject;
            bool wasOn = container.activeSelf, fog = RenderSettings.fog;
            AmbientMode mode = RenderSettings.ambientMode;
            Color light = RenderSettings.ambientLight;
            int studio = StudioLayer;
            RenderTexture target = RenderTexture.GetTemporary(size, size, 24);
            Texture2D read = null;
            try
            {
                for (int i = 0; i < parts.Length; i++)
                {
                    layers[i] = parts[i].gameObject.layer;
                    parts[i].gameObject.layer = studio;
                }
                container.SetActive(true);
                RenderSettings.fog = false;
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = Color.white;

                Vector3 head = body._headCollider.transform.position + Vector3.up * 0.06f;
                Vector3 ahead = Vector3.ProjectOnPlane(who.transform.forward, Vector3.up).normalized;
                Camera eye = Studio(head + ahead * 1.6f, Quaternion.LookRotation(-ahead, Vector3.up), Wall);
                eye.orthographic = false;
                eye.fieldOfView = 30f;
                eye.farClipPlane = 4f;
                Clean(() => Render(eye, target));
                read = Read(target, TextureFormat.RGBA32);
                return read.GetRawTextureData();
            }
            finally
            {
                RenderSettings.ambientMode = mode;
                RenderSettings.ambientLight = light;
                RenderSettings.fog = fog;
                container.SetActive(wasOn);
                for (int i = 0; i < parts.Length; i++)
                    if (parts[i] != null)
                        parts[i].gameObject.layer = layers[i];
                RenderTexture.ReleaseTemporary(target);
                if (read != null)
                    UnityEngine.Object.Destroy(read);
            }
        }

        /// <summary>The page lying at this spot, pixel for pixel.</summary>
        public static Texture2D Page(Vector3 at, int width, int height)
        {
            Camera eye = Studio(at - Vector3.forward * 5f, Quaternion.identity, Color.black);
            eye.orthographic = true;
            eye.orthographicSize = height * PageScale / 2f;
            eye.farClipPlane = 10f;
            RenderTexture target = RenderTexture.GetTemporary(width, height, 24);
            try
            {
                Clean(() => Render(eye, target));
                Texture2D page = Read(target, TextureFormat.RGB24);
                page.hideFlags = HideFlags.HideAndDontSave;
                page.wrapMode = TextureWrapMode.Clamp;
                return page;
            }
            finally
            {
                RenderTexture.ReleaseTemporary(target);
            }
        }

        private static Camera Studio(Vector3 position, Quaternion rotation, Color background)
        {
            Camera eye = Eye();
            eye.enabled = false;
            eye.transform.SetPositionAndRotation(position, rotation);
            eye.cullingMask = 1 << StudioLayer;
            eye.clearFlags = CameraClearFlags.SolidColor;
            eye.backgroundColor = background;
            eye.nearClipPlane = 0.05f;
            UniversalAdditionalCameraData data = Settings(eye);
            data.renderPostProcessing = false;
            return eye;
        }

        // Light rays and the like would shine through, so the game turns them off for its icons too.
        private static void Clean(Action render)
        {
            IconGenerator icons = Singleton<IconGenerator>.Instance;
            icons?.DisableRenderFeatures();
            try
            {
                render();
            }
            finally
            {
                icons?.ReenableRenderFeatures();
            }
        }

        // ---- Pixels ----

        private static Texture2D Read(RenderTexture from, TextureFormat format)
        {
            RenderTexture before = RenderTexture.active;
            var read = new Texture2D(from.width, from.height, format, false);
            try
            {
                RenderTexture.active = from;
                read.ReadPixels(new Rect(0f, 0f, from.width, from.height), 0, 0);
                read.Apply();
                return read;
            }
            finally
            {
                RenderTexture.active = before;
            }
        }

        /// <summary>Packs a picture and throws the texture away.</summary>
        public static byte[] ToJpg(Texture2D picture)
        {
            try
            {
                Il2CppStructArray<byte> jpg = ImageConversion.EncodeToJPG(picture, Quality);
                return jpg != null && jpg.Length > 0 ? jpg : null;
            }
            finally
            {
                UnityEngine.Object.Destroy(picture);
            }
        }

        public static byte[] ToJpg(byte[] rgba, int size)
        {
            var picture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            picture.LoadRawTextureData(rgba);
            picture.Apply();
            return ToJpg(picture);
        }

        /// <summary>Unpacks a picture. Null when it is broken.</summary>
        public static Texture2D FromJpg(byte[] jpg, bool readable = false)
        {
            var picture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
            if (Size(jpg, out int width, out int height) && ImageConversion.LoadImage(picture, jpg, !readable) && picture.width == width && picture.height == height)
                return picture;
            UnityEngine.Object.Destroy(picture);
            return null;
        }

        /// <summary>Reads the size out of a JPG without unpacking it, and turns down anything that is not a sensible one.</summary>
        public static bool Size(byte[] jpg, out int width, out int height)
        {
            const int largest = 1600;
            width = height = 0;
            if (jpg == null || jpg.Length < 100 || jpg[0] != 0xff || jpg[1] != 0xd8)
                return false;
            for (int i = 2; i + 8 < jpg.Length && jpg[i] == 0xff;)
            {
                int mark = jpg[i + 1];
                if (mark == 0xc0 || mark == 0xc1 || mark == 0xc2)
                {
                    height = jpg[i + 5] << 8 | jpg[i + 6];
                    width = jpg[i + 7] << 8 | jpg[i + 8];
                    return width > 0 && height > 0 && width <= largest && height <= largest;
                }
                i += 2 + (jpg[i + 2] << 8 | jpg[i + 3]);
            }
            return false;
        }
    }
}
