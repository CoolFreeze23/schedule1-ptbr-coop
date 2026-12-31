using System;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace S1CoopTalk
{
    /// <summary>
    /// Lets the player type a short text on the game's own text screen, which brings up the on-screen keyboard for a
    /// controller by itself. The notebook closes for it and comes back at the same line.
    /// </summary>
    public static class Write
    {
        private const float ReopenWithin = 1.5f;

        private static TextInputScreen.OnSubmit _submit;
        private static Action<string> _done;
        private static Action _cancelled, _reopen;
        private static string _typed, _title, _start;
        private static float _reopenUntil;
        private static int _maxLength, _openAt;

        public static bool IsOpen => _done != null;

        /// <summary>False when the screen is not available, so the caller can offer ready-made texts instead.</summary>
        public static bool Ask(string title, string start, int maxLength, Action<string> done, Action cancelled = null)
        {
            TextInputScreen screen = Singleton<TextInputScreen>.Instance;
            if (screen == null || screen.IsOpen || IsOpen)
                return false;
            _reopen = Panel.IsOpen ? Panel.Pause() : null;
            Wheel.Close();
            _typed = null;
            _title = title;
            _start = start ?? "";
            _maxLength = maxLength;
            _done = done;
            _cancelled = cancelled;
            // Not at once, or the press of Enter that chose this would also send off the empty text.
            _openAt = Time.frameCount + 2;
            return true;
        }

        private static bool Open(TextInputScreen screen)
        {
            Player me = Player.Local;
            if (screen == null || screen.IsOpen || me == null || me.IsArrested || me.IsUnconscious)
                return false;
            _submit ??= new Action<string>(text => _typed = text ?? "");
            screen.Open(_title, _start, _submit, _maxLength);
            return screen.IsOpen;
        }

        public static void Tick()
        {
            if (_done != null)
            {
                TextInputScreen screen = Singleton<TextInputScreen>.Instance;
                if (_openAt > 0)
                {
                    Block.Want(Block.Hands);
                    Block.Want(Block.Legs);
                    if (Time.frameCount < _openAt)
                        return;
                    _openAt = 0;
                    if (Open(screen))
                        return;
                }
                else if (screen != null && screen.IsOpen)
                {
                    // The game's field takes several lines, so Enter alone would only start a new one.
                    Keyboard kb = Keyboard.current;
                    if (kb != null && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame))
                        screen.Submit();
                    if (screen.IsOpen)
                        return;
                }
                Action<string> done = _done;
                Action cancelled = _cancelled;
                _done = null;
                _cancelled = null;
                _reopenUntil = Time.unscaledTime + ReopenWithin;
                if (_typed != null)
                    done(string.Join(" ", _typed.Split((char[])null, StringSplitOptions.RemoveEmptyEntries)));
                else
                    cancelled?.Invoke();
            }
            // The game needs a moment to hand control back.
            if (_reopen == null)
                return;
            if (Time.unscaledTime > _reopenUntil || Panel.IsOpen)
                _reopen = null;
            else if (Wheel.PlayerIsFree)
            {
                Action reopen = _reopen;
                _reopen = null;
                reopen();
            }
        }

        public static void Reset()
        {
            _done = null;
            _cancelled = _reopen = null;
            _openAt = 0;
        }
    }
}
