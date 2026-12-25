// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Drawing;

namespace OpenSmash.Launcher
{
    sealed partial class FriendsPage
    {
        /// <summary>what the launcher is at before it can be used, or while Smash starts: in the page's own look</summary>
        void Wait(Graphics g, (string Title, string Text, float Done, bool Ask) at)
        {
            float pop = Sway("wait", 1, .9f, 320, 22), x = X(400), y = Y(190), w = 800 * _u, h = 500 * _u;
            Scaled(g, x, y, w, h, pop, () =>
            {
                Lifted(g, x, y, w, h, 26 * _u, .6f);
                Glyph(g, "play", X(800), Y(300) - 5 * _breath * _u, 110 * _u, at.Ask ? Look.Red : Look.Mark);
                Words(g, at.Title, 46, Look.Ink, X(430), Y(376), 740 * _u, 66 * _u);
                float ty = Y(456); int n = 0;
                foreach (string part in at.Text.Split('\n')) if (part.Length > 0 && n++ < 3) FriendWords.Middle(g, UiLocale.Text(part), F(25, false), _h.A(Look.Soft), X(450), ref ty, 36 * _u, 700 * _u);
                if (at.Ask) return;
                float bx = X(520), by = Y(612), bw = 560 * _u, bh = 14 * _u;
                Fill(g, Color.FromArgb(230, 230, 232), bx, by, bw, bh, bh / 2);
                float t = Still ? .4f : Environment.TickCount64 % 1500 / 1500f, from = at.Done >= 0 ? 0 : Math.Max(0, t * 1.3f - .3f), to = at.Done >= 0 ? Math.Clamp(Sway("done", at.Done, 0, 120, 22), .03f, 1) : Math.Min(1, t * 1.3f);
                if ((to - from) * bw > bh) Fill(g, Look.Mark, bx + from * bw, by, (to - from) * bw, bh, bh / 2);
            });
            _spots.Clear();
            if (!at.Ask) return;
            int i = 0;
            foreach (var (id, says) in new[] { ("boot:retry", "Try Again"), ("boot:continue", "Go On") })
            {
                float bw = 300 * _u, bh = 76 * _u, bx = X(480 + 340 * i++), by = Y(588);
                Scaled(g, bx, by, bw, bh, pop * Size(id, 0, .03f), () => { Fill(g, i == 1 ? Look.Mark : Color.FromArgb(238, 238, 240), bx, by, bw, bh, bh / 2); Words(g, says, 30, i == 1 ? Look.Ink : Look.Soft, bx, by, bw, bh); });
                _rounds[id] = bh / 2;
                Place(id, bx, by, bw, bh);
            }
        }
    }
}
