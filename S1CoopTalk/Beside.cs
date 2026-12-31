using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// Where the game's own screens are, measured the way the mod's overlay is: from the bottom left corner, on a screen
    /// 1080 lines high. The mod's boxes stay on that overlay, so they cannot disturb the layout of a game screen.
    /// </summary>
    internal static class Beside
    {
        private static readonly Il2CppStructArray<Vector3> Corners = new Il2CppStructArray<Vector3>(4);

        public const float ScreenHeight = 1080f;

        public static float ScreenWidth => ScreenHeight * Screen.width / Mathf.Max(1, Screen.height);

        /// <summary>False when the element is gone, switched off or somewhere outside the screen.</summary>
        public static bool TryMeasure(RectTransform element, out Rect rect)
        {
            rect = default;
            if (element == null || !element.gameObject.activeInHierarchy)
                return false;
            Canvas canvas = element.GetComponentInParent<Canvas>();
            if (canvas == null)
                return false;
            canvas = canvas.rootCanvas;
            Camera camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            element.GetWorldCorners(Corners);
            float scale = ScreenHeight / Mathf.Max(1, Screen.height);
            Vector2 low = RectTransformUtility.WorldToScreenPoint(camera, Corners[0]) * scale, high = RectTransformUtility.WorldToScreenPoint(camera, Corners[2]) * scale;
            rect = Rect.MinMaxRect(low.x, low.y, high.x, high.y);
            return rect.xMax > 0f && rect.xMin < ScreenWidth && rect.yMax > 0f && rect.yMin < ScreenHeight;
        }
    }
}
