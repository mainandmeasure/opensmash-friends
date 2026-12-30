// SPDX-License-Identifier: GPL-3.0-or-later
// Native 4K/full-DPI GPU-accelerated Lumina Play startup intro (HTML5 Canvas + crisp SVG vectors synced to the
// 13.4s power-up audio track), playing fullscreen in the foreground, handing off seamlessly to the spinning
// Games play icon, and smoothly shrinking down to the launcher's windowed size.
#nullable enable
using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
#if WEBVIEW || FRIENDS_HAS_StartPlayCore
using Microsoft.Web.WebView2.Core;
#endif

namespace OpenSmash.Launcher
{
    sealed partial class FriendsPage
    {
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        static void LogIntro(string msg)
        {
            try { File.AppendAllText(Path.Combine(CatalogFolder, "intro_debug.log"), $"{DateTime.Now:HH:mm:ss.fff} {msg}\r\n"); } catch { }
        }

        static void ForceForeground(Form form)
        {
            if (form.IsDisposed || !form.IsHandleCreated) return;
            try
            {
                ShowWindow(form.Handle, 9); // SW_RESTORE
                IntPtr fg = GetForegroundWindow();
                uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
                uint myThread = GetCurrentThreadId();
                bool attached = fgThread != 0 && fgThread != myThread && AttachThreadInput(myThread, fgThread, true);
                try
                {
                    BringWindowToTop(form.Handle);
                    SetForegroundWindow(form.Handle);
                    form.Activate();
                }
                finally
                {
                    if (attached) AttachThreadInput(myThread, fgThread, false);
                }
            }
            catch { }
        }

        static bool _sessionIntroPlayed;
        bool _videoIntroLaunched;
        bool _videoIntroActive;
        bool _videoIntroFallback;
        bool _introCurtainActive;
        bool _introExpandedWindow;
        bool _shrinkingIntro;
        double _introStartedAt;
        Bitmap? _shrinkSnap;
        Rectangle _introReturnBounds;
        FormWindowState _introReturnState;
        System.Windows.Forms.Timer? _shrinkTimer;
        System.Windows.Forms.Timer? _introWatchdog;
        double _playSpinOriginSec;
        float _playSpinStartDeg = 108f;

        /// <summary>Continuous clockwise rotation angle for the Games play emblem (~46 deg/sec = 7.826s per rev).</summary>
        float PlayEmblemAngleDeg()
        {
            if (Still || _link.View.Playing) return 0f;
            double elapsed = Math.Max(0, _clock.Elapsed.TotalSeconds - _playSpinOriginSec);
            return (_playSpinStartDeg + (float)(elapsed * 46.0)) % 360f;
        }

        internal static string FindMediaAsset(string root, string fileName)
        {
            string baseDir = AppContext.BaseDirectory;
            string[] candidates =
            {
                Path.Combine(baseDir, "Assets", fileName),
                Path.Combine(baseDir, fileName),
                string.IsNullOrEmpty(root) ? "" : Path.Combine(root, "friends_addon", "ui", "Assets", fileName),
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "ui", "Assets", fileName)),
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "ui", "Assets", fileName)),
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "ui", "Assets", fileName)),
            };
            foreach (string path in candidates)
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path)) return path;
            }
            return "";
        }

#if WEBVIEW || FRIENDS_HAS_StartPlayCore
        CoreWebView2Controller? _introView;
        Task<CoreWebView2Environment>? _introEnv;

        void UpdateIntroBounds()
        {
            if (_introView == null || _h.Window.IsDisposed) return;
            try { _introView.Bounds = _h.Window.ClientRectangle; }
            catch (Exception) { }
        }

        internal bool WillPlayStartupIntro()
        {
            if (_introDone || _sessionIntroPlayed || Still || _link.View.Playing) return false;
            bool quietEnv = Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_QUIET") == "1" ||
                            Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_STILL") == "1" ||
                            Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_NO_INTRO") == "1";
            return !quietEnv && !_videoIntroFallback;
        }

        void EnsureWindowVisible()
        {
            if (!_disposed && !_h.Window.IsDisposed && _h.Window.Opacity < 0.99)
                _h.Window.Opacity = 1.0;
        }

        void MaybeStartVideoIntro()
        {
            if (_introDone || _videoIntroLaunched || _disposed || !_h.Window.Visible || !_h.Window.IsHandleCreated) return;
            bool quietEnv = Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_QUIET") == "1" ||
                            Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_STILL") == "1" ||
                            Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_NO_INTRO") == "1";
            if (_sessionIntroPlayed || Still || quietEnv || _link.View.Playing)
            {
                _introDone = true;
                _sessionIntroPlayed = true;
                _introCurtainActive = false;
                EnsureWindowVisible();
                _playSpinStartDeg = 0f;
                _playSpinOriginSec = _clock.Elapsed.TotalSeconds;
                StartBgmAfterIntro();
                return;
            }
            _videoIntroLaunched = true;
            _videoIntroActive = true;
            _introCurtainActive = false;
            _introStartedAt = _clock.Elapsed.TotalSeconds;
            // Safety fallback: never let the window remain invisible >1.5s if WebView2 takes long
            _ = Task.Delay(1500).ContinueWith(_ =>
            {
                try { if (!_disposed && !_h.Window.IsDisposed) _h.Window.BeginInvoke(new Action(EnsureWindowVisible)); } catch { }
            });
            // Launch cleanly in normal windowed mode in the foreground (smooth rubber-band fullscreen is available on demand)
            ForceForeground(_h.Window);
            // Pre-open BGM silently right now so music starts with 0ms delay the instant the intro ends!
            _bgm.Preload(_h.Root);
            StartIntroWatchdog();
            string audioPath = FindMediaAsset(_h.Root, "lumina_intro_audio.m4a");
            string bgPath = FindMediaAsset(_h.Root, "lumina_intro_bg.mp4");
            _ = LaunchNative4KIntroAsync(audioPath, bgPath);
        }

        /// <summary>Smooth elastic rubber-band transition between windowed and fullscreen bounds using a single snapshot blit.</summary>
        void AnimateWindowBounds(Rectangle targetBounds, Action? onDone = null)
        {
            var form = _h.Window;
            if (_disposed || form.IsDisposed) { onDone?.Invoke(); return; }
            var from = form.Bounds;
            if (Still || from == targetBounds)
            {
                SetWindowPos(form.Handle, IntPtr.Zero, targetBounds.X, targetBounds.Y, targetBounds.Width, targetBounds.Height, 0x0014);
                form.Bounds = targetBounds;
                onDone?.Invoke();
                _h.Redraw();
                return;
            }
            _shrinkTimer?.Stop();
            _shrinkTimer?.Dispose();
            _shrinkSnap?.Dispose();
            _shrinkSnap = null;
            try
            {
                int sw0 = Math.Min(form.ClientSize.Width, 1600), sh0 = Math.Min(form.ClientSize.Height, 900);
                if (sw0 > 64 && sh0 > 64)
                {
                    var snap = new Bitmap(sw0, sh0, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using (var sg = Graphics.FromImage(snap)) Paint(sg, sw0, sh0);
                    _shrinkSnap = snap;
                }
            }
            catch { _shrinkSnap?.Dispose(); _shrinkSnap = null; }

            _shrinkingIntro = true;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            const double durationMs = 420.0;
            var timer = new System.Windows.Forms.Timer { Interval = 16 };
            _shrinkTimer = timer;
            timer.Tick += (_, _) =>
            {
                if (_disposed || form.IsDisposed)
                {
                    _shrinkingIntro = false;
                    _shrinkSnap?.Dispose(); _shrinkSnap = null;
                    timer.Stop(); timer.Dispose();
                    return;
                }
                double p = Math.Clamp(sw.Elapsed.TotalMilliseconds / durationMs, 0.0, 1.0);
                // Elastic rubber-band ease-out (back-out curve with gentle overshoot)
                const double c1 = 1.35;
                double c3 = c1 + 1.0;
                double ease = 1.0 + c3 * Math.Pow(p - 1.0, 3.0) + c1 * Math.Pow(p - 1.0, 2.0);
                if (p >= 1.0) ease = 1.0;
                int x = (int)Math.Round(from.X + (targetBounds.X - from.X) * ease);
                int y = (int)Math.Round(from.Y + (targetBounds.Y - from.Y) * ease);
                int w = Math.Max(480, (int)Math.Round(from.Width + (targetBounds.Width - from.Width) * ease));
                int h = Math.Max(270, (int)Math.Round(from.Height + (targetBounds.Height - from.Height) * ease));
                SetWindowPos(form.Handle, IntPtr.Zero, x, y, w, h, 0x0014);
                if (p >= 1.0)
                {
                    _shrinkingIntro = false;
                    _shrinkSnap?.Dispose(); _shrinkSnap = null;
                    timer.Stop(); timer.Dispose();
                    if (_shrinkTimer == timer) _shrinkTimer = null;
                    SetWindowPos(form.Handle, IntPtr.Zero, targetBounds.X, targetBounds.Y, targetBounds.Width, targetBounds.Height, 0x0014);
                    form.Bounds = targetBounds;
                    onDone?.Invoke();
                    _h.Redraw();
                }
            };
            timer.Start();
        }

        void StartIntroWatchdog()
        {
            _introWatchdog?.Stop();
            _introWatchdog?.Dispose();
            var wd = new System.Windows.Forms.Timer { Interval = 15200 };
            _introWatchdog = wd;
            wd.Tick += (_, _) =>
            {
                wd.Stop();
                wd.Dispose();
                if (_introWatchdog == wd) _introWatchdog = null;
                if (!_introDone && !_disposed) FinishVideoIntro(skipped: false, naturalEnd: true);
            };
            wd.Start();
        }

        void ExpandForIntro()
        {
            var form = _h.Window;
            if (form.IsDisposed || _introExpandedWindow || _h.HeaderPx > 0) return;
            _introReturnState = form.WindowState;
            var normalBounds = form.WindowState == FormWindowState.Normal ? form.Bounds : form.RestoreBounds;
            var screen = Screen.FromControl(form);
            // Always return to a clean windowed size (16:9) if the saved bounds were fullscreen/oversized
            if (normalBounds.Width < 640 || normalBounds.Height < 360 ||
                normalBounds.Width >= screen.Bounds.Width - 40 || normalBounds.Height >= screen.Bounds.Height - 40)
            {
                int w = Math.Min(1280, (int)(screen.WorkingArea.Width * 0.65));
                int h = (int)Math.Round(w * 9.0 / 16.0);
                normalBounds = new Rectangle(
                    screen.WorkingArea.Left + (screen.WorkingArea.Width - w) / 2,
                    screen.WorkingArea.Top + (screen.WorkingArea.Height - h) / 2,
                    w, h);
                _introReturnState = FormWindowState.Normal;
            }
            _introReturnBounds = normalBounds;
            _introExpandedWindow = true;
            LogIntro($"Expand from={normalBounds} to={screen.Bounds} state={_introReturnState}");
            form.WindowState = FormWindowState.Normal;
            form.Bounds = screen.Bounds;
            form.TopMost = true;
            ForceForeground(form);
        }

        void AnimateShrinkFromIntro()
        {
            LogIntro($"AnimateShrinkFromIntro called expanded={_introExpandedWindow} disposed={_disposed}");
            if (!_introExpandedWindow || _disposed || _h.Window.IsDisposed) return;
            _introExpandedWindow = false;
            var form = _h.Window;
            var from = form.Bounds;
            var to = _introReturnBounds;
            LogIntro($"Shrinking from={from} to={to} Still={Still}");
            if (Still || from == to)
            {
                SetWindowPos(form.Handle, IntPtr.Zero, to.X, to.Y, to.Width, to.Height, 0x0014);
                form.Bounds = to;
                if (_introReturnState == FormWindowState.Maximized) form.WindowState = FormWindowState.Maximized;
                form.TopMost = false;
                ForceForeground(form);
                _h.Redraw();
                return;
            }

            _shrinkTimer?.Stop();
            _shrinkTimer?.Dispose();
            // Capture a single snapshot of the Home screen so every shrink frame blits in <2ms (silky 60fps, zero 4K GDI+ lag!)
            _shrinkSnap?.Dispose();
            _shrinkSnap = null;
            try
            {
                int sw0 = Math.Min(form.ClientSize.Width, 1920), sh0 = Math.Min(form.ClientSize.Height, 1080);
                if (sw0 > 64 && sh0 > 64)
                {
                    var snap = new Bitmap(sw0, sh0, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using (var sg = Graphics.FromImage(snap)) Paint(sg, sw0, sh0);
                    _shrinkSnap = snap;
                }
            }
            catch { _shrinkSnap?.Dispose(); _shrinkSnap = null; }
            _shrinkingIntro = true;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            const double durationMs = 460.0;
            var timer = new System.Windows.Forms.Timer { Interval = 16 };
            _shrinkTimer = timer;
            timer.Tick += (_, _) =>
            {
                if (_disposed || form.IsDisposed)
                {
                    _shrinkingIntro = false;
                    _shrinkSnap?.Dispose(); _shrinkSnap = null;
                    timer.Stop();
                    timer.Dispose();
                    return;
                }
                double p = Math.Clamp(sw.Elapsed.TotalMilliseconds / durationMs, 0.0, 1.0);
                double ease = 1.0 - Math.Pow(1.0 - p, 3.0);
                int x = (int)Math.Round(from.X + (to.X - from.X) * ease);
                int y = (int)Math.Round(from.Y + (to.Y - from.Y) * ease);
                int w = (int)Math.Round(from.Width + (to.Width - from.Width) * ease);
                int h = (int)Math.Round(from.Height + (to.Height - from.Height) * ease);
                SetWindowPos(form.Handle, IntPtr.Zero, x, y, w, h, 0x0014);
                if (p >= 1.0)
                {
                    _shrinkingIntro = false;
                    _shrinkSnap?.Dispose(); _shrinkSnap = null;
                    timer.Stop();
                    timer.Dispose();
                    if (_shrinkTimer == timer) _shrinkTimer = null;
                    SetWindowPos(form.Handle, IntPtr.Zero, to.X, to.Y, to.Width, to.Height, 0x0014);
                    form.Bounds = to;
                    if (_introReturnState == FormWindowState.Maximized) form.WindowState = FormWindowState.Maximized;
                    form.TopMost = false;
                    ForceForeground(form);
                    _h.Redraw();
                    LogIntro($"Shrink done in {sw.ElapsedMilliseconds}ms final={form.Bounds}");
                }
            };
            timer.Start();
        }

        async Task LaunchNative4KIntroAsync(string audioPath, string bgVideoPath)
        {
            try
            {
                _introEnv ??= CoreWebView2Environment.CreateAsync(
                    null,
                    Path.Combine(CatalogFolder, "IntroWeb"),
                    new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required"));
                var env = await _introEnv;
                if (_disposed || _introDone || _h.Window.IsDisposed) return;

                var controller = await env.CreateCoreWebView2ControllerAsync(_h.Window.Handle);
                if (_disposed || _introDone || _h.Window.IsDisposed)
                {
                    controller.Close();
                    return;
                }
                _introView = controller;
                // Transparent WebView2 surface so the cosmic backdrop dissolves directly onto the settled live Home screen underneath!
                controller.DefaultBackgroundColor = Color.Transparent;
                controller.Bounds = _h.Window.ClientRectangle;
                PreSettleHomeForIntro();
                _h.Redraw();
                var web = controller.CoreWebView2;
                web.Settings.AreDefaultContextMenusEnabled = false;
                web.Settings.AreDevToolsEnabled = false;
                web.Settings.IsStatusBarEnabled = false;
                web.Settings.IsZoomControlEnabled = false;

                string audioSrc = "", bgSrc = "";
                string? assetDir = !string.IsNullOrEmpty(audioPath) ? Path.GetDirectoryName(audioPath) : Path.GetDirectoryName(bgVideoPath);
                if (!string.IsNullOrEmpty(assetDir))
                {
                    web.SetVirtualHostNameToFolderMapping("lumina-intro.local", assetDir, CoreWebView2HostResourceAccessKind.Allow);
                    if (!string.IsNullOrEmpty(audioPath)) audioSrc = "https://lumina-intro.local/" + Uri.EscapeDataString(Path.GetFileName(audioPath));
                    if (!string.IsNullOrEmpty(bgVideoPath)) bgSrc = "https://lumina-intro.local/" + Uri.EscapeDataString(Path.GetFileName(bgVideoPath));
                }

                web.WebMessageReceived += (_, e) =>
                {
                    if (_disposed || _introView != controller) return;
                    string msg = "";
                    try { msg = e.TryGetWebMessageAsString(); } catch { }
                    if (msg == "ready")
                    {
                        controller.IsVisible = true;
                        EnsureWindowVisible();
                        ForceForeground(_h.Window);
                        controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
                    }
                    else if (msg == "layout" && _w > 1 && _hh > 1 && _gamesBtnRadius > 0)
                    {
                        web.PostWebMessageAsJson(FormattableString.Invariant($"[{_gamesBtnCenter.X / _w},{_gamesBtnCenter.Y / _hh},{_gamesBtnRadius / _hh}]"));
                    }
                    else if (msg.StartsWith("handoff:", StringComparison.Ordinal))
                    {
                        if (float.TryParse(msg[8..], System.Globalization.CultureInfo.InvariantCulture, out float parsed))
                        {
                            _playSpinStartDeg = ((parsed % 360f) + 360f) % 360f;
                            _playSpinOriginSec = _clock.Elapsed.TotalSeconds;
                            _introPhaseSynced = true;
                            _h.Redraw();
                        }
                    }
                    else if (msg.StartsWith("ended", StringComparison.Ordinal))
                    {
                        float angle = 108f;
                        int colon = msg.IndexOf(':');
                        if (colon > 0 && float.TryParse(msg[(colon + 1)..], System.Globalization.CultureInfo.InvariantCulture, out float parsed))
                            angle = ((parsed % 360f) + 360f) % 360f;
                        FinishVideoIntro(skipped: false, naturalEnd: true, handoffAngle: angle);
                    }
                    else if (msg == "skipped") FinishVideoIntro(skipped: true, naturalEnd: false, handoffAngle: 0f);
                };

                // Compute normalized live Games button dock coordinates (works even when invite/voice buttons shift the row!)
                float normDockX = (_w > 1 && _gamesBtnCenter.X > 1) ? (_gamesBtnCenter.X / _w) : -1f;
                float normDockY = (_hh > 1 && _gamesBtnCenter.Y > 1) ? (_gamesBtnCenter.Y / _hh) : -1f;
                float normDockR = (_u > 0.01f && _gamesBtnRadius > 1) ? (_gamesBtnRadius / _u) : 33f;

                string html = """
<!doctype html>
<html>
<head>
<meta charset="utf-8"/>
<style>
  html,body{margin:0;padding:0;width:100%;height:100%;overflow:hidden;background:transparent;user-select:none;cursor:pointer;}
  /**/#wrap{position:fixed;inset:0;background:transparent;opacity:1;transition:opacity 420ms ease-out;}
  /**/#wrap.fade{opacity:0;}
  /**/#backdrop{position:fixed;inset:0;background:linear-gradient(135deg,#0f1426 0%,#181432 50%,#0b152a 100%);opacity:1;pointer-events:none;}
  /**/#bgv{position:fixed;inset:0;width:100%;height:100%;object-fit:cover;opacity:.76;filter:contrast(1.06) saturate(1.12);transition:opacity 1100ms ease;pointer-events:none;}
  /**/#bgv.hide{opacity:0;}
  canvas{position:fixed;inset:0;width:100%;height:100%;display:block;}
  /**/#hint{position:fixed;right:28px;bottom:24px;padding:8px 16px;border-radius:999px;background:rgba(15,21,34,.62);color:rgba(244,248,255,.86);
        font:600 14px/1.2 "Segoe UI",system-ui,sans-serif;letter-spacing:.25px;opacity:0;transition:opacity 320ms ease;pointer-events:none;
        border:1px solid rgba(255,255,255,.16);backdrop-filter:blur(8px);}
  /**/#hint.show{opacity:1;}
</style>
</head>
<body>
  <div id="wrap">
    <div id="backdrop"></div>
    <video id="bgv" muted playsinline preload="auto"></video>
    <canvas id="c"></canvas>
    <div id="hint">Click or press Esc / Space / A to skip</div>
  </div>
  <audio id="a" preload="auto"></audio>
<script>
const wrap = document.getElementById('wrap');
const backdrop = document.getElementById('backdrop');
const bgv = document.getElementById('bgv');
const canvas = document.getElementById('c');
const ctx = canvas.getContext('2d', { alpha: true });
const hint = document.getElementById('hint');
const audio = document.getElementById('a');
const AUDIO_SRC = "__AUDIO_SRC__";
const BG_SRC = "__BG_SRC__";
const LIVE_DOCK_X = __DOCK_X__;
const LIVE_DOCK_Y = __DOCK_Y__;
const LIVE_DOCK_R = __DOCK_R__;
const DURATION = 13.0;

let done = false;
let handoffSent = false, revealSent = false, nextLayout = 10, liveDock = null;
chrome.webview.addEventListener('message', e => { liveDock = e.data; });
let lastAngle = 108;
let W = 1920, H = 1080, DPR = 1;
function resize() {
  DPR = Math.min(window.devicePixelRatio || 1, 2.5);
  W = Math.round(window.innerWidth * DPR);
  H = Math.round(window.innerHeight * DPR);
  canvas.width = W;
  canvas.height = H;
}
resize();
window.addEventListener('resize', resize);

const post = m => { try { chrome.webview.postMessage(m); } catch (_) {} };
function finish(kind) {
  if (done) return;
  done = true;
  try { audio.pause(); } catch (_) {}
  hint.classList.remove('show');
  bgv.classList.add('hide');
  wrap.classList.add('fade');
  const payload = kind === 'ended' ? ('ended:' + lastAngle.toFixed(2)) : kind;
  setTimeout(() => post(payload), kind === 'ended' ? 430 : 260);
}

setTimeout(() => { if (!done) hint.classList.add('show'); }, 1000);
window.addEventListener('pointermove', () => { if (!done) hint.classList.add('show'); }, { passive: true });
window.addEventListener('pointerdown', () => finish('skipped'));
window.addEventListener('keydown', e => {
  if (e.key === 'Escape' || e.key === 'Enter' || e.key === ' ' || e.code === 'Space') {
    e.preventDefault();
    finish('skipped');
  }
});

// Gamepad skip polling (A=0, B=1, Start=9)
let padInit = false, prevPad = new Set();
function pollPad() {
  if (done) return;
  try {
    const pads = navigator.getGamepads ? navigator.getGamepads() : [];
    for (const p of pads) {
      if (!p || !p.buttons) continue;
      for (const idx of [0, 1, 9]) {
        const down = p.buttons[idx] && p.buttons[idx].pressed;
        const k = p.index + ':' + idx;
        if (down && padInit && !prevPad.has(k)) { finish('skipped'); return; }
        if (down) prevPad.add(k); else prevPad.delete(k);
      }
    }
    padInit = true;
  } catch (_) {}
}

// Starfield & ambient energy particles (deterministic, native resolution)
const stars = Array.from({ length: 110 }, (_, i) => ({
  x: ((i * 397 + 71) % 1000) / 1000,
  y: ((i * 613 + 193) % 1000) / 1000,
  r: (i % 5 === 0 ? 2.4 : i % 3 === 0 ? 1.6 : 1.0),
  spd: 0.015 + (i % 7) * 0.006,
  phase: i * 1.37,
  cyan: i % 2 === 0
}));

// Subtle retro pixel-grid constellations drifting in the cosmic backdrop
const blocks = Array.from({ length: 28 }, (_, i) => ({
  x: ((i * 271 + 43) % 1000) / 1000,
  y: ((i * 487 + 131) % 1000) / 1000,
  sz: 12 + (i % 5) * 10,
  vy: 0.012 + (i % 4) * 0.005,
  hue: i % 3 === 0 ? 'rgba(94,219,231,' : i % 3 === 1 ? 'rgba(255,91,88,' : 'rgba(138,116,255,'
}));

function clamp(v, a, b) { return Math.max(a, Math.min(b, v)); }
function smooth(v) { v = clamp(v, 0, 1); return v * v * (3 - 2 * v); }
function easeOutCubic(v) { v = clamp(v, 0, 1); return 1 - Math.pow(1 - v, 3); }
function easeInOutCubic(v) { v = clamp(v, 0, 1); return v < 0.5 ? 4*v*v*v : 1 - Math.pow(-2*v + 2, 3)/2; }
function lerp(a, b, t) { return a + (b - a) * t; }

// Draw razor-sharp native 4K vector Lumina Play emblem centered at (cx, cy) with radius R and rotation angleDeg
function drawEmblem(cx, cy, R, angleDeg, alpha, glowStrength) {
  if (alpha <= 0.005) return;
  ctx.save();
  ctx.globalAlpha = clamp(alpha, 0, 1);
  ctx.translate(cx, cy);
  ctx.rotate(angleDeg * Math.PI / 180);

  // Soft outer energy halo
  if (glowStrength > 0) {
    const g = ctx.createRadialGradient(0, 0, R * 0.45, 0, 0, R * 1.85);
    g.addColorStop(0, `rgba(94,219,231,${0.32 * glowStrength})`);
    g.addColorStop(0.55, `rgba(255,91,88,${0.18 * glowStrength})`);
    g.addColorStop(1, 'rgba(0,0,0,0)');
    ctx.fillStyle = g;
    ctx.beginPath();
    ctx.arc(0, 0, R * 1.85, 0, Math.PI * 2);
    ctx.fill();
  }

  // Subtle thin outer accent orbit ring
  ctx.strokeStyle = 'rgba(255,91,88,0.42)';
  ctx.lineWidth = R * 0.032;
  ctx.lineCap = 'round';
  ctx.beginPath();
  ctx.arc(0, 0, R * 1.18, 0.25, Math.PI * 1.35);
  ctx.stroke();

  // Main coral open ring (matches LogoArtwork.cs: start 54 deg, sweep 292 deg)
  ctx.shadowColor = 'rgba(255,91,88,0.65)';
  ctx.shadowBlur = R * 0.28 * Math.max(0.4, glowStrength);
  ctx.strokeStyle = '#ff5b58';
  ctx.lineWidth = R * 0.21;
  ctx.lineCap = 'round';
  ctx.beginPath();
  ctx.arc(0, 0, R * 0.86, 54 * Math.PI / 180, (54 + 292) * Math.PI / 180);
  ctx.stroke();

  // Inner cyan energy arc (matches LogoArtwork.cs: start 207 deg, sweep 73 deg)
  ctx.shadowColor = 'rgba(94,219,231,0.85)';
  ctx.shadowBlur = R * 0.30 * Math.max(0.4, glowStrength);
  ctx.strokeStyle = '#5edbe7';
  ctx.lineWidth = R * 0.105;
  ctx.beginPath();
  ctx.arc(0, 0, R * 0.72, 207 * Math.PI / 180, (207 + 73) * Math.PI / 180);
  ctx.stroke();

  // Crisp ivory play triangle centered cleanly inside the ring
  ctx.shadowColor = 'rgba(255,255,255,0.55)';
  ctx.shadowBlur = R * 0.18;
  ctx.fillStyle = '#f8f8f4';
  const s = R / 130;
  ctx.beginPath();
  ctx.moveTo(-38.5 * s, -53.5 * s);
  ctx.lineTo(52.5 * s, 1.0 * s);
  ctx.lineTo(-38.5 * s, 55.5 * s);
  ctx.closePath();
  ctx.fill();
  ctx.restore();
}

// Draw electric power-up lightning bolt between two points
function drawSpark(x1, y1, x2, y2, color, width, alpha) {
  ctx.save();
  ctx.globalAlpha = alpha;
  ctx.strokeStyle = color;
  ctx.shadowColor = color;
  ctx.shadowBlur = width * 4;
  ctx.lineWidth = width;
  ctx.lineCap = 'round';
  ctx.lineJoin = 'round';
  ctx.beginPath();
  ctx.moveTo(x1, y1);
  const segs = 6;
  for (let i = 1; i < segs; i++) {
    const f = i / segs;
    const jitter = (Math.random() - 0.5) * width * 10;
    ctx.lineTo(lerp(x1, x2, f) + jitter, lerp(y1, y2, f) + (Math.random() - 0.5) * width * 10);
  }
  ctx.lineTo(x2, y2);
  ctx.stroke();
  ctx.restore();
}

// Draw crisp native 4K Lumina Play wordmark
function drawWordmark(x, y, fontSize, chargeProgress, alpha, glow) {
  if (alpha <= 0.005) return;
  ctx.save();
  ctx.globalAlpha = clamp(alpha, 0, 1);
  ctx.font = `800 ${fontSize}px "Segoe UI Variable Display","Segoe UI",system-ui,sans-serif`;
  ctx.textBaseline = 'middle';
  ctx.textAlign = 'left';

  const letters = [
    { ch: 'L', play: false }, { ch: 'u', play: false }, { ch: 'm', play: false },
    { ch: 'i', play: false }, { ch: 'n', play: false }, { ch: 'a', play: false },
    { ch: ' ', play: false },
    { ch: 'P', play: true }, { ch: 'l', play: true }, { ch: 'a', play: true }, { ch: 'y', play: true }
  ];

  let cx = x;
  let sparkX = x;
  const totalVisible = letters.length - 1;
  let idx = 0;
  for (const item of letters) {
    const w = ctx.measureText(item.ch).width;
    if (item.ch !== ' ') {
      const lit = smooth((chargeProgress * totalVisible - idx + 0.6) / 1.1);
      if (lit > 0.05 && lit < 0.95) sparkX = cx + w * 0.5;
      // Unlit metallic silhouette + charged glowing fill
      ctx.shadowColor = 'rgba(8,12,24,0.65)';
      ctx.shadowBlur = fontSize * 0.14;
      ctx.fillStyle = 'rgba(130,146,174,0.28)';
      ctx.fillText(item.ch, cx, y);

      if (lit > 0.01) {
        ctx.save();
        ctx.globalAlpha = clamp(alpha * lit, 0, 1);
        ctx.shadowColor = item.play ? `rgba(255,91,88,${0.75 * glow})` : `rgba(94,219,231,${0.55 * glow})`;
        ctx.shadowBlur = fontSize * 0.28 * glow;
        ctx.fillStyle = item.play ? '#ff5b58' : '#f8f8f4';
        ctx.fillText(item.ch, cx, y);
        ctx.restore();
      }
      idx++;
    }
    cx += w;
  }
  ctx.restore();
  return { totalW: cx - x, sparkX };
}

if (BG_SRC) {
  bgv.src = BG_SRC;
  const vp = bgv.play();
  if (vp && vp.catch) vp.catch(() => {});
}
if (AUDIO_SRC) {
  audio.src = AUDIO_SRC;
  audio.volume = 0.35;
  const ap = audio.play();
  if (ap && ap.catch) ap.catch(() => {});
}

const t0 = performance.now();
function render(now) {
  if (done) return;
  pollPad();
  const t = (now - t0) / 1000;
  if (t >= DURATION) { finish('ended'); return; }
  if (t > 9.4 && !bgv.classList.contains('hide')) bgv.classList.add('hide');

  let u = Math.min(W / 1600, H / 900);
  const expanded = (W >= 1720 * DPR && H >= 920 * DPR) || (H >= 1000 * DPR && H > W);
  if (expanded) u = Math.min(u, H / (H > W ? 1230 : 1120));
  const extra = expanded ? Math.max(0, H / u - 900) : 0;
  const ox = (W - 1600 * u) / 2;
  const oy = Math.max(0, H - (900 + extra) * u) / 2;
  const cx = W / 2, cy = H / 2;

  // 1. Keep launcher 100% hidden until closer to the end, then fade smoothly into view right as Play & logo land!
  ctx.clearRect(0, 0, W, H);
  if (!revealSent) {
    revealSent = true;
    post('ready');
  }
  const revealLauncher = smooth((t - 9.2) / 2.25); // 9.20s -> 11.45s: launcher stays 100% hidden until near the end, then fades smoothly in as logo & Play button land!
  const sceneOpacity = 1 - revealLauncher;
  backdrop.style.opacity = sceneOpacity.toFixed(3);
  if (sceneOpacity > 0.01) {
    ctx.save();
    ctx.globalAlpha = sceneOpacity * (BG_SRC ? 0.55 + 0.45 * smooth((t - 9.2) / 1.0) : 1.0);
    const bg = ctx.createLinearGradient(0, 0, W, H);
    bg.addColorStop(0, '#13182b');
    bg.addColorStop(0.5, '#1b1736');
    bg.addColorStop(1, '#0d182e');
    ctx.fillStyle = bg;
    ctx.fillRect(0, 0, W, H);
    ctx.restore();
  }
  const veilAlpha = (1 - smooth((t - 9.8) / 0.8)) * 0.72 * sceneOpacity;
  if (BG_SRC && veilAlpha > 0.01) {
    const cg = ctx.createRadialGradient(cx, cy, 40 * u, cx, cy, 520 * u);
    cg.addColorStop(0, `rgba(14,18,32,${veilAlpha.toFixed(3)})`);
    cg.addColorStop(0.55, `rgba(14,18,32,${(veilAlpha * 0.55).toFixed(3)})`);
    cg.addColorStop(1, 'rgba(14,18,32,0)');
    ctx.fillStyle = cg;
    ctx.fillRect(0, 0, W, H);
  }

  // Flowing aurora nebulae (fade out cleanly as the live launcher emerges)
  if (sceneOpacity > 0.01) {
    ctx.save();
    ctx.globalAlpha = sceneOpacity;
    const pulse = 0.75 + 0.25 * Math.sin(t * 1.4);
    const g1 = ctx.createRadialGradient(cx - 320 * u + Math.sin(t * 0.6) * 90 * u, cy - 120 * u, 0, cx - 220 * u, cy, 780 * u);
    g1.addColorStop(0, `rgba(94,219,231,${0.18 * pulse})`);
    g1.addColorStop(1, 'rgba(0,0,0,0)');
    ctx.fillStyle = g1;
    ctx.fillRect(0, 0, W, H);

    const g2 = ctx.createRadialGradient(cx + 340 * u + Math.cos(t * 0.5) * 90 * u, cy + 160 * u, 0, cx + 260 * u, cy + 120 * u, 760 * u);
    g2.addColorStop(0, `rgba(255,91,88,${0.16 * pulse})`);
    g2.addColorStop(1, 'rgba(0,0,0,0)');
    ctx.fillStyle = g2;
    ctx.fillRect(0, 0, W, H);
    ctx.restore();
  }

  // Subtle drifting pixel squares & starlight
  const bgFade = 1 - smooth((t - 10.6) / 1.2);
  if (bgFade > 0.01) {
    ctx.save();
    for (const b of blocks) {
      const by = ((b.y - t * b.vy) % 1 + 1) % 1;
      const a = 0.065 * bgFade * (0.6 + 0.4 * Math.sin(t * 1.8 + b.x * 12));
      ctx.fillStyle = b.hue + a.toFixed(3) + ')';
      const sz = b.sz * u;
      ctx.fillRect(b.x * W - sz / 2, by * H - sz / 2, sz, sz);
    }
    for (const s of stars) {
      const sy = ((s.y - t * s.spd) % 1 + 1) % 1;
      const tw = 0.35 + 0.65 * Math.abs(Math.sin(t * 1.7 + s.phase));
      ctx.fillStyle = s.cyan ? `rgba(120,232,245,${(0.55 * tw * bgFade).toFixed(3)})` : `rgba(255,190,190,${(0.45 * tw * bgFade).toFixed(3)})`;
      ctx.beginPath();
      ctx.arc(s.x * W, sy * H, s.r * u, 0, Math.PI * 2);
      ctx.fill();
    }
    ctx.restore();
  }

  // 2. Phase choreography
  const entrance = easeOutCubic((t - 0.35) / 1.45);
  const charge = smooth((t - 1.6) / 7.8);          // 1.6s -> 9.4s progressive power-up charge
  const burst = smooth((t - 9.4) / 1.15);          // 9.4s -> 10.55s radial shockwave burst
  const dock = easeInOutCubic((t - 10.2) / 1.45);  // 10.2s -> 11.65s smooth docking onto launcher UI positions
  const postSpin = Math.max(0, t - 11.65);         // 11.65s -> 13.40s continuous 46 deg/s clockwise spin -> ~80-108 deg

  // Horizontal flare beam sweeping behind logo during power-up
  if (t > 1.2 && t < 11.2) {
    const flareA = smooth((t - 1.2) / 0.8) * (1 - smooth((t - 10.2) / 1.0)) * (0.28 + 0.45 * charge);
    const fl = ctx.createLinearGradient(cx - 640 * u, cy, cx + 640 * u, cy);
    fl.addColorStop(0, 'rgba(94,219,231,0)');
    fl.addColorStop(0.35, `rgba(94,219,231,${(flareA * 0.7).toFixed(3)})`);
    fl.addColorStop(0.5, `rgba(255,255,255,${flareA.toFixed(3)})`);
    fl.addColorStop(0.65, `rgba(255,91,88,${(flareA * 0.7).toFixed(3)})`);
    fl.addColorStop(1, 'rgba(255,91,88,0)');
    ctx.fillStyle = fl;
    ctx.fillRect(cx - 640 * u, cy - 2.2 * u, 1280 * u, 4.4 * u);
  }

  // Radial power-up shockwave ring at 9.4s -> 11.4s
  if (burst > 0.01 && burst < 0.99) {
    const maxR = Math.hypot(W, H) * 0.62;
    const rad = maxR * easeOutCubic(burst);
    ctx.save();
    ctx.strokeStyle = `rgba(94,219,231,${((1 - burst) * 0.72).toFixed(3)})`;
    ctx.shadowColor = '#5edbe7';
    ctx.shadowBlur = 24 * u;
    ctx.lineWidth = (10 * (1 - burst) + 2) * u;
    ctx.beginPath();
    ctx.arc(cx, cy, rad, 0, Math.PI * 2);
    ctx.stroke();
    ctx.strokeStyle = `rgba(255,91,88,${((1 - burst) * 0.45).toFixed(3)})`;
    ctx.lineWidth = (5 * (1 - burst) + 1) * u;
    ctx.beginPath();
    ctx.arc(cx, cy, rad * 0.86, 0, Math.PI * 2);
    ctx.stroke();
    ctx.restore();
  }

  // Compute exact start (centered hero) -> docked (matches Home.cs Games button & upper-left wordmark!) positions
  const heroEmblemX = cx - 295 * u;
  const heroEmblemY = cy;
  const heroEmblemR = 76 * u * (0.72 + 0.28 * entrance);

  // Use live Games button coordinates from Home.cs when available (handles invite/voice buttons + Expanded layout!)
  if (t >= nextLayout && t < 12.7) { post('layout'); nextLayout = t + 0.1; }
  const dockEmblemX = liveDock ? liveDock[0] * W : LIVE_DOCK_X > 0 ? LIVE_DOCK_X * W : (ox + 472 * u);
  const dockEmblemY = liveDock ? liveDock[1] * H : LIVE_DOCK_Y > 0 ? LIVE_DOCK_Y * H : (oy + 702 * u);
  const dockEmblemR = liveDock ? liveDock[2] * H : LIVE_DOCK_R * u;

  const emX = lerp(heroEmblemX, dockEmblemX, dock);
  const emY = lerp(heroEmblemY, dockEmblemY, dock);
  const emR = lerp(heroEmblemR, dockEmblemR, dock);

  // Spin: gentle settle during entrance, charge spin during dock, then exact 46 deg/s clockwise
  const baseAngle = (1 - entrance) * -180 + dock * 27.5 + postSpin * 46.0;
  lastAngle = baseAngle;
  // Sync live Games button phase right BEFORE the overlay begins melting at 11.85s (zero late jump!)
  if (!handoffSent && t >= 11.72) {
    handoffSent = true;
    post('handoff:' + baseAngle.toFixed(2));
  }

  // Wordmark: centered hero -> upper-left above RyzeJones.TV avatar (X(56), Y(22))
  const heroWordSize = 112 * u;
  const dockWordSize = 31 * u;
  const wordSize = lerp(heroWordSize, dockWordSize, dock);
  const wordX = lerp(cx - 185 * u, ox + 56 * u, dock);
  const wordY = lerp(cy + 4 * u, oy + 23 * u, dock);

  // Melt the overlay logo & wordmark seamlessly into the live settled Home UI after docking at 11.65s
  const handoffMelt = 1 - smooth((t - 11.85) / 0.85);
  const wmAlpha = smooth((t - 0.9) / 0.8) * handoffMelt;
  const wm = drawWordmark(wordX, wordY, wordSize, charge, wmAlpha, 0.7 + 0.5 * (1 - dock));

  // Electric sparks dancing on the charging frontier during 1.8s -> 9.6s
  if (t > 1.8 && t < 9.6 && wm && Math.random() < 0.55) {
    const sx = wm.sparkX;
    drawSpark(sx, wordY - 38 * u, sx + (Math.random() - 0.5) * 44 * u, wordY + 38 * u, '#5edbe7', 2.2 * u, 0.78);
    drawSpark(sx, wordY + 32 * u, sx + (Math.random() - 0.5) * 36 * u, wordY - 28 * u, '#ff5b58', 1.7 * u, 0.65);
  }

  // Draw the glowing circular coral/cyan play emblem on top — smoothly melting into the live Games button!
  drawEmblem(emX, emY, emR, baseAngle, smooth((t - 0.2) / 0.6) * handoffMelt, (0.75 + 0.65 * (1 - dock)) * handoffMelt);

  requestAnimationFrame(render);
}
requestAnimationFrame(render);
</script>
</body>
</html>
""".Replace("__AUDIO_SRC__", audioSrc)
   .Replace("__BG_SRC__", bgSrc)
   .Replace("__DOCK_X__", normDockX.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture))
   .Replace("__DOCK_Y__", normDockY.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture))
   .Replace("__DOCK_R__", normDockR.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));

                PreSettleHomeForIntro();
                _h.Window.Invalidate();
                _h.Window.Update();
                controller.IsVisible = true;
                web.NavigateToString(html);
                LogIntro($"WebView2 native 4K intro loading audio={(audioSrc.Length > 0)}");
            }
            catch (Exception ex)
            {
                LogIntro($"WebView2 exception: {ex.GetType().Name}: {ex.Message}");
                System.Diagnostics.Trace.WriteLine("Native 4K intro fallback: " + ex.Message);
                DisposeIntroView();
                _videoIntroActive = false;
                _introCurtainActive = false;
                _videoIntroFallback = true;
                EnsureWindowVisible();
                if (!_disposed) _h.Redraw();
            }
        }

        void TriggerSkipVideoIntro()
        {
            if (!_videoIntroActive) return;
            // Ignore stray focus/key/pad events in the first 700ms while the native 4K intro initializes
            if (_clock.Elapsed.TotalSeconds - _introStartedAt < 0.7) return;
            if (_introView?.CoreWebView2 is { } web)
            {
                try { _ = web.ExecuteScriptAsync("finish('skipped')"); return; }
                catch { }
            }
            FinishVideoIntro(skipped: true, naturalEnd: false);
        }

        void FinishVideoIntro(bool skipped, bool naturalEnd, float handoffAngle = 108f)
        {
            if (_introDone) return;
            LogIntro($"FinishVideoIntro skipped={skipped} naturalEnd={naturalEnd} angle={handoffAngle:F1}");
            _introDone = true;
            _sessionIntroPlayed = true;
            _videoIntroActive = false;
            _introCurtainActive = false;
            EnsureWindowVisible();
            if (_introWatchdog != null)
            {
                try { _introWatchdog.Stop(); _introWatchdog.Dispose(); } catch { }
                _introWatchdog = null;
            }
            PreSettleHomeForIntro();
            DisposeIntroView();
            // Only seed spin phase here if pre-dissolve handoff did not already synchronize it
            if (!_introPhaseSynced)
            {
                _playSpinStartDeg = naturalEnd ? handoffAngle : 0f;
                _playSpinOriginSec = _clock.Elapsed.TotalSeconds;
            }
            _introPhaseSynced = false;
            StartBgmAfterIntro();
            if (!_disposed && !_h.Window.IsDisposed)
            {
                try { _h.Window.Focus(); } catch { }
                _h.Redraw();
                AnimateShrinkFromIntro();
            }
        }

        void DisposeIntroView()
        {
            if (_introWatchdog != null)
            {
                try { _introWatchdog.Stop(); _introWatchdog.Dispose(); } catch { }
                _introWatchdog = null;
            }
            if (_shrinkTimer != null)
            {
                _shrinkingIntro = false;
                _shrinkSnap?.Dispose(); _shrinkSnap = null;
                try { _shrinkTimer.Stop(); _shrinkTimer.Dispose(); } catch { }
                _shrinkTimer = null;
            }
            var v = _introView;
            _introView = null;
            if (v != null)
            {
                try { v.IsVisible = false; v.Close(); } catch { }
            }
        }
#else
        internal bool WillPlayStartupIntro() => false;
        void AnimateShrinkFromIntro() { }
        void UpdateIntroBounds() { }
        void MaybeStartVideoIntro() { _videoIntroFallback = true; }
        void TriggerSkipVideoIntro() { }
        void FinishVideoIntro(bool skipped, bool naturalEnd) { _introDone = true; _sessionIntroPlayed = true; StartBgmAfterIntro(); }
        void DisposeIntroView() { }
#endif
    }
}
