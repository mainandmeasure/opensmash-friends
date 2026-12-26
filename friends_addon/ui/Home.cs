// SPDX-License-Identifier: GPL-3.0-or-later
// How the FRIENDS page looks and moves: a bright home with the friends as tiles, round buttons under them, and plain lists behind
// those. One marker goes from thing to thing, by the mouse, the keys or a controller. Everything rests on springs, so nothing
// jumps, and what is marked breathes. It moves only while the page is seen, and never beside a running game.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    /// <summary>Switch 2-style Day/Night frosted palette (Auto/Light/Dark, syncing live with Windows AppsUseLightTheme)</summary>
    static class Look
    {
        static string _mode = LoadMode();   // "auto" | "light" | "dark"
        static bool _systemDark = QuerySystemDark();
        internal static bool? DarkOverrideForTest;

        public static string Mode => _mode;
        public static bool SystemDark => _systemDark;
        public static bool Dark => DarkOverrideForTest ?? (_mode == "dark" || (_mode == "auto" && _systemDark));
        public static string ModeLabel => _mode switch { "light" => "Light", "dark" => "Dark", _ => "Auto (System)" };

        static string ThemeFile => System.IO.Path.Combine(FriendsPlace.Folder, "theme.txt");
        static string LoadMode()
        {
            try
            {
                string f = ThemeFile;
                if (System.IO.File.Exists(f))
                {
                    string v = System.IO.File.ReadAllText(f).Trim().ToLowerInvariant();
                    if (v is "auto" or "light" or "dark") return v;
                }
            }
            catch (Exception) { }
            return "auto";
        }

        public static void SetMode(string mode)
        {
            if (mode is not ("auto" or "light" or "dark")) mode = "auto";
            _mode = mode;
            try
            {
                System.IO.Directory.CreateDirectory(FriendsPlace.Folder);
                System.IO.File.WriteAllText(ThemeFile, mode);
            }
            catch (Exception) { }
        }

        public static void CycleMode() => SetMode(_mode switch { "auto" => "light", "light" => "dark", _ => "auto" });

        public static void RefreshSystemTheme() => _systemDark = QuerySystemDark();

        static bool QuerySystemDark()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                if (key?.GetValue("AppsUseLightTheme") is int v) return v == 0;
            }
            catch (Exception) { }
            return false;
        }

        public static Color Back => Dark ? Color.FromArgb(26, 30, 38) : Color.FromArgb(235, 238, 244);
        public static Color Card => Dark ? Color.FromArgb(40, 46, 58) : Color.White;
        public static Color Glass => Dark ? Color.FromArgb(204, 42, 48, 62) : Color.FromArgb(196, 255, 255, 255);
        public static Color GlassStrong => Dark ? Color.FromArgb(228, 46, 54, 68) : Color.FromArgb(216, 255, 255, 255);
        public static Color GlassBorder => Dark ? Color.FromArgb(145, 96, 112, 136) : Color.FromArgb(215, 255, 255, 255);
        public static Color SurfaceAlt => Dark ? Color.FromArgb(52, 60, 74) : Color.FromArgb(236, 240, 245);
        public static Color InputBg => Dark ? Color.FromArgb(32, 38, 48) : Color.FromArgb(245, 247, 250);
        public static Color CardHighlight => Dark ? Color.FromArgb(54, 64, 80) : Color.White;
        public static Color Ink => Dark ? Color.FromArgb(240, 244, 250) : Color.FromArgb(38, 42, 50);
        public static Color Soft => Dark ? Color.FromArgb(156, 166, 182) : Color.FromArgb(106, 112, 122);
        public static Color Line => Dark ? Color.FromArgb(66, 76, 92) : Color.FromArgb(212, 216, 224);
        public static Color Mark => Dark ? Color.FromArgb(0, 214, 245) : Color.FromArgb(0, 195, 227);
        public static Color Blue => Dark ? Color.FromArgb(86, 204, 255) : Color.FromArgb(0, 116, 200);
        public static Color Green => Dark ? Color.FromArgb(62, 224, 148) : Color.FromArgb(0, 146, 70);
        public static Color Orange => Dark ? Color.FromArgb(255, 174, 72) : Color.FromArgb(196, 98, 0);
        public static Color Red => Dark ? Color.FromArgb(255, 82, 96) : Color.FromArgb(230, 0, 18);
        public static Color Off => Dark ? Color.FromArgb(74, 84, 100) : Color.FromArgb(168, 174, 184);
        public static Color TabActiveBg => Dark ? Color.FromArgb(175, 0, 168, 210) : Color.FromArgb(185, 128, 226, 246);
        public static Color ChipActiveBg => Dark ? Color.FromArgb(85, 0, 204, 240) : Color.FromArgb(55, 0, 195, 227);
        public static Color BadgeCyanBg => Dark ? Color.FromArgb(224, 20, 62, 82) : Color.FromArgb(232, 232, 250, 255);
        public static Color BadgeGreenBg => Dark ? Color.FromArgb(224, 22, 68, 52) : Color.FromArgb(232, 218, 250, 232);
        public static Color ToastBg => Dark ? Color.FromArgb(18, 22, 30) : Color.FromArgb(28, 34, 44);
        public static Color Of(int place) => place switch { 0 or 1 => Green, 2 => Orange, _ => Soft };
    }

    /// <summary>a value that swings to where it belongs</summary>
    sealed class Spring
    {
        public float X, V, To;
        public bool Rests => Math.Abs(To - X) < .002f * Math.Max(1, Math.Abs(To)) && Math.Abs(V) < .02f * Math.Max(1, Math.Abs(To));
        public void Step(float dt, float pull, float drag)
        {
            for (float left = dt; left > 0; left -= .004f)
            {
                float t = Math.Min(left, .004f);
                V += ((To - X) * pull - V * drag) * t;
                X += V * t;
            }
            if (Rests) (X, V) = (To, 0);
        }
    }

    sealed partial class FriendsPage
    {
        // ---- the movement

        readonly Dictionary<string, Spring> _springs = new();
        readonly HashSet<string> _used = new();
        readonly Beat _motion;
        readonly Stopwatch _clock = Stopwatch.StartNew();
        double _stepAt, _paintedAt = -10;
        double _movedAt = -10;
        bool _moving, _busy;
        float _breath;   // 0 to 1 and back, about every three seconds
        static bool _clientAreaAnim = QueryClientAreaAnimation();
        static bool Still => StillForTest ?? ReducedMotion(SystemInformation.UIEffectsEnabled, _clientAreaAnim);
        internal static bool? StillForTest;   // (tests: toggle reduced motion without changing Windows settings)
        internal static bool ReducedMotion(bool uiEffects, bool clientAreaAnim) => !uiEffects || !clientAreaAnim;
        static void RefreshMotionPreference() => _clientAreaAnim = QueryClientAreaAnimation();
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
        static extern bool SystemParametersInfo(uint action, uint param, out bool value, uint winIni);
        static bool QueryClientAreaAnimation() => !SystemParametersInfo(0x1042, 0, out bool on, 0) || on;   // SPI_GETCLIENTAREAANIMATION

        /// <summary>where that thing is on its way to there; new ones begin at from</summary>
        float Sway(string key, float to, float from, float pull = 320, float drag = 21)
        {
            if (!_springs.TryGetValue(key, out var p)) _springs[key] = p = new Spring { X = Still ? to : from };
            if (_used.Add(key))
            {
                p.To = to;
                if (Still) (p.X, p.V) = (to, 0); else p.Step(_dt, pull, drag);
            }
            return p.X;
        }
        void Kick(string key, float speed) { if (!Still && _springs.TryGetValue(key, out var p)) p.V += speed; }
        float _dt;

        void Begin()
        {
            double now = _clock.Elapsed.TotalSeconds;
            if (now - _paintedAt > 1.5) _springs.Clear();   // (the page was away: it comes in anew)
            _dt = (float)Math.Clamp(now - _stepAt, 0, .05);
            _stepAt = _paintedAt = now;
            _used.Clear();
            _breath = Still ? .5f : .5f + .5f * MathF.Sin((float)(now % 1000 * 2.1));
        }

        void End()
        {
            foreach (var old in _springs.Keys.Where(k => !_used.Contains(k)).ToList()) _springs.Remove(old);
            bool moving = _springs.Values.Any(p => !p.Rests);
            _moving = moving;
            if (Still && !_busy || _link.View.Playing && !_busy || !_busy && !moving && Form.ActiveForm != _h.Window) { _motion.Stop(); return; }
            _motion.Start(moving || _clock.Elapsed.TotalSeconds - _movedAt < .4 ? 0 : 66);
        }

        void Moved()
        {
            if (_h.Window.IsDisposed || _h.Window.WindowState == FormWindowState.Minimized || !_h.Window.Visible || _clock.Elapsed.TotalSeconds - _paintedAt > 1) { _motion.Stop(); return; }
            _h.Redraw();
            _h.Window.Update();   // (now: a paint that waits its turn comes after everything else)
        }

        // ---- the marker: what is under it is what A or ENTER does

        readonly record struct Spot(string Id, RectangleF R);
        readonly List<Spot> _spots = new();
        string _focus = "", _hovered = "", _down = "";
        readonly Dictionary<string, string> _last = new();   // where the marker was on each screen

        void Place(string id, float x, float y, float w, float h, bool see = true)
        {
            _h.AddHit(id, x, y, w, h);
            if (see) _spots.Add(new(id, new RectangleF(x, y, w, h)));
        }

        /// <summary>the same thing, also when its state is in its id: a switch that was pressed stays marked</summary>
        static string Same(string id)
        {
            var parts = id.Split(Mark);
            var of = parts[0].Split(':');
            string head = of.Length > 2 && of[1] is "voiceauto" or "groupmute" or "answer" or "hang" or "accept" ? of[0] + ":" + of[1] : of.Length > 3 && of[1] == "tune" ? string.Join(':', of.Take(3)) : of.Length > 2 && of[1] == "tunebest" ? string.Join(':', of.Take(3)) : parts[0];
            return parts.Length > 1 ? head + Mark + parts[1] : head;
        }
        bool Marked(string id) => Same(id) == Same(_focus);

        void Marker()
        {
            string over = _h.Hover;
            if (over != _hovered)
            {
                _hovered = over;
                if (_spots.Any(p => p.Id == over) && !Marked(over)) { _focus = over; _movedAt = _clock.Elapsed.TotalSeconds; Tap("move"); }
            }
            if (_spots.Count > 0 && !_spots.Any(p => Marked(p.Id)))
                _focus = _last.TryGetValue(Where, out var was) && _spots.FirstOrDefault(p => Same(p.Id) == Same(was)) is { Id: not null } again ? again.Id : new[] { "fr:accept:", "fr:approve:", "fr:tile", "fr:go:add" }.Select(b => _spots.Where(p => Where == "0/0" && p.Id.StartsWith(b)).OrderBy(p => p.R.X).FirstOrDefault().Id).FirstOrDefault(i => i != null) ?? _spots[0].Id;
            if (_spots.FirstOrDefault(p => Marked(p.Id)) is { Id: not null } now) _focus = now.Id;
            _last[Where] = _focus;
        }

        void Tap(string sound) { if (_link.View.Sound && !_link.View.Playing) Taps.Play(sound); }

        void Go(Keys way)
        {
            if (_spots.FirstOrDefault(p => Marked(p.Id)) is not { Id: not null } from) return;
            PointF Mid(RectangleF r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);
            var a = from.R;
            Spot best = default;
            float least = float.MaxValue;
            foreach (var p in _spots)
            {
                if (p.Id == from.Id) continue;
                var b = p.R;
                bool there = way switch { Keys.Left => Mid(b).X < a.X, Keys.Right => Mid(b).X > a.Right, Keys.Up => Mid(b).Y < a.Y, _ => Mid(b).Y > a.Bottom };
                if (!there) continue;
                bool across = way is Keys.Left or Keys.Right;
                float along = across ? Math.Abs(Mid(b).X - Mid(a).X) : Math.Abs(Mid(b).Y - Mid(a).Y), aside = across ? Math.Abs(Mid(b).Y - Mid(a).Y) : Math.Abs(Mid(b).X - Mid(a).X);
                if (across && aside > (a.Height + b.Height) / 2) continue;   // (left and right stay in the row)
                float far = along + aside * (across ? 3 : .35f);
                if (far < least) (least, best) = (far, p);
            }
            if (best.Id == null) { Kick("mark:" + (way is Keys.Left or Keys.Right ? "x" : "y"), (way is Keys.Left or Keys.Up ? -260 : 260) * _u); _h.Redraw(); return; }   // (nothing there: it leans against the end)
            _focus = best.Id;
            Tap("move");
            _h.Redraw();
            _h.Window.Update();   // (at once: ENTER right after this is for what is now marked)
        }

        // ---- the pieces. _u: one unit of a 1600 x 900 picture, in pixels

        float _u, _ox, _oy, _w, _hh;
        readonly Dictionary<(float, bool), Font> _fonts = new();
        static readonly string Family = new[] { "Segoe UI Variable Display Semib", "Segoe UI Semibold", "Segoe UI" }.First(n => { using var f = new Font(n, 10); return f.Name == n || n == "Segoe UI"; });
        Font F(float units, bool bold = true)
        {
            float px = Math.Max(1, MathF.Round(units * _u));
            if (!_fonts.TryGetValue((px, bold), out var f)) _fonts[(px, bold)] = f = new Font(bold ? Family : "Segoe UI", px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            return f;
        }
        float X(float x) => _ox + x * _u;
        float Y(float y) => _oy + y * _u;

        void Words(Graphics g, string text, float size, Color ink, float x, float y, float w, float h, int align = 1, bool bold = true)
        {
            var font = F(size, bold);
            var (fitted, wide) = FriendWords.FitMeasured(g, UiLocale.Text(text), font, w);
            float drawX = MathF.Round(align == 0 ? x : align == 1 ? x + (w - wide) / 2 : x + w - wide);
            FriendWords.DrawFitted(g, fitted, font, _h.A(ink), drawX, MathF.Round(y), MathF.Round(h));
        }

        static GraphicsPath Pill(float x, float y, float w, float h, float r) => Theme.RoundRect(x, y, w, h, r);
        void Fill(Graphics g, Color c, float x, float y, float w, float h, float r) { using var p = Pill(x, y, w, h, r); using var b = new SolidBrush(_h.A(c)); g.FillPath(b, p); }

        void Lifted(Graphics g, float x, float y, float w, float h, float r, float lift, bool card = true)
        {
            int shBase = Look.Dark ? 22 : 7, shMid = Look.Dark ? 34 : 12;
            for (int i = 2; i >= 1; i--) Fill(g, Color.FromArgb((int)((i == 2 ? shBase : shMid) + (i == 2 ? 10 : 16) * lift), 0, 0, 0), x - i * _u, y + (i + 2 * lift) * _u, w + 2 * i * _u, h + i * _u, r + i * _u);
            if (card)
            {
                Fill(g, Look.Card, x, y, w, h, r);
                if (Look.Dark)
                {
                    using var border = new Pen(_h.A(Color.FromArgb(95, 110, 126, 152)), Math.Max(1, 1.2f * _u));
                    using var path = Pill(x, y, w, h, r);
                    g.DrawPath(border, path);
                }
            }
        }

        // The marker itself: it glides to its new place and glows slowly.
        RectangleF? _markerClip;
        void PaintMarker(Graphics g, string layer)
        {
            if (_spots.FirstOrDefault(p => Marked(p.Id)) is not { Id: not null } at) return;
            var r = at.R;
            float round = _rounds.GetValueOrDefault(at.Id, 10 * _u);
            float x = Sway(layer + "x", r.X, r.X, 1700, 68), y = Sway(layer + "y", r.Y, r.Y, 1700, 68), w = Sway(layer + "w", r.Width, r.Width, 1700, 72), h = Sway(layer + "h", r.Height, r.Height, 1700, 72), c = Sway(layer + "r", round, round, 1700, 74);
            float gap = (5 + 1.6f * _breath) * _u;
            GraphicsState? clipped = null;
            if (_card.Length == 0 && layer == "mark:" && _markerClip is { } clip)
            {
                float pad = gap + 15 * _u;
                if (y + h + pad < clip.Top || y - pad > clip.Bottom) return;
                clipped = g.Save();
                g.SetClip(clip, CombineMode.Intersect);
            }
            try
            {
                using (var halo = new Pen(_h.A(Color.FromArgb((int)(40 + 50 * _breath), Look.Mark)), 14 * _u)) using (var p = Pill(x - gap, y - gap, w + 2 * gap, h + 2 * gap, c + gap)) g.DrawPath(halo, p);
                using (var pen = new Pen(_h.A(Mood.Mix(Look.Mark, Color.FromArgb(120, 232, 250), _breath * .7f)), 7 * _u)) using (var p = Pill(x - gap, y - gap, w + 2 * gap, h + 2 * gap, c + gap)) g.DrawPath(pen, p);
            }
            finally { if (clipped != null) g.Restore(clipped); }
        }
        readonly Dictionary<string, float> _rounds = new();

        /// <summary>draws something a little larger or smaller, around its middle</summary>
        void Scaled(Graphics g, float x, float y, float w, float h, float by, Action draw)
        {
            if (Math.Abs(by - 1) < .0015f) { draw(); return; }
            var keep = g.Save();
            g.TranslateTransform(x + w / 2, y + h / 2); g.ScaleTransform(by, by); g.TranslateTransform(-x - w / 2, -y - h / 2);
            draw();
            g.Restore(keep);
        }
        /// <summary>how large a thing is now: it pops in, grows under the marker, and gives way under a press</summary>
        float Size(string id, int order, float more = .035f)
        {
            string key = "size:" + Same(id);
            float to = _h.Press(id) > 0 || _down == id ? .95f : Marked(id) ? 1 + more + .006f * _breath : 1;
            return Sway(key, to, .8f - Math.Min(order, 8) * .03f, 340, 17);
        }

        // ---- the slow light behind everything

        const int AirW = 96, AirH = 54;
        Bitmap? _air, _airBig;
        readonly int[] _airPx = new int[AirW * AirH];
        double _airAt = -10;
        float _airR = 235, _airG = 235, _airB = 235, _airA = -1;
        bool _airDark;
        internal int AirRebuilds { get; private set; }   // (tests & benchmarks: how often the frosted backdrop was recomputed)
        void Air(Graphics g, int w, int h)
        {
            bool dark = Look.Dark;
            var (goal, want) = SelectedGameAccent();
            // Smooth ~600ms ambient transition strictly behind the frosted cards & text; resets cleanly to default theme when leaving Games/Catalog
            float tr = Sway("air:r", goal.R, Look.Back.R, 58, 15), tg = Sway("air:g", goal.G, Look.Back.G, 58, 15), tb = Sway("air:b", goal.B, Look.Back.B, 58, 15), ta = Math.Clamp(Sway("air:a", want, 0, 58, 15), 0, 1);
            double now = Still ? 0 : _clock.Elapsed.TotalSeconds;
            bool sized = _airBig == null || _airBig.Width != w || _airBig.Height != h || _airDark != dark;
            bool tinted = MathF.Abs(tr - _airR) + MathF.Abs(tg - _airG) + MathF.Abs(tb - _airB) > 1.0f || MathF.Abs(ta - _airA) > .010f;
            bool due = !Still && now - _airAt > (_moving ? 1.5 : .45);
            if (sized || tinted && (Still || now - _airAt >= .033) || due)   // (drifts gently; freezes under reduced motion until tint or size changes)
            {
                _airAt = now;
                _airDark = dark;
                (_airR, _airG, _airB, _airA) = (tr, tg, tb, ta);
                AirRebuilds++;
                _air ??= new Bitmap(AirW, AirH, PixelFormat.Format32bppPArgb);
                float t = (float)(now % 100000);
                static float Mix(float a, float b, float k) => a + (b - a) * k;
                float baseR, baseG, baseB;
                (float X, float Y, float InvR2, float Red, float Green, float Blue)[] lights;
                if (dark)
                {
                    // Switch 2-style deep charcoal/slate ambient glow strictly behind the frosted cards
                    float dr = tr * .42f, dg = tg * .42f, db = tb * .42f;
                    float glowR = tr * .56f, glowG = tg * .56f, glowB = tb * .56f;
                    baseR = Mix(Look.Back.R, dr, .38f * ta); baseG = Mix(Look.Back.G, dg, .38f * ta); baseB = Mix(Look.Back.B, db, .38f * ta);
                    lights = new[]
                    {
                        (.14f + .07f * MathF.Sin(t * .13f), .30f + .10f * MathF.Cos(t * .11f), 1f / (.40f * .40f * .22f), Mix(34, glowR, .82f * ta), Mix(52, glowG, .82f * ta), Mix(74, glowB, .82f * ta)),
                        (.52f + .10f * MathF.Sin(t * .09f + 2), .10f + .09f * MathF.Cos(t * .12f + 1), 1f / (.36f * .36f * .22f), Mix(30, glowR, .72f * ta), Mix(48, glowG, .72f * ta), Mix(64, glowB, .72f * ta)),
                        (.84f + .07f * MathF.Cos(t * .10f + 4), .74f + .10f * MathF.Sin(t * .14f + 3), 1f / (.44f * .44f * .22f), Mix(48, dr, .78f * ta), Mix(38, dg, .78f * ta), Mix(58, db, .78f * ta)),
                        (.30f + .10f * MathF.Cos(t * .08f + 5), .95f + .06f * MathF.Sin(t * .10f), 1f / (.34f * .34f * .22f), Mix(36, dr, .64f * ta), Mix(44, dg, .64f * ta), Mix(58, db, .64f * ta)),
                    };
                }
                else
                {
                    baseR = Mix(Look.Back.R, tr, .38f * ta); baseG = Mix(Look.Back.G, tg, .38f * ta); baseB = Mix(Look.Back.B, tb, .38f * ta);
                    float hiR = Mix(tr, 255f, .34f), hiG = Mix(tg, 255f, .34f), hiB = Mix(tb, 255f, .34f);
                    float softR = tr * .92f + 16f, softG = tg * .92f + 16f, softB = tb * .92f + 16f;
                    float veilR = Mix(tr, Look.Back.R, .32f), veilG = Mix(tg, Look.Back.G, .32f), veilB = Mix(tb, Look.Back.B, .32f);
                    lights = new[]
                    {
                        (.14f + .07f * MathF.Sin(t * .13f), .30f + .10f * MathF.Cos(t * .11f), 1f / (.38f * .38f * .22f), Mix(214, tr, .76f * ta), Mix(236, tg, .76f * ta), Mix(246, tb, .76f * ta)),
                        (.50f + .10f * MathF.Sin(t * .09f + 2), .08f + .09f * MathF.Cos(t * .12f + 1), 1f / (.34f * .34f * .22f), Mix(219, hiR, .68f * ta), Mix(243, hiG, .68f * ta), Mix(222, hiB, .68f * ta)),
                        (.84f + .07f * MathF.Cos(t * .10f + 4), .74f + .10f * MathF.Sin(t * .14f + 3), 1f / (.42f * .42f * .22f), Mix(251, softR, .66f * ta), Mix(216, softG, .66f * ta), Mix(218, softB, .66f * ta)),
                        (.30f + .10f * MathF.Cos(t * .08f + 5), .95f + .06f * MathF.Sin(t * .10f), 1f / (.32f * .32f * .22f), Mix(250, veilR, .58f * ta), Mix(240, veilG, .58f * ta), Mix(212, veilB, .58f * ta)),
                    };
                }
                const float invW = 1f / AirW, invH = 1f / AirH, aspect = (float)AirH / AirW;
                for (int y = 0; y < AirH; y++)
                {
                    float ny = (y + .5f) * invH;
                    int row = y * AirW;
                    for (int x = 0; x < AirW; x++)
                    {
                        float nx = (x + .5f) * invW;
                        float r = baseR, gr = baseG, b = baseB;
                        for (int i = 0; i < 4; i++)
                        {
                            var l = lights[i];
                            float dx = nx - l.X, dy = (ny - l.Y) * aspect, k = MathF.Exp(-(dx * dx + dy * dy) * l.InvR2);
                            r += (l.Red - r) * k; gr += (l.Green - gr) * k; b += (l.Blue - b) * k;
                        }
                        float grain = ((x * 97 + y * 57 + x * y * 13) & 15) * (1f / 16f);   // (between two shades: no steps are seen)
                        int ir = Math.Clamp((int)(r + grain), 0, 255), ig = Math.Clamp((int)(gr + grain), 0, 255), ib = Math.Clamp((int)(b + grain), 0, 255);
                        _airPx[row + x] = unchecked((int)0xFF000000) | ir << 16 | ig << 8 | ib;
                    }
                }
                var data = _air.LockBits(new Rectangle(0, 0, AirW, AirH), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                System.Runtime.InteropServices.Marshal.Copy(_airPx, 0, data.Scan0, _airPx.Length);
                _air.UnlockBits(data);
                if (sized) { _airBig?.Dispose(); _airBig = new Bitmap(w, h, PixelFormat.Format32bppPArgb); }
                using var to = Graphics.FromImage(_airBig!);
                to.CompositingMode = CompositingMode.SourceCopy; to.InterpolationMode = InterpolationMode.HighQualityBilinear; to.PixelOffsetMode = PixelOffsetMode.Half;
                using var how = new ImageAttributes(); how.SetWrapMode(WrapMode.TileFlipXY);
                to.DrawImage(_air, new Rectangle(0, 0, w, h), 0, 0, AirW, AirH, GraphicsUnit.Pixel, how);
            }
            var keep = (g.CompositingMode, g.InterpolationMode);
            if (_h.Alpha >= 1) { g.CompositingMode = CompositingMode.SourceCopy; g.DrawImageUnscaled(_airBig!, 0, 0); g.CompositingMode = keep.CompositingMode; }
            else { using var how = new ImageAttributes(); how.SetColorMatrix(new ColorMatrix { Matrix33 = _h.Alpha }); g.DrawImage(_airBig!, new Rectangle(0, 0, w, h), 0, 0, w, h, GraphicsUnit.Pixel, how); }
        }

        // ---- round pictures, kept in the size they are shown

        static readonly Dictionary<(string, string, int, bool), (Bitmap Image, DateTime At)> Faces = new();
        void Face(Graphics g, string picture, string name, string root, float x, float y, float size, bool there)
        {
            int px = Math.Max(8, (int)MathF.Ceiling(size));
            var key = (picture, name, px, there);
            if (!Faces.TryGetValue(key, out var kept) || DateTime.UtcNow - kept.At > TimeSpan.FromMinutes(1))
            {
                if (Faces.Count > 200) { foreach (var f in Faces.Values) f.Image.Dispose(); Faces.Clear(); }
                var made = new Bitmap(px, px, PixelFormat.Format32bppPArgb);
                using (var to = Graphics.FromImage(made))
                using (var letter = new Font(Family, px * .46f, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    to.SmoothingMode = SmoothingMode.AntiAlias; to.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                    Avatar.Round(to, picture, name, root, px, there, letter);
                }
                if (kept.Image != null) kept.Image.Dispose();
                Faces[key] = kept = (made, DateTime.UtcNow);
            }
            if (_h.Alpha >= 1) g.DrawImage(kept.Image, x, y, size, size);
            else { using var how = new ImageAttributes(); how.SetColorMatrix(new ColorMatrix { Matrix33 = _h.Alpha }); g.DrawImage(kept.Image, new[] { new PointF(x, y), new PointF(x + size, y), new PointF(x, y + size) }, new RectangleF(0, 0, px, px), GraphicsUnit.Pixel, how); }
        }

        // ---- the page

        string _screen = "";   // "" the home or, with _tab, a list; "messages", "add", "menu", "options"
        bool _gate;            // nobody is signed in: only that can be done
        string Where => _gate ? "signin" : (_card.Length > 0 ? _more ? "more" : "card" : "") + _screen + _tab + "/" + _guide;
        string _card = "";     // whose card is open
        bool _more;            // ... at its second page
        float _slide;          // the lists: how far down, in units

        public void Paint(Graphics g, int W, int H)
        {
            var v = _link.View;
            Begin();
            float top = _h.HeaderPx * _h.S;   // (0: the whole window is the page's)
            _u = Math.Min(W / 1600f, (H - top) / 900f);
            _w = W; _hh = H;
            _ox = (W - 1600 * _u) / 2; _oy = top + (H - top - 900 * _u) / 2;
            _spots.Clear(); _rounds.Clear(); _markerClip = null;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = _moving ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBilinear;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.TextContrast = 1;
            if (top > 0) g.SetClip(new RectangleF(0, top, W, H - top));
            Air(g, W, H);

            bool guide = _link.Connected && v.State.Length > 0 && (!v.GuideSeen || _guide > 0);
            var row = _card.Length > 0 ? Rows(v).FirstOrDefault(r => Who(r) == _card) : null;
            var game = _screen == "games" ? _games.FirstOrDefault(o => "game:" + o.Id == _card) : null;
            bool setup = _card.StartsWith("setup:") && _setupRelease != null;
            if (_card.Length > 0 && row == null && game == null && !setup) { _card = ""; _more = false; }
            var (wanted, waits, trouble) = _h.Account;
            _busy = _h.Waits != null;
            _gate = wanted || _busy;
            if (_h.Waits is { } at) { guide = true; _card = ""; row = null; game = null; setup = false; Wait(g, at); }
            else if (wanted) { guide = true; _card = ""; row = null; game = null; setup = false; SignIn(g, waits, trouble); }
            else if (guide) Guide(g, v);
            else if (_screen == "options") Options(g, v);
            else if (_screen == "games") Games(g);
            else if (_screen == "catalog") Catalog(g);
            else if (_screen == "downloads") Downloads(g);
            else if (_screen == "steamguide") SteamGuide(g);
            else if (_screen.Length > 0 || _tab != 0) Sheet(g, v);
            else Home(g, v);
            Frame(g);
            if (row != null && !guide)
            {
                PaintMarkerOf(g, false);
                FriendCard(g, v, row);
            }
            if (game != null && !guide) { PaintMarkerOf(g, false); GameCard(g, game); }
            if (setup && !guide) { PaintMarkerOf(g, false); EasySetupCard(g); }
            Marker();
            PaintMarkerOf(g, true);
            Foot(g, v, row != null || game != null || setup);
            string says = _note.Length > 0 ? _note : v.Message.Length > 0 ? v.Message : !_link.Connected ? "Starting Friends..." : "";
            Bubble(g, says);
            g.Restore(state);
            End();
            Painted++; PaintTook += _clock.Elapsed.TotalMilliseconds - _paintedAt * 1000; Told?.Invoke();
        }
        internal static int Painted; internal static double PaintTook; internal static Action? Told;   // (how often and how long: tests\cards, speed)

        // the window's own two buttons, small, at the top right
        void Frame(Graphics g)
        {
            if (_h.HeaderPx > 0) return;
            float d = 34 * _u, y = 24 * _u;
            foreach (var (id, x) in new[] { ("close", _w - 24 * _u - d), ("min", _w - 40 * _u - 2 * d) })
            {
                float on = Sway("frame:" + id, _h.Hover == id ? 1 : 0, 0, 400, 30);
                Fill(g, Color.FromArgb((int)(255 * Math.Clamp(on, 0, 1)), id == "close" ? Look.Red : Look.Line), x, y, d, d, d / 2);
                using var pen = new Pen(_h.A(Mood.Mix(Look.Soft, id == "close" ? Color.White : Look.Ink, Math.Clamp(on, 0, 1))), 2.6f * _u) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                float a = d * .34f, b = d * .66f;
                if (id == "close") { g.DrawLine(pen, x + a, y + a, x + b, y + b); g.DrawLine(pen, x + b, y + a, x + a, y + b); } else g.DrawLine(pen, x + a, y + d / 2, x + b, y + d / 2);
                _h.AddHit(id, x - 6 * _u, y - 6 * _u, d + 12 * _u, d + 12 * _u);
            }
        }

        void PaintMarkerOf(Graphics g, bool live) { if (live) PaintMarker(g, _card.Length > 0 ? "card:" : "mark:"); }

        // Toast notifications appear top-right cleanly under the header divider and auto-dismiss after 4 seconds
        string _bubble = "", _lastNote = "";
        double _noteAt = -100;
        void Bubble(Graphics g, string says)
        {
            double now = _clock.Elapsed.TotalSeconds;
            if (_note != _lastNote) { _lastNote = _note; _noteAt = _note.Length > 0 ? now : -100; }
            if (_note.Length > 0 && now - _noteAt > 4.0) { _note = ""; _lastNote = ""; if (says == _bubble) says = ""; }
            if (says.Length > 0) _bubble = says;
            float up = Sway("bubble", says.Length > 0 ? 1 : 0, 0, 260, 24);
            if (up < .01f || _bubble.Length == 0) return;
            var font = F(20);
            float w = Math.Min(680 * _u, FriendWords.Width(g, UiLocale.Text(_bubble), font) + 56 * _u), h = 46 * _u;
            float x = X(1548) - w, y = Y(146) - 18 * _u * (1 - up);
            int alpha = (int)(236 * Math.Clamp(up, 0, 1));
            Fill(g, Color.FromArgb(alpha, Look.ToastBg), x, y, w, h, h / 2);
            if (Look.Dark) { using var tp = new Pen(_h.A(Color.FromArgb(alpha / 2, Look.Mark)), 1.2f * _u); using var tpath = Pill(x, y, w, h, h / 2); g.DrawPath(tp, tpath); }
            Words(g, _bubble, 20, Color.FromArgb((int)(255 * Math.Clamp(up, 0, 1)), Color.White), x + 22 * _u, y, w - 44 * _u, h);
        }

        void Foot(Graphics g, FriendsView v, bool card)
        {
            using (var line = new Pen(_h.A(Color.FromArgb(card ? 40 : 255, Look.Ink)), Math.Max(1, 1.6f * _u))) g.DrawLine(line, X(50), Y(830), X(1550), Y(830));
            float x = X(1500);
            void Hint(string key, string what, string id)
            {
                var font = F(27);
                float w = FriendWords.Width(g, UiLocale.Text(what), font);
                x -= w;
                Words(g, what, 27, Look.Ink, x, Y(842), w + 4, 46 * _u, 0);
                float d = 36 * _u;
                x -= d + 12 * _u;
                Fill(g, Look.Ink, x, Y(847), d, d, d / 2);
                Words(g, key, 20, Look.Dark ? Look.Back : Color.White, x, Y(847), d, d);
                Place(id, x, Y(840), w + d + 12 * _u, 50 * _u, false);
                x -= 50 * _u;
            }
            bool pad = _pad;
            Hint(pad ? "A" : "\u21b5", "OK", "fr:ok");
            Hint(pad ? "B" : "\u2190", !_gate && (card || _screen.Length > 0 || _tab != 0 || _guide > 0) ? "Back" : "Hide", "fr:leave");
            if (!card && (_focus.StartsWith("fr:game:") || _focus.StartsWith("fr:tile") || _focus.StartsWith("fr:catopen:"))) Hint("X", "Options", "fr:options");
        }
        bool _pad;   // the last press came from a controller

        void Home(Graphics g, FriendsView v)
        {
            // me, and the time
            float drop = Sway("top", 0, -40, 200, 20) * _u;
            string me = "fr:picture";
            float big = Size(me, 0, .05f);
            Scaled(g, X(56), Y(46), 88 * _u, 88 * _u, big, () =>
            {
                Lifted(g, X(56), Y(46) + drop, 88 * _u, 88 * _u, 44 * _u, 0);
                Face(g, v.MyPicture, v.MyName, v.Root, X(61), Y(51) + drop, 78 * _u, true);
            });
            _rounds[me] = 44 * _u;
            Place(me, X(56), Y(46), 88 * _u, 88 * _u);
            Words(g, v.MyName.Length > 0 ? v.MyName : "You", 34, Look.Ink, X(166), Y(66) + drop, 700 * _u, 50 * _u, 0);
            float right = _h.HeaderPx > 0 ? 1510 : 1400;
            Words(g, DateTime.Now.ToString("t"), 34, Look.Ink, X(right - 300), Y(66) + drop, 300 * _u, 50 * _u, 2);

            var rows = v.Friends;
            const float tw = 380, th = 380, step = 410;
            if (rows.Count == 0)
            {
                float into = Sway("empty", 1, .8f, 260, 16);
                Scaled(g, X(500), Y(220), 600 * _u, 340 * _u, into, () =>
                {
                    Lifted(g, X(500), Y(220), 600 * _u, 340 * _u, 26 * _u, .2f);
                    Glyph(g, "add", X(800), Y(320) + 4 * _breath * _u, 90 * _u, Look.Red);
                    Words(g, "Add your first friend", 38, Look.Ink, X(520), Y(420), 560 * _u, 50 * _u);
                    Words(g, "Then you play together here", 26, Look.Soft, X(520), Y(474), 560 * _u, 40 * _u);
                });
                _rounds["fr:go:add"] = 26 * _u;
                Place("fr:go:add", X(500), Y(220), 600 * _u, 340 * _u);
            }
            else
            {
                int at = rows.FindIndex(r => Who(r) == _chosen);
                foreach (var (r, i) in rows.Select((r, i) => (r, i))) if (Marked(For("fr:tile", r))) { at = i; _chosen = Who(r); }
                at = Math.Max(0, at);
                float all = rows.Count * step - 30, first = rows.Count <= 3 ? 800 - all / 2 : 190;
                int from = (int)(_springs.TryGetValue("tiles", out var had) ? MathF.Round(had.To) : 0);
                if (at < from) from = at; else if (at > from + 2) from = at - 2;
                from = Math.Clamp(from, 0, Math.Max(0, rows.Count - 3));
                float slide = Sway("tiles", from, from, 190, 24);
                foreach (int i in Enumerable.Range(0, rows.Count).OrderBy(i => i == at ? 1 : 0))
                {
                    var r = rows[i];
                    float x = X(first + Sway("tile:" + Who(r), i, i + 1.2f, 170, 20) * step - slide * step), y = Y(200);
                    if (x > _w + 420 * _u || x + tw * _u < -420 * _u) continue;
                    string id = For("fr:tile", r);
                    float size = Size(id, i);
                    bool mark = Marked(id) && _card.Length == 0;
                    Scaled(g, x, y, tw * _u, th * _u, size, () => Tile(g, v, r, x, y, tw * _u, th * _u, mark));
                    if (mark) Words(g, r.State.StartsWith("HOST") || r.State.StartsWith("IN AN ARENA") ? "Join " + r.Name : r.Name, 32, Look.Blue, x - 100 * _u, Y(142), (tw + 200) * _u, 44 * _u);
                    _rounds[id] = 12 * _u;
                    Place(id, x, y, tw * _u, th * _u);
                }
                // more of them on a side: a dot for each, the ones shown dark
                if (rows.Count > 3) for (int i = 0; i < Math.Min(rows.Count, 40); i++)
                {
                    float d = 10 * _u, dx = X(800) + (i - (Math.Min(rows.Count, 40) - 1) / 2f) * 22 * _u, near = Math.Clamp(1.6f - Math.Abs(i - 1 - slide), 0, 1);
                    Fill(g, Mood.Mix(Look.Line, Look.Soft, near), dx - d / 2, Y(612) - d / 2, d, d, d / 2);
                }
            }

            var buttons = new List<(string Id, string Glyph, string Name, Color Ink, int Badge)>
            {
                ("fr:go:games", "play", "Games", Look.Red, 0), ("fr:go:messages", "talk", "Messages", Look.Green, v.Friends.Sum(f => f.Unread)), ("fr:go:add", "add", "Add Friend", Color.FromArgb(240, 120, 0), v.Recent.Count(r => r.Ask.Length > 0)),
                ("fr:voice", "mic", "Mic & Sound", Color.FromArgb(0, 137, 220), 0), ("fr:go:menu", "gear", "Settings", Color.FromArgb(92, 92, 98), (v.UpdateTo.Length > 0 ? 1 : 0) + _games.Count(o => o.Newer.Length > 0)),
            };
            if (v.GroupOn && v.VoiceRoom.Length > 0) buttons.Insert(0, ("fr:groupmute" + Mark + v.VoiceRoom + Mark + (v.GroupMuted ? "muted" : "live"), "mic", v.GroupMuted ? "Unmute Me" : "Mute Me", v.GroupMuted ? Look.Red : Look.Green, 0));
            if (v.InviteId.Length > 0) buttons.Insert(0, ("fr:notnow:" + v.InviteId, "block", "Decline", Look.Red, 0));
            if (v.InviteId.Length > 0) buttons.Insert(0, ("fr:accept:" + v.InviteId, "join", "Join " + v.InviteFrom, Look.Blue, 1));
            float gap = 164, x0 = 800 - (buttons.Count - 1) * gap / 2;
            for (int i = 0; i < buttons.Count; i++)
            {
                var b = buttons[i];
                float cx = X(x0 + i * gap), cy = Y(702), d = 108 * _u, x = cx - d / 2, y = cy - d / 2, rise = Sway("rise:" + b.Glyph, 0, 60 + 24 * i, 220, 17) * _u;
                if (b.Id == "fr:go:add" && rows.Count == 0) { }
                float size = Size(b.Id, i, .08f);
                bool mark = Marked(b.Id) && _card.Length == 0;
                Scaled(g, x, y, d, d, size, () =>
                {
                    Lifted(g, x, y + rise, d, d, d / 2, mark ? .5f : 0);
                    Glyph(g, b.Glyph, cx, cy + rise, 56 * _u, b.Ink);
                    if (b.Badge > 0)
                    {
                        float bd = (34 + 3 * _breath) * _u;
                        Fill(g, Look.Red, x + d - bd * .8f, y + rise - bd * .1f, bd, bd, bd / 2);
                        Words(g, b.Badge > 9 ? "9+" : b.Badge.ToString(), 20, Color.White, x + d - bd * .8f, y + rise - bd * .1f, bd, bd);
                    }
                });
                Words(g, b.Name, 23, mark ? Look.Blue : Look.Ink, cx - gap / 2 * _u, Y(770) + rise, gap * _u, 34 * _u);
                _rounds[b.Id] = d / 2;
                if (!_spots.Any(p => p.Id == b.Id)) Place(b.Id, x, y, d, d);
                else _h.AddHit(b.Id, x, y, d, d);
            }
        }

        void Tile(Graphics g, FriendsView v, FriendRow r, float x, float y, float w, float h, bool mark)
        {
            Lifted(g, x, y, w, h, 12 * _u, mark ? 1 : 0);
            bool there = r.Place < 3;
            if (r.Place == 0 && GameArt.Get(r.Art) is { } art)   // what they play, faintly behind them, drifting
            {
                var keep = g.Save();
                using (var shape = Pill(x, y, w, h, 12 * _u)) g.SetClip(shape, CombineMode.Intersect);
                float ah = h * .52f, aw = ah * art.Width / art.Height; if (aw < w * 1.1f) { aw = w * 1.1f; ah = aw * art.Height / art.Width; }
                float drift = (aw - w) * (.5f + (Still ? 0 : .5f * MathF.Sin((float)(_clock.Elapsed.TotalSeconds * .25))));
                using var how = new ImageAttributes(); how.SetColorMatrix(new ColorMatrix { Matrix33 = .30f * _h.Alpha });
                g.DrawImage(art, new[] { new PointF(x - drift, y), new PointF(x - drift + aw, y), new PointF(x - drift, y + ah) }, new RectangleF(0, 0, art.Width, art.Height), GraphicsUnit.Pixel, how);
                using var melt = new LinearGradientBrush(new RectangleF(x, y - 1, w, ah + 2), _h.A(Color.FromArgb(0, Look.Card)), _h.A(Look.Card), LinearGradientMode.Vertical);
                g.FillRectangle(melt, x, y, w, ah + 1);
                g.Restore(keep);
            }
            float bob = mark && !Still ? 3 * _u * (_breath - .5f) : 0, d = 188 * _u, fx = x + (w - d) / 2, fy = y + 44 * _u - bob;
            if (there) { float o = (5 + (r.Place == 0 ? 2.5f * _breath : 0)) * _u; Fill(g, Look.Of(r.Place), fx - o, fy - o, d + 2 * o, d + 2 * o, d / 2 + o); }
            Face(g, r.Picture, r.Name, v.Root, fx, fy, d, there);
            Words(g, r.Name, 36, there ? Look.Ink : Look.Soft, x + 14 * _u, y + 256 * _u, w - 28 * _u, 50 * _u);
            string first = r.Place switch { 0 or 1 => "Online", 2 => "Away", _ => "Offline" }, second = "";
            if (r.Place == 0) (first, second) = (r.Game.Length > 0 ? r.Game : "Playing", r.Doing);
            else if (r.Place == 1 && r.Doing.Length > 0 && r.Doing != "Online") second = r.Doing;
            else if (r.Place == 3 && r.LastOnline.Length > 0) second = r.LastOnline;
            if (second.Length == 0 && r.Place == 0 && r.Since != default) second = Since(r);
            Words(g, first, 25, Look.Of(r.Place), x + 16 * _u, y + (second.Length > 0 ? 302 : 312) * _u, w - 32 * _u, 34 * _u);
            if (second.Length > 0) Words(g, second, 21, Look.Soft, x + 16 * _u, y + 334 * _u, w - 32 * _u, 30 * _u);
            if (r.Favorite) Words(g, "\u2605", 30, Color.FromArgb(245, 178, 0), x + 14 * _u, y + 12 * _u, 40 * _u, 40 * _u);
            if (r.Unread > 0)
            {
                float bd = (46 + 4 * _breath) * _u, bx = x + w - bd - 14 * _u, by = y + 14 * _u;
                Fill(g, Look.Red, bx, by, bd, bd, bd / 2);
                Words(g, r.Unread > 9 ? "9+" : r.Unread.ToString(), 25, Color.White, bx, by, bd, bd);
            }
        }

        static string Since(FriendRow r)
        {
            var d = DateTime.UtcNow - r.Since.ToUniversalTime();
            return d.TotalMinutes < 1 ? "Just started" : d.TotalHours < 1 ? (int)d.TotalMinutes + " min" : (int)d.TotalHours + " h " + d.Minutes + " min";
        }

        // ---- a friend's card

        void FriendCard(Graphics g, FriendsView v, FriendRow r)
        {
            float dark = Math.Clamp(Sway("dim", 1, 0, 200, 28), 0, 1);
            using (var b = new SolidBrush(_h.A(Color.FromArgb((int)(118 * dark), 0, 0, 0)))) g.FillRectangle(b, 0, 0, _w, _hh);
            _spots.Clear();
            _h.AddHit("fr:leave", 0, _h.HeaderPx * _h.S, _w, _hh);

            var acts = _more ? Choices(r).Where(c => c.Id.Length > 0 && !Acts(v, r).Any(a => a.Id == c.Id && a.Id is not ("fr:edit" or "fr:fav"))).ToList() : Acts(v, r).Where(a => a.Id is not ("fr:edit" or "fr:fav")).ToList();
            if (_tab == 0 && !r.Open) acts.RemoveAll(a => a.Id == "fr:join");   // (nothing to join: no button that only says so)
            if (!_more && _tab == 0 && r.Game == "Mario Tennis Fever" && Tennis.Executable(v.TennisExe)) acts.Insert(0, ("fr:tennis", "Open Mario Tennis Fever"));
            if (!_more && _tab == 0 && (r.Game == KartName || r.Doing == "In Mario Kart") && v.KartExe.Length > 0) acts.Insert(0, ("fr:kart", "Hop In"));
            if (!_more && _tab == 0) acts.Insert(acts.Count - 1, ("fr:more", "More"));
            const float w = 600, line = 74;
            float h = 300 + acts.Count * line + 24, x = X(500), y = Y(Math.Max(16, 415 - h / 2));
            float pop = Sway("pop", 1, .72f, 420, 21);
            var keep = g.Save();
            g.TranslateTransform(X(800), y + h * _u / 2); g.ScaleTransform(pop, pop); g.TranslateTransform(-X(800), -y - h * _u / 2);
            Lifted(g, x, y, w * _u, h * _u, 22 * _u, 1);
            float d = 144 * _u;
            Face(g, r.Picture, r.Name, v.Root, X(800) - d / 2, y + (26 - 3 * _breath) * _u, d, r.Place < 3 || _tab != 0);
            Words(g, r.Name, 40, Look.Ink, x + 24 * _u, y + 184 * _u, (w - 48) * _u, 50 * _u);
            string under = _tab == 0 ? r.Place == 0 ? Mood.Line(r) : r.Place == 3 ? r.LastOnline.Length > 0 ? r.LastOnline : "Offline" : r.Place == 2 ? "Away" : "Online" : r.Detail;
            Words(g, under, 25, _tab == 0 ? Look.Of(r.Place) : Look.Soft, x + 24 * _u, y + 234 * _u, (w - 48) * _u, 36 * _u);
            for (int i = 0; i < acts.Count; i++)
            {
                var (id, label) = acts[i];
                string what = For(id, r);
                float ay = y + (292 + i * line) * _u, ax = x + 42 * _u, aw = (w - 84) * _u, ah = (line - 14) * _u;
                bool bad = id is "fr:remove" or "fr:block";
                if (i > 0) using (var pen = new Pen(_h.A(Look.Line), Math.Max(1, 1.4f * _u))) g.DrawLine(pen, ax, ay - 7 * _u, ax + aw, ay - 7 * _u);
                Scaled(g, ax, ay, aw, ah, Size(what, i, .02f), () =>
                {
                    if (Marked(what)) Fill(g, Look.CardHighlight, ax, ay, aw, ah, 8 * _u);
                    Words(g, Plainly(label), 30, bad ? Look.Red : Look.Ink, ax, ay, aw, ah);
                });
                _rounds[what] = 8 * _u;
                Place(what, ax, ay, aw, ah);
            }
            g.Restore(keep);
        }

        /// <summary>"JOIN LOBBY" as "Join": calm words, no shouting</summary>
        internal static string Plainly(string label)
        {
            if (label.StartsWith("JOIN LOBBY")) return "Join";
            if (label is "STAR") return "Favorite";
            if (label is "UNSTAR") return "Not a Favorite";
            if (label is "REMOVE") return "Remove Friend";
            if (label != label.ToUpperInvariant()) return label;
            var words = label.ToLowerInvariant().Split(' ');
            return string.Join(' ', words.Select((w, i) => w.Length == 0 || i > 0 && w is "a" or "at" or "by" or "in" or "my" or "of" or "on" or "the" or "to" or "with" && i > 0 ? w : w is "pc" ? "PC" : char.ToUpperInvariant(w[0]) + w[1..]));
        }

        // ---- the lists behind the buttons

        /// <summary>one line of a list. Kind: 0 a thing to press, 1 a switch that is off, 2 one that is on, 3 a heading</summary>
        readonly record struct Item(string Id, string Name, string Why = "", string Says = "", int Kind = 0, FriendRow? Row = null, string Glyph = "", Color Ink = default);

        (string Title, List<Item> Items, string Empty) Things(FriendsView v)
        {
            var all = new List<Item>();
            void Rowed(IEnumerable<FriendRow> rows, Func<FriendRow, string> why, string id = "fr:tile") { foreach (var r in rows) all.Add(new(For(id, r), r.Name, why(r), r.Unread > 0 ? r.Unread + " new" : "", 0, r)); }
            switch (_screen, _tab)
            {
                case ("messages", _):
                    Rowed(v.Friends.OrderByDescending(f => f.Unread > 0).ThenBy(f => f.Place), r => r.Unread > 0 ? "New message" : r.Place < 3 ? Mood.Line(r) : "Offline", "fr:chat");
                    if (v.Friends.Count > 1)
                    {
                        all.Add(new("", "Group Chat", Kind: 3));
                        all.Add(new("fr:groupchat", "New Group Chat", "Message multiple friends together in one thread", "Create", Glyph: "people", Ink: Look.Blue));
                    }
                    return ("Messages", all, "No friends yet. Add one first.");
                case ("add", _):
                    foreach (var r in v.Recent.Where(r => r.Ask.Length > 0 && r.Detail.StartsWith("wants to be your friend"))) all.Add(new("fr:approve:" + r.Ask, r.Name, "Wants to be your friend", "Approve", 0, r));
                    foreach (var r in v.Steam.Where(r => r.State != "FRIEND").OrderByDescending(r => r.State == "WAITING"))
                        all.Add(new("fr:addsteam:" + r.SteamId, r.Name, r.State == "WAITING" ? "Waits for their Approve. Press to send it again" : "From your Steam friends", r.State == "WAITING" ? "Asked" : "Add", 0, r));
                    if (all.Count > 0) all.Add(new("", "Other Ways", Kind: 3));
                    all.Add(new("fr:mine", "Copy My Code", "Send it to your friend. It holds your internet address: friends only.", Glyph: "copy", Ink: Look.Blue));
                    all.Add(new("fr:add", "Enter a Friend's Code", "Copied already? It is filled in for you.", Glyph: "add", Ink: Color.FromArgb(240, 120, 0)));
                    int asks = v.Recent.Count(r => r.Ask.Length > 0 && !r.Detail.StartsWith("wants to be your friend"));
                    all.Add(new("fr:tab:1", "Recent Players", asks > 0 ? "A friend's PC changed: is it them?" : "People you played with", asks > 0 ? asks + " new" : v.Recent.Count.ToString(), Glyph: "clock", Ink: Look.Red));
                    return ("Add Friend", all, "");
                case ("more", _):
                    foreach (var m in GameLibrary.More.Where(m => !_games.Any(o => o.Repo.Equals(m.Repo, StringComparison.OrdinalIgnoreCase) || o.Name == m.Name)))
                        all.Add(new("fr:web:" + m.Repo, m.Name, m.Why, "Open", Glyph: "down", Ink: Look.Green));
                    return ("Get More", all, "You have them all.");
                case ("updates", _):
                    all.Add(new(v.UpdateTo.Length > 0 ? "fr:update" : "fr:updatelook", "OpenSmash Friends", v.UpdateTo.Length > 0 ? "Version " + v.UpdateTo + " is out. The launcher closes and opens again" : v.AutoUpdate ? "Updates itself" : "Updating by itself is off",
                        v.Update switch { "checking" => "Looking...", "loading" => v.UpdatePercent + "%", "installing" => "Installing...", _ => v.UpdateTo.Length > 0 ? "Update" : "Up to date" }, Glyph: "down", Ink: Look.Green));
                    foreach (var o in _games.Where(o => o.Kind == "Recomp").OrderByDescending(o => o.Newer.Length > 0).ThenBy(o => o.Id != "smash").ThenBy(o => o.Checked != "latest"))
                    {
                        var (why, says) = o.Id == "smash" && v.KeepSays.Length > 0 ? (v.KeepWhy, v.KeepSays) : Updates.Words(o);
                        all.Add(new("fr:gamenew:" + o.Id, o.Name, why, says, Glyph: o.Checked is "norepo" or "noversion" or "noanswer" ? "help" : "play", Ink: o.Newer.Length > 0 ? Look.Green : o.Checked == "latest" ? Look.Blue : Look.Soft));
                    }
                    if (_kartMod is { } kart)
                    {
                        var (why, says) = kart.Words();
                        all.Add(new("fr:kartmod", "Friends in Mario Kart", why, says, Glyph: kart.Out.Length == 0 ? "help" : "people", Ink: kart.Newer ? Look.Green : kart.Out.Length > 0 ? Look.Blue : Look.Soft));
                        if (kart.Back.Length > 0) all.Add(new("fr:kartback", "Go Back to Mario Kart Friends " + kart.Back, "If the new one makes trouble. Your saves and settings stay", "Go Back", Glyph: "clock", Ink: Look.Red));
                    }
                    if (v.KeepBack.Length > 0) all.Add(new("fr:goback", "Go Back to OpenSmash " + v.KeepBack, "If the new one makes trouble. Your saves stay, and the launcher opens again", "Go Back", Glyph: "clock", Ink: Look.Red));
                    foreach (var o in _games.Where(o => o.Kind.StartsWith("Switch"))) all.Add(new("fr:gamenew:" + o.Id, o.Name, "Its updates come from the console it was copied from", "Can't check", Glyph: "help", Ink: Look.Soft));
                    return ("Updates", all, "");
                case ("menu", _):
                    if (v.UpdateTo.Length > 0 || v.Update.Length > 0) all.Add(new("fr:update", v.Update switch { "checking" => "Checking for Updates...", "loading" => "Loading " + v.UpdatePercent + "%", "installing" => "Installing...", _ => "Update Friends to " + v.UpdateTo }, "Your friends and settings stay", "New", Glyph: "down", Ink: Look.Red));
                    int news = _games.Count(o => o.Newer.Length > 0);
                    all.Add(new("fr:go:updates", "Updates", news > 0 ? "New versions are out" : "Friends and all your games", news > 0 ? news + " new" : "", Glyph: "down", Ink: Look.Green));
                    all.Add(new("fr:theme", "Appearance", $"Day/Night frosted theme (currently {(Look.Dark ? "Dark" : "Light")})", Look.ModeLabel, Glyph: "star", Ink: Look.Mark));
                    all.Add(new("fr:sources", "Manage Sources", "Custom GitHub, RSS, and JSON game feeds", Glyph: "down", Ink: Look.Blue));
                    all.Add(new("fr:voice", "Mic & Sound", "Choose your microphone and speakers", Glyph: "mic", Ink: Color.FromArgb(0, 137, 220)));
                    all.Add(new("fr:tab:5", "Friends Settings", "Who sees you, sounds, voice chat, notices", Glyph: "people", Ink: Look.Green));
                    all.Add(new("fr:tab:4", "Best Setup", "The best settings for this PC", Glyph: "star", Ink: Color.FromArgb(245, 160, 0)));
                    all.Add(new("fr:tab:2", "Blocked Players", "", v.Blocked.Count > 0 ? v.Blocked.Count.ToString() : "", Glyph: "block", Ink: Look.Red));
                    if (v.SteamApp.Length > 0)
                    {
                        bool bad = v.SteamApp.StartsWith("trouble ");
                        all.Add(new("fr:fixsteam", bad || v.SteamApp == "restart" ? "Fix Steam" : "Steam", bad ? v.SteamApp[8..] : v.SteamApp switch { "busy" => "One moment...", "ready" => "Smash is in your Steam library", _ => "Smash is missing there. Steam closes and opens again once" },
                            v.SteamApp switch { "ready" => "Set", "busy" => "", _ => "Fix" }, Glyph: "play", Ink: Look.Green));
                        if (bad) all.Add(new("fr:steamguide", "Add It to Steam Yourself", "Four small steps, with pictures", Glyph: "help", Ink: Look.Blue));
                    }
                    if (_h.SignedInAs is { Length: > 0 } me) all.Add(new("fr:signout", "Account", "Signed in as " + me, "Sign Out", Glyph: "people", Ink: Look.Blue));
                    all.Add(new("fr:guide:1", "How It Works", "Three short pages", Glyph: "help", Ink: Look.Blue));
                    all.Add(new("fr:bugform", "Report a Problem", "Tell the maker of Friends what went wrong", Glyph: "talk", Ink: Color.FromArgb(240, 120, 0)));
                    all.Add(new("fr:go:options", "All Options", "Everything OpenSmash itself can do", Glyph: "gear", Ink: Color.FromArgb(92, 92, 98)));
                    return ("Settings", all, "");
                case (_, 1): Rowed(v.Recent, r => r.Detail); return ("Recent Players", all, "People you played with appear here.");
                case (_, 2): Rowed(v.Blocked, r => r.Detail); return ("Blocked Players", all, "Nobody is blocked.");
                case (_, 3): Rowed(v.Steam, r => r.Detail); return ("Steam Friends", all, "No Steam friends found on this PC. Sign in to Steam first.");
                case (_, 4):
                    foreach (bool graphics in new[] { false, true })
                    {
                        var rows = v.Tune.Where(r => r.Graphics == graphics).ToList();
                        if (rows.Count == 0) continue;
                        bool best = rows.All(r => r.Now == r.Best || r.Fine);
                        all.Add(new("", graphics ? "Graphics" : "Online", graphics ? v.Pc : "", Kind: 3));
                        if (graphics) all.Add(new("fr:tunescan", "Look at My PC", "Finds the best graphics for it"));
                        if (!graphics || v.Pc.Length > 0) all.Add(new("fr:tunebest:" + (graphics ? "graphics:" : "net:") + Tune.Plan(v.Tune, graphics), "Use the Best", "", best ? "Set" : "Not set"));
                        foreach (var r in rows) all.Add(new(r.Next.Length > 0 ? "fr:tune:" + r.Key + ":" + r.Now : "", Plainly(r.Label), r.BestShown.Length > 0 && v.Pc.Length > 0 ? "Best: " + Plainly(r.BestShown) + ". " + r.Why : r.Why, Plainly(r.Shown)));
                    }
                    return ("Best Setup", all, "Start the game once: it makes its settings then.");
                default:
                    foreach (var s in Switches(v)) all.Add(new(s.Id, Plainly(s.Title), s.Why, s.Says.Length > 0 ? Plainly(s.Says) : "", s.Says.Length > 0 ? 0 : s.On ? 2 : 1));
                    all.Add(new("", "Tools", Kind: 3));
                    all.Add(new("fr:update", "Check for Updates", v.Version.Length > 0 ? "You have " + v.Version : ""));
                    all.Add(new("fr:test", "Test My Connection", "Can friends reach this PC?"));
                    all.Add(new("fr:soundtest", "Test the Sounds"));
                    all.Add(new("fr:export", "Copy My Friends List"));
                    all.Add(new("fr:import", "Add From a Copied List"));
                    all.Add(new("fr:reportcopy", "Copy a Report", "About problems, to read or send"));
                    return ("Friends Settings", all, "");
            }
        }

        void Title(Graphics g, string title)
        {
            float drop = Sway("title:" + title, 0, -30, 240, 20) * _u;
            Words(g, title, 46, Look.Ink, X(100), Y(40) + drop, 1400 * _u, 80 * _u);
            using var line = new Pen(_h.A(Look.Ink), Math.Max(1, 1.6f * _u));
            g.DrawLine(line, X(50), Y(136), X(1550), Y(136));
        }

        void Sheet(Graphics g, FriendsView v)
        {
            var (title, items, empty) = Things(v);
            Title(g, title);
            if (items.Count == 0) { Words(g, empty, 30, Look.Soft, X(200), Y(400), 1200 * _u, 60 * _u); return; }
            const float top = 156, room = 660, x0 = 260, w = 1080;
            float High(Item i) => i.Kind == 3 ? 62 : 96;
            float whole = items.Sum(High), at = 0, most = Math.Max(0, whole - room);
            foreach (var i in items)   // (what is marked is always in sight)
            {
                float hi = High(i);
                if (i.Id.Length > 0 && Marked(i.Id) && _steer) { if (at - 62 < _slide) _slide = at - 62; else if (at + hi + 30 > _slide + room) _slide = at + hi + 30 - room; }
                at += hi;
            }
            _steer = false;
            _slide = Math.Clamp(_slide, 0, most);
            float slide = Sway("slide", _slide, _slide, 260, 30), y = top - slide;
            if (_card.Length == 0) _markerClip = new RectangleF(0, Y(140), _w, Y(824) - Y(140));
            var keep = g.Save();
            g.SetClip(new RectangleF(0, Y(140), _w, Y(824) - Y(140)), CombineMode.Intersect);
            int n = 0;
            foreach (var it in items)
            {
                float hi = High(it), iy = y;
                y += hi;
                float inX = Sway("in:" + title + n, 0, 90 + 26 * Math.Min(n, 9), 230, 23);
                n++;
                if (iy + hi < 120 || iy > 840) { if (it.Id.Length > 0) _spots.Add(new(it.Id, new RectangleF(X(x0), Y(iy), w * _u, (hi - 12) * _u))); continue; }
                float x = X(x0 + inX), yy = Y(iy);
                if (it.Kind == 3) { Words(g, it.Name, 30, Look.Blue, x + 6 * _u, yy + 8 * _u, 260 * _u, 46 * _u, 0); if (it.Why.Length > 0) Words(g, it.Why, 20, Look.Soft, x + 220 * _u, yy + 8 * _u, (w - 220) * _u, 46 * _u, 2); continue; }
                float rh = (hi - 12) * _u, rw = w * _u;
                Scaled(g, x, yy, rw, rh, it.Id.Length > 0 ? Size(it.Id, 0, .012f) : 1, () => OneItem(g, v, it, x, yy, rw, rh));
                if (it.Id.Length == 0) continue;
                _rounds[it.Id] = 12 * _u;
                float a = Math.Max(yy, Y(140)), b = Math.Min(yy + rh, Y(824));
                if (b > a) _h.AddHit(it.Id, X(x0), a, rw, b - a);
                _spots.Add(new(it.Id, new RectangleF(X(x0), yy, rw, rh)));
            }
            g.Restore(keep);
            if (most > 0)
            {
                float high = room * _u, thumb = Math.Max(50 * _u, high * room / whole);
                Fill(g, Look.Line, X(1400), Y(top), 8 * _u, high, 4 * _u);
                Fill(g, Look.Soft, X(1400), Y(top) + (high - thumb) * slide / most, 8 * _u, thumb, 4 * _u);
            }
        }
        bool _steer;   // the marker was moved by a key: the list follows it

        void OneItem(Graphics g, FriendsView v, Item it, float x, float y, float w, float h)
        {
            Lifted(g, x, y, w, h, 12 * _u, it.Id.Length > 0 && Marked(it.Id) ? .6f : 0);
            float tx = x + 28 * _u, right = x + w - 28 * _u;
            if (it.Row is { } r)
            {
                bool there = _tab == 0 && r.Place < 3 || r.Up || _tab != 0;
                Face(g, r.Picture, r.Name, v.Root, x + 14 * _u, y + 8 * _u, h - 16 * _u, there);
                tx = x + h + 14 * _u;
            }
            else if (it.Glyph.Length > 0) { Glyph(g, it.Glyph, x + 50 * _u, y + h / 2, 44 * _u, it.Ink); tx = x + 96 * _u; }
            if (it.Kind is 1 or 2)
            {
                float kw = 74 * _u, kh = 40 * _u, kx = right - kw, ky = y + (h - kh) / 2, on = Sway("switch:" + Same(it.Id), it.Kind - 1, it.Kind - 1, 420, 22), k = Math.Clamp(on, 0, 1);
                Fill(g, Mood.Mix(Look.Off, Look.Mark, k), kx, ky, kw, kh, kh / 2);
                float d = kh - 8 * _u;
                Fill(g, Color.White, kx + 4 * _u + (kw - kh) * on, ky + 4 * _u, d, d, d / 2);
                right = kx - 24 * _u;
            }
            else if (it.Says.Length > 0)
            {
                bool news = it.Says.EndsWith("new") || it.Says == "New";
                var font = F(25);
                float sw = Math.Min(420 * _u, FriendWords.Width(g, UiLocale.Text(it.Says), font));
                if (news) Fill(g, Look.Red, right - sw - 28 * _u, y + h / 2 - 20 * _u, sw + 28 * _u, 40 * _u, 20 * _u);
                Words(g, it.Says, 25, news ? Color.White : it.Says is "Set" ? Look.Green : Look.Blue, right - sw - (news ? 14 : 0) * _u, y, sw + 2, h, 0);
                right -= sw + 40 * _u;
            }
            bool two = it.Why.Length > 0;
            Words(g, it.Name, 29, Look.Ink, tx, y + (two ? 9 : 0) * _u, right - tx, two ? 38 * _u : h, 0);
            if (two) Words(g, it.Why, 20, Look.Soft, tx, y + 46 * _u, right - tx, 28 * _u, 0, false);
        }

        // ---- all options: the launcher's own pages

        void Options(Graphics g, FriendsView v)
        {
            Title(g, "All Options");
            var all = _h.Pages;
            const float w = 600, h = 118, gx = 20, gy = 12;
            for (int i = 0; i < all.Count; i++)
            {
                var (id, name, why) = all[i];
                bool alone = i == all.Count - 1 && all.Count % 2 == 1;
                float x = X(alone ? 500 : 190 + i % 2 * (w + gx)), y = Y(164 + i / 2 * (h + gy));
                string what = "fr:page:" + id;
                Scaled(g, x, y, w * _u, h * _u, Size(what, i, .02f), () =>
                {
                    Lifted(g, x, y, w * _u, h * _u, 12 * _u, Marked(what) ? .6f : 0);
                    Words(g, name, 34, Look.Ink, x + 20 * _u, y + 18 * _u, (w - 40) * _u, 48 * _u);
                    Words(g, why, 23, Look.Soft, x + 20 * _u, y + 66 * _u, (w - 40) * _u, 34 * _u);
                });
                _rounds[what] = 12 * _u;
                Place(what, x, y, w * _u, h * _u);
            }
        }

        // ---- signs, drawn with round strokes

        void Glyph(Graphics g, string sign, float cx, float cy, float size, Color color)
        {
            float u = size / 24;
            using var ink = new SolidBrush(_h.A(color));
            using var pen = new Pen(_h.A(color), 2.6f * u) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            using var gap = new SolidBrush(_h.A(Look.Card));
            PointF P(float x, float y) => new(cx + x * u, cy + y * u);
            void Dot(Brush b, float x, float y, float r) => g.FillEllipse(b, cx + (x - r) * u, cy + (y - r) * u, 2 * r * u, 2 * r * u);
            void Box(float x, float y, float w, float h, float r) { using var p = Pill(cx + x * u, cy + y * u, w * u, h * u, r * u); g.FillPath(ink, p); }
            switch (sign)
            {
                case "play": g.FillPolygon(ink, new[] { P(-6, -9), P(10, 0), P(-6, 9) }); pen.Width = 3.4f * u; g.DrawPolygon(pen, new[] { P(-6, -9), P(10, 0), P(-6, 9) }); break;
                case "join": g.DrawLine(pen, P(-9, 0), P(6, 0)); g.DrawLines(pen, new[] { P(0, -6), P(6, 0), P(0, 6) }); g.DrawLines(pen, new[] { P(4, -10), P(11, -10), P(11, 10), P(4, 10) }); break;
                case "talk": g.FillEllipse(ink, cx - 12 * u, cy - 10 * u, 24 * u, 17 * u); g.FillPolygon(ink, new[] { P(-8, 3), P(-7, 12), P(1, 6) }); break;
                case "add": Dot(ink, -3, -6, 5); Box(-12, 1, 18, 10, 5); g.DrawLine(pen, P(9, -8), P(9, 0)); g.DrawLine(pen, P(5, -4), P(13, -4)); break;
                case "people": Dot(ink, -5, -5, 4.4f); Box(-12, 1.5f, 14, 9, 4.5f); Dot(ink, 6, -4, 3.8f); Box(4, 2.5f, 9, 8, 4); break;
                case "mic": Box(-4.5f, -12, 9, 15, 4.5f); g.DrawArc(pen, cx - 8.5f * u, cy - 9 * u, 17 * u, 16 * u, 10, 160); g.DrawLine(pen, P(0, 7.5f), P(0, 11.5f)); break;
                case "gear":
                    for (int i = 0; i < 8; i++) { double a = i * Math.PI / 4 + (Still ? 0 : _clock.Elapsed.TotalSeconds * .12 % (Math.PI * 2)); Dot(ink, (float)Math.Cos(a) * 8.6f, (float)Math.Sin(a) * 8.6f, 3); }
                    Dot(ink, 0, 0, 8.6f); Dot(gap, 0, 0, 3.6f); break;
                case "copy": Box(-9, -10, 13, 15, 3); using (var p = Pill(cx - 4 * u, cy - 5 * u, 13 * u, 15 * u, 3 * u)) { g.FillPath(gap, p); g.DrawPath(pen, p); } break;
                case "clock": Dot(ink, 0, 0, 11); pen.Color = _h.A(Look.Card); g.DrawLines(pen, new[] { P(0, -6), P(0, 0), P(4.5f, 3) }); break;
                case "down": g.DrawLine(pen, P(0, -10), P(0, 4)); g.DrawLines(pen, new[] { P(-6, -1), P(0, 5), P(6, -1) }); g.DrawLine(pen, P(-9, 11), P(9, 11)); break;
                case "star": { var p = new PointF[10]; for (int i = 0; i < 10; i++) { double a = -Math.PI / 2 + i * Math.PI / 5, r = i % 2 == 0 ? 11 : 4.8; p[i] = P((float)(Math.Cos(a) * r), (float)(Math.Sin(a) * r)); } g.FillPolygon(ink, p); pen.Width = 1.6f * u; g.DrawPolygon(pen, p); break; }
                case "block": g.DrawEllipse(pen, cx - 10 * u, cy - 10 * u, 20 * u, 20 * u); g.DrawLine(pen, P(-7, 7), P(7, -7)); break;
                case "help": Dot(ink, 0, 0, 11); Words(g, "?", 0.72f * size / _u, Look.Card, cx - 12 * u, cy - 12 * u, 24 * u, 24 * u); break;
                case "check": pen.Width = 3.6f * u; g.DrawLines(pen, new[] { P(-9, 0), P(-3, 7), P(10, -7) }); break;
            }
        }
    }
}
