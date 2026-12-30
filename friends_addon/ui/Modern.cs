// SPDX-License-Identifier: GPL-3.0-or-later
// The look of every window that opens beside the FRIENDS page: no Windows frame, round corners, a soft light from above, and
// controls that move. They are Windows' own controls underneath (keyboard, screen readers and tests find them as such), only
// drawn here.
#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OpenSmash.Launcher
{
    /// <summary>a value that glides to where it should be; the clock runs only while something glides</summary>
    internal sealed class Glide : IDisposable
    {
        readonly System.Windows.Forms.Timer _clock = new() { Interval = 10 };
        readonly Action _draw;
        readonly Func<float> _to;
        readonly float _part;
        public float Now { get; private set; }
        public Glide(Func<float> to, Action draw, float part = .28f)
        {
            _to = to; _draw = draw; _part = part; Now = to();
            _clock.Tick += (_, _) =>
            {
                float goal = _to();
                Now += (goal - Now) * _part;
                if (Math.Abs(goal - Now) < .01f) { Now = goal; _clock.Stop(); }
                _draw();
            };
        }
        public void Go() { if (Math.Abs(_to() - Now) >= .01f) _clock.Start(); else _draw(); }
        public void Jump() { Now = _to(); _clock.Stop(); }
        public void Dispose() => _clock.Dispose();
    }

    internal static class Modern
    {
        // Dynamic Day/Night frosted-glass + cyan palette synchronized with Look.Dark (Auto / Light / Dark)
        public static Color Surface => Look.Dark ? Color.FromArgb(255, 30, 35, 44) : Color.FromArgb(255, 245, 247, 250);
        public static Color Field => Look.Dark ? Color.FromArgb(255, 42, 48, 60) : Color.FromArgb(255, 255, 255, 255);
        public static Color Raised => Look.Dark ? Color.FromArgb(255, 52, 60, 74) : Color.FromArgb(255, 234, 240, 247);
        public static Color Edge => Look.Dark ? Color.FromArgb(255, 74, 84, 102) : Color.FromArgb(255, 210, 218, 228);
        public static Color Ink => Look.Dark ? Color.FromArgb(255, 240, 244, 250) : Color.FromArgb(255, 30, 36, 46);
        public static Color MutedInk => Look.Dark ? Color.FromArgb(255, 156, 166, 182) : Color.FromArgb(255, 98, 108, 124);
        public static Color Cyan => Look.Dark ? Color.FromArgb(255, 0, 214, 245) : Color.FromArgb(255, 0, 195, 227);
        public static Color CyanHover => Look.Dark ? Color.FromArgb(255, 34, 224, 250) : Color.FromArgb(255, 0, 174, 206);
        public static Color Green => Look.Dark ? Color.FromArgb(255, 52, 220, 140) : Color.FromArgb(255, 34, 208, 122);
        public static Color SwitchOff => Look.Dark ? Color.FromArgb(255, 74, 84, 100) : Color.FromArgb(255, 202, 209, 218);
        public static Color Mix(Color a, Color b, float t) => Theme.Mix(a, b, Math.Clamp(t, 0, 1));

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int what, ref int value, int size);
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr window, ref Edges edges);
        [StructLayout(LayoutKind.Sequential)] struct Edges { public int L, R, T, B; }
        /// <summary>round corners and a shadow, both Windows' own; on Windows 10 the corners stay square</summary>
        public static void Round(Form form)
        {
            try
            {
                int dark = Look.Dark ? 1 : 0, round = 2, edge = ColorTranslator.ToWin32(Edge);
                DwmSetWindowAttribute(form.Handle, 20, ref dark, 4);
                DwmSetWindowAttribute(form.Handle, 33, ref round, 4);
                DwmSetWindowAttribute(form.Handle, 34, ref edge, 4);
                var e = new Edges { B = 1 };
                DwmExtendFrameIntoClientArea(form.Handle, ref e);
            }
            catch { } // Safe fallback on Windows 10 / non-DWM environments
        }

        public static void Smooth(Graphics g) { g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; g.TextContrast = 1; }
        public static void Fill(Graphics g, RectangleF r, float round, Color c) { if (r.Width < 1 || r.Height < 1) return; using var p = Theme.RoundRect(r.X, r.Y, r.Width, r.Height, Math.Min(round, Math.Min(r.Width, r.Height) / 2)); using var b = new SolidBrush(c); g.FillPath(b, p); }
        public static void Line(Graphics g, RectangleF r, float round, Color c, float wide = 1) { using var p = Theme.RoundRect(r.X, r.Y, r.Width, r.Height, Math.Min(round, r.Height / 2)); using var b = new Pen(c, wide); g.DrawPath(b, p); }

        /// <summary>A window that moves only while the left button is down. (Windows' own moving goes on with the mouse when the
        /// button came up before it began: the window then hangs on the pointer.)</summary>
        public static void Movable(Control by, Form form, Func<Point, bool>? where = null)
        {
            Point? from = null;
            by.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left && (where == null || where(e.Location))) from = e.Location; };
            by.MouseMove += (_, e) =>
            {
                if (from is not { } f) return;
                if ((Control.MouseButtons & MouseButtons.Left) == 0) { from = null; return; }
                form.Location = new Point(form.Left + e.X - f.X, form.Top + e.Y - f.Y);
            };
            by.MouseUp += (_, _) => from = null;
            by.MouseCaptureChanged += (_, _) => { if (!by.Capture) from = null; };
        }

        /// <summary>asks in our own window; the number of the pressed button, -1: closed without an answer</summary>
        public static int Ask(IWin32Window? owner, string title, string text, params string[] buttons) => Question(owner, title, text, "", buttons).Said;
        /// <summary>the same with a switch under the words ("Don't warn me again"); "" for none</summary>
        public static (int Said, bool Ticked) Question(IWin32Window? owner, string title, string text, string tick, params string[] buttons)
        {
            float s = owner is Control c ? c.DeviceDpi / 96f : Theme.MonitorScale(Screen.FromPoint(Cursor.Position));
            using var sheet = new Sheet(title, 420, s);
            int said = -1;
            sheet.Words(text, 15, Modern.Ink);
            var box = tick.Length > 0 ? new SwitchBox((int)(420 * s), s) { Text = tick } : null;
            if (box != null) sheet.Add(box);
            sheet.Row(buttons.Select((b, i) => (b, i == 0, (Action)(() => { said = i; sheet.DialogResult = DialogResult.OK; }))).ToArray());
            UiLocale.Attach(sheet);
            sheet.StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
            sheet.ShowDialog(owner);
            return (said, box?.Checked == true);
        }
        public static void Tell(IWin32Window? owner, string text) => Ask(owner, LauncherBrand.Name, text, "OK");
    }

    /// <summary>one of our windows: its title, then rows under each other</summary>
    internal class Sheet : Form
    {
        protected readonly FlowLayoutPanel Rows;
        protected readonly float S;
        protected readonly int Wide;   // of a row
        readonly System.Windows.Forms.Timer _in = new() { Interval = 10 };
        readonly Cross _cross;
        readonly string _title;
        readonly long _born = Environment.TickCount64;
        const int Top_ = 58, Pad = 24;

        sealed class Cross : Control
        {
            readonly Glide _hot;
            bool _on;
            public Cross() { DoubleBuffered = true; SetStyle(ControlStyles.SupportsTransparentBackColor, true); BackColor = Color.Transparent; Cursor = Cursors.Hand; AccessibleName = "Close"; AccessibleRole = AccessibleRole.PushButton; _hot = new Glide(() => _on ? 1 : 0, Invalidate); }
            protected override void OnMouseEnter(EventArgs e) { _on = true; _hot.Go(); }
            protected override void OnMouseLeave(EventArgs e) { _on = false; _hot.Go(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                Modern.Smooth(e.Graphics);
                Modern.Fill(e.Graphics, new RectangleF(0, 0, Width, Height), Height, Modern.Mix(Color.FromArgb(0, Modern.Raised), Modern.Raised, _hot.Now));
                float d = Width * .34f;
                using var pen = new Pen(Modern.Mix(Modern.MutedInk, Modern.Ink, _hot.Now), Math.Max(1.5f, Width / 18f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                e.Graphics.DrawLine(pen, d, d, Width - d, Height - d); e.Graphics.DrawLine(pen, Width - d, d, d, Height - d);
            }
            protected override void Dispose(bool disposing) { if (disposing) _hot.Dispose(); base.Dispose(disposing); }
        }

        public Sheet(string title, int width, float scale)
        {
            S = scale; _title = title; Wide = (int)(width * scale);
            Text = title;
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Modern.Surface; ForeColor = Modern.Ink;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            int pad = (int)(Pad * S);
            Rows = new Panel_ { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Location = new Point(pad, (int)(Top_ * S)), BackColor = Color.Transparent, Margin = Padding.Empty };
            Controls.Add(Rows);
            _cross = new Cross { Size = new Size((int)(30 * S), (int)(30 * S)) };
            _cross.Click += (_, _) => Leave_();
            Controls.Add(_cross);
            Rows.SizeChanged += (_, _) => Fit();
            Rows.Layout += (_, _) => { if (_cross != null && Rows.AutoSize && ClientSize.Height != (int)(Top_ * S) + Rows.PreferredSize.Height + (int)(Pad * S)) Fit(); };
            Modern.Movable(this, this);
            _in.Tick += (_, _) => { double t = Math.Min(1, (Environment.TickCount64 - _born) / 160.0); Opacity = t; if (t >= 1) _in.Stop(); };
            Fit();
        }
        sealed class Said : Label { public Said() => UseCompatibleTextRendering = true; protected override void OnPaint(PaintEventArgs e) { e.Graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; base.OnPaint(e); } }
        sealed class Panel_ : FlowLayoutPanel { public Panel_() { DoubleBuffered = true; } }

        void Leave_() { if (Modal) DialogResult = DialogResult.Cancel; else Close(); }

        void Fit()
        {
            int pad = (int)(Pad * S), most = Screen.FromPoint(Cursor.Position).WorkingArea.Height - (int)(40 * S), top = (int)(Top_ * S);
            int want = top + Rows.PreferredSize.Height + pad;
            if (want > most && Rows.AutoSize)
            {   // (higher than the screen, as at a large scaling: it scrolls)
                Rows.AutoSize = false; Rows.AutoScroll = true;
                Rows.Size = new Size(Wide + SystemInformation.VerticalScrollBarWidth, most - top - pad);
                want = most;
            }
            ClientSize = new Size(Wide + 2 * pad, Rows.AutoSize ? want : ClientSize.Height > top ? Rows.Height + top + pad : want);
            _cross.Location = new Point(ClientSize.Width - _cross.Width - (int)(14 * S), (int)(14 * S));
            Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Modern.Round(this); }
        protected override void OnLoad(EventArgs e) { base.OnLoad(e); if (!Still) { Opacity = 0; _in.Start(); } }
        /// <summary>(pictures for a look: nothing fades)</summary>
        internal static bool Still = Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_STILL") == "1";
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (!e.Handled && e.KeyCode == Keys.Escape) Leave_(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Modern.Smooth(g);
            var all = new RectangleF(0, 0, ClientSize.Width, Math.Max(2, 130 * S));
            using (var light = new LinearGradientBrush(all, Modern.Mix(Modern.Surface, Modern.Cyan, .10f), Modern.Surface, LinearGradientMode.Vertical)) g.FillRectangle(light, 0, 0, all.Width, all.Height - 1);
            Modern.Fill(g, new RectangleF(24 * S, 20 * S, 4 * S, 22 * S), 2 * S, Modern.Cyan);
            using var f = Theme.Body(18 * S, true);
            FriendWords.Label(g, UiLocale.Text(_title), f, Modern.Ink, 38 * S, 14 * S, 34 * S, ClientSize.Width - 100 * S);
            using var border = new Pen(Modern.Edge, 1f);
            g.DrawRectangle(border, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        // ---- its rows

        public Label Title(string text) => Add<Label>(new Said { Text = text, ForeColor = Modern.MutedInk, Font = Theme.Body(12.5f * S, true), AutoSize = true, MaximumSize = new Size(Wide, 0), Margin = new Padding(0, (int)(12 * S), 0, (int)(6 * S)), BackColor = Color.Transparent });
        public Label Words(string text, float px, Color color) => Add<Label>(new Said { Text = text, ForeColor = color == Theme.Text ? Modern.Ink : color == Theme.Muted || color == Theme.Dim ? Modern.MutedInk : color, Font = Theme.Body(px * S), AutoSize = true, MaximumSize = new Size(Wide, 0), Margin = new Padding(0, (int)(4 * S), 0, 0), BackColor = Color.Transparent });
        public T Add<T>(T c) where T : Control { Rows.Controls.Add(c); return c; }
        public PillButton Pill(string name, string text, bool primary, Action does, int gap = 10)
        {
            var b = new PillButton { Name = name, Text = text, Primary = primary, Size = new Size(Wide, (int)(40 * S)), Font = Theme.Body(14 * S, true), Margin = new Padding(0, (int)(gap * S), 0, 0) };
            b.Click += (_, _) => does();
            return Add(b);
        }
        /// <summary>buttons beside each other, all as wide</summary>
        public void Row(params (string Text, bool Primary, Action Does)[] all)
        {
            int gap = (int)(10 * S), w = (Wide - gap * (all.Length - 1)) / all.Length;
            var row = new Panel { Size = new Size(Wide, (int)(40 * S)), Margin = new Padding(0, (int)(20 * S), 0, 0), BackColor = Color.Transparent };
            for (int i = 0; i < all.Length; i++)
            {
                var (text, primary, does) = all[i];
                var b = new PillButton { Text = text, Primary = primary, Bounds = new Rectangle(i * (w + gap), 0, w, row.Height), Font = Theme.Body(14 * S, true) };
                b.Click += (_, _) => does();
                row.Controls.Add(b);
                if (i == 0) AcceptButton = b;
            }
            Add(row);
        }
        /// <summary>a text box in a round field that lights up while it has the keyboard</summary>
        public void Field(TextBox box, int lines = 1)
        {
            box.BorderStyle = BorderStyle.None; box.BackColor = Modern.Field; box.ForeColor = Modern.Ink; box.Font = Theme.Body(16 * S);
            if (lines > 1) { box.Multiline = true; box.AcceptsReturn = true; box.WordWrap = true; }
            Add(new FieldPanel(box, Wide, lines > 1 ? (int)((lines * 23 + 20) * S) : (int)(42 * S), S));
        }

        protected override void Dispose(bool disposing) { if (disposing) _in.Dispose(); base.Dispose(disposing); }
    }

    internal sealed class FieldPanel : Panel
    {
        readonly TextBox _box; readonly float _s; readonly Glide _lit;
        public FieldPanel(TextBox box, int wide, int high, float s)
        {
            _box = box; _s = s; DoubleBuffered = true; Size = new Size(wide, high); Margin = Padding.Empty; BackColor = Color.Transparent; Cursor = Cursors.IBeam;
            int side = (int)(14 * s);
            box.Width = wide - 2 * side;
            box.Location = box.Multiline ? new Point(side, (int)(10 * s)) : new Point(side, (high - box.PreferredHeight) / 2 + 1);
            if (box.Multiline) box.Height = high - (int)(20 * s);
            _lit = new Glide(() => box.Focused ? 1 : 0, Invalidate);
            box.GotFocus += (_, _) => _lit.Go(); box.LostFocus += (_, _) => _lit.Go();
            Click += (_, _) => box.Focus();
            Controls.Add(box);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Modern.Smooth(e.Graphics);
            var r = new RectangleF(.5f, .5f, Width - 1.5f, Height - 1.5f);
            Modern.Fill(e.Graphics, r, 10 * _s, Modern.Field);
            Modern.Line(e.Graphics, r, 10 * _s, Modern.Mix(Modern.Edge, Modern.Cyan, _lit.Now), 1 + _lit.Now * .8f * _s);
        }
        protected override void Dispose(bool disposing) { if (disposing) _lit.Dispose(); base.Dispose(disposing); }
    }

    internal sealed class PillButton : Button
    {
        public bool Primary { get; set; }
        readonly Glide _hot, _down;
        bool _over, _press;
        public PillButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; BackColor = Color.Transparent; ForeColor = Modern.Ink; Cursor = Cursors.Hand; UseVisualStyleBackColor = false;
            _hot = new Glide(() => _over || Focused && ShowFocusCues ? 1 : 0, Invalidate); _down = new Glide(() => _press ? 1 : 0, Invalidate, .45f);
        }
        protected override void OnMouseEnter(EventArgs e) { _over = true; _hot.Go(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _over = _press = false; _hot.Go(); _down.Go(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _press = true; _down.Go(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _press = false; _down.Go(); base.OnMouseUp(e); }
        protected override void OnGotFocus(EventArgs e) { _hot.Go(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { _hot.Go(); base.OnLostFocus(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            OnPaintBackground(e);
            Modern.Smooth(g);
            float s = Height / 40f, in_ = _down.Now * 1.6f * s;
            var r = new RectangleF(.5f + in_, .5f + in_, Width - 1.5f - 2 * in_, Height - 1.5f - 2 * in_);
            Color low = Primary ? Modern.Cyan : Modern.Field, high = Primary ? Modern.CyanHover : Modern.Raised;
            if (!Enabled) { low = Modern.Raised; high = low; }
            Modern.Fill(g, r, 11 * s, Modern.Mix(low, high, _hot.Now));
            if (!Primary) Modern.Line(g, r, 11 * s, Modern.Mix(Modern.Edge, Modern.Cyan, _hot.Now * .7f), 1.1f * s);
            else if (Focused && ShowFocusCues) Modern.Line(g, r, 11 * s, Color.White, 1.5f * s);
            float room = Width - 20 * s, px = Font.Size;
            var f = Font; Font? smaller = null;
            while (px > 9 && g.MeasureString(Text, smaller ?? f).Width > room) { smaller?.Dispose(); smaller = Theme.Body(px -= .5f, f.Bold); }
            Color fg = !Enabled ? Modern.MutedInk : Primary ? Color.White : Modern.Ink;
            Theme.DrawText(g, Text, smaller ?? f, fg, 6 * s, 0, Width - 12 * s, Height, StringAlignment.Center);
            smaller?.Dispose();
        }
        protected override void Dispose(bool disposing) { if (disposing) { _hot.Dispose(); _down.Dispose(); } base.Dispose(disposing); }
    }

    /// <summary>a check box, drawn as a switch behind its text</summary>
    internal sealed class SwitchBox : CheckBox
    {
        readonly Glide _on;
        public SwitchBox(int wide, float s)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            AutoSize = false; Size = new Size(wide, (int)(36 * s)); BackColor = Color.Transparent; ForeColor = Modern.Ink; Cursor = Cursors.Hand; Margin = new Padding(0, (int)(4 * s), 0, 0); Font = Theme.Body(14 * s);
            _on = new Glide(() => Checked ? 1 : 0, Invalidate);
            CheckedChanged += (_, _) => { if (IsHandleCreated) _on.Go(); else _on.Jump(); };
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            OnPaintBackground(e);
            Modern.Smooth(g);
            float s = Height / 36f, w = 42 * s, h = 23 * s, x = Width - w - s, y = (Height - h) / 2;
            Modern.Fill(g, new RectangleF(x, y, w, h), h, Modern.Mix(Modern.SwitchOff, Modern.Green, _on.Now));
            if (Focused && ShowFocusCues) Modern.Line(g, new RectangleF(x - 2, y - 2, w + 4, h + 4), h, Modern.Cyan, 1.5f * s);
            using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, x + 3 * s + (w - h) * _on.Now, y + 3 * s, h - 6 * s, h - 6 * s);
            Theme.DrawText(g, Text, Font, ForeColor, 0, 0, x - 8 * s, Height);
        }
        protected override void Dispose(bool disposing) { if (disposing) _on.Dispose(); base.Dispose(disposing); }
    }

    /// <summary>a slider: a line that is filled up to a round knob</summary>
    internal sealed class SlideBar : TrackBar
    {
        readonly Glide _hot;
        bool _over;
        public SlideBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            AutoSize = false; TickStyle = TickStyle.None; BackColor = Modern.Surface; Cursor = Cursors.Hand;
            _hot = new Glide(() => _over || Focused ? 1 : 0, Invalidate);
            ValueChanged += (_, _) => Invalidate();
        }
        float Edge => Height * .5f;
        void To(int x) { int v = Minimum + (int)Math.Round((x - Edge) / Math.Max(1, Width - 2 * Edge) * (Maximum - Minimum)); Value = Math.Clamp(v, Minimum, Maximum); }
        protected override void WndProc(ref Message m)
        {   // (Windows' own knob is elsewhere: the mouse is followed here)
            if (m.Msg is 0x201 or 0x203) { Focus(); Capture = true; To((short)(long)m.LParam); return; }
            if (m.Msg == 0x200 && Capture) { To((short)(long)m.LParam); return; }
            if (m.Msg == 0x202) { Capture = false; return; }
            base.WndProc(ref m);
        }
        protected override void OnMouseWheel(MouseEventArgs e) { if (e is HandledMouseEventArgs h) h.Handled = true; }   // (the wheel scrolls the window)
        protected override void OnMouseEnter(EventArgs e) { _over = true; _hot.Go(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _over = false; _hot.Go(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { _hot.Go(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { _hot.Go(); base.OnLostFocus(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            Modern.Smooth(g);
            float h = Height, line = h * .2f, x = Edge + (Width - 2 * Edge) * (Value - Minimum) / Math.Max(1, Maximum - Minimum), r = h * (.3f + .06f * _hot.Now);
            Modern.Fill(g, new RectangleF(Edge - r / 2, (h - line) / 2, Width - 2 * Edge + r, line), line, Modern.Edge);
            Modern.Fill(g, new RectangleF(Edge - r / 2, (h - line) / 2, x - Edge + r / 2, line), line, Modern.Cyan);
            using (var glow = new SolidBrush(Color.FromArgb((int)(70 * _hot.Now), Modern.Cyan))) g.FillEllipse(glow, x - h * .48f, h * .02f, h * .96f, h * .96f);
            using (var ring = new SolidBrush(Color.White)) g.FillEllipse(ring, x - r - 1.5f, h / 2 - r - 1.5f, 2 * r + 3, 2 * r + 3);
            using var b = new SolidBrush(Modern.Cyan); g.FillEllipse(b, x - r * .78f, h / 2 - r * .78f, 1.56f * r, 1.56f * r);
        }
        protected override void Dispose(bool disposing) { if (disposing) _hot.Dispose(); base.Dispose(disposing); }
    }

    /// <summary>a list that drops down, in a round field</summary>
    internal sealed class PickBox : ComboBox
    {
        readonly Glide _hot; bool _over; readonly float _s;
        public PickBox(int wide, float s)
        {
            _s = s;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            DropDownStyle = ComboBoxStyle.DropDownList; DrawMode = DrawMode.OwnerDrawFixed; FlatStyle = FlatStyle.Flat; Font = Theme.Body(15 * s); BackColor = Modern.Field; ForeColor = Modern.Ink; Cursor = Cursors.Hand;
            Width = wide; ItemHeight = (int)(34 * s); Margin = Padding.Empty; MaxDropDownItems = 10;
            _hot = new Glide(() => _over || Focused || DroppedDown ? 1 : 0, Invalidate);
            SelectedIndexChanged += (_, _) => Invalidate();
        }
        protected override void OnMouseEnter(EventArgs e) { _over = true; _hot.Go(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _over = false; _hot.Go(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { _hot.Go(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { _hot.Go(); base.OnLostFocus(e); }
        protected override void OnMouseWheel(MouseEventArgs e) { if (!DroppedDown && e is HandledMouseEventArgs h) h.Handled = true; else base.OnMouseWheel(e); }   // (nobody changes the microphone by scrolling past it)
        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            bool on = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(on ? Modern.Mix(Modern.Field, Modern.Cyan, .24f) : Modern.Field)) e.Graphics.FillRectangle(b, e.Bounds);
            e.Graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            if (e.Index >= 0) Theme.DrawText(e.Graphics, Items[e.Index]?.ToString() ?? "", Font, Modern.Ink, e.Bounds.X + 12 * _s, e.Bounds.Y, e.Bounds.Width - 20 * _s, e.Bounds.Height);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent is { } p && p.BackColor.A == 255 ? p.BackColor : Modern.Surface);
            Modern.Smooth(g);
            var r = new RectangleF(.5f, .5f, Width - 1.5f, Height - 1.5f);
            Modern.Fill(g, r, 10 * _s, Modern.Mix(Modern.Field, Modern.Raised, _hot.Now * .4f)); Modern.Line(g, r, 10 * _s, Modern.Mix(Modern.Edge, Modern.Cyan, _hot.Now * .7f));
            Theme.DrawText(g, SelectedItem?.ToString() ?? "", Font, Modern.Ink, 13 * _s, 0, Width - 48 * _s, Height);
            float x = Width - 24 * _s, y = Height / 2f - 2 * _s;
            using var pen = new Pen(Modern.MutedInk, 1.8f * _s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(pen, new[] { new PointF(x - 5 * _s, y), new PointF(x, y + 5 * _s), new PointF(x + 5 * _s, y) });
        }
        protected override void Dispose(bool disposing) { if (disposing) _hot.Dispose(); base.Dispose(disposing); }
    }

    /// <summary>right click: round, dark, with room around each line</summary>
    internal sealed class MenuLook : ToolStripProfessionalRenderer
    {
        readonly float _s;
        public MenuLook(float s) { _s = s; RoundedEdges = false; }
        public static void Dress(ContextMenuStrip menu, float s)
        {
            menu.ShowImageMargin = false; menu.Renderer = new MenuLook(s); menu.BackColor = Modern.Field; menu.ForeColor = Modern.Ink; menu.Padding = new Padding((int)(6 * s));
            menu.HandleCreated += (_, _) => { int round = 2; _ = Dwm(menu.Handle, 33, ref round, 4); };
        }
        [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")] static extern int Dwm(IntPtr window, int what, ref int value, int size);
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(Modern.Field);
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { using var p = new Pen(Modern.Edge); e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1); }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            Modern.Smooth(e.Graphics);
            bool bad = e.Item.Tag is "bad";
            Modern.Fill(e.Graphics, new RectangleF(2 * _s, _s, e.Item.Width - 4 * _s, e.Item.Height - 2 * _s), 7 * _s, bad ? (Look.Dark ? Color.FromArgb(255, 76, 32, 38) : Color.FromArgb(255, 253, 232, 232)) : Modern.Mix(Modern.Field, Modern.Cyan, .18f));
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.Graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; e.TextColor = e.Item is ToolStripLabel ? Modern.MutedInk : e.Item.Tag is "bad" ? Theme.Bad : Modern.Ink; base.OnRenderItemText(e); }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e) { using var p = new Pen(Modern.Edge); int y = e.Item.Height / 2; e.Graphics.DrawLine(p, 8 * _s, y, e.Item.Width - 8 * _s, y); }
    }
}
