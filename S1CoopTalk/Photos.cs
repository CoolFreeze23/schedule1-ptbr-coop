using System;
using System.Collections.Generic;
using System.Globalization;
using Il2CppScheduleOne;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;

namespace S1CoopTalk
{
    /// <summary>
    /// Taking a photo together: a small camera that flies a few steps away, a countdown everybody sees, a face for
    /// everyone, and one picture that ends up in all albums.
    /// </summary>
    public static class Photos
    {
        private const string CountMessage = "f0", FaceMessage = "f1", FaceLabel = "s1ct_photo";
        private const float Reach = 8f, Body = 0.18f, Speed = 2.6f, WidestView = 75f, NarrowestView = 22f, NearHead = 0.75f, HearDistance = 40f, FlashSeconds = 0.45f, FaceSeconds = 3f;
        private const float AimEvery = 1f / 40f, SmallEvery = 1f / 12f, ShareOfTime = 0.45f;
        // How far the game's own controls turn the view, in degrees.
        private const float MouseTurn = 0.05f, StickTurn = 150f;
        private const int LongCount = 10, ShortCount = 5;

        private static readonly (string emotion, string en, string pt)[] Faces =
        {
            ("Cheery", "smile", "sorriso"), ("Surprised", "shocked", "susto"), ("Angry", "scowl", "cara feia"), ("Sleeping", "sleepy", "soninho"),
        };

        // On a controller these buttons choose a face during the countdown.
        private static readonly string[] Dpad = { "ViewAvatar", "OpenTexts", "OpenMap", "Holster", "ToggleFlashlight" };

        private static bool _aiming, _counting;
        private static Vector3 _position;
        private static float _yaw, _pitch, _fov, _health, _nextFrame, _shootAt;
        private static int _openedAt;
        private static bool _toldAgain;

        // The countdown on this screen, whoever takes the photo.
        private static string _photographer;
        private static float _until;
        private static int _face = -1;
        private static readonly Dictionary<string, float> FaceUntil = new Dictionary<string, float>();
        private static readonly List<(Animator animator, AnimatorCullingMode before)> Animators = new List<(Animator, AnimatorCullingMode)>();

        private static GameObject _finder, _count, _small, _flash;
        private static RawImage _view, _smallView;
        private static TextMeshProUGUI _zoom, _countText;
        private static HintLine _shoot, _move, _faceHints;
        private static Image _white;
        private static float _flashUntil;

        public static void Install()
        {
            Menus.Add(Menus.Spot.Together, 1, () => _counting ? Text.Pick("Cancel photo", "Cancelar foto") : Text.Pick("Take a photo", "Tirar foto"), () =>
            {
                if (_counting)
                    Cancel();
                else
                    Aim();
            }, () => _counting || Me.CanMove && !Me.InTrouble);
            Net.On(CountMessage, OnCount);
            Net.On(FaceMessage, (who, a, b, body) =>
            {
                if (who != Net.LocalName && int.TryParse(body, out int face))
                    MakeFace(who, face);
            });
            Album.Received += p =>
            {
                if (p.Kind == Album.Photo)
                    Announce(p);
            };
        }

        public static bool IsAiming => _aiming;
        public static bool IsCounting => _counting;

        /// <summary>The countdown is on this screen, whoever takes the photo.</summary>
        public static bool CountShown => _photographer != null;

        public static void Tick()
        {
            if (_aiming)
                TickAim();
            if (_counting)
                TickCount();
            if (_photographer != null)
                DrawCount();
            if (_flash != null && _flash.activeSelf)
            {
                float left = (_flashUntil - Time.unscaledTime) / FlashSeconds;
                _white.color = new Color(1f, 1f, 1f, Mathf.Clamp01(left) * 0.95f);
                if (left <= 0f)
                    _flash.SetActive(false);
            }
            if (FaceUntil.Count > 0)
                EndFaces(false);
        }

        public static void Reset()
        {
            _aiming = _counting = false;
            Hide(_finder);
            Hide(_flash);
            LetGo();
            EndCount();
            EndFaces(true);
        }

        private static void Hide(GameObject go)
        {
            if (go != null)
                go.SetActive(false);
        }

        private static bool MayGoOn()
        {
            Player me = Player.Local;
            if (me == null || !Me.CanMove || Me.InTrouble || me.IsTased || Camera.main == null)
                return false;
            float health = me.Health != null ? me.Health.CurrentHealth : 0f;
            bool hurt = health < _health - 0.5f;
            _health = health;
            return !hurt;
        }

        // ---- Aiming ----

        private static void Aim()
        {
            Camera main = Camera.main;
            if (_counting || !MayAim() || main == null)
                return;
            Emotes.Stop();
            SelfView.Stop();
            BuildFinder();
            _aiming = true;
            _openedAt = Time.frameCount;
            _position = main.transform.position;
            _yaw = main.transform.eulerAngles.y;
            _pitch = Mathf.DeltaAngle(0f, main.transform.eulerAngles.x);
            _fov = Mathf.Clamp(main.fieldOfView, NarrowestView, 60f);
            _nextFrame = 0f;
            _finder.SetActive(true);
            _finder.transform.SetAsLastSibling();
        }

        private static bool MayAim()
        {
            Player me = Player.Local;
            _health = me != null && me.Health != null ? me.Health.CurrentHealth : 0f;
            if (MayGoOn())
                return true;
            Feed.System(Text.Pick("Not a good moment for a photo", "Agora não dá pra tirar foto"));
            return false;
        }

        private static void TickAim()
        {
            if (Keys.Typing || !Wheel.PlayerIsFree || Wheel.IsOpen || Panel.IsOpen || Viewer.IsOpen || !MayGoOn())
            {
                StopAiming();
                return;
            }
            Block.Want(Block.Hands);
            Block.Want(Block.Legs);
            Fly();

            float head = Vector3.Distance(_position, Player.Local.EyePosition);
            float now = Time.unscaledTime;
            if (now >= _nextFrame)
            {
                float before = Time.realtimeSinceStartup;
                _view.texture = Snapshot.Preview(_position, Rotation, _fov, head > NearHead);
                // On a slow PC the preview gets fewer frames, so the game itself keeps running well.
                _nextFrame = now + Mathf.Max(AimEvery, (Time.realtimeSinceStartup - before) / ShareOfTime);
            }
            Ui.Set(_zoom, (60f / _fov).ToString("0.0", CultureInfo.InvariantCulture) + "×");
            _shoot.Set(new Hint(Keys.ConfirmPath, Text.Pick($"in {LongCount} s", $"em {LongCount} s")), new Hint(Keys.SecondPath, Text.Pick($"in {ShortCount} s", $"em {ShortCount} s")),
                new Hint(Keys.ThirdPath, Text.Pick("now", "agora")), new Hint(Keys.BackPath, Text.Pick("leave", "sair")));
            bool pad = Keys.OnPad;
            _move.Set(new Hint(pad ? "<Gamepad>/rightTrigger|<Gamepad>/leftTrigger" : "<Keyboard>/space|<Keyboard>/c", Text.Pick("up and down", "subir e descer")),
                new Hint(pad ? "<Gamepad>/leftShoulder|<Gamepad>/rightShoulder" : "<Mouse>/scroll", "zoom"));

            // The press that opened the camera must not take the photo.
            if (Time.frameCount <= _openedAt + 1)
                return;
            // Space flies up here, so it is left out.
            bool confirm = Keys.Confirm && !Keys.Down("Space");
            if (Keys.Back)
                StopAiming();
            else if (confirm)
                Start(LongCount);
            else if (Keys.Second)
                Start(ShortCount);
            else if (Keys.Third)
                Start(0);
        }

        public static void StopAiming()
        {
            _aiming = false;
            Hide(_finder);
        }

        private static Quaternion Rotation => Quaternion.Euler(_pitch, _yaw, 0f);

        private static bool Pad(GamepadButton b)
        {
            for (int i = 0; i < Gamepad.all.Count; i++)
                if (Gamepad.all[i][b].isPressed)
                    return true;
            return false;
        }

        private static void Fly()
        {
            float time = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            Settings settings = Singleton<Settings>.Instance;
            float mouse = MouseTurn, stick = StickTurn;
            bool upsideDown = false;
            if (settings != null)
            {
                mouse *= settings.mouseCameraSensitivity;
                stick *= settings.gamepadCameraSensitivity;
                upsideDown = settings.InvertMouse;
            }
            Vector2 turn = Keys.MouseMove * mouse;
            Vector2 aim = Keys.AimStick;
            if (aim.magnitude > 0.12f)
                turn += aim * (stick * time);
            turn *= _fov / 60f;
            _yaw += turn.x;
            _pitch = Mathf.Clamp(_pitch + (upsideDown ? turn.y : -turn.y), -85f, 85f);

            Mouse m = Mouse.current;
            float wheel = m != null ? m.scroll.ReadValue().y : 0f;
            float zoom = Mathf.Abs(wheel) > 0.01f ? Mathf.Sign(wheel) * 4f : 0f;
            zoom += ((Pad(GamepadButton.RightShoulder) ? 1f : 0f) - (Pad(GamepadButton.LeftShoulder) ? 1f : 0f)) * 32f * time;
            _fov = Mathf.Clamp(_fov - zoom, NarrowestView, WidestView);

            Vector2 walk = Keys.MoveStick;
            if (walk.magnitude < 0.2f)
                walk = new Vector2((Keys.Held("D") ? 1f : 0f) - (Keys.Held("A") ? 1f : 0f), (Keys.Held("W") ? 1f : 0f) - (Keys.Held("S") ? 1f : 0f));
            float up = (Keys.Held("Space") || Pad(GamepadButton.RightTrigger) ? 1f : 0f) - (Keys.Held("C") || Keys.Held("LeftCtrl") || Pad(GamepadButton.LeftTrigger) ? 1f : 0f);
            Vector3 move = Vector3.ClampMagnitude(Rotation * new Vector3(walk.x, 0f, walk.y) + Vector3.up * up, 1f) * (Speed * time);
            if (move.sqrMagnitude < 0.0000001f)
                return;
            Vector3 from = _position;
            Vector3 rest = Glide(ref _position, move);
            if (rest.sqrMagnitude > 0.0000001f)
                Glide(ref _position, rest);
            if (Vector3.Distance(_position, Player.Local.EyePosition) > Reach && Vector3.Distance(_position, Player.Local.EyePosition) > Vector3.Distance(from, Player.Local.EyePosition))
                _position = from;
        }

        // Moves until something is in the way and returns what is left of the step along that surface.
        private static Vector3 Glide(ref Vector3 position, Vector3 step)
        {
            float length = step.magnitude;
            if (!Physics.SphereCast(position, Body, step / length, out RaycastHit hit, length + 0.02f, Snapshot.Walls, QueryTriggerInteraction.Ignore))
            {
                position += step;
                return Vector3.zero;
            }
            float free = Mathf.Max(0f, hit.distance - 0.02f);
            position += step / length * free;
            return Vector3.ProjectOnPlane(step / length * (length - free), hit.normal);
        }

        // ---- The countdown on the photographer's PC ----

        private static void Start(int seconds)
        {
            StopAiming();
            _counting = true;
            _toldAgain = seconds <= ShortCount;
            _shootAt = Time.unscaledTime + Mathf.Max(seconds, 0.35f);
            _nextFrame = 0f;
            KeepMoving();
            if (seconds > 0)
            {
                Tell(seconds);
                BeginCount(Net.LocalName, seconds);
            }
        }

        private static void Tell(int seconds) =>
            Net.Send(CountMessage, Net.LocalName, "", "", string.Format(CultureInfo.InvariantCulture, "{0};{1:0.0};{2:0.0};{3:0.0}", seconds, _position.x, _position.y, _position.z));

        private static void Cancel()
        {
            _counting = false;
            Net.Send(CountMessage, Net.LocalName, "", "", "-1;0;0;0");
            EndCount();
            LetGo();
            Feed.System(Text.Pick("Photo cancelled", "Foto cancelada"));
        }

        private static void TickCount()
        {
            if (!MayGoOn())
            {
                Cancel();
                return;
            }
            float now = Time.unscaledTime, left = _shootAt - now;
            if (!_toldAgain && left <= ShortCount)
            {
                // For whoever missed the first message or came closer since.
                _toldAgain = true;
                Tell(ShortCount);
            }
            if (left <= 0f)
            {
                Shoot();
                return;
            }
            if (_small != null && _small.activeInHierarchy && now >= _nextFrame && left > 0.2f)
            {
                float before = Time.realtimeSinceStartup;
                _smallView.texture = Snapshot.Preview(_position, Rotation, _fov, true);
                _nextFrame = now + Mathf.Max(SmallEvery, (Time.realtimeSinceStartup - before) / 0.15f);
            }
        }

        private static void Shoot()
        {
            _counting = false;
            var who = new List<string>();
            byte[] jpg = null;
            try
            {
                jpg = Snapshot.Photo(_position, Rotation, _fov, who);
            }
            catch (Exception e)
            {
                Mod.Log.Warning("The photo failed: " + e);
            }
            EndCount();
            LetGo();
            Flash();
            Album.Picture p = Album.Add(jpg, Album.Photo, who);
            if (p != null)
                Announce(p);
            else if (jpg == null)
                Feed.System(Text.Pick("The photo didn't work out", "A foto não deu certo"));
        }

        private static void Announce(Album.Picture p)
        {
            Feed.System(Text.Pick("Photo in the album", "Foto no álbum"));
            if (Viewer.IsOpen || Panel.IsOpen || Me.InTrouble)
                return;
            string names = Album.Names(p.Who);
            Glance.Show(Album.TextureOf(p.Id), names.Length > 0 ? names : Album.DayName(p.Day));
            Effects.Notice();
        }

        // Characters nobody is looking at stop moving, and would be caught in an old pose.
        private static void KeepMoving()
        {
            LetGo();
            foreach (Player p in Player.PlayerList)
            {
                Animator a = p != null && p.Avatar != null && p.Avatar.Animation != null ? p.Avatar.Animation._animator : null;
                if (a == null)
                    continue;
                Animators.Add((a, a.cullingMode));
                a.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            }
        }

        private static void LetGo()
        {
            foreach ((Animator animator, AnimatorCullingMode before) in Animators)
                if (animator != null)
                    animator.cullingMode = before;
            Animators.Clear();
        }

        // ---- The countdown on every screen ----

        private static void OnCount(string who, string a, string b, string body)
        {
            if (who == Net.LocalName || !Peers.IsHere(who))
                return;
            string[] parts = body.Split(';');
            if (parts.Length != 4 || !int.TryParse(parts[0], out int seconds) || seconds > LongCount)
                return;
            if (seconds < 0)
            {
                if (_photographer == who)
                    EndCount();
                return;
            }
            Player me = Player.Local;
            // Two photos at once: the first countdown stays.
            if (me == null || _photographer != null && _photographer != who || !Number(parts[1], out float x) || !Number(parts[2], out float y) || !Number(parts[3], out float z)
                || !(Vector3.Distance(me.transform.position, new Vector3(x, y, z)) <= HearDistance))
                return;
            BeginCount(who, seconds);
        }

        private static bool Number(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

        private static void BeginCount(string who, int seconds)
        {
            BuildCount();
            if (_photographer != who)
                _face = -1;
            _photographer = who;
            _until = Time.unscaledTime + seconds;
            _count.SetActive(true);
        }

        private static void DrawCount()
        {
            float left = _until - Time.unscaledTime;
            if (left <= 0f)
            {
                // Whoever takes the photo ends it with the shot itself.
                if (_photographer != Net.LocalName)
                {
                    EndCount();
                    Flash();
                }
                return;
            }
            string seconds = Mathf.CeilToInt(left).ToString();
            Ui.Set(_countText, Text.Pick("Photo in ", "Foto em ") + $"<b><size=130%>{seconds}</size></b>…");
            _small.SetActive(_photographer == Net.LocalName && _counting);
            // On a controller the answers of the drawing game are on the same buttons.
            bool free = Wheel.PlayerIsFree && !Wheel.IsOpen && !Panel.IsOpen && !Viewer.IsOpen && !(Keys.OnPad && DrawGame.TakesAnswers);
            _faceHints.Root.gameObject.SetActive(free);
            if (!free)
                return;

            bool pad = Keys.OnPad;
            if (pad)
                Block.Want(Dpad);
            var hints = new Hint[4];
            for (int i = 0; i < 4; i++)
            {
                string name = Text.Pick(Faces[i].en, Faces[i].pt);
                hints[i] = new Hint(pad ? "<Gamepad>/dpad/" + new[] { "up", "right", "down", "left" }[i] : "<Keyboard>/" + new[] { "▲", "▶", "▼", "◀" }[i],
                    _face == i ? Ui.Hex(new Color(1f, 0.85f, 0.4f), $"<b>{name}</b>") : name);
            }
            _faceHints.Set(hints);
            int pressed = Pressed(GamepadButton.DpadUp, "UpArrow") ? 0 : Pressed(GamepadButton.DpadRight, "RightArrow") ? 1 : Pressed(GamepadButton.DpadDown, "DownArrow") ? 2 : Pressed(GamepadButton.DpadLeft, "LeftArrow") ? 3 : -1;
            if (pressed < 0)
                return;
            _face = pressed == _face ? -1 : pressed;
            MakeFace(Net.LocalName, _face);
            Net.Send(FaceMessage, Net.LocalName, "", "", _face.ToString());
        }

        private static bool Pressed(GamepadButton b, string key)
        {
            for (int i = 0; i < Gamepad.all.Count; i++)
                if (Gamepad.all[i][b].wasPressedThisFrame)
                    return true;
            return Keys.Down(key);
        }

        private static void EndCount()
        {
            _photographer = null;
            Hide(_count);
            foreach (string who in new List<string>(FaceUntil.Keys))
                FaceUntil[who] = Mathf.Min(FaceUntil[who], Time.unscaledTime + FaceSeconds);
        }

        // ---- Faces ----

        private static void MakeFace(string who, int face)
        {
            var emotions = Peers.Find(who)?.Avatar?.EmotionManager;
            if (emotions == null || face >= Faces.Length)
                return;
            if (face < 0)
            {
                emotions.RemoveEmotionOverride(FaceLabel);
                FaceUntil.Remove(who);
                return;
            }
            if (!emotions.HasEmotion(Faces[face].emotion))
                return;
            emotions.AddEmotionOverride(Faces[face].emotion, FaceLabel, 0f, 60);
            FaceUntil[who] = Time.unscaledTime + LongCount + FaceSeconds;
        }

        private static void EndFaces(bool all)
        {
            List<string> done = null;
            foreach (KeyValuePair<string, float> f in FaceUntil)
                if (all || Time.unscaledTime > f.Value)
                    (done ??= new List<string>()).Add(f.Key);
            if (done == null)
                return;
            foreach (string who in done)
            {
                FaceUntil.Remove(who);
                Peers.Find(who)?.Avatar?.EmotionManager?.RemoveEmotionOverride(FaceLabel);
            }
        }

        // ---- Drawing ----

        private static void Flash()
        {
            if (_flash == null)
            {
                Feed.Ensure();
                RectTransform root = Ui.Box(Feed.Root.transform, "Flash", Vector2.zero).Fill();
                _flash = root.gameObject;
                _white = _flash.AddComponent<Image>();
                _white.raycastTarget = false;
            }
            _flashUntil = Time.unscaledTime + FlashSeconds;
            _white.color = Color.white;
            _flash.SetActive(true);
        }

        private static void BuildFinder()
        {
            if (_finder != null)
                return;
            Feed.Ensure();
            RectTransform root = Ui.Box(Feed.Root.transform, "Viewfinder", Vector2.zero).Fill();
            _finder = root.gameObject;
            Image back = _finder.AddComponent<Image>();
            back.color = new Color(0.02f, 0.022f, 0.03f, 0.985f);
            back.raycastTarget = false;

            _view = Press.Picture(root, null, 1200f, 900f);
            _view.rectTransform.anchoredPosition = new Vector2(0f, 48f);
            var white = new Color(1f, 1f, 1f, 0.8f);
            foreach (Vector2 corner in new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) })
            {
                var inward = new Vector2(corner.x < 0.5f ? 34f : -34f, corner.y < 0.5f ? 34f : -34f);
                Press.Bar(_view.transform, 54f, 3f, white).At(corner.x, corner.y, inward.x, inward.y);
                Press.Bar(_view.transform, 3f, 54f, white).At(corner.x, corner.y, inward.x, inward.y);
            }
            foreach (float third in new[] { 1f / 3f, 2f / 3f })
            {
                Press.Bar(_view.transform, 1200f, 1f, new Color(1f, 1f, 1f, 0.13f)).anchoredPosition = new Vector2(0f, (third - 0.5f) * 900f);
                Press.Bar(_view.transform, 1f, 900f, new Color(1f, 1f, 1f, 0.13f)).anchoredPosition = new Vector2((third - 0.5f) * 1200f, 0f);
            }
            _zoom = Ui.Label(_view.transform, 22f, TextAlignmentOptions.TopRight);
            _zoom.rectTransform.sizeDelta = new Vector2(120f, 30f);
            _zoom.rectTransform.At(1f, 1f, -52f, -46f);
            _shoot = new HintLine(root, 21f, true, 40f);
            _shoot.Root.At(0.5f, 0f, 0f, 76f);
            _move = new HintLine(root, 17f, true, 34f);
            _move.Root.At(0.5f, 0f, 0f, 26f);
            _finder.SetActive(false);
        }

        private static void BuildCount()
        {
            if (_count != null)
                return;
            Feed.Ensure();
            RectTransform root = Ui.Box(Feed.Root.transform, "Countdown", Vector2.zero).Fill();
            _count = root.gameObject;
            RectTransform pill = Ui.Box(root, "Pill", new Vector2(620f, 116f), Ui.Dark).At(0.5f, 1f, 0f, -84f);
            _countText = Ui.Label(pill, 32f, TextAlignmentOptions.Center);
            _countText.rectTransform.Fill(12f, 48f, 12f, 8f);
            _faceHints = new HintLine(pill, 19f, true, 26f);
            _faceHints.Root.At(0.5f, 0f, 0f, 12f);

            RectTransform small = Press.Bar(root, 376f, 284f, new Color(0.96f, 0.95f, 0.92f)).At(1f, 0f, -36f, 150f);
            _small = small.gameObject;
            _smallView = Press.Picture(small, null, 0f, 0f);
            _smallView.rectTransform.Fill(8f, 8f, 8f, 8f);
            _count.SetActive(false);
        }
    }
}
