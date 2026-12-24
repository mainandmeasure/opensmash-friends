// SPDX-License-Identifier: GPL-3.0-or-later
// The game starts anew for another lobby: this card is on the screen until it is there again.
#nullable enable
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace OpenSmash.Launcher
{
    sealed class MovingCard : Overlay
    {
        readonly Func<(bool Starting, string Message)> _how;
        readonly System.Windows.Forms.Timer _poll = new() { Interval = 40 };
        string _what = "";
        long _since;
        int _from;
        bool _gone;
        Rectangle _where;

        public MovingCard(Func<(bool, string)> how)
        {
            _how = how;
            Text = "OpenSmash friends";
            _ = Handle;
            _poll.Tick += (_, _) => Look();
        }

        public void Begin(string what)
        {
            nint game = GameKeys.Smash();
            if (game == 0) return;
            (_what, _since, _from, _gone, _where) = (what, Environment.TickCount64, GameKeys.Process(game), false, Screen.FromHandle(game).Bounds);
            _poll.Start();
        }

        void Look()
        {
            nint game = GameKeys.Smash();
            long age = Environment.TickCount64 - _since;
            bool other = game != 0 && GameKeys.Process(game) != _from;
            var (starting, message) = _how();
            if (!_gone) { using var p = Still(_from); _gone = p == null; }
            if (age > 90000 || other && _gone || !_gone && age > 8000 && !starting) { _poll.Stop(); Hide(); return; }
            if (_gone) Card(message);
        }

        static System.Diagnostics.Process? Still(int id) { try { var p = System.Diagnostics.Process.GetProcessById(id); if (!p.HasExited) return p; p.Dispose(); } catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { } return null; }

        void Card(string note)
        {
            float s = _where.Height / 1080f;
            var size = new Size((int)(760 * s), (int)(190 * s));
            Bounds = new Rectangle(_where.Left + (_where.Width - size.Width) / 2, _where.Top + (_where.Height - size.Height) / 2, size.Width, size.Height);
            if (!Visible) Show();
            Draw(size, (_, bits) =>
            {
                using var picture = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, bits);
                using var g = Graphics.FromImage(picture);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.Clear(Color.Transparent);
                using var shape = Theme.RoundRect(1, 1, size.Width - 3, size.Height - 3, 22 * s);
                using (var back = new LinearGradientBrush(new Rectangle(Point.Empty, size), Color.FromArgb(246, 30, 24, 48), Color.FromArgb(246, 14, 14, 20), 70f)) g.FillPath(back, shape);
                using (var edge = new Pen(Color.FromArgb(120, 255, 255, 255), 1.2f * s)) g.DrawPath(edge, shape);
                using var big = Theme.Body(28 * s, true);
                using var small = Theme.Body(17 * s);
                using var white = new SolidBrush(Color.White);
                using var dim = new SolidBrush(Theme.Muted);
                using var mid = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
                g.DrawString(_what, big, white, new RectangleF(20 * s, 40 * s, size.Width - 40 * s, 46 * s), mid);
                g.DrawString(note.Length > 0 ? note : "The game starts again by itself", small, dim, new RectangleF(20 * s, 94 * s, size.Width - 40 * s, 34 * s), mid);
                float t = (Environment.TickCount64 - _since) % 1100 / 1100f;   // three dots, one after the other
                for (int i = 0; i < 3; i++)
                {
                    float up = Math.Max(0, (float)Math.Sin((t - i * .14f) * Math.PI * 2));
                    using var dot = new SolidBrush(Color.FromArgb(120 + (int)(135 * up), Theme.Accent));
                    g.FillEllipse(dot, size.Width / 2f + (i - 1) * 26 * s - 6 * s, (146 - 9 * up) * s, 12 * s, 12 * s);
                }
            });
        }

        protected override void Dispose(bool disposing) { if (disposing) _poll.Dispose(); base.Dispose(disposing); }
    }
}
