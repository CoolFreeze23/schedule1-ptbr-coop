using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppScheduleOne;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.EntityFramework;
using Il2CppScheduleOne.Interaction;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.Tools;
using UnityEngine;
using UnityEngine.UI;

namespace S1CoopTalk
{
    /// <summary>
    /// Holding the interact button on something the game itself has no use for, such as the other player. A small hint
    /// shows there with the button, and a bar fills while it is held.
    /// </summary>
    public static class Reach
    {
        private const float LookEvery = 0.12f, HoldSeconds = 0.4f, OthersWithin = 6f, BarWidth = 120f;

        // A player's position is the middle of the body, not the feet.
        private const float Knees = -0.4f, Head = 0.7f, BodyStep = 0.25f;

        /// <summary>From a player's position to where a hint about them goes.</summary>
        public static readonly Vector3 Chest = new Vector3(0f, 0.3f, 0f);

        // On a controller these are on the interact button too and would reload or place what is about to be handed over.
        private static readonly string[] HandActions = { "Reload", "SkateboardMount", "PlaceObject" };

        public sealed class Target
        {
            public string Key, Label;
            public Transform At;
            public Vector3 Offset;
            public Action Go;
        }

        private static readonly List<(int order, Func<Target> look)> Finders = new List<(int, Func<Target>)>();
        private static Target _target;
        private static string[] _sameButton = Array.Empty<string>();
        private static float _nextLook, _heldSince = -1f;
        private static RectTransform _root, _bar, _fill;
        private static HintLine _hint;

        /// <summary>Look is asked a few times per second while another player is near and returns null for nothing.</summary>
        public static void Add(int order, Func<Target> look)
        {
            Finders.Add((order, look));
            Finders.Sort((a, b) => a.order.CompareTo(b.order));
        }

        public static void Reset() => Drop();

        public static void Tick()
        {
            float now = Time.unscaledTime;
            if (now >= _nextLook)
            {
                _nextLook = now + LookEvery;
                Target found = Look();
                if (found == null || _target == null || found.Key != _target.Key)
                    _heldSince = -1f;
                _target = found;
                if (found != null)
                    _sameButton = HandActions.Where(a => Keys.GamePath(a) == Keys.GamePath("Interact")).ToArray();
            }
            if (_target == null || _target.At == null || !CanReach())
            {
                Drop();
                return;
            }

            Block.Want(_sameButton);
            // Only a press that began here counts, not one still held from opening a door.
            if (GameInput.GetButtonDown(GameInput.ButtonCode.Interact))
                _heldSince = now;
            else if (!GameInput.GetButton(GameInput.ButtonCode.Interact))
                _heldSince = -1f;
            float held = _heldSince < 0f ? 0f : now - _heldSince;
            if (held >= HoldSeconds)
            {
                Action go = _target.Go;
                Drop();
                go();
                return;
            }
            Draw(held / HoldSeconds);
        }

        private static bool CanReach()
        {
            InteractionManager interaction = Singleton<InteractionManager>.Instance;
            return interaction != null && interaction.HoveredValidInteractableObject == null && !Wheel.IsOpen && !Panel.IsOpen
                && Me.CanMove && Wheel.PlayerIsFree;
        }

        private static Target Look()
        {
            if (Player.PlayerList == null || Player.PlayerList.Count < 2 || Peers.Nearest(OthersWithin) == null || !CanReach() || HoldsClipboard)
                return null;
            foreach ((int order, Func<Target> look) f in Finders)
            {
                Target t = f.look();
                if (t != null)
                    return t;
            }
            return null;
        }

        // It opens with the interact button whatever is in front of the player.
        private static bool HoldsClipboard => PlayerSingleton<PlayerInventory>.Instance.Equippable?.TryCast<ManagementClipboard_Equippable>() != null;

        /// <summary>Whether somebody is what the player looks at, anywhere from the knees to the head.</summary>
        public static bool LooksAt(Player p, float within, float width = 0.45f)
        {
            Transform eyes = PlayerSingleton<PlayerCamera>.Instance.transform;
            for (float height = Knees; height <= Head; height += BodyStep)
            {
                Vector3 point = p.transform.position + Vector3.up * height, to = point - eyes.position;
                if (to.magnitude <= within && Vector3.Dot(eyes.forward, to) > 0f && Vector3.Cross(eyes.forward, to).magnitude <= width && Sees(point))
                    return true;
            }
            return false;
        }

        /// <summary>Whether no wall is between. Players never are in the way, nor is the object the point is on.</summary>
        public static bool Sees(Vector3 point, BuildableItem itself = null)
        {
            Vector3 from = PlayerSingleton<PlayerCamera>.Instance.transform.position, to = point - from;
            foreach (RaycastHit hit in Physics.RaycastAll(from, to, to.magnitude, Singleton<InteractionManager>.Instance.InteractionMask, QueryTriggerInteraction.Ignore))
                if (hit.collider.GetComponentInParent<Player>() == null && (itself == null || hit.collider.GetComponentInParent<BuildableItem>() != itself))
                    return false;
            return true;
        }

        private static void Drop()
        {
            _target = null;
            _heldSince = -1f;
            if (_root != null && _root.gameObject.activeSelf)
                _root.gameObject.SetActive(false);
        }

        private static void Draw(float filled)
        {
            Camera cam = PlayerSingleton<PlayerCamera>.Instance.Camera;
            Vector3 screen = cam.WorldToScreenPoint(_target.At.position + _target.Offset);
            if (!Feed.Ensure() || screen.z < 0f)
            {
                Drop();
                return;
            }
            Build();
            if (!_root.gameObject.activeSelf)
                _root.gameObject.SetActive(true);
            float scale = Feed.Root.transform.Cast<RectTransform>().rect.width / Mathf.Max(1f, Screen.width);
            _root.anchoredPosition = new Vector2(screen.x * scale, screen.y * scale);
            _hint.Set(new Hint(Keys.GamePath("Interact"), _target.Label, Text.Pick("hold", "segura")));
            _root.sizeDelta = new Vector2(_hint.Width + 32f, 56f);
            if (_bar.gameObject.activeSelf != filled > 0f)
                _bar.gameObject.SetActive(filled > 0f);
            _fill.anchorMax = new Vector2(Mathf.Clamp01(filled), 1f);
        }

        private static void Build()
        {
            if (_root != null)
                return;
            _root = Ui.Box(Feed.Root.transform, "Reach", new Vector2(200f, 56f), Ui.Dark);
            _root.anchorMin = _root.anchorMax = Vector2.zero;
            _root.pivot = new Vector2(0.5f, 0.5f);
            _hint = new HintLine(_root, 21f, true);
            _hint.Root.At(0.5f, 0.5f, 0f, 2f);
            _bar = Ui.Box(_root, "Bar", new Vector2(BarWidth, 4f)).At(0.5f, 0f, 0f, 5f);
            _fill = Ui.Box(_bar, "Fill", Vector2.zero);
            _fill.gameObject.AddComponent<Image>().raycastTarget = false;
            _fill.anchorMin = Vector2.zero;
            _fill.offsetMin = _fill.offsetMax = Vector2.zero;
        }
    }
}
