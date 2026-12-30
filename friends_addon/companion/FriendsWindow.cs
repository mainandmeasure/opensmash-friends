// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    // The FRIENDS page in a window of its own, in the launcher's look and colors: used when the launcher has no tab, or is
    // closed. Its timer runs only while a button fades.
    sealed class FriendsWindow : Form, IFriendsHost
    {
        readonly List<(string Id, RectangleF R)> _hits = new();
        readonly Dictionary<string, float> _hov = new();
        readonly Dictionary<(int, float), Font> _fonts = new();
        readonly System.Windows.Forms.Timer _fade = new() { Interval = 15 };
        readonly Action _openLauncher;
        readonly IFriendsLink _link;
        readonly PadNav _padNav;
        bool _fromPad;
        public FriendsPage Page { get; }
        string _hover = "", _pressed = "";

        public FriendsWindow(IFriendsLink link, string root, Icon icon, Action openLauncher)
        {
            _link = link;
            Root = root;
            _openLauncher = openLauncher;
            Color Read(string key, string fallback)
            {
                string v = GameStart.Ini(root, key);
                if (!System.Text.RegularExpressions.Regex.IsMatch(v, "^#[0-9A-Fa-f]{6}$")) v = fallback;
                return Color.FromArgb(255, Color.FromArgb(int.Parse(v.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
            }
            var colors = (Read("theme_accent", "#FF3B30"), Read("theme_background", "#050505"), Read("theme_text", "#F4F4F2"));
            Theme.SetPalette(colors.Item1, colors.Item2, colors.Item3, colors == (Color.FromArgb(255, 255, 59, 48), Color.FromArgb(255, 5, 5, 5), Color.FromArgb(255, 244, 244, 242)));
            Page = new FriendsPage(this, link);
            Text = LauncherBrand.Name;
            Icon = icon;
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            KeyPreview = true;
            Snapping.For(this, new Size((int)(480 * Theme.MonitorScale(Screen.PrimaryScreen!)), (int)(270 * Theme.MonitorScale(Screen.PrimaryScreen!))));
            Snapping.Configure(this, null, HasHitAt);
            Room.Take(this);
            SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            _fade.Tick += (s, e) => Step();
            KeyDown += (s, e) => { _fromPad = false; Page.Key(e); };
            MouseWheel += (s, e) => Page.Wheel(e.Delta);
            Shown += (s, e) => Page.Enter();
            if (Page.WillPlayStartupIntro()) Opacity = 0;
            _padNav = new PadNav(this, () => _link.View.Playing, k =>
            {
                _fromPad = true;
                try { Page.Key(new KeyEventArgs(k)); }
                finally { _fromPad = false; }
            });
        }

        public float S => Math.Min(ClientSize.Height / 720f, ClientSize.Width / 1280f);   // (snapped to a side it is narrow)
        public float Alpha => 1;
        public string Hover => _hover;
        public float GutterPx => 56;
        public float HeaderPx => 0;   // (the page draws the whole window)
        public bool FromPad => _fromPad;
        public IReadOnlyList<(string Id, string Name, string Why)> Pages => new[] { ("play", "Open the Launcher", "Play Smash, mods and settings") };
        public void OpenPage(string id) { if (Plays() != null) Opens(); else _openLauncher(); }
        public Action Opens = () => { };
        public string Root { get; }
        public Func<Action?> Plays = () => null;   // (no launcher with Friends on this PC: Smash starts without one)
        public Func<bool> Works = () => false;
        public void PlaySmash() { if (Plays() is { } play) play(); else _openLauncher(); }
        public (string Title, string Text, float Done, bool Ask)? Waits => Works() ? ("Updating OpenSmash", "It opens by itself when that is done", 0, false) : null;
        internal (bool Wanted, bool Waits, string Trouble) Gate;   // (the launcher signs in; set by tests only)
        public (bool Wanted, bool Waits, string Trouble) Account => Gate;
        internal string Name1 = "";   // (tests only, too)
        public string SignedInAs => Name1;
        public bool CanGoBack => false;
        public Form Window => this;
        public float Press(string id) => _pressed == id ? 1 : 0;
        public void AddHit(string id, float x, float y, float w, float h) => _hits.Add((id, new RectangleF(x, y, w, h)));
        public Color A(Color c) => c;
        public void Redraw() => Invalidate();
        public void Back() => Close();
        public Font FD(float px) => Get(0, px);
        public Font FB(float px, bool bold = false) => Get(bold ? 2 : 1, px);
        public Font FM(float px, bool bold = false) => Get(bold ? 4 : 3, px);
        Font Get(int kind, float px)
        {
            if (!_fonts.TryGetValue((kind, px), out var f))
                _fonts[(kind, px)] = f = kind == 0 ? Theme.Display(px) : kind < 3 ? Theme.Body(px, kind == 2) : Theme.Mono(px, kind == 4);
            return f;
        }

        public float Hov(string id, bool on)
        {
            if (on && !_hov.ContainsKey(id)) { _hov[id] = 0; _fade.Start(); }
            return _hov.GetValueOrDefault(id);
        }

        void Step()
        {
            bool moving = false;
            foreach (var id in _hov.Keys.ToList())
            {
                float to = id == _hover ? 1 : 0, now = _hov[id], next = now < to ? Math.Min(to, now + 0.12f) : Math.Max(to, now - 0.12f);
                if (next == 0 && to == 0) _hov.Remove(id); else _hov[id] = next;
                moving |= next != to;
            }
            if (!moving) _fade.Stop();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int W = ClientSize.Width, H = ClientSize.Height;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.CompositingQuality = CompositingQuality.HighSpeed;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            _hits.Clear();
            Page.Paint(g, W, H);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                // Keep WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX permanently so Windows Aero Snap always works!
                // Snapping.WndProc returns 0 on WM_NCCALCSIZE so zero Windows titlebar chrome is ever drawn.
                cp.Style |= 0x00C70000;
                return cp;
            }
        }

        internal bool HasHitAt(Point p) => HitAt(p).Length > 0;

        string HitAt(Point p) { for (int i = _hits.Count - 1; i >= 0; i--) if (_hits[i].R.Contains(p)) return _hits[i].Id; return ""; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Page.IsDraggingBgmVol) return;
            string id = HitAt(e.Location);
            if (id == _hover) return;
            _hover = id;
            Cursor = id.Length > 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
            if (_hov.Count > 0) _fade.Start();
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = ""; Invalidate(); if (_hov.Count > 0) _fade.Start(); }

        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int msg, IntPtr w, IntPtr l);

        // its edges and corners make it bigger and smaller, as the launcher's do
        int Edge(Point p)
        {
            if (WindowState != FormWindowState.Normal) return 0;
            int d = Math.Max(6, (int)(6 * S)), x = p.X < d ? 1 : p.X >= ClientSize.Width - d ? 2 : 0, y = p.Y < d ? 3 : p.Y >= ClientSize.Height - d ? 6 : 0;
            return x + y == 0 ? 0 : 9 + x + y;   // (HTLEFT 10, HTRIGHT 11, HTTOP 12 .. HTBOTTOMRIGHT 17)
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0231) Page.SetWindowMoving(true);        // WM_ENTERSIZEMOVE — pause Beat while dragging!
            else if (m.Msg == 0x0232) Page.SetWindowMoving(false);  // WM_EXITSIZEMOVE — resume Beat smoothly!
            if (m.Msg == 0x84)
            {
                long at = m.LParam;
                if (Edge(PointToClient(new Point((short)(at & 0xffff), (short)(at >> 16 & 0xffff)))) is > 0 and int edge) { m.Result = edge; return; }
            }
            base.WndProc(ref m);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (Page.IsDraggingBgmVol) { _pressed = ""; Invalidate(); return; }
            _pressed = HitAt(e.Location);
            if (_pressed.Length == 0 && e.Y < 130 * S)
            {
                if (e.Clicks == 2) { Page.ToggleMaximizeAnimated(); return; }
                ReleaseCapture(); SendMessage(Handle, 0xA1, 2, 0);
            }   // (moved by its header)
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool wasDraggingVol = Page.IsDraggingBgmVol;
            base.OnMouseUp(e);
            if (wasDraggingVol) { _pressed = ""; Invalidate(); return; }
            if (e.Button == MouseButtons.Right) { Page.Menu(HitAt(e.Location), PointToScreen(e.Location)); return; }
            string id = _pressed;
            _pressed = "";
            Invalidate();
            if (id.Length == 0 || id != HitAt(e.Location)) return;
            if (id == "close") Close();
            else if (id == "min") WindowState = FormWindowState.Minimized;
            else Page.Click(id);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _padNav.Dispose(); _fade.Dispose(); foreach (var f in _fonts.Values) f.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
