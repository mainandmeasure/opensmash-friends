// SPDX-License-Identifier: GPL-3.0-or-later
// The last way of all to have Smash in Steam: four pictures of how it is added by hand. Drawn here, no picture of Steam's is used.
#nullable enable
using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace OpenSmash.Launcher
{
    sealed partial class FriendsPage
    {
        static readonly Color SteamDark = Color.FromArgb(27, 40, 56), SteamPanel = Color.FromArgb(42, 63, 90), SteamText = Color.FromArgb(200, 213, 226);

        void SteamGuide(Graphics g)
        {
            Title(g, "Add Smash to Steam");
            var steps = new[] { "1. In Steam, press Add a Game", "2. Choose Add a Non-Steam Game", "3. Press Browse", "4. Pick this file, then Add" };
            _spots.Clear();
            for (int i = 0; i < 4; i++)
            {
                float x = X(190 + i % 2 * 630), y = Y(158 + i / 2 * 268), w = 590 * _u, h = 250 * _u, pop = Sway("steamguide" + i, 1, .8f - i * .05f, 280 - i * 25, 20);
                int step = i;
                Scaled(g, x, y, w, h, pop, () =>
                {
                    Lifted(g, x, y, w, h, 16 * _u, .3f);
                    Words(g, steps[step], 26, Look.Ink, x + 24 * _u, y + 10 * _u, w - 48 * _u, 44 * _u, 0);
                    float px = x + 24 * _u, py = y + 62 * _u, pw = w - 48 * _u, ph = h - 82 * _u;
                    Fill(g, SteamDark, px, py, pw, ph, 8 * _u);
                    void Bar(string text, float bx, float by, float bw, bool here)
                    {
                        float rx = px + bx * _u, ry = py + by * _u, rw = bw * _u, rh = 38 * _u;
                        if (here) { float r = (4 + 2 * _breath) * _u; Fill(g, Look.Mark, rx - r, ry - r, rw + 2 * r, rh + 2 * r, 10 * _u); }
                        Fill(g, SteamPanel, rx, ry, rw, rh, 6 * _u);
                        Words(g, text, 19, here ? Color.White : SteamText, rx + 12 * _u, ry, rw - 20 * _u, rh, 0);
                    }
                    switch (step)
                    {
                        case 0: Bar("Library", 14, 14, 200, false); Bar("+  Add a Game", 14, 116, 200, true); break;
                        case 1: Bar("Activate a Product on Steam...", 14, 14, 340, false); Bar("Add a Non-Steam Game...", 14, 64, 340, true); Bar("+  Add a Game", 14, 116, 200, false); break;
                        case 2: Bar("Select a program to add", 14, 14, 340, false); Bar("Browse...", 14, 116, 150, true); Bar("Add Selected Programs", 290, 116, 236, false); break;
                        default: Bar("OpenSmash-Steam", 14, 14, 300, true); Bar("Browse...", 14, 116, 150, false); Bar("Add Selected Programs", 290, 116, 236, true); break;
                    }
                });
            }
            const string id = "fr:steamfile";
            float bw = 420 * _u, bh = 72 * _u, bx = X(800) - bw / 2, by = Y(708);
            Scaled(g, bx, by, bw, bh, Size(id, 0, .03f), () => { Fill(g, Look.Mark, bx, by, bw, bh, bh / 2); Words(g, "Show Me the File", 28, Color.White, bx, by, bw, bh); });
            _rounds[id] = bh / 2;
            Place(id, bx, by, bw, bh);
        }
    }
}
