// SPDX-License-Identifier: GPL-3.0-or-later
// Friends' own notification: an invite (JOIN and NOT NOW), and everything else that Friends tells, at the bottom right. It never
// takes the focus or the keyboard.
#nullable enable
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace OpenSmash.Launcher
{
    sealed class InviteCard : Form
    {
        static readonly List<InviteCard> Open = new();
        /// <summary>ms; then it goes (an invite waits at its tray icon and on the FRIENDS page). 0: it stays until it is taken away</summary>
        public int Lives { get; set; } = 20000;
        readonly int _place;   // (counted from the bottom)
        readonly string _who;
        readonly Action _join;
        readonly float _s;
        readonly RectangleF _yes, _no;
        readonly System.Windows.Forms.Timer _clock = new() { Interval = 15 };
        readonly Point _home;
        readonly (float X, float Y, float Fast, float Size, float From)[] _sparks;
        int _hot, _down;
        float _hotYes, _hotNo, _lightX, _lightY, _left = 1;   // (_left: of its time)
        long _born, _then, _end = -1;   // (_end: when it began to go)
        bool _joined;
        PointF _light;

        /// <summary>the friend's picture, and the folder of the fighters' icons</summary>
        public string Picture { get; set; } = "";
        public string Root { get; set; } = "";
        /// <summary>a smaller line under "invites you to play"</summary>
        public string Extra { get; set; } = "";
        public string Says { get; set; } = "invites you to play Smash";
        public string Yes { get; set; } = "JOIN";
        public string No { get; set; } = "NOT NOW";
        public Color Tint { get; set; } = Theme.Accent;
        /// <summary>a press beside the buttons; null: it does nothing</summary>
        public Action? Opened { get; set; }
        /// <summary>the second button; null: it only goes away</summary>
        public Action? Refused { get; set; }
        /// <summary>an invite is worth a "LET'S GO!"</summary>
        public bool Cheers { get; set; } = true;
        /// <summary>a button was pressed: the game's own sound for it (yes: chosen, no: back)</summary>
        public Action<bool>? Pressed { get; set; }

        public InviteCard(string who, Icon icon, Action join)
        {
            _who = who;
            _join = join;
            var screen = Screen.PrimaryScreen!;
            _s = Theme.MonitorScale(screen);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            BackColor = Theme.Bg2;
            Icon = icon;
            Text = "OpenSmash invite";
            Size = new Size((int)(420 * _s), Tall(_s));
            float h = 44 * _s, y = Height - h - 20 * _s, all = Width - 52 * _s;
            _yes = new RectangleF(20 * _s, y, all * .62f, h);
            _no = new RectangleF(32 * _s + all * .62f, y, all * .38f, h);
            int gap = Gap(_s);
            while (Open.Any(c => c._place == _place)) _place++;   // (the lowest place that is free: one below may have closed)
            Location = _home = new Point(screen.WorkingArea.Right - Width - gap, screen.WorkingArea.Bottom - (Height + gap) * (_place + 1));
            var random = new Random();
            _sparks = Enumerable.Range(0, 16).Select(_ => ((float)random.NextDouble(), (float)random.NextDouble(), .05f + .1f * (float)random.NextDouble(), 1.2f + 2.2f * (float)random.NextDouble(), (float)random.NextDouble() * 6)).ToArray();
            _light = new PointF(Width * .2f, 0);
            (_lightX, _lightY) = (_light.X, _light.Y);
            _clock.Tick += (s, e) => Step();
            Open.Add(this);
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Modern.Round(this); }
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            _born = _then = Environment.TickCount64;
            AccessibleName = _who + " " + Says;
            if (!Sheet.Still) { Opacity = 0; Left = _home.X + (int)(60 * _s); }
            _clock.Start();
        }

        static float Back(float t) { t = Math.Clamp(t, 0, 1) - 1; return 1 + 2.4f * t * t * t + 1.4f * t * t; }   // (a little too far, then back)

        void Step()
        {
            long now = Environment.TickCount64;
            float ms = Math.Clamp(now - _then, 0, 100);
            _then = now;
            if (_end >= 0)
            {
                float t = (now - _end) / (_joined ? 620f : 200f), go = _joined ? Math.Clamp((t - .55f) / .45f, 0, 1) : Math.Clamp(t, 0, 1);
                Opacity = 1 - go;
                Location = new Point(_home.X + (int)(go * go * (_joined ? 0 : 60) * _s), _home.Y - (int)(go * go * (_joined ? 26 : 0) * _s));
                if (t >= 1) { _clock.Stop(); Close(); return; }
            }
            else
            {
                float t = (now - _born) / 420f;
                if (!Sheet.Still && t < 1.2f) { Opacity = Math.Clamp(t * 2.2f, 0, 1); Left = _home.X + (int)(60 * _s * (1 - Back(t))); }
                if (_hot == 0 && Lives > 0) _left -= ms / Lives;   // (it waits while the mouse is on a button)
                if (_left <= 0) { Leave(); return; }
            }
            float part = 1 - MathF.Pow(.74f, ms / 16f);
            _hotYes += ((_hot == 1 ? 1 : 0) - _hotYes) * part; _hotNo += ((_hot == 2 ? 1 : 0) - _hotNo) * part;
            _lightX += (_light.X - _lightX) * part * .5f; _lightY += (_light.Y - _lightY) * part * .5f;
            Invalidate();
        }

        /// <summary>it goes away, moving</summary>
        public void Leave()
        {
            if (Sheet.Still || !Visible) { Close(); return; }
            if (_end < 0) { _end = Environment.TickCount64; _then = _end; _clock.Start(); }
        }

        static int Tall(float s) => (int)(172 * s);
        static int Gap(float s) => (int)(16 * s);
        /// <summary>how many whole cards stand above each other on a screen of this height at this scale</summary>
        static int Places(int height, float s) => height / (Tall(s) + Gap(s));
        /// <summary>whether one more fits: with fewer open than places, the lowest free one is on the screen</summary>
        public static bool Fits() => Screen.PrimaryScreen is { } screen && Open.Count < Places(screen.WorkingArea.Height, Theme.MonitorScale(screen));

        /// <summary>whether a window may come up now: not over a full-screen game or film, nor in quiet time</summary>
        public static bool Welcome() => SHQueryUserNotificationState(out int state) == 0 && state == 5 && !Covered();   // QUNS_ACCEPTS_NOTIFICATIONS

        /// <summary>a sound may be heard: beside another game too. Not on a locked PC, nor in Windows' quiet time</summary>
        public static bool Hears() => SHQueryUserNotificationState(out int state) != 0 || state is not (1 or 6);

        // Windows does not notice every borderless game: a window without a frame over a whole screen is one too.
        static bool Covered()
        {
            nint w = GetForegroundWindow();
            if (w == 0 || w == GetShellWindow() || !GetWindowRect(w, out var r) || (GetWindowLong(w, -16) & 0xC00000) == 0xC00000) return false;   // (WS_CAPTION)
            var name = new System.Text.StringBuilder(64);
            GetClassName(w, name, 64);
            if (name.ToString() is "WorkerW" or "Progman") return false;   // (the desktop)
            GetWindowThreadProcessId(w, out int id);
            try { using var p = System.Diagnostics.Process.GetProcessById(id); if (id == Environment.ProcessId || p.ProcessName.Equals("OpenSmash", StringComparison.OrdinalIgnoreCase)) return false; }   // (the launcher over the whole screen)
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }
            var all = Screen.FromHandle(w).Bounds;
            return r.L <= all.Left && r.T <= all.Top && r.R >= all.Right && r.B >= all.Bottom;
        }
        [StructLayout(LayoutKind.Sequential)] struct Edges { public int L, T, R, B; }
        [DllImport("user32.dll")] static extern nint GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out int process);
        [DllImport("user32.dll")] static extern nint GetShellWindow();
        [DllImport("user32.dll")] static extern bool GetWindowRect(nint window, out Edges r);
        [DllImport("user32.dll")] static extern int GetWindowLong(nint window, int what);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint window, System.Text.StringBuilder name, int size);
        [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);

        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80 | 0x8; return p; }   // NOACTIVATE, TOOLWINDOW, TOPMOST
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = 3; return; }   // WM_MOUSEACTIVATE: MA_NOACTIVATE
            base.WndProc(ref m);
        }

        int At(Point p) => _end >= 0 ? 0 : _yes.Contains(p) ? 1 : _no.Contains(p) ? 2 : 0;
        protected override void OnMouseMove(MouseEventArgs e) { _light = e.Location; Hot(At(e.Location)); base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _light = new PointF(Width * .2f, 0); _down = 0; Hot(0); base.OnMouseLeave(e); }
        void Hot(int at) { if (at == _hot) return; _hot = at; Cursor = at > 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = e.Button == MouseButtons.Left ? At(e.Location) : 0; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = 0; base.OnMouseUp(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (_end >= 0 || e.Button != MouseButtons.Left) return;
            int at = At(e.Location);
            if (at == 0) { if (Opened != null) { Leave(); Opened(); } return; }
            _joined = at == 1 && Cheers;
            Pressed?.Invoke(at == 1);
            Leave();
            if (at == 1) _join(); else Refused?.Invoke();
        }

        // Layers, from the back: a warm light that follows the mouse, sparks that rise, the friend's picture large and faint, the
        // picture itself in rings that go outwards, the words, the buttons with a gleam that runs over JOIN, the time that is left.
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Modern.Smooth(g);
            float s = _s, W = Width, H = Height;
            var second = Tint == Theme.Accent ? Theme.Warn : Modern.Mix(Tint, Color.White, .45f);
            bool still = Sheet.Still;
            float now = still ? 1.4f : (Environment.TickCount64 - _born) / 1000f;
            using (var ground = new LinearGradientBrush(new RectangleF(0, 0, W, H), Modern.Mix(Theme.Bg2, Tint, .34f), Theme.Bg, 28f)) g.FillRectangle(ground, 0, 0, W, H);
            void Glow(float x, float y, float r, Color c, float strong)
            {
                using var path = new GraphicsPath();
                path.AddEllipse(x - r, y - r, 2 * r, 2 * r);
                using var b = new PathGradientBrush(path) { CenterColor = Color.FromArgb((int)(255 * strong), c), SurroundColors = new[] { Color.FromArgb(0, c) } };
                g.FillPath(b, path);
            }
            Glow(_lightX, _lightY, 190 * s, Tint, .34f);
            Glow(W * .92f, H * .1f, 130 * s, second, .10f + .05f * MathF.Sin(now * 1.7f));
            var state = g.Save();
            using (var huge = Theme.Body(120 * s, true)) Avatar.Draw(g, Picture, _who, Root, W - 150 * s + 5 * s * MathF.Sin(now * .9f) - (_lightX - W / 2) * .02f, -34 * s + 4 * s * MathF.Cos(now * .7f), 178 * s, true, Color.Transparent, huge, c => Color.FromArgb(c.A * 30 / 255, c));
            g.Restore(state);
            foreach (var (x, y, fast, size, from) in _sparks)
            {
                float up = (y + now * fast) % 1, a = MathF.Sin(up * MathF.PI) * (.35f + .3f * MathF.Sin(now * 3 + from));
                if (a <= 0) continue;
                using var b = new SolidBrush(Color.FromArgb((int)(255 * a), Modern.Mix(Tint, second, x)));
                g.FillEllipse(b, x * W + 8 * s * MathF.Sin(now + from), H * (1 - up), size * s, size * s);
            }

            float face = 60 * s, fx = 22 * s, fy = 22 * s;
            for (int i = 0; i < 2; i++)
            {
                float t = (now / 1.8f + i * .5f) % 1, more = 16 * s * t;
                using var ring = new Pen(Color.FromArgb((int)(150 * (1 - t) * (1 - t)), Tint), 2 * s);
                using var shape = Theme.RoundRect(fx - more, fy - more, face + 2 * more, face + 2 * more, face * .18f + more);
                g.DrawPath(ring, shape);
            }
            using (var letter = Theme.Body(face * .5f, true)) Avatar.Draw(g, Picture, _who, Root, fx, fy, face, true, Tint, letter, c => c);

            float tx = fx + face + 18 * s, w = W - tx - 18 * s;
            using var big = Theme.Body(21 * s, true);
            using var small = Theme.Body(15 * s);
            using var tiny = Theme.Body(12.5f * s);
            FriendWords.Label(g, _who, big, Theme.Text, tx, 22 * s, 30 * s, w);
            string says = _joined ? "Here we go!" : Says;
            var words = Modern.Mix(Theme.Muted, Theme.Text, .4f);
            if (Extra.Length == 0 && g.MeasureString(says, small).Width > w) FriendWords.Wrapped(g, says, small, words, tx, 52 * s, 22 * s, w, 2);   // (a longer message)
            else FriendWords.Label(g, says, small, words, tx, 51 * s, 24 * s, w);
            if (Extra.Length > 0) FriendWords.Wrapped(g, Extra, tiny, second, tx, 73 * s, 16 * s, w, 2);

            // ---- JOIN stands out of the card: a shadow, a light edge above, and it goes in when it is pressed
            void Press(RectangleF r, string label, bool main, float hot, bool down)
            {
                float lift = down ? 0 : (main ? 2 : 1) * s + 2 * s * hot, round = 13 * s;
                if (main) Modern.Fill(g, new RectangleF(r.X - 4 * s, r.Y - 2 * s, r.Width + 8 * s, r.Height + 9 * s), round + 4 * s, Color.FromArgb((int)(36 + 40 * hot + 14 * MathF.Sin(now * 3)), Tint));
                Modern.Fill(g, new RectangleF(r.X, r.Y + 3 * s, r.Width, r.Height), round, main ? Modern.Mix(Tint, Color.Black, .62f) : Color.FromArgb(120, 0, 0, 0));
                var top = new RectangleF(r.X, r.Y - lift + (down ? 2 * s : 0), r.Width, r.Height);
                using (var shape = Theme.RoundRect(top.X, top.Y, top.Width, top.Height, round))
                {
                    using var fill = new LinearGradientBrush(new RectangleF(top.X, top.Y - 1, top.Width, top.Height + 2), main ? Modern.Mix(Tint, Color.White, .2f + .12f * hot) : Color.FromArgb(255, 58, 58, 65), main ? Modern.Mix(Tint, Color.Black, .18f) : Color.FromArgb(255, 36, 36, 41), LinearGradientMode.Vertical);
                    g.FillPath(fill, shape);
                    if (main)
                    {
                        var kept = g.Save();
                        g.SetClip(shape, CombineMode.Intersect);
                        float run = (now % 2.6f) / 2.6f * 2.2f - .5f, gx = top.X + top.Width * run, gw = 46 * s;
                        g.TranslateTransform(gx, top.Y);
                        g.MultiplyTransform(new Matrix(1, 0, -.4f, 1, 0, 0));
                        using var gleam = new LinearGradientBrush(new RectangleF(-1, 0, gw + 2, top.Height), Color.Transparent, Color.Transparent, LinearGradientMode.Horizontal)
                        { InterpolationColors = new ColorBlend { Positions = new[] { 0, .5f, 1 }, Colors = new[] { Color.FromArgb(0, 255, 255, 255), Color.FromArgb(95, 255, 255, 255), Color.FromArgb(0, 255, 255, 255) } } };
                        g.FillRectangle(gleam, 0, 0, gw, top.Height);
                        g.Restore(kept);
                    }
                    using var edge = new LinearGradientBrush(new RectangleF(top.X, top.Y - 1, top.Width, top.Height + 2), Color.FromArgb(main ? 130 : 60, 255, 255, 255), Color.FromArgb(8, 255, 255, 255), LinearGradientMode.Vertical);
                    using var pen = new Pen(edge, 1.2f * s);
                    g.DrawPath(pen, shape);
                }
                using var f = Theme.Body((main ? 17 : 13) * s, true);
                Theme.DrawText(g, label, f, main ? Color.White : Modern.Mix(Theme.Muted, Color.White, hot), top.X, top.Y, top.Width, top.Height, StringAlignment.Center);
            }
            Press(_yes, _joined ? "LET'S GO!" : Yes, true, _hotYes, _down == 1 || _joined);
            Press(_no, No, false, _hotNo, _down == 2);
            float time = Lives > 0 ? Math.Clamp(_left, 0, 1) : 1;
            using (var line = new LinearGradientBrush(new RectangleF(-1, 0, W + 2, 4), Tint, second, LinearGradientMode.Horizontal)) g.FillRectangle(line, 0, H - 3 * s, W * time, 3 * s);
            if (_joined && _end >= 0)
            {   // (a flash of light goes over the whole card)
                float t = Math.Clamp((Environment.TickCount64 - _end) / 350f, 0, 1);
                Glow(_yes.X + _yes.Width / 2, _yes.Y + _yes.Height / 2, (40 + 420 * t) * s, Color.White, .55f * (1 - t));
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _clock.Dispose(); Open.Remove(this); }
            base.Dispose(disposing);
        }
    }
}
