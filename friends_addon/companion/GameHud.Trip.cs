// SPDX-License-Identifier: GPL-3.0-or-later
// The card of a trip (core\ArenaTrip.cs): "Your turn!" with a bar that runs out, drawn by the game at its top. One picture for
// each text; the bar is a plain area, so a count-down costs no new picture. Never in an online match.
#nullable enable
using System.Drawing;
using System.Drawing.Drawing2D;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    sealed partial class GameHud
    {
        const float TripWide = 640, TripHigh = 110, TripY = 420;
        string _tripText = "";
        long _tripAt;

        // true: the card has the picture
        bool TripCard()
        {
            var trip = Friends?.Trip;
            string text = trip is { Kind: TripKind.Training } || _link.Phase == 0 ? trip?.Card ?? "" : "";
            if (text.Length == 0 || _shown != MutePanel.None)
            {
                if (_tripText.Length > 0) { _tripText = ""; _panel.Clear(); _changed = true; }
                return false;
            }
            long now = Environment.TickCount64;
            if (text != _tripText)
            {
                if (_tripText.Length == 0) { _tripAt = now; Friends!.Sound(4); }
                _tripText = text;
                using var b = TripPicture(text);
                _link.Picture(PanelImage, b);
            }
            _panel.Clear();
            _noticeEnds = now;   // (a notice waits: it is the same picture's place)
            _timer.Interval = 25;
            float t = Math.Clamp((now - _tripAt) / 380f, 0, 1), y = TripY + (1 - t) * (1 - t) * 260;   // (in from above)
            var sprites = new List<HudSprite> { HudSprite.Still(PanelImage, 0, y, TripWide, TripHigh) };
            float left = trip!.Left;
            if (left > 0) sprites.Add(HudSprite.Still(-1, -(1 - left) * (TripWide - 60) / 2, y - TripHigh / 2 + 16, left * (TripWide - 60), 10, 0xff78ef40));
            _link.Show(sprites);
            _changed = true;
            return true;
        }

        static Bitmap TripPicture(string text)
        {
            var b = new Bitmap(768, 132, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(b);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            using var back = new SolidBrush(Color.FromArgb(236, 22, 22, 26));
            g.FillPolygon(back, new Point[] { new(24, 2), new(766, 2), new(742, 130), new(0, 130) });
            using var font = Theme.Body(46, true);
            using var fit = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(text, font, Brushes.White, new RectangleF(28, 0, 712, 112), fit);
            return b;
        }
    }
}
