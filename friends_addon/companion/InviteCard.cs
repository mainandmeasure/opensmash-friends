// SPDX-License-Identifier: GPL-3.0-or-later
// An invite's notification: who invites, JOIN and NOT NOW, at the bottom right. It never takes the focus or the keyboard.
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
        readonly int _place;   // (counted from the bottom)
        readonly string _who;
        readonly Action _join;
        readonly float _s;
        readonly RectangleF _yes, _no;
        readonly System.Windows.Forms.Timer _end = new() { Interval = 60000 };   // (the invite then waits at its tray icon and on the FRIENDS page)
        int _hot;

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
            AccessibleName = who + " invites you to play";
            Size = new Size((int)(380 * _s), Tall(_s));
            float w = (Width - 52 * _s) / 2, h = 42 * _s, y = Height - h - 20 * _s;
            _yes = new RectangleF(20 * _s, y, w, h);
            _no = new RectangleF(32 * _s + w, y, w, h);
            int gap = Gap(_s);
            while (Open.Any(c => c._place == _place)) _place++;   // (the lowest place that is free: one below may have closed)
            Location = new Point(screen.WorkingArea.Right - Width - gap, screen.WorkingArea.Bottom - (Height + gap) * (_place + 1));
            _end.Tick += (s, e) => Close();
            _end.Start();
            Open.Add(this);
        }

        static int Tall(float s) => (int)(150 * s);
        static int Gap(float s) => (int)(16 * s);
        /// <summary>how many whole cards stand above each other on a screen of this height at this scale</summary>
        static int Places(int height, float s) => height / (Tall(s) + Gap(s));
        /// <summary>whether one more fits: with fewer open than places, the lowest free one is on the screen</summary>
        public static bool Fits() => Screen.PrimaryScreen is { } screen && Open.Count < Places(screen.WorkingArea.Height, Theme.MonitorScale(screen));

        /// <summary>whether a window may come up now: not over a full-screen game or film, nor in quiet time</summary>
        public static bool Welcome() => SHQueryUserNotificationState(out int state) == 0 && state == 5 && !Covered();   // QUNS_ACCEPTS_NOTIFICATIONS

        // Windows does not notice every borderless game: a window without a frame over a whole screen is one too.
        static bool Covered()
        {
            nint w = GetForegroundWindow();
            if (w == 0 || w == GetShellWindow() || !GetWindowRect(w, out var r) || (GetWindowLong(w, -16) & 0xC00000) == 0xC00000) return false;   // (WS_CAPTION)
            var name = new System.Text.StringBuilder(64);
            GetClassName(w, name, 64);
            if (name.ToString() is "WorkerW" or "Progman") return false;   // (the desktop)
            var all = Screen.FromHandle(w).Bounds;
            return r.L <= all.Left && r.T <= all.Top && r.R >= all.Right && r.B >= all.Bottom;
        }
        [StructLayout(LayoutKind.Sequential)] struct Edges { public int L, T, R, B; }
        [DllImport("user32.dll")] static extern nint GetForegroundWindow();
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

        int At(Point p) => _yes.Contains(p) ? 1 : _no.Contains(p) ? 2 : 0;
        protected override void OnMouseMove(MouseEventArgs e) { Hot(At(e.Location)); base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { Hot(0); base.OnMouseLeave(e); }
        void Hot(int at) { if (at == _hot) return; _hot = at; Cursor = at > 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            int at = e.Button == MouseButtons.Left ? At(e.Location) : 0;
            if (at > 0) Close();
            if (at == 1) _join();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (var line = new Pen(Theme.Line)) g.DrawRectangle(line, 0, 0, Width - 1, Height - 1);
            using (var bar = new SolidBrush(Theme.Accent)) g.FillRectangle(bar, 0, 0, 4 * _s, Height);
            float w = Width - 40 * _s;
            using var big = Theme.Body(20 * _s, true);
            using var small = Theme.Body(15 * _s);
            FriendWords.Label(g, _who, big, Theme.Text, 20 * _s, 14 * _s, 28 * _s, w);
            Theme.DrawText(g, "invites you to play Smash", small, Theme.Muted, 20 * _s, 44 * _s, w, 24 * _s);
            Theme.Button(g, "JOIN", _yes.X, _yes.Y, _yes.Width, _yes.Height, _s, true, _hot == 1);
            Theme.Button(g, "NOT NOW", _no.X, _no.Y, _no.Width, _no.Height, _s, false, _hot == 2);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _end.Dispose(); Open.Remove(this); }
            base.Dispose(disposing);
        }
    }
}
