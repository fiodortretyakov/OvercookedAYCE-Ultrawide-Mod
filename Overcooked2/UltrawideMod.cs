// Overcooked! 2 port of the AYCE Ultrawide Fix v3.13.0 (fork fiodortretyakov/OvercookedAYCE-Ultrawide-Mod).
// Same logic and the same preference names; Mono instead of IL2CPP, C# 5 so the Windows csc builds it.
// Build: .\build.ps1 (csc against the game's Managed\ and MelonLoader\net35\ assemblies).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(Oc2Ultrawide.UltrawideMod), "OC2 Ultrawide Fix", "1.4.0", "fiodo")]
[assembly: MelonGame("Team17", "Overcooked2")]

namespace Oc2Ultrawide
{
    public class UltrawideMod : MelonMod
    {
        private static int _targetW = 5120;
        private static int _targetH = 1440;
        private static bool _on = true;
        private static bool _chatty = true;
        private static bool _wantBorderless = true;
        private static bool _skipHudCamera;
        private static bool _resetAspectOn = true;
        private static MelonLogger.Instance _log;
        private static int _intercepted;
        private static int _modeBlocked;

        private MelonPreferences_Category _cfg;
        private MelonPreferences_Entry<bool> _enabled;
        private MelonPreferences_Entry<bool> _borderless;
        private MelonPreferences_Entry<bool> _forceCameraRect;

        private float _sweepUntil, _nextSweep, _nextGuard, _nextUiCheck;
        private bool _loggedHudSkip, _dumped;

        public override void OnInitializeMelon()
        {
            _cfg = MelonPreferences.CreateCategory("OC2UltrawideFix");
            _enabled = _cfg.CreateEntry("Enabled", true);
            var width = _cfg.CreateEntry("TargetWidth", 5120);
            var height = _cfg.CreateEntry("TargetHeight", 1440);
            _borderless = _cfg.CreateEntry("UseBorderless", true);
            _forceCameraRect = _cfg.CreateEntry("ForceCameraRect", true);
            var verbose = _cfg.CreateEntry("Verbose", true);
            var skipHud = _cfg.CreateEntry("SkipHudCamera", false);
            var resetAspect = _cfg.CreateEntry("ResetCameraAspect", true);
            var fixHover = _cfg.CreateEntry("FixHoverIconAspect", true);
            var hideLetterbox = _cfg.CreateEntry("HideLetterbox", true);
            _letterboxOn = hideLetterbox.Value;
            _bestVisuals = _cfg.CreateEntry("BestVisuals", true).Value;
            // 1.4.0: the AYCE canvas stretch widened every hover icon and its text 2x; off by default now.
            _stretchHover = _cfg.CreateEntry("StretchHoverIcons", false).Value;
            _skipIntro = _cfg.CreateEntry("SkipIntro", true).Value;

            _log = LoggerInstance;
            _targetW = width.Value;
            _targetH = height.Value;
            _on = _enabled.Value;
            _chatty = verbose.Value;
            _wantBorderless = _borderless.Value;
            _skipHudCamera = skipHud.Value;
            _resetAspectOn = resetAspect.Value;
            _hoverOn = fixHover.Value;

            ResolveGameMembers();
            PatchSetResolution();
            if (_bestVisuals)
            {
                try { PatchQuality(); }
                catch (Exception e) { LoggerInstance.Warning("best visuals failed: " + e.GetType().Name + ": " + e.Message); }
            }
            if (_hoverOn) HookWillRender();
            ApplyResolution();
        }

        // ---- resolution interception (preventive, as in AYCE 3.x) ----

        private static HarmonyMethod Pre(string name)
        {
            return new HarmonyMethod(typeof(UltrawideMod).GetMethod(name, BindingFlags.Public | BindingFlags.Static));
        }

        private void PatchSetResolution()
        {
            int ok = 0, failed = 0;
            foreach (var m in typeof(Screen).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(x => x.Name == "SetResolution"))
            {
                var ps = m.GetParameters();
                HarmonyMethod prefix;
                if (ps.Any(p => p.ParameterType == typeof(FullScreenMode))) prefix = Pre("PrefixMode");
                else if (ps.Any(p => p.ParameterType == typeof(bool))) prefix = Pre("PrefixBool");
                else prefix = Pre("SetResolutionPrefix");
                try
                {
                    HarmonyInstance.Patch(m, prefix);
                    ok++;
                    if (_chatty) LoggerInstance.Msg("patched " + m + " via " + prefix.method.Name);
                }
                catch (Exception e) { failed++; LoggerInstance.Warning("could not patch " + m + ": " + e.Message); }
            }

            foreach (var pair in new[] { new[] { "set_fullScreen", "PrefixSetFullScreen" }, new[] { "set_fullScreenMode", "PrefixSetFullScreenMode" } })
            {
                var m = typeof(Screen).GetMethod(pair[0], BindingFlags.Public | BindingFlags.Static);
                if (m == null) { LoggerInstance.Warning(pair[0] + " not found"); failed++; continue; }
                try
                {
                    HarmonyInstance.Patch(m, Pre(pair[1]));
                    ok++;
                    if (_chatty) LoggerInstance.Msg("patched " + pair[0] + " via " + pair[1]);
                }
                catch (Exception e) { failed++; LoggerInstance.Warning("could not patch " + pair[0] + ": " + e.Message); }
            }
            LoggerInstance.Msg(string.Format("SetResolution overloads patched: {0} ok, {1} failed. {2}", ok, failed,
                ok > 0 ? "interception active" : "INTERCEPTION UNAVAILABLE - falling back to correcting after the fact"));

            // 1.1.0: the camera sweep only ran for 8 s after a scene load, so a camera the game letterboxes
            // later (level intro, camera switches) kept black side bars. Rewrite the request instead.
            if (_forceCameraRect.Value) PatchCameraSetter("set_rect", "PrefixCameraRect");
            if (_resetAspectOn) PatchCameraSetter("set_aspect", "PrefixCameraAspect");
        }

        // ---- 1.3.0: best visuals. Highest quality level always, plus engine extras the levels may leave low. ----

        private static bool _bestVisuals = true;

        private void PatchQuality()
        {
            LoggerInstance.Msg(string.Format("quality levels: [{0}], current {1}", string.Join(", ", QualitySettings.names), QualitySettings.GetQualityLevel()));
            foreach (var m in typeof(QualitySettings).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(x => x.Name == "SetQualityLevel"))
            {
                try
                {
                    HarmonyInstance.Patch(m, Pre("PrefixQualityLevel"), new HarmonyMethod(typeof(UltrawideMod).GetMethod("ApplyVisualExtras", BindingFlags.Public | BindingFlags.Static)));
                    LoggerInstance.Msg("patched " + m);
                }
                catch (Exception e) { LoggerInstance.Warning("could not patch " + m + ": " + e.Message); }
            }
            int max = QualitySettings.names.Length - 1;
            if (QualitySettings.GetQualityLevel() != max) QualitySettings.SetQualityLevel(max, true);
            ApplyVisualExtras();
        }

        public static void PrefixQualityLevel(ref int index)
        {
            if (!_on || !_bestVisuals) return;
            int max = QualitySettings.names.Length - 1;
            if (index == max) return;
            if (_chatty && _log != null) _log.Msg("quality level " + index + " -> " + max + " (" + QualitySettings.names[max] + ")");
            index = max;
        }

        public static void ApplyVisualExtras()
        {
            if (!_on || !_bestVisuals) return;
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.ForceEnable;
            Texture.SetGlobalAnisotropicFilteringLimits(16, 16);
            if (QualitySettings.antiAliasing < 8) QualitySettings.antiAliasing = 8;
            QualitySettings.shadowResolution = ShadowResolution.VeryHigh;
            if (QualitySettings.lodBias < 2f) QualitySettings.lodBias = 2f;
            QualitySettings.masterTextureLimit = 0;
            QualitySettings.softParticles = true;
            if (_chatty && _log != null)
                _log.Msg(string.Format("visuals: level {0} '{1}', AA {2}x, aniso {3}, shadows {4} {5} dist {6}, lodBias {7}, pixel lights {8}, vSync {9}",
                    QualitySettings.GetQualityLevel(), QualitySettings.names[QualitySettings.GetQualityLevel()], QualitySettings.antiAliasing,
                    QualitySettings.anisotropicFiltering, QualitySettings.shadows, QualitySettings.shadowResolution, QualitySettings.shadowDistance,
                    QualitySettings.lodBias, QualitySettings.pixelLightCount, QualitySettings.vSyncCount));
        }

        private void PatchCameraSetter(string setter, string prefix)
        {
            var m = typeof(Camera).GetMethod(setter, BindingFlags.Public | BindingFlags.Instance);
            if (m == null) { LoggerInstance.Warning("Camera." + setter + " not found"); return; }
            try { HarmonyInstance.Patch(m, Pre(prefix)); LoggerInstance.Msg("patched Camera." + setter); }
            catch (Exception e) { LoggerInstance.Warning("could not patch Camera." + setter + ": " + e.Message); }
        }

        private static int _rectRewrites, _aspectRewrites;

        public static void PrefixCameraRect(Camera __instance, ref Rect value)
        {
            if (!_on || __instance == null || __instance.targetTexture != null) return;
            if (_skipHudCamera && IsHudCamera(__instance)) return;
            if (Mathf.Abs(value.x) < 0.0001f && Mathf.Abs(value.y) < 0.0001f &&
                Mathf.Abs(value.width - 1f) < 0.0001f && Mathf.Abs(value.height - 1f) < 0.0001f) return;
            _rectRewrites++;
            if (_chatty && _rectRewrites <= 20 && _log != null)
                _log.Msg("camera '" + __instance.name + "' rect " + value + " rewritten to full");
            value = new Rect(0f, 0f, 1f, 1f);
        }

        public static void PrefixCameraAspect(Camera __instance, ref float value)
        {
            if (!_on || __instance == null || __instance.targetTexture != null) return;
            if (_skipHudCamera && IsHudCamera(__instance)) return;
            float want = (float)Screen.width / Mathf.Max(1, Screen.height);
            if (want < 2f || Mathf.Abs(value - want) < 0.01f) return;
            _aspectRewrites++;
            if (_chatty && _aspectRewrites <= 20 && _log != null)
                _log.Msg(string.Format("camera '{0}' aspect {1:F3} rewritten to {2:F3}", __instance.name, value, want));
            value = want;
        }

        public static void SetResolutionPrefix(ref int width, ref int height)
        {
            if (!_on || (width == _targetW && height == _targetH)) return;
            _intercepted++;
            if (_chatty && _intercepted <= 20 && _log != null)
                _log.Msg(string.Format("intercepted SetResolution({0}x{1}) -> {2}x{3}", width, height, _targetW, _targetH));
            width = _targetW;
            height = _targetH;
        }

        public static void PrefixMode(ref int width, ref int height, ref FullScreenMode fullscreenMode)
        {
            SetResolutionPrefix(ref width, ref height);
            if (!_on) return;
            var want = _wantBorderless ? FullScreenMode.FullScreenWindow : FullScreenMode.ExclusiveFullScreen;
            if (fullscreenMode != want)
            {
                if (_chatty && _intercepted <= 20 && _log != null) _log.Msg("  ...and mode " + fullscreenMode + " -> " + want);
                fullscreenMode = want;
            }
        }

        public static void PrefixBool(ref int width, ref int height, ref bool fullscreen)
        {
            SetResolutionPrefix(ref width, ref height);
            if (!_on || fullscreen) return;
            if (_chatty && _intercepted <= 20 && _log != null) _log.Msg("  ...and fullscreen false -> true");
            fullscreen = true;
        }

        public static void PrefixSetFullScreen(ref bool value)
        {
            if (!_on || value) return;
            _modeBlocked++;
            if (_chatty && _modeBlocked <= 20 && _log != null) _log.Msg("blocked Screen.fullScreen = false");
            value = true;
        }

        public static void PrefixSetFullScreenMode(ref FullScreenMode value)
        {
            if (!_on) return;
            var want = _wantBorderless ? FullScreenMode.FullScreenWindow : FullScreenMode.ExclusiveFullScreen;
            if (value == want) return;
            _modeBlocked++;
            if (_chatty && _modeBlocked <= 20 && _log != null) _log.Msg("blocked Screen.fullScreenMode = " + value + " -> " + want);
            value = want;
        }

        public override void OnSceneWasLoaded(int buildIndex, string sceneName)
        {
            if (!_enabled.Value) return;
            _sweepUntil = Time.realtimeSinceStartup + 8f;
            _nextSweep = 0f;
            _dumped = false;
            _hoverDumped = false;
            _probes = 0;
            _nextUiCheck = 0f;
            ApplyResolution();
            try { ApplyVisualExtras(); } catch (Exception e) { LoggerInstance.Warning("visual extras failed: " + e.Message); }
        }

        // ---- hover icons (AYCE 3.13.0: canvas stretch for shape, root shift for placement) ----

        private static readonly List<Canvas> _hoverCanvases = new List<Canvas>();
        private static bool _hoverOn = true;
        private static bool _hoverHooked, _hoverDumped;
        private static int _hoverFixes, _placed, _probes;
        private static float _nextProbe;

        private static Type _ctlType;
        private static FieldInfo _fFollowTransform, _fFollowOffset;
        private static MethodInfo _mGetScreenPos;

        private void ResolveGameMembers()
        {
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            _ctlType = AccessTools.TypeByName("HoverIconUIController");
            if (_ctlType != null)
            {
                _fFollowTransform = _ctlType.GetField("m_followTransform", all);
                _fFollowOffset = _ctlType.GetField("m_followOffset", all);
                _mGetScreenPos = _ctlType.GetMethod("GetScreenPos", all, null, Type.EmptyTypes, null);
            }
            LoggerInstance.Msg(string.Format("HoverIconUIController {0}, m_followTransform {1}, m_followOffset {2}, GetScreenPos {3}",
                _ctlType != null, _fFollowTransform != null, _fFollowOffset != null, _mGetScreenPos != null));
            ResolveLetterbox();
            LoggerInstance.Msg(string.Format("FixedAspectRatioLetterbox {0}, bar fields {1}", _lbType != null, _lbBars != null ? _lbBars.Length : 0));
        }

        private static void FindHoverCanvases()
        {
            _hoverCanvases.Clear();
            var found = UnityEngine.Object.FindObjectsOfType<Canvas>();
            if (found == null) return;
            foreach (var c in found)
                if (c != null && c.name == "HoverIconCanvas") _hoverCanvases.Add(c);
        }

        private void HookWillRender()
        {
            try
            {
                Canvas.willRenderCanvases += FixHoverIcons;
                _hoverHooked = true;
                LoggerInstance.Msg("hover-icon fix runs in Canvas.willRenderCanvases");
            }
            catch (Exception e)
            {
                LoggerInstance.Warning("willRenderCanvases unavailable (" + e.Message + "); hover-icon fix runs in OnLateUpdate");
            }
        }

        public override void OnLateUpdate()
        {
            if (!_hoverHooked) FixHoverIcons();
            HideLetterbox();
        }

        // ---- 1.2.0: the game's FixedAspectRatioLetterbox draws black bars (m_left/m_right/m_top/m_bottom)
        // around a 16:9 box on top of the widened picture. Hide them every frame; no game-method hooks. ----

        private static bool _letterboxOn = true;
        private static Type _lbType;
        private static FieldInfo[] _lbBars;
        private static UnityEngine.Object[] _letterboxes = new UnityEngine.Object[0];
        private static int _barsHidden;

        private static void ResolveLetterbox()
        {
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            _lbType = AccessTools.TypeByName("FixedAspectRatioLetterbox");
            if (_lbType == null) return;
            _lbBars = new[] { "m_left", "m_right", "m_top", "m_bottom" }
                .Select(n => _lbType.GetField(n, all)).Where(f => f != null).ToArray();
        }

        private static void FindLetterboxes()
        {
            if (_lbType == null) return;
            _letterboxes = UnityEngine.Object.FindObjectsOfType(_lbType) ?? new UnityEngine.Object[0];
        }

        private static GameObject BarObject(object v)
        {
            var go = v as GameObject;
            if (go != null) return go;
            var co = v as Component;
            return co != null ? co.gameObject : null;
        }

        private static void HideLetterbox()
        {
            if (!_on || !_letterboxOn || _lbBars == null) return;
            try
            {
                foreach (var lb in _letterboxes)
                {
                    if (lb == null) continue;
                    foreach (var f in _lbBars)
                    {
                        var go = BarObject(f.GetValue(lb));
                        if (go == null || !go.activeSelf) continue;
                        go.SetActive(false);
                        _barsHidden++;
                        if (_chatty && _barsHidden <= 12 && _log != null)
                            _log.Msg("letterbox bar '" + go.name + "' (" + f.Name + ", " + f.FieldType.Name + ") hidden");
                    }
                }
            }
            catch (Exception e)
            {
                _letterboxOn = false;
                if (_log != null) _log.Warning("letterbox hide disabled: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static void FixHoverIcons()
        {
            if (!_on || !_hoverOn || _hoverCanvases.Count == 0) return;
            try
            {
                foreach (var c in _hoverCanvases)
                {
                    if (c == null) continue;
                    var rts = c.GetComponentsInChildren<RectTransform>(false);
                    if (rts == null) continue;
                    if (!_hoverDumped && rts.Length > 3) { _hoverDumped = true; DumpHover(rts); }
                    var crt = c.GetComponent<RectTransform>();
                    if (crt == null) continue;
                    var box = crt.rect;
                    if (box.width < 1f || box.height < 1f) continue;
                    float k = ((float)Screen.width / Mathf.Max(1, Screen.height)) / (box.width / box.height);
                    if (k < 1.02f) continue;
                    var cs = crt.localScale;
                    if (!_stretchHover)
                    {
                        // Keep the canvas uniform (normal text), move each icon over its object instead.
                        if (Mathf.Abs(cs.x - cs.y) >= 0.001f) crt.localScale = new Vector3(cs.y, cs.y, cs.z);
                        if (c.renderMode != RenderMode.ScreenSpaceOverlay) continue;
                        ProbeIcons(c);
                        CentreIcons(c);
                        continue;
                    }
                    if (Mathf.Abs(cs.x - k * cs.y) >= 0.001f)
                    {
                        crt.localScale = new Vector3(k * cs.y, cs.y, cs.z);
                        _hoverFixes++;
                        if (_chatty && _hoverFixes <= 5 && _log != null)
                            _log.Msg(string.Format("HoverIconCanvas {0:F1}x{1:F1} pivot {2} stretched x{3:F3}, localScale {4} -> {5}",
                                box.width, box.height, crt.pivot, k, cs, crt.localScale));
                    }
                    ProbeIcons(c);
                    AlignIcons(c);
                }
            }
            catch (Exception e)
            {
                _hoverOn = false;
                if (_log != null) _log.Warning("hover-icon fix disabled: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static Component[] Controllers(Canvas c)
        {
            if (_ctlType == null) return new Component[0];
            return c.GetComponentsInChildren(_ctlType, false);
        }

        private static bool FollowPoint(Component ctl, out Transform ft, out Vector3 wp)
        {
            ft = null;
            wp = Vector3.zero;
            if (_fFollowTransform == null) return false;
            ft = _fFollowTransform.GetValue(ctl) as Transform;
            if (ft == null) return false;
            var off = _fFollowOffset != null ? _fFollowOffset.GetValue(ctl) : null;
            wp = ft.position + (off is Vector3 ? (Vector3)off : Vector3.zero);
            return true;
        }

        // The game places each icon at k * object x from the left edge, k = (16/9) / screen aspect;
        // the root gets the missing (1 - k) share, absolute, never accumulated.
        private static void AlignIcons(Canvas c)
        {
            var cam = Camera.main;
            if (cam == null) return;
            float k = (16f / 9f) / ((float)Screen.width / Mathf.Max(1, Screen.height));
            if (k > 0.98f) return;
            foreach (var ctl in Controllers(c))
            {
                if (ctl == null) continue;
                Transform ft; Vector3 wp;
                if (!FollowPoint(ctl, out ft, out wp)) continue;
                var sp = cam.WorldToScreenPoint(wp);
                if (sp.z <= 0f) continue;
                var t = ctl.transform;
                float want = (1f - k) * sp.x;
                float dx = want - t.position.x;
                if (Mathf.Abs(dx) < 0.5f) continue;
                t.position = new Vector3(want, t.position.y, t.position.z);
                _placed++;
                if (_chatty && _placed <= 8 && _log != null)
                    _log.Msg(string.Format("align '{0}' on '{1}': object x {2:F0}, root x {3:F0} -> {4:F0} (k {5:F3})",
                        t.name, ft.name, sp.x, t.position.x - dx, want, k));
            }
        }

        // 1.4.0: unstretched canvas. The game maps the object into the 16:9 box, so the icon lands off its object.
        // Measure where the icon's visible parts are drawn and shift the root by the difference (absolute, no drift).
        private static readonly List<CanvasRenderer> _renderers = new List<CanvasRenderer>();
        private static readonly Vector3[] _corners = new Vector3[4];

        private static bool VisualCentre(Component ctl, out float centre)
        {
            centre = 0f;
            float min = float.MaxValue, max = float.MinValue;
            ctl.GetComponentsInChildren<CanvasRenderer>(false, _renderers);
            float limit = Screen.width * 0.5f;
            foreach (var r in _renderers)
            {
                if (r == null || r.cull) continue;
                var rt = r.transform as RectTransform;
                if (rt == null) continue;
                rt.GetWorldCorners(_corners);
                float w = _corners[2].x - _corners[0].x;
                if (w < 0.5f || w > limit) continue;
                if (_corners[0].x < min) min = _corners[0].x;
                if (_corners[2].x > max) max = _corners[2].x;
            }
            if (min > max) return false;
            centre = (min + max) * 0.5f;
            return true;
        }

        private static void CentreIcons(Canvas c)
        {
            var cam = Camera.main;
            if (cam == null) return;
            foreach (var ctl in Controllers(c))
            {
                if (ctl == null) continue;
                Transform ft; Vector3 wp;
                if (!FollowPoint(ctl, out ft, out wp)) continue;
                var sp = cam.WorldToScreenPoint(wp);
                if (sp.z <= 0f) continue;
                float centre;
                if (!VisualCentre(ctl, out centre)) continue;
                float dx = sp.x - centre;
                if (Mathf.Abs(dx) < 0.5f) continue;
                var t = ctl.transform;
                t.position = new Vector3(t.position.x + dx, t.position.y, t.position.z);
                _placed++;
                if (_chatty && _placed <= 8 && _log != null)
                    _log.Msg(string.Format("centre '{0}' on '{1}': object x {2:F0}, drawn x {3:F0}, root moved {4:F0}",
                        t.name, ft.name, sp.x, centre, dx));
            }
        }

        // ---- 1.4.0: skip the startup idents (Team17 / Ghost Town). The game's IdentScreenFlow plays them through
        // an Animator; run that Animator fast so its own events load the next scene. No game-method hooks. ----

        private static bool _skipIntro = true;
        private static bool _stretchHover;
        private static Type _identType;
        private static FieldInfo _fIdentAnimator;
        private bool _introDone, _introSeen;

        private void SkipIntro()
        {
            if (_introDone || !_skipIntro || !_on) return;
            if (Time.realtimeSinceStartup > 90f) { _introDone = true; return; }
            if (_identType == null)
            {
                _identType = AccessTools.TypeByName("IdentScreenFlow");
                if (_identType == null) { _introDone = true; LoggerInstance.Warning("IdentScreenFlow not found; intro not skipped"); return; }
                _fIdentAnimator = _identType.GetField("m_animator", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            }
            var flow = UnityEngine.Object.FindObjectOfType(_identType) as Component;
            if (flow == null) { if (_introSeen) _introDone = true; return; }
            _introSeen = true;
            var anim = (_fIdentAnimator != null ? _fIdentAnimator.GetValue(flow) as Animator : null) ?? flow.GetComponentInChildren<Animator>();
            if (anim == null) return;
            if (anim.speed < 20f)
            {
                anim.speed = 20f;
                LoggerInstance.Msg("intro idents sped up 20x ('" + anim.name + "')");
            }
        }

        // Measurement only: every 2 s, up to 8 times per scene, log what the game asks for and where icons are drawn.
        private static void ProbeIcons(Canvas c)
        {
            float now = Time.realtimeSinceStartup;
            if (!_chatty || _probes >= 8 || now < _nextProbe || _log == null) return;
            var ctls = Controllers(c);
            if (ctls.Length == 0) return;
            _nextProbe = now + 2f;
            _probes++;
            var crt = c.GetComponent<RectTransform>();
            var corners = new Vector3[4];
            crt.GetWorldCorners(corners);
            _log.Msg(string.Format("--- ICON PROBE {0}: canvas '{1}' rect {2} scale {3} corners x {4:F0}..{5:F0}, screen {6}x{7}",
                _probes, c.name, crt.rect, crt.localScale, corners[0].x, corners[2].x, Screen.width, Screen.height));
            int n = 0;
            foreach (var ctl in ctls)
            {
                if (ctl == null) continue;
                if (++n > 8) break;
                try
                {
                    var rt = ctl.GetComponent<RectTransform>();
                    var wc = new Vector3[4];
                    rt.GetWorldCorners(wc);
                    string gsp;
                    try { gsp = _mGetScreenPos != null ? Convert.ToString(_mGetScreenPos.Invoke(ctl, null)) : "-"; }
                    catch (Exception e) { gsp = e.GetType().Name; }
                    Transform ft; Vector3 wp;
                    bool has = FollowPoint(ctl, out ft, out wp);
                    var cam = Camera.main;
                    float vc;
                    _log.Msg(string.Format("  icon {0} '{1}' on '{2}': GetScreenPos {3}, root x {4:F0}, visible centre x {5}, object x {6}",
                        n, ctl.name, has ? ft.name : "-", gsp, (wc[0].x + wc[2].x) / 2f,
                        VisualCentre(ctl, out vc) ? vc.ToString("F0") : "-",
                        has && cam != null ? cam.WorldToScreenPoint(wp).x.ToString("F0") : "-"));
                }
                catch (Exception e) { _log.Warning("  icon " + n + " probe failed: " + e.GetType().Name + ": " + e.Message); }
            }
        }

        private static void DumpHover(RectTransform[] rts)
        {
            if (_log == null) return;
            _log.Msg(string.Format("--- HOVER ICON DUMP ({0} transforms, screen {1}x{2})", rts.Length, Screen.width, Screen.height));
            int n = 0;
            foreach (var rt in rts)
            {
                if (rt == null) continue;
                if (++n > 40) break;
                string comps = "";
                try { foreach (var co in rt.GetComponents<Component>()) if (co != null) comps += co.GetType().Name + " "; } catch { }
                _log.Msg(string.Format("  '{0}' <- '{1}' size {2:F1}x{3:F1} local {4} lossy {5} [{6}]",
                    rt.name, rt.parent != null ? rt.parent.name : "-", rt.rect.width, rt.rect.height, rt.localScale, rt.lossyScale, comps.Trim()));
            }
        }

        private void DumpCanvases()
        {
            var canvases = UnityEngine.Object.FindObjectsOfType<Canvas>();
            if (canvases == null || canvases.Length == 0) return;
            LoggerInstance.Msg("--- CANVAS DUMP (" + canvases.Length + " canvases)");
            foreach (var c in canvases)
            {
                if (c == null) continue;
                string cam = c.worldCamera != null
                    ? string.Format("{0} rect={1} aspect={2:F3}", c.worldCamera.name, c.worldCamera.rect, c.worldCamera.aspect) : "<none>";
                var rt = c.GetComponent<RectTransform>();
                string scale = rt != null ? string.Format(" rect={0}x{1} scale={2}", rt.rect.width, rt.rect.height, rt.localScale) : "";
                LoggerInstance.Msg(string.Format("  '{0}' mode={1} sortOrder={2} camera={3}{4}", c.name, c.renderMode, c.sortingOrder, cam, scale));
            }
        }

        // ---- per-frame guard and camera sweep ----

        public override void OnUpdate()
        {
            if (!_enabled.Value) return;
            var now = Time.realtimeSinceStartup;
            try { SkipIntro(); }
            catch (Exception e) { _introDone = true; LoggerInstance.Warning("intro skip failed: " + e.GetType().Name + ": " + e.Message); }

            if (now >= _nextGuard)
            {
                _nextGuard = now + 1f;
                int cw, ch;
                if (TryGetRealSize(out cw, out ch) && (cw != _targetW || ch != _targetH))
                {
                    if (_chatty) LoggerInstance.Msg("guard: real window " + cw + "x" + ch + " -> correcting");
                    ApplyResolution();
                }
            }

            if (now >= _nextUiCheck)
            {
                _nextUiCheck = now + 1f;
                try { FindLetterboxes(); }
                catch (Exception e) { LoggerInstance.Warning("letterbox lookup failed: " + e.Message); }
                try { FindHoverCanvases(); }
                catch (Exception e) { LoggerInstance.Warning("hover canvas lookup failed: " + e.Message); }
            }

            // 4 Hz for 8 s after a scene load, then 1 Hz for good (backstop for the setter patches).
            if (now < _nextSweep) return;
            _nextSweep = now + (now > _sweepUntil ? 1f : 0.25f);

            if (!_dumped)
            {
                _dumped = true;
                try { DumpCanvases(); } catch (Exception e) { LoggerInstance.Warning("canvas dump failed: " + e.Message); }
            }
            try { FixCameras(); }
            catch (Exception e) { LoggerInstance.Warning("camera sweep failed: " + e.Message); }
        }

        private void ApplyResolution()
        {
            Screen.SetResolution(_targetW, _targetH, _borderless.Value ? FullScreenMode.FullScreenWindow : FullScreenMode.ExclusiveFullScreen);
        }

        // A camera that renders only the UI layer (5) is the HUD camera; mask 0 = screen fillers, still widened.
        private static bool IsHudCamera(Camera cam)
        {
            int mask = cam.cullingMask;
            return mask != 0 && (mask & ~(1 << 5)) == 0;
        }

        private void FixCameras()
        {
            if (!_forceCameraRect.Value) return;
            var cams = Camera.allCameras;
            if (cams == null) return;
            foreach (var cam in cams)
            {
                if (cam == null) continue;
                if (_skipHudCamera && IsHudCamera(cam))
                {
                    if (_chatty && !_loggedHudSkip)
                    {
                        _loggedHudSkip = true;
                        LoggerInstance.Msg(string.Format("HUD camera '{0}' (mask 0x{1:x}, rect {2}) left as the game set it", cam.name, cam.cullingMask, cam.rect));
                    }
                    continue;
                }
                var r = cam.rect;
                if (Mathf.Abs(r.x) > 0.0001f || Mathf.Abs(r.y) > 0.0001f || Mathf.Abs(r.width - 1f) > 0.0001f || Mathf.Abs(r.height - 1f) > 0.0001f)
                {
                    cam.rect = new Rect(0f, 0f, 1f, 1f);
                    if (_chatty) LoggerInstance.Msg("camera '" + cam.name + "' rect -> full");
                }
                if (_resetAspectOn)
                {
                    float screenAspect = (float)Screen.width / Mathf.Max(1, Screen.height);
                    if (Mathf.Abs(cam.aspect - screenAspect) > 0.01f)
                    {
                        float was = cam.aspect;
                        cam.ResetAspect();
                        if (_chatty) LoggerInstance.Msg(string.Format("camera '{0}' aspect {1:F3} (was pinned) -> screen {2:F3}", cam.name, was, screenAspect));
                    }
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT r);

        // Screen.width reports the last REQUESTED size, so the guard measures the real window.
        private static bool TryGetRealSize(out int width, out int height)
        {
            width = height = 0;
            var hwnd = GetActiveWindow();
            if (hwnd == IntPtr.Zero) return false;
            RECT r;
            if (!GetClientRect(hwnd, out r)) return false;
            width = r.Right - r.Left;
            height = r.Bottom - r.Top;
            return width > 100 && height > 100;
        }

        public override void OnApplicationQuit()
        {
            LoggerInstance.Msg(string.Format("SetResolution intercepted: {0}, mode changes blocked: {1}, hover canvas stretches: {2}, icon alignments: {3}, camera rect rewrites: {4}, aspect rewrites: {5}, letterbox bars hidden: {6}",
                _intercepted, _modeBlocked, _hoverFixes, _placed, _rectRewrites, _aspectRewrites, _barsHidden));
        }
    }
}
