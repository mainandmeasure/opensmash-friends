// SPDX-License-Identifier: GPL-3.0-or-later
// Friends' own notification on the Windows desktop: an invite (Join and Not Now), and everything else that Friends tells, at the
// top right, in the same look as the home. It never takes the focus or the keyboard.
#nullable enable
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace OpenSmash.Launcher
{
    /// <summary>how a notice looks, wherever it is drawn. All sizes at scale 1</summary>
    static class Banner
    {
        public const float Wide = 480, High = 148;
        public static RectangleF Yes(float s) => new(140 * s, 96 * s, 178 * s, 38 * s);
        public static RectangleF No(float s) => new(330 * s, 96 * s, 130 * s, 38 * s);

        /// <summary>as the game shows it: a picture of 768 x 240 with the notice in the middle</summary>
        public static Bitmap Picture(string who, string says, string extra, string button, string picture, string root)
        {
            var b = new Bitmap(HudLink.Wide, HudLink.High, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(b);
            g.TranslateTransform((HudLink.Wide - Wide * 1.5f) / 2, 6);
            Draw(g, 1.5f, who, says, extra, button, "", picture, root);
            return b;
        }

        /// <summary>hotYes, hotNo: 0 to 1, the mouse is there; breath: 0 to 1; press: 1 or 2, the button that is held down</summary>
        public static void Draw(Graphics g, float s, string who, string says, string extra, string yes, string no, string picture, string root, float hotYes = 0, float hotNo = 0, float breath = 0, int press = 0)
        {
            Modern.Smooth(g);
            float W = Wide * s, H = High * s;
            for (int i = 4; i > 0; i--)   // (a soft shadow)
                using (var b = new SolidBrush(Color.FromArgb(12, 0, 0, 0))) using (var under = Theme.RoundRect(-i * 1.6f * s, 3 * s - i * 1.2f * s, W + i * 3.2f * s, H + i * 3f * s, (24 + i) * s)) g.FillPath(b, under);
            using (var card = Theme.RoundRect(0, 0, W, H, 24 * s)) using (var white = new SolidBrush(Look.Card)) g.FillPath(white, card);
            float edge = (4 + 1.2f * breath) * s;
            using (var line = Theme.RoundRect(edge / 2, edge / 2, W - edge, H - edge, 22 * s)) using (var pen = new Pen(Modern.Mix(Look.Mark, Color.White, .22f * breath), edge)) g.DrawPath(pen, line);

            float face = (94 + 3 * breath) * s, fx = 71 * s - face / 2, fy = H / 2 - face / 2;
            var kept = g.Save();
            g.TranslateTransform(fx, fy);
            using (var letter = Theme.Body(face * .46f, true)) Avatar.Round(g, picture, who, root, (int)MathF.Round(face), true, letter);
            g.Restore(kept);

            float tx = 134 * s, w = W - tx - 18 * s;
            float down = yes.Length == 0 ? (extra.Length > 0 ? 20 : 24) : 0;   // (no buttons: the words are in the middle)
            void Middle(string text, float size, bool bold, Color ink, float y, float high)
            {
                y += down;
                using var f = Theme.Body(size * s, bold);
                float wide = Math.Min(w, FriendWords.Width(g, text, f) + 2 * s);
                FriendWords.Label(g, text, f, ink, tx + (w - wide) / 2, y * s, high * s, wide + 2 * s);
            }
            using var small = Theme.Body(16.5f * s, true);
            bool two = extra.Length == 0 && FriendWords.Width(g, says, small) > w;
            Middle(who, 23, true, Look.Ink, extra.Length > 0 || two ? 12 : 18, 32);
            if (two) FriendWords.Wrapped(g, says, small, Look.Soft, tx, (43 + down) * s, 22 * s, w, 2);   // (a longer message)
            else Middle(says, 17.5f, true, Look.Soft, extra.Length > 0 ? 43 : 53, 26);
            if (extra.Length > 0) Middle(extra, 13.5f, false, Look.Soft, 68, 20);

            void Button(RectangleF r, string label, bool main, float hot, bool down)
            {
                float grow = (down ? -2 : 3 * hot + (main ? 1.2f * breath : 0)) * s;
                using var shape = Theme.RoundRect(r.X - grow, r.Y - grow * .6f, r.Width + 2 * grow, r.Height + 1.2f * grow, r.Height / 2 + grow * .6f);
                using var fill = new SolidBrush(main ? Modern.Mix(Look.Mark, Color.White, .14f * hot) : Modern.Mix(Color.FromArgb(235, 235, 238), Color.FromArgb(214, 238, 246), hot));
                g.FillPath(fill, shape);
                using var f = Theme.Body(17 * s, true);
                Theme.DrawText(g, label, f, main ? Color.White : Look.Ink, r.X, r.Y, r.Width, r.Height, StringAlignment.Center);
            }
            var first = Yes(s);
            if (no.Length == 0) first.Width = No(s).Right - first.X;   // (one button: as wide as two)
            if (yes.Length > 0) Button(first, yes, true, hotYes, press == 1);
            if (no.Length > 0) Button(No(s), no, false, hotNo, press == 2);
        }
    }

    sealed class InviteCard : Overlay
    {
        static readonly List<InviteCard> Open = new();
        const int Edge = 12;   // (around the card: its shadow, and room to grow)
        /// <summary>ms; then it goes (an invite waits at its tray icon and in Messages). 0: it stays until it is taken away</summary>
        public int Lives { get; set; } = 20000;
        readonly int _place;   // (counted from the top)
        readonly string _who;
        readonly Action _join;
        readonly float _s;
        readonly System.Windows.Forms.Timer _clock = new() { Interval = 15 };
        readonly Point _home;
        readonly Spring _in = new() { To = 1 }, _hotYes = new(), _hotNo = new();   // (_in: 0 beside the screen, 1 in its place)
        int _hot, _down;
        float _left = 1;       // of its time
        long _born, _then;
        bool _going;

        /// <summary>the friend's picture, and the folder of the fighters' icons</summary>
        public string Picture { get; set; } = "";
        public string Root { get; set; } = "";
        /// <summary>a smaller line under the first</summary>
        public string Extra { get; set; } = "";
        public string Says { get; set; } = "Come play Smash!";
        public string Yes { get; set; } = "Join";
        public string No { get; set; } = "Decline";
        /// <summary>a press beside the buttons; null: it does nothing</summary>
        public Action? Opened { get; set; }
        /// <summary>the second button; null: it only goes away</summary>
        public Action? Refused { get; set; }
        /// <summary>a button was pressed: the game's own sound for it (yes: chosen, no: back)</summary>
        public Action<bool>? Pressed { get; set; }

        public InviteCard(string who, Icon icon, Action join)
        {
            _who = who;
            _join = join;
            var screen = Screen.PrimaryScreen!;
            _s = Theme.MonitorScale(screen);
            AutoScaleMode = AutoScaleMode.None;
            Icon = icon;
            Text = "OpenSmash invite";
            int edge = (int)(Edge * _s), gap = Gap(_s);
            Size = new Size((int)(Banner.Wide * _s) + 2 * edge, Tall(_s) + 2 * edge);
            while (Open.Any(c => c._place == _place)) _place++;   // (the highest place that is free: one above may have closed)
            Location = _home = new Point(screen.WorkingArea.Right - Width + edge - gap, screen.WorkingArea.Top - edge + gap + (Tall(_s) + gap) * _place);
            _clock.Tick += (s, e) => Step();
            Open.Add(this);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            _born = _then = Environment.TickCount64;
            AccessibleName = _who + " " + Says;
            if (Sheet.Still) _in.X = 1;
            Step();
            _clock.Start();
        }

        void Step()
        {
            long now = Environment.TickCount64;
            float ms = Math.Clamp(now - _then, 0, 100);
            _then = now;
            if (_going && _in.X < .02f) { _clock.Stop(); Close(); return; }
            if (!_going && _hot == 0 && Lives > 0) { _left -= ms / Lives; if (_left <= 0) { Leave(); return; } }   // (it waits while the mouse is on a button)
            (_in.To, _hotYes.To, _hotNo.To) = (_going ? 0 : 1, _hot == 1 ? 1 : 0, _hot == 2 ? 1 : 0);
            // (in with a little too much, and back; out without looking back)
            _in.Step(ms / 1000, _going ? 300 : 210, _going ? 34 : 19); _hotYes.Step(ms / 1000, 420, 26); _hotNo.Step(ms / 1000, 420, 26);
            Location = new Point(_home.X + (int)((1 - _in.X) * (Width + 20 * _s)), _home.Y);
            Draw(Size, (_, bits) =>
            {
                using var picture = new Bitmap(Width, Height, Width * 4, PixelFormat.Format32bppPArgb, bits);
                using var g = Graphics.FromImage(picture);
                g.Clear(Color.Transparent);
                PaintCard(g);
            });
        }

        void PaintCard(Graphics g)
        {
            float breath = Sheet.Still ? 0 : .5f - .5f * MathF.Cos((Environment.TickCount64 - _born) / 1000f * 2.4f);
            g.TranslateTransform((int)(Edge * _s), (int)(Edge * _s));
            Banner.Draw(g, _s, _who, Says, Extra, Yes, No, Picture, Root, _hotYes.X, _hotNo.X, breath, _down);
        }

        /// <summary>it goes away, moving</summary>
        public void Leave()
        {
            if (Sheet.Still || !Visible) { Close(); return; }
            _going = true;
        }

        static int Tall(float s) => (int)(Banner.High * s);
        static int Gap(float s) => (int)(14 * s);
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

        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle &= ~0x20; return p; } }   // (not TRANSPARENT: it has buttons)

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = 3; return; }   // WM_MOUSEACTIVATE: MA_NOACTIVATE
            base.WndProc(ref m);
        }

        int At(Point p)
        {
            if (_going) return 0;
            p.Offset(-(int)(Edge * _s), -(int)(Edge * _s));
            return Banner.Yes(_s).Contains(p) ? 1 : Banner.No(_s).Contains(p) ? 2 : 0;
        }
        protected override void OnMouseMove(MouseEventArgs e) { Hot(At(e.Location)); base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _down = 0; Hot(0); base.OnMouseLeave(e); }
        void Hot(int at) { if (at == _hot) return; _hot = at; Cursor = at > 0 ? Cursors.Hand : Cursors.Default; }
        protected override void OnMouseDown(MouseEventArgs e) { _down = e.Button == MouseButtons.Left ? At(e.Location) : 0; base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = 0; base.OnMouseUp(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (_going || e.Button != MouseButtons.Left) return;
            int at = At(e.Location);
            if (at == 0) { if (Opened != null) { Leave(); Opened(); } return; }
            Pressed?.Invoke(at == 1);
            Leave();
            if (at == 1) _join(); else Refused?.Invoke();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _clock.Dispose(); Open.Remove(this); }
            base.Dispose(disposing);
        }
    }
}
