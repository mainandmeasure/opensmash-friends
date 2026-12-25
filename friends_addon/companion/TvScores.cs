// SPDX-License-Identifier: GPL-3.0-or-later
// The TV's channel with who won how often in this arena, as this PC's own game saw it: the one fighter that had a stock left when a
// match ended. Who that was is known of this player and of friends in the voice chat (each says their own fighter's number there).
#nullable enable
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    sealed class TvScores : ITvSource
    {
        readonly Dictionary<string, int> _wins = new(StringComparer.OrdinalIgnoreCase);
        Near.Scene _last = Near.Scene.None;
        Dictionary<int, string> _names = new();
        bool _counted = true, _on, _stale = true;
        uint _arena;
        int _serial;
        volatile TvPicture? _picture;

        public string Name => "Scoreboard";
        public TvPicture? Newest => _picture;
        public int Volume { get; set; }
        public void Start() { _on = true; if (_stale) Draw(); }
        public void Stop() => _on = false;
        public IReadOnlyDictionary<string, int> Wins => _wins;
        /// <summary>a friend says how often they won in this arena: who only watched has it from them. It never goes down</summary>
        public bool Told(string friend, int wins)
        {
            if (wins is < 0 or > 999 || _wins.TryGetValue(friend, out int was) && wins <= was) return false;
            _wins[friend] = wins;
            Changed();
            return wins > 0;
        }

        /// <param name="phase">0 no match, 1 it is about to begin, 2 the fight, 3 it is over</param>
        /// <param name="names">who each fighter is, as far as it is known</param>
        public void Watch(uint arena, int phase, Near.Scene scene, IReadOnlyDictionary<int, string> names)
        {
            if (arena != 0 && arena != _arena) { _arena = arena; _wins.Clear(); _counted = true; Changed(); }
            if (phase == 0) foreach (string name in names.Values) if (_wins.TryAdd(name, 0)) Changed();
            if (phase == 2)
            {
                if (scene.Present == 0) return;
                (_last, _counted) = (scene, false);
                foreach (var (slot, name) in names) _names[slot] = name;
            }
            else if (!_counted)
            {
                if (scene.Present == _last.Present && scene.Stocks != null && _last.Stocks != null && phase == 3) _last = scene;
                int won = Winner(_last);
                if (won < 0 && phase == 3) return;   // (the last stock is lost with the end of the fight: seen a moment after it)
                _counted = true;
                if (won >= 0 && _names.TryGetValue(won, out string? name)) { _wins[name] = _wins.GetValueOrDefault(name) + 1; Changed(); }
                (_last, _names) = (Near.Scene.None, new());
            }
        }

        /// <summary>the only one with a stock left; -1: it is not that clear</summary>
        internal static int Winner(Near.Scene s)
        {
            int won = -1, all = 0;
            for (int i = 0; i < 8; i++)
            {
                if (!s.Has(i)) continue;
                all++;
                int left = s.StocksOf(i);
                if (left < 0 || left > 0 && won >= 0) return -1;
                if (left > 0) won = i;
            }
            return all >= 2 ? won : -1;
        }

        void Changed() { _stale = true; if (_on) Draw(); }
        void Draw()
        {
            _stale = false;
            var rows = _wins.OrderByDescending(w => w.Value).ThenBy(w => w.Key, StringComparer.OrdinalIgnoreCase).Take(8).ToList();
            _picture = TvCards.Of(++_serial, g =>
            {
                TvCards.Back(g);
                using var big = Theme.Display(46);
                TvCards.Words(g, "SCOREBOARD", big, Color.FromArgb(255, 196, 40), new RectangleF(30, 10, 580, 62), StringAlignment.Near);
                if (rows.Count == 0)
                {
                    using var mid = Theme.Body(34, true);
                    TvCards.Words(g, "Who wins the first one?", mid, Color.White, new RectangleF(30, 130, 580, 90), StringAlignment.Center);
                    return;
                }
                float step = Math.Min(64, 270f / rows.Count);
                using var font = Theme.Body(Math.Min(33, step * .56f), true);
                using var bar = new SolidBrush(Color.FromArgb(120, 255, 255, 255));
                using var first = new SolidBrush(Color.FromArgb(230, 230, 60, 40));
                for (int i = 0; i < rows.Count; i++)
                {
                    float y = 80 + i * step;
                    bool top = rows[i].Value > 0 && rows[i].Value == rows[0].Value;
                    g.FillPolygon(top ? first : bar, new PointF[] { new(34, y), new(612, y), new(600, y + step - 6), new(22, y + step - 6) });
                    TvCards.Words(g, FriendWords.Plain(rows[i].Key), font, Color.White, new RectangleF(48, y, 440, step - 5), StringAlignment.Near);
                    TvCards.Words(g, rows[i].Value.ToString(), font, Color.White, new RectangleF(490, y, 90, step - 5), StringAlignment.Far);
                }
            });
        }
    }

    /// <summary>still pictures for the TV</summary>
    static class TvCards
    {
        public static TvPicture Of(int serial, Action<Graphics> draw)
        {
            using var b = new Bitmap(TvLink.Wide, TvLink.High, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b)) { g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAlias; draw(g); }
            return new TvPicture(Bytes(b), b.Width, b.Height, serial);
        }
        public static byte[] Bytes(Bitmap b)
        {
            var bits = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var all = new byte[b.Width * b.Height * 4];
            for (int y = 0; y < b.Height; y++) Marshal.Copy(bits.Scan0 + y * bits.Stride, all, y * b.Width * 4, b.Width * 4);
            b.UnlockBits(bits);
            return all;
        }
        public static void Back(Graphics g)
        {
            using var blue = new LinearGradientBrush(new Rectangle(0, 0, TvLink.Wide, TvLink.High), Color.FromArgb(18, 34, 96), Color.FromArgb(8, 120, 160), 60f);
            g.FillRectangle(blue, 0, 0, TvLink.Wide, TvLink.High);
        }
        public static void Words(Graphics g, string text, Font font, Color colour, RectangleF at, StringAlignment across)
        {
            using var how = new StringFormat { Alignment = across, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
            using var brush = new SolidBrush(colour);
            g.DrawString(text, font, brush, at, how);
        }
        public static TvPicture Say(int serial, string big, string small) => Of(serial, g =>
        {
            Back(g);
            using var one = Theme.Display(58);
            using var two = Theme.Body(28, true);
            Words(g, big, one, Color.White, new RectangleF(20, 90, 600, 90), StringAlignment.Center);
            Words(g, small, two, Color.FromArgb(210, 228, 240), new RectangleF(20, 190, 600, 90), StringAlignment.Center);
        });
    }
}
