using System;
using System.Linq;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.PlayerScripts;
using UnityEngine;

namespace Bums
{
    /// <summary>
    /// "[E] Talk to Rusty" prompt when you're next to a bum, and a small conversation window to hire them, check
    /// how they're doing, or let them go. Uses only IMGUI methods confirmed to exist natively in this game build.
    /// </summary>
    public static class BumUI
    {
        static BumActor _near;      // bum you're standing next to
        static BumActor _talking;   // bum you're talking to
        static string _message;
        static bool _eDown, _f7Down, _closeRequested, _choosingRegion;
        static Rect _window;
        static GUI.WindowFunction _windowFunc;
        static Il2CppScheduleOne.GameInput.ExitDelegate _exitDelegate;

        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        static bool GameHasFocus()
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            return pid == (uint)Environment.ProcessId;
        }

        public static void Update()
        {
            if (_talking != null)
            {
                if (_closeRequested || !_talking.Alive) { Close(); return; }
                Cursor.lockState = CursorLockMode.None; Cursor.visible = true;
                try
                {
                    var move = PlayerSingleton<PlayerMovement>.Instance;
                    if (move != null && move.CanMove) move.CanMove = false;
                    var cam = PlayerSingleton<PlayerCamera>.Instance;
                    if (cam != null && cam.CanLook) cam.SetCanLook(false);
                }
                catch { }
                return;
            }

            _near = FindNear();
            bool e = (GetAsyncKeyState(0x45) & 0x8000) != 0;
            bool pressed = e && !_eDown;
            _eDown = e;
            if (pressed && _near != null && GameHasFocus() && NoOtherUI()) Open(_near);

            bool f7 = (GetAsyncKeyState(0x76) & 0x8000) != 0;
            if (f7 && !_f7Down && GameHasFocus()) { Mod.Trace("F7 pressed"); BumManager.SpawnWandererNow(); }
            _f7Down = f7;

            bool f6 = (GetAsyncKeyState(0x75) & 0x8000) != 0;
            if (f6 && !_f6Down && GameHasFocus()) { Mod.Trace("F6 pressed"); DiagnoseNearest(); }
            _f6Down = f6;
        }

        static bool _f6Down;

        /// <summary>F6: log everything on the nearest bum, plus anything shown just above their head (stray icons).</summary>
        static void DiagnoseNearest()
        {
            try
            {
                var cam = PlayerSingleton<PlayerCamera>.Instance;
                if (cam == null) return;
                var me = cam.transform.position;
                var a = BumManager.Actors.Where(x => x.Alive).OrderBy(x => (x.Position - me).sqrMagnitude).FirstOrDefault();
                if (a == null) { Mod.Log.Msg("F6: no bums around"); return; }
                Mod.Log.Msg($"F6: nearest bum {a.Name} ({(a.Hired != null ? "hired" : "wanderer")}{(a.KnockedOut ? ", knocked out" : "")})");
                BumAvatar.DumpLook(a.Body);
                var head = a.Position + Vector3.up * 2f;
                var sb = new System.Text.StringBuilder("F6: other things shown within 1.5 m of their head: ");
                foreach (var r in UnityEngine.Object.FindObjectsOfType<Renderer>())
                {
                    if (r == null || !r.enabled || (r.bounds.center - head).sqrMagnitude > 1.5f * 1.5f) continue;
                    if (r.transform.IsChildOf(a.Body.Root.transform)) continue;
                    var path = r.name; for (var t = r.transform.parent; t != null && path.Length < 160; t = t.parent) path = t.name + "/" + path;
                    sb.Append($"\n   {path} ({r.GetIl2CppType().Name}, mat={(r.sharedMaterial != null ? r.sharedMaterial.name : "-")})");
                }
                foreach (var c in UnityEngine.Object.FindObjectsOfType<Canvas>())
                    if (c != null && c.isActiveAndEnabled && c.renderMode == RenderMode.WorldSpace && (c.transform.position - head).sqrMagnitude < 2.5f * 2.5f)
                        sb.Append($"\n   canvas {c.name} under {(c.transform.parent != null ? c.transform.parent.name : "-")}");
                Mod.Log.Msg(sb.ToString());
            }
            catch (System.Exception e) { Mod.Log.Warning($"F6 diagnosis failed: {e.Message}"); }
        }

        static bool NoOtherUI()
        {
            try
            {
                var cam = PlayerSingleton<PlayerCamera>.Instance;
                if (cam != null && cam.ActiveUIElementCount > 0) return false;
                var phone = PlayerSingleton<Il2CppScheduleOne.UI.Phone.Phone>.Instance;
                if (phone != null && phone.IsOpen) return false;
            }
            catch { }
            return true;
        }

        /// <summary>The bum within 2.3 m that you're roughly facing.</summary>
        static BumActor FindNear()
        {
            try
            {
                var cam = PlayerSingleton<PlayerCamera>.Instance;
                if (cam == null) return null;
                var from = cam.transform.position; var fwd = cam.transform.forward;
                BumActor best = null; float bestD = 2.3f * 2.3f;
                foreach (var a in BumManager.Actors)
                {
                    if (!a.Alive || a.KnockedOut || Fights.IsFighting(a)) continue;
                    var to = a.Position + Vector3.up * 1.2f - from;
                    var d = to.sqrMagnitude;
                    if (d < bestD && Vector3.Dot(to.normalized, fwd) > 0.6f) { bestD = d; best = a; }
                }
                return best;
            }
            catch { return null; }
        }

        static void Open(BumActor a)
        {
            _talking = a; a.Talking = true; _message = null; _closeRequested = false;
            Mod.Trace($"talking to bum {a.Name}");
            SetPlayerControl(false);
            try
            {
                _exitDelegate ??= new Action<Il2CppScheduleOne.ExitAction>(OnExit);
                Il2CppScheduleOne.GameInput.RegisterExitListener(_exitDelegate, 100);
            }
            catch { }
        }

        static void Close()
        {
            if (_talking != null)
            {
                _talking.Talking = false;
                if (_talking.SendAwayAfterTalk) BumManager.WalkOff(_talking); // off to their new part of town
            }
            _talking = null; _closeRequested = false; _choosingRegion = false;
            try { if (_exitDelegate != null) Il2CppScheduleOne.GameInput.DeregisterExitListener(_exitDelegate); } catch { }
            SetPlayerControl(true);
        }

        // Called by the game's input code: guarded so nothing escapes into the game.
        static void OnExit(Il2CppScheduleOne.ExitAction action)
        {
            try
            {
                if (_talking == null || action == null || action.Used) return;
                action.used = true;
                _closeRequested = true;
            }
            catch { }
        }

        static void SetPlayerControl(bool enabled)
        {
            try
            {
                var cam = PlayerSingleton<PlayerCamera>.Instance;
                if (cam != null)
                {
                    if (enabled)
                    {
                        cam.RemoveActiveUIElement("BumsTalk");
                        if (cam.ActiveUIElementCount == 0) { cam.SetCanLook(true); cam.LockMouse(true); }
                    }
                    else { cam.AddActiveUIElement("BumsTalk"); cam.SetCanLook(false); cam.FreeMouse(true); }
                }
                var move = PlayerSingleton<PlayerMovement>.Instance;
                if (move != null) move.CanMove = enabled;
                var inv = PlayerSingleton<PlayerInventory>.Instance;
                if (inv != null) inv.SetEquippingEnabled(enabled); // not SetInventoryEnabled: that drops the hotbar selection
            }
            catch (Exception e) { Mod.Log.Warning($"Could not change player controls: {e.Message}"); }
        }

        // ---------------------------------------------------------------- drawing

        static Il2CppReferenceArray<GUILayoutOption> O(params GUILayoutOption[] o) => new(o);

        static string _toastTitle, _toastText; static float _toastUntil;
        /// <summary>A short message at the top of the screen for 7 seconds.</summary>
        public static void Toast(string title, string text) { _toastTitle = title; _toastText = text; _toastUntil = Time.unscaledTime + 7f; }

        public static void OnGUI()
        {
            float scale = Mathf.Clamp(Screen.height / 1080f, 0.75f, 2f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            float sw = Screen.width / scale, sh = Screen.height / scale;

            if (_toastText != null && Time.unscaledTime < _toastUntil)
                GUI.Box(new Rect(sw / 2 - 260, 60, 520, 56), $"{_toastTitle}\n{_toastText}");

            if (_talking == null)
            {
                if (_near != null)
                {
                    var r = new Rect(sw / 2 - 160, sh * 0.62f, 320, 32);
                    GUI.Box(r, "");
                    GUI.Label(new Rect(r.x + 12, r.y + 6, r.width - 24, 22),
                        $"[E]  Talk to {_near.Name}" + (_near.Hired != null ? "  (works for you)" : "  (bum)"));
                }
                GUI.matrix = Matrix4x4.identity;
                return;
            }

            float height = _choosingRegion ? 520 : 340; // the region list needs more room
            if (_window.width == 0 || _window.x > sw) _window = new Rect(sw / 2 - 230, sh / 2 - 170, 460, height);
            _window.height = height;
            _windowFunc ??= DelegateSupport.ConvertDelegate<GUI.WindowFunction>(new Action<int>(DrawWindow));
            _window = GUI.Window(0x42554D53, _window, _windowFunc, _talking.Name);
            GUI.matrix = Matrix4x4.identity;
        }

        static void DrawWindow(int id)
        {
            try
            {
                var a = _talking;
                if (a == null) return;
                var s = Mod.Settings;
                GUILayout.BeginVertical(O());
                GUILayout.Space(6);
                if (a.Hired == null)
                {
                    GUILayout.Label($"\"Hey friend... spare ${s.HireCost:0} and a trash grabber? I'll pick up litter all over town " +
                                    $"and take it to recycling. We split what it pays, {s.PlayerShare * 100:0}/{100 - s.PlayerShare * 100:0}.\"", O(GUILayout.Width(430)));
                    GUILayout.Space(8);
                    bool cash = BumManager.Cash >= s.HireCost, grabber = BumManager.HasGrabber();
                    GUILayout.Label($"Cash: ${BumManager.Cash:0}  {(cash ? "(enough)" : $"(need ${s.HireCost:0})")}", O());
                    GUILayout.Label($"Trash grabber in hotbar: {(grabber ? "yes" : "no")}", O());
                    GUILayout.Label($"Bums working for you: {BumManager.HiredCount}/{s.MaxHired}", O());
                    var rival = Fights.Rival(a.Region, null);
                    if (rival != null)
                        GUILayout.Label($"{rival.Name} already works {Regions.Name(a.Region)}. Bums sharing a patch fight if they run into each other.", O(GUILayout.Width(430)));
                    GUILayout.Space(8);
                    if (GUILayout.Button($"Hire {a.Name}  (${s.HireCost:0} + trash grabber)", O(GUILayout.Height(30))))
                    {
                        var why = BumManager.Hire(a);
                        _message = why ?? $"\"Thanks, boss. You won't regret it.\"";
                    }
                    if (GUILayout.Button("Not now", O(GUILayout.Height(28)))) _closeRequested = true;
                }
                else
                {
                    var h = a.Hired;
                    GUILayout.Label($"\"Picked up {h.ItemsCollected} pieces so far. Town's looking better, huh?\"", O(GUILayout.Width(430)));
                    GUILayout.Space(8);
                    GUILayout.Label($"Working in: {Regions.Name(h.Region)}", O());
                    GUILayout.Label($"Recycling value collected: ${h.Revenue:0.00}", O());
                    GUILayout.Label($"Your share so far: ${h.PlayerEarned:0.00}  (${h.Pending:0.00} not yet paid)", O());
                    GUILayout.Label($"Working for you since {h.HiredOn}", O());
                    GUILayout.Space(8);
                    if (_choosingRegion)
                    {
                        GUILayout.Label("Send them to:", O());
                        foreach (var r in Regions.Unlocked())
                        {
                            if (r.ToString() == h.Region) continue;
                            var taken = Fights.Rival(r.ToString(), h);
                            if (GUILayout.Button(Regions.Name(r) + (taken != null ? $"  ({taken.Name} works here: they may fight)" : ""), O(GUILayout.Height(26))))
                            {
                                var why = BumManager.SendTo(a, r);
                                _message = why ?? $"\"{Regions.Name(r)}? Sure thing, boss. I'll head over there.\"";
                                _choosingRegion = false;
                            }
                        }
                        if (GUILayout.Button("Cancel", O(GUILayout.Height(26)))) _choosingRegion = false;
                    }
                    else
                    {
                        if (GUILayout.Button("Keep it up", O(GUILayout.Height(30)))) _closeRequested = true;
                        if (GUILayout.Button("Send to another part of town", O(GUILayout.Height(28)))) _choosingRegion = true;
                        if (GUILayout.Button($"Let {a.Name} go", O(GUILayout.Height(28))))
                        {
                            BumManager.LetGo(a);
                            _message = "\"Alright... it was good while it lasted.\"";
                        }
                    }
                }
                if (_message != null) { GUILayout.Space(6); GUILayout.Label(_message, O(GUILayout.Width(430))); }
                GUILayout.Label("Esc to close", O());
                GUILayout.EndVertical();
            }
            catch (Exception e) { Mod.Log.Error($"Bum window error: {e.Message}"); }
        }
    }
}
