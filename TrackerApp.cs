using System;
using System.Linq;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.UI.Phone;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Bums
{
    /// <summary>
    /// "Bum Tracker" phone app: lists your hired bums and which part of town each is working in.
    ///
    /// No hooks: the icon is added by polling for the phone's home screen, made from the game's own app-icon template
    /// with game scripts stripped before it's activated. Tapping it closes the phone the way Esc does, then opens a
    /// small list window (Esc closes it).
    /// </summary>
    public static class TrackerApp
    {
        static GameObject _icon, _holder;
        static Sprite _sprite;
        static float _nextIconCheck, _openAt = -1f;
        static bool _closePhonePending, _open, _closeRequested;
        static Rect _window;
        static GUI.WindowFunction _windowFunc;
        static Il2CppScheduleOne.GameInput.ExitDelegate _exitDelegate;

        public static void Update()
        {
            if (_icon == null && Time.unscaledTime >= _nextIconCheck)
            {
                _nextIconCheck = Time.unscaledTime + 1f;
                try { AddIcon(PlayerSingleton<HomeScreen>.Instance); } catch { }
            }
            if (_closePhonePending)
            {
                _closePhonePending = false;
                try { PersistentSingleton<Il2CppScheduleOne.GameInput>.Instance?.Exit(Il2CppScheduleOne.ExitType.Primary); } catch { }
            }
            if (_openAt >= 0 && Time.unscaledTime >= _openAt) { _openAt = -1f; Open(); }

            if (_open)
            {
                if (_closeRequested) { Close(); return; }
                Cursor.lockState = CursorLockMode.None; Cursor.visible = true;
                try
                {
                    var move = PlayerSingleton<PlayerMovement>.Instance;
                    if (move != null && move.CanMove) move.CanMove = false;
                    var cam = PlayerSingleton<PlayerCamera>.Instance;
                    if (cam != null && cam.CanLook) cam.SetCanLook(false);
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- phone icon

        static void AddIcon(HomeScreen hs)
        {
            if (_icon != null || hs == null || hs.appIconPrefab == null || hs.appIconContainer == null) return;
            if (_holder == null)
            {
                _holder = new GameObject("Bums_TrackerIconHolder");
                _holder.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(_holder);
            }
            var icon = UnityEngine.Object.Instantiate(hs.appIconPrefab, _holder.transform);
            icon.name = "Bums_TrackerIcon";
            foreach (var mb in icon.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                if ((mb.GetIl2CppType().Namespace ?? "").StartsWith("UnityEngine")) continue;
                try { UnityEngine.Object.DestroyImmediate(mb); } catch { }
            }

            foreach (var t in icon.GetComponentsInChildren<Text>(true))
            {
                if (IsNotification(t.transform)) continue;
                t.text = "Bum Tracker";
                break;
            }
            foreach (var tr in icon.GetComponentsInChildren<Transform>(true))
                if (tr != icon.transform && tr.name.IndexOf("notif", StringComparison.OrdinalIgnoreCase) >= 0) tr.gameObject.SetActive(false);

            Image picture = null; int depth = -1;
            foreach (var img in icon.GetComponentsInChildren<Image>(true))
            {
                if (img.gameObject == icon) continue;
                int dd = 0; for (var p = img.transform; p != null && p != icon.transform; p = p.parent) dd++;
                if (dd > depth) { depth = dd; picture = img; }
            }
            if (picture != null) { picture.sprite = MakeSprite(); picture.color = Color.white; }

            var button = icon.GetComponent<Button>() ?? icon.GetComponentInChildren<Button>(true);
            if (button != null)
            {
                button.onClick.RemoveAllListeners();
                button.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(new Action(OnTapped)));
            }

            icon.transform.SetParent(hs.appIconContainer, false);
            icon.SetActive(true);
            _icon = icon;
            Mod.Log.Msg("Added Bum Tracker app to the phone");
        }

        static bool IsNotification(Transform t) =>
            t.name.IndexOf("notif", StringComparison.OrdinalIgnoreCase) >= 0 ||
            (t.parent != null && t.parent.name.IndexOf("notif", StringComparison.OrdinalIgnoreCase) >= 0);

        // Called by the game's UI code: guarded so nothing escapes into the game.
        static void OnTapped()
        {
            try
            {
                Mod.Trace("bum tracker tapped");
                _closePhonePending = true;
                _openAt = Time.unscaledTime + 0.15f;
            }
            catch { }
        }

        /// <summary>Generated icon: a map pin over a green-grey backdrop.</summary>
        static Sprite MakeSprite()
        {
            if (_sprite != null) return _sprite;
            const int S = 128;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false) { name = "Bums_TrackerIcon" };
            var top = new Color(0.35f, 0.45f, 0.3f); var bottom = new Color(0.2f, 0.25f, 0.2f);
            var pin = new Color(0.95f, 0.75f, 0.2f);
            for (int y = 0; y < S; y++)
                for (int x = 0; x < S; x++)
                {
                    var c = Color.Lerp(bottom, top, y / (float)S);
                    float u = (x - S / 2f) / S, v = (y - S * 0.6f) / S;
                    bool head = u * u + v * v < 0.03f;                                   // pin head
                    bool tip = v < 0 && v > -0.35f && Mathf.Abs(u) < 0.17f * (1 + v / 0.35f); // pin point
                    bool hole = u * u + v * v < 0.006f;
                    if ((head || tip) && !hole) c = pin;
                    tex.SetPixel(x, y, c);
                }
            tex.Apply();
            _sprite = Sprite.Create(tex, new Rect(0, 0, S, S), new Vector2(0.5f, 0.5f), 100f);
            UnityEngine.Object.DontDestroyOnLoad(tex);
            UnityEngine.Object.DontDestroyOnLoad(_sprite);
            return _sprite;
        }

        // ---------------------------------------------------------------- list window

        static void Open()
        {
            if (_open) return;
            _open = true; _closeRequested = false;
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
            _open = false; _closeRequested = false;
            try { if (_exitDelegate != null) Il2CppScheduleOne.GameInput.DeregisterExitListener(_exitDelegate); } catch { }
            SetPlayerControl(true);
        }

        static void OnExit(Il2CppScheduleOne.ExitAction action)
        {
            try
            {
                if (!_open || action == null || action.Used) return;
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
                        cam.RemoveActiveUIElement("BumTracker");
                        if (cam.ActiveUIElementCount == 0) { cam.SetCanLook(true); cam.LockMouse(true); }
                    }
                    else { cam.AddActiveUIElement("BumTracker"); cam.SetCanLook(false); cam.FreeMouse(true); }
                }
                var move = PlayerSingleton<PlayerMovement>.Instance;
                if (move != null) move.CanMove = enabled;
                var inv = PlayerSingleton<PlayerInventory>.Instance;
                if (inv != null) inv.SetEquippingEnabled(enabled);
            }
            catch { }
        }

        static Il2CppReferenceArray<GUILayoutOption> O(params GUILayoutOption[] o) => new(o);

        public static void OnGUI()
        {
            if (!_open) return;
            float scale = Mathf.Clamp(Screen.height / 1080f, 0.75f, 2f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            float sw = Screen.width / scale, sh = Screen.height / scale;
            int rows = Math.Max(1, Store.Data?.Hired.Count ?? 0);
            float height = Mathf.Min(sh - 40, 150 + rows * 26);
            _window = new Rect(sw / 2 - 260, sh / 2 - height / 2, 520, height);
            _windowFunc ??= DelegateSupport.ConvertDelegate<GUI.WindowFunction>(new Action<int>(Draw));
            GUI.Window(0x42554D54, _window, _windowFunc, "Bum Tracker");
            GUI.matrix = Matrix4x4.identity;
        }

        static void Draw(int id)
        {
            try
            {
                GUILayout.BeginVertical(O());
                GUILayout.Space(6);
                var hired = Store.Data?.Hired;
                if (hired == null || hired.Count == 0)
                {
                    GUILayout.Label("No bums working for you yet.", O());
                }
                else
                {
                    GUILayout.BeginHorizontal(O());
                    GUILayout.Label("Name", O(GUILayout.Width(170)));
                    GUILayout.Label("Part of town", O(GUILayout.Width(140)));
                    GUILayout.Label("Collected", O(GUILayout.Width(80)));
                    GUILayout.Label("", O(GUILayout.Width(90)));
                    GUILayout.EndHorizontal();
                    foreach (var h in hired.OrderBy(h => Regions.Name(h.Region)).ThenBy(h => h.Name))
                    {
                        bool near = BumManager.Actors.Any(a => a.Hired == h);
                        GUILayout.BeginHorizontal(O());
                        GUILayout.Label(h.Name, O(GUILayout.Width(170)));
                        GUILayout.Label(Regions.Name(h.Region), O(GUILayout.Width(140)));
                        GUILayout.Label(h.ItemsCollected.ToString(), O(GUILayout.Width(80)));
                        string status = (h.IsOutCold() ? "Zzz " : "") + (near ? "near you" : "");
                        GUILayout.Label(status, O(GUILayout.Width(90)));
                        GUILayout.EndHorizontal();
                    }
                }
                GUILayout.Space(8);
                if (GUILayout.Button("Close", O(GUILayout.Height(28)))) _closeRequested = true;
                GUILayout.Label("Esc to close", O());
                GUILayout.EndVertical();
            }
            catch (Exception e) { Mod.Log.Error($"Bum Tracker window error: {e.Message}"); }
        }
    }
}
