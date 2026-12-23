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
        public FriendsPage Page { get; }
        string _hover = "", _pressed = "";
        Bitmap? _bg;

        public FriendsWindow(IFriendsLink link, string root, Icon icon, Action openLauncher)
        {
            _link = link;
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
            Text = "OpenSmash Friends";
            Icon = icon;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            KeyPreview = true;
            ClientSize = Theme.WindowSize();
            Snapping.For(this, new Size((int)(480 * Theme.MonitorScale(Screen.PrimaryScreen!)), (int)(270 * Theme.MonitorScale(Screen.PrimaryScreen!))));
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            _fade.Tick += (s, e) => Step();
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); else Page.Key(e); };
            MouseWheel += (s, e) => Page.Wheel(e.Delta);
            Shown += (s, e) => Page.Enter();
        }

        public float S => Math.Min(ClientSize.Height / 720f, ClientSize.Width / 1280f);   // (snapped to a side it is narrow)
        public float Alpha => 1;
        public string Hover => _hover;
        public float GutterPx => 56;
        public float HeaderPx => 64;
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
            float s = S;
            if (_bg == null || _bg.Size != ClientSize) { _bg?.Dispose(); _bg = Theme.MakeBackground(W, H, null); }
            g.DrawImageUnscaled(_bg, 0, 0);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            _hits.Clear();
            float at = Theme.Label(g, "OPENSMASH", FD(21 * s), Theme.Text, 40 * s, 0, 64 * s, 0.84f * s);
            Theme.Label(g, "FRIENDS", FD(21 * s), Theme.Dim, 48 * s + at, 0, 64 * s, 0.84f * s);
            using (var line = new Pen(Theme.Line, Math.Max(1, s))) g.DrawLine(line, 0, 64 * s, W, 64 * s);
            float ow = 170 * s, ox = W - 80 * s - ow;
            Theme.ButtonAnimated(g, "OPEN LAUNCHER", ox, 16 * s, ow, 32 * s, s, false, Hov("open", _hover == "open"), true, 12 * s, press: Press("open"));
            AddHit("open", ox, 16 * s, ow, 32 * s);
            var v = _link.View;
            bool fine = v.State != FriendsState.Standalone && v.NetState == FriendsState.NetOk;
            Theme.Label(g, v.State + (v.NetState == FriendsState.NetOk ? "" : "  ·  " + v.NetState), FM(11 * s, true), fine ? Theme.Ready : Theme.Warn, 0, 0, 64 * s, 0, StringAlignment.Far, ox - 20 * s);
            Theme.CloseButton(g, W, s, _hover == "close", out var close);
            _hits.Add(("close", close));
            Page.Paint(g, W, H);
        }

        string HitAt(Point p) { for (int i = _hits.Count - 1; i >= 0; i--) if (_hits[i].R.Contains(p)) return _hits[i].Id; return ""; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            string id = HitAt(e.Location);
            if (id == _hover) return;
            _hover = id;
            Cursor = id.Length > 0 ? Cursors.Hand : Cursors.Default;
            _fade.Start();
        }

        protected override void OnMouseLeave(EventArgs e) { _hover = ""; _fade.Start(); }

        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int msg, IntPtr w, IntPtr l);

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            _pressed = HitAt(e.Location);
            if (_pressed.Length == 0 && e.Y < 64 * S) { ReleaseCapture(); SendMessage(Handle, 0xA1, 2, 0); }   // (moved by its header)
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { Page.Menu(HitAt(e.Location), PointToScreen(e.Location)); return; }
            string id = _pressed;
            _pressed = "";
            Invalidate();
            if (id.Length == 0 || id != HitAt(e.Location)) return;
            if (id == "close") Close();
            else if (id == "open") _openLauncher();
            else Page.Click(id);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _fade.Dispose(); _bg?.Dispose(); foreach (var f in _fonts.Values) f.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
