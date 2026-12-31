using System;
using System.Collections.Generic;
using Il2CppScheduleOne;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Interaction;
using Il2CppScheduleOne.PlayerScripts;
using MelonLoader;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;

namespace S1CoopTalk
{
    /// <summary>Keyboard, mouse and controller input for the mod's own menus, read from the devices directly.</summary>
    public static class Keys
    {
        private const float StickOn = 0.55f, RepeatFirst = 0.38f, RepeatNext = 0.11f;

        private static MelonPreferences_Entry<string> _key, _button;
        private static int _heldStep;
        private static float _nextStep;

        public static void Install(MelonPreferences_Category prefs)
        {
            _key = prefs.CreateEntry("QuickMenuKey", "G", "Quick menu key", "Hold it and point, or tap it and choose.");
            _button = prefs.CreateEntry("QuickMenuButton", "Select", "Quick menu controller button",
                "Select is the small button with two squares (View). Others: LeftStick, RightStick, DpadUp, DpadDown, DpadLeft, DpadRight.");
        }

        public static bool Typing => Chat.IsOpen || Write.IsOpen || GameInput.IsTyping;
        public static bool OnPad => GameInput.GetCurrentInputDeviceIsGamepad();

        private static KeyControl Find(string name)
        {
            Keyboard kb = Keyboard.current;
            return kb != null && Enum.TryParse(name, true, out Key key) && key != Key.None ? kb[key] : null;
        }

        public static bool Down(string name) => !Typing && Find(name)?.wasPressedThisFrame == true;

        public static bool Held(string name) => !Typing && Find(name)?.isPressed == true;

        private static bool Pressed(ButtonControl b) => b != null && b.wasPressedThisFrame;

        // A handheld can report its built-in controls twice, once as a virtual controller, so every controller counts.
        public static bool PadDown(GamepadButton b)
        {
            for (int i = 0; i < Gamepad.all.Count; i++)
                if (Gamepad.all[i][b].wasPressedThisFrame)
                    return true;
            return false;
        }

        public static bool PadHeld(GamepadButton b)
        {
            for (int i = 0; i < Gamepad.all.Count; i++)
                if (Gamepad.all[i][b].isPressed)
                    return true;
            return false;
        }

        private static Vector2 Stick(bool right)
        {
            Vector2 best = Vector2.zero;
            for (int i = 0; i < Gamepad.all.Count; i++)
            {
                Vector2 v = (right ? Gamepad.all[i].rightStick : Gamepad.all[i].leftStick).ReadValue();
                if (v.sqrMagnitude > best.sqrMagnitude)
                    best = v;
            }
            return best;
        }

        private static GamepadButton WheelButton => Enum.TryParse(_button.Value, true, out GamepadButton b) ? b : GamepadButton.Select;

        public static bool WheelDown => Down(_key.Value) || PadDown(WheelButton);
        public static bool WheelHeld => Held(_key.Value) || PadHeld(WheelButton);

        public static bool Confirm => Down("Enter") || Down("E") || Down("Space") || Pressed(Mouse.current?.leftButton) || PadDown(GamepadButton.South);
        public static bool Back => Down("Escape") || Pressed(Mouse.current?.rightButton) || PadDown(GamepadButton.East);
        public static bool Second => Down("R") || PadDown(GamepadButton.West);
        public static bool Third => Down("F") || PadDown(GamepadButton.North);
        public static bool NextTab => Down("Tab") || Down("D") || Down("RightArrow") || PadDown(GamepadButton.RightShoulder) || PadDown(GamepadButton.DpadRight);
        public static bool PreviousTab => Down("A") || Down("LeftArrow") || PadDown(GamepadButton.LeftShoulder) || PadDown(GamepadButton.DpadLeft);

        /// <summary>One line up (-1) or down (1), repeating while held.</summary>
        public static int Step()
        {
            Mouse mouse = Mouse.current;
            if (mouse != null && Mathf.Abs(mouse.scroll.ReadValue().y) > 0.01f)
                return mouse.scroll.ReadValue().y > 0f ? -1 : 1;

            int now = 0;
            float stick = MoveStick.y;
            if (Held("UpArrow") || Held("W") || PadHeld(GamepadButton.DpadUp) || stick > StickOn)
                now = -1;
            else if (Held("DownArrow") || Held("S") || PadHeld(GamepadButton.DpadDown) || stick < -StickOn)
                now = 1;

            if (now == 0 || Typing)
            {
                _heldStep = 0;
                return 0;
            }
            if (now != _heldStep)
            {
                _heldStep = now;
                _nextStep = Time.unscaledTime + RepeatFirst;
                return now;
            }
            if (Time.unscaledTime < _nextStep)
                return 0;
            _nextStep = Time.unscaledTime + RepeatNext;
            return now;
        }

        public static Vector2 AimStick => Stick(true);
        public static Vector2 MoveStick => Stick(false);
        public static bool WantsToWalk => MoveStick.magnitude > 0.3f || Held("W") || Held("A") || Held("S") || Held("D") || Held("Space");
        public static Vector2 MouseMove => Mouse.current != null ? Mouse.current.delta.ReadValue() : Vector2.zero;

        // ---- What to show for them ----

        public static string WheelPath => Path(PadPath(WheelButton), _key.Value);
        public static string ConfirmPath => Path("buttonSouth", "e");
        public static string BackPath => Path("buttonEast", "escape");
        public static string SecondPath => Path("buttonWest", "r");
        public static string ThirdPath => Path("buttonNorth", "f");
        public static string TabsPath => OnPad ? "<Gamepad>/leftShoulder|<Gamepad>/rightShoulder" : "<Keyboard>/a|<Keyboard>/d";

        private static string Path(string pad, string key) => OnPad ? "<Gamepad>/" + pad : "<Keyboard>/" + key;

        private static string PadPath(GamepadButton b)
        {
            switch (b)
            {
                case GamepadButton.LeftStick: return "leftStickPress";
                case GamepadButton.RightStick: return "rightStickPress";
                case GamepadButton.DpadUp: return "dpad/up";
                case GamepadButton.DpadDown: return "dpad/down";
                case GamepadButton.DpadLeft: return "dpad/left";
                case GamepadButton.DpadRight: return "dpad/right";
                case GamepadButton.Start: return "start";
                default: return "select";
            }
        }

        /// <summary>The button one of the game's own actions is on right now, such as Interact.</summary>
        public static string GamePath(string action)
        {
            GameInput input = PersistentSingleton<GameInput>.Instance;
            InputAction found = input != null && input.PlayerInput != null ? input.PlayerInput.actions.FindAction(action, false) : null;
            if (found != null)
                for (int i = 0; i < found.bindings.Count; i++)
                {
                    string path = found.bindings[i].effectivePath;
                    if (path != null && !found.bindings[i].isComposite && path.StartsWith("<Gamepad>") == OnPad)
                        return path;
                }
            return ConfirmPath;
        }
    }

    /// <summary>
    /// Pauses single game actions while one of the mod's menus needs their buttons. A menu asks again every frame it is
    /// open, so the moment it closes, fails or disappears the player gets everything back.
    /// </summary>
    public static class Block
    {
        /// <summary>Everything the aiming stick, the mouse and the face buttons do. Walking and driving stay.</summary>
        public static readonly string[] Hands =
        {
            "Camera", "PrimaryClick", "SecondaryClick", "TertiaryClick", "ScrollWheel", "Jump", "Crouch", "PrimaryExit", "SecondaryExit",
            "Interact", "Submit", "Complete", "TogglePhone", "ToggleFlashlight", "Rotate", "BuildRotateLeft", "BuildRotateRight", "OpenMap",
            "OpenJournal", "OpenTexts", "SprayMistBottle", "DropProduct", "ViewAvatar", "Reload", "TogglePause", "InventoryLeft", "InventoryRight",
            "Holster", "VehicleToggleLights", "VehicleMoveCamera", "VehicleResetCamera", "SkateboardDismount", "SkateboardMount", "PlaceObject",
            "AddSingle", "RemoveSingle", "AddMulti", "RemoveMulti", "DismissHint", "UIBack", "UISelect", "UIContinue", "VehicleHandbrake",
        };

        /// <summary>For menus where the player stands still.</summary>
        public static readonly string[] Legs = { "Motion", "Sprint", "VehicleDrive", "UINavigationDirection" };

        private const float CameraWait = 0.4f, StuckCheck = 1.5f;
        private const int StuckFrames = 15;

        private static readonly HashSet<string> Wanted = new HashSet<string>();
        private static readonly Dictionary<string, InputAction> Paused = new Dictionary<string, InputAction>();
        private static readonly List<string> Done = new List<string>();
        private static readonly Dictionary<GameInput.ButtonCode, int> Stuck = new Dictionary<GameInput.ButtonCode, int>();
        private static float _cameraBackBy, _checkUntil;
        private static bool _handsBusy;

        /// <summary>One of the mod's own screens keeps the player in place right now.</summary>
        public static bool LegsHeld => Paused.ContainsKey("Motion");

        public static void Install()
        {
            Repairs.Patch(typeof(PlayerInventory), "UpdateHotbarSelection", typeof(Block), prefix: nameof(HotbarFree));
            Repairs.Patch(typeof(InteractionManager), "IsAnythingBlockingInteraction", typeof(Block), postfix: nameof(HideHint));
        }

        // Otherwise the game's own hint for the thing in front of the player shines through the menu.
        private static void HideHint(ref bool __result) => __result |= _handsBusy;

        // The number keys are read from the keyboard directly, so pausing actions does not stop them.
        private static bool HotbarFree() => !_handsBusy;

        public static void Want(string[] actions)
        {
            foreach (string a in actions)
                Wanted.Add(a);
        }

        /// <summary>Runs after every menu had its turn.</summary>
        public static void Apply()
        {
            _handsBusy = Wanted.Contains("InventoryLeft");
            if (Wanted.Count == 0 && Paused.Count == 0)
            {
                if (Time.unscaledTime < _checkUntil)
                    FreeStuckButtons();
                return;
            }
            float time = Time.unscaledTime;
            if (Wanted.Contains("Camera"))
                _cameraBackBy = time + CameraWait;

            GameInput input = PersistentSingleton<GameInput>.Instance;
            InputActionAsset actions = input != null && input.PlayerInput != null ? input.PlayerInput.actions : null;
            if (actions != null)
                foreach (string name in Wanted)
                {
                    if (Paused.ContainsKey(name))
                        continue;
                    InputAction action = actions.FindAction(name, false);
                    // The game counts presses and releases in pairs. Pausing a button that is down would leave it stuck.
                    if (action != null && action.enabled && !IsDown(action))
                    {
                        action.Disable();
                        Paused[name] = action;
                    }
                }

            Done.Clear();
            foreach (KeyValuePair<string, InputAction> p in Paused)
            {
                // The stick that was just used for pointing would swing the view around.
                bool aiming = p.Key == "Camera" && Keys.AimStick.magnitude > 0.2f && time < _cameraBackBy;
                if (Wanted.Contains(p.Key) || aiming || IsDown(p.Value))
                    continue;
                p.Value.Enable();
                Done.Add(p.Key);
                _checkUntil = time + StuckCheck;
            }
            foreach (string name in Done)
                Paused.Remove(name);
            Wanted.Clear();
        }

        // If a release got lost after all, the game would treat the button as held for good.
        private static void FreeStuckButtons()
        {
            GameInput input = PersistentSingleton<GameInput>.Instance;
            if (input == null)
                return;
            Il2CppSystem.Collections.Generic.List<GameInput.ButtonCode> down = input.buttonsDown;
            for (int i = down.Count - 1; i >= 0; i--)
            {
                GameInput.ButtonCode code = down[i];
                InputAction action = input.GetAction(code);
                if (action == null || !action.enabled || IsDown(action))
                {
                    Stuck.Remove(code);
                    continue;
                }
                Stuck.TryGetValue(code, out int frames);
                Stuck[code] = ++frames;
                if (frames < StuckFrames)
                    continue;
                Stuck.Remove(code);
                down.RemoveAt(i);
            }
        }

        private static bool IsDown(InputAction action)
        {
            if (action.type != InputActionType.Button)
                return false;
            foreach (InputControl c in action.controls)
            {
                ButtonControl b = c.TryCast<ButtonControl>();
                if (b != null && b.isPressed)
                    return true;
            }
            return false;
        }
    }
}
