using Il2CppScheduleOne;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Localization.Components;
using UnityEngine.UI;

namespace S1CoopTalk
{
    /// <summary>
    /// A copy of one of the game's own buttons with other words and another job. It joins the panel of the buttons around
    /// it, so mouse and controller reach it like any other.
    /// </summary>
    public sealed class GameButton
    {
        private const float Side = 14f, SmallestText = 9f;

        private readonly GameObject _go;
        private readonly Button _button;
        private readonly TextMeshProUGUI _label;
        private readonly UISelectable _selectable;

        public readonly RectTransform Rect;

        /// <param name="pressed">Keep it in a static field: the game only holds on to its own side of it.</param>
        /// <param name="like">One of the game's selectables, for copies of a button that has none.</param>
        public GameButton(GameObject original, Transform parent, string name, UnityAction pressed, UISelectable like = null)
        {
            // Nothing in the copy may wake up before it has its own words and job.
            var bench = new GameObject("S1 Bench");
            bench.SetActive(false);
            _go = Object.Instantiate(original, bench.transform);
            _go.name = name;
            foreach (LocalizeStringEvent words in _go.GetComponentsInChildren<LocalizeStringEvent>(true))
                Object.DestroyImmediate(words);
            _button = _go.GetComponent<Button>();
            _button.onClick = new Button.ButtonClickedEvent();
            _button.onClick.AddListener(pressed);
            _button.interactable = true;
            _selectable = Selectable(like);

            _label = _go.GetComponentInChildren<TextMeshProUGUI>(true);
            _label.rectTransform.Fill(Side / 2f, 0f, Side / 2f, 0f);
            _label.enableWordWrapping = false;
            _label.fontSizeMax = _label.fontSize;
            _label.fontSizeMin = SmallestText;
            _label.enableAutoSizing = true;

            LayoutElement layout = _go.GetComponent<LayoutElement>();
            if (layout != null)
                layout.ignoreLayout = true;
            Rect = _go.GetComponent<RectTransform>();
            Rect.SetParent(parent, false);
            _go.SetActive(true);
            Object.Destroy(bench);
        }

        private UISelectable Selectable(UISelectable like)
        {
            UISelectable s = _go.GetComponent<UISelectable>();
            if (s == null && like == null)
                return null;
            if (s == null)
            {
                s = _go.AddComponent<UISelectable>();
                // The game reads this without looking whether it is there, and only its own prefabs have it filled in.
                s.navigationOverride = like.navigationOverride;
                s.uGUISelectable = _button;
                Transform frame = _go.transform.Find("SelectedFrame");
                if (frame != null)
                    s.selectedImage = frame.gameObject;
            }
            s.addToPanelOnAwake = false;
            s.findAnotherSelectableInPanelOnDisable = true;
            // A controller press reaches the button itself. Anything here would run on top of that.
            s.OnTrigger = new UnityEvent();
            return s;
        }

        /// <summary>The game can throw away what the button sits on, and the button with it.</summary>
        public bool Exists => _go != null;

        public bool Visible
        {
            get => _go.activeSelf;
            set
            {
                if (_go.activeSelf != value)
                    _go.SetActive(value);
            }
        }

        public Color Color
        {
            set => _go.GetComponent<Image>().color = value;
        }

        public float TextSize
        {
            set => _label.fontSizeMax = value;
        }

        /// <summary>Lets the controller go there. Asking again does nothing.</summary>
        public void Join(UIPanel panel)
        {
            if (panel != null && _selectable != null)
                panel.AddSelectable(_selectable);
        }

        /// <summary>Writes on the button, which gets as wide as the text needs. Longer texts get smaller letters.</summary>
        public void Set(string text, float widest)
        {
            if (_label.text == text)
                return;
            _label.text = text;
            Rect.sizeDelta = new Vector2(Mathf.Min(widest, Mathf.Ceil(_label.GetPreferredValues(text).x) + 2f * Side), Rect.sizeDelta.y);
        }

        public void Destroy()
        {
            if (_go != null)
                Object.Destroy(_go);
        }
    }
}
