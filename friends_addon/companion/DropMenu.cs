// SPDX-License-Identifier: GPL-3.0-or-later
// The friends' drop-down as the game draws it: the tab beside NEWS, the number at the mail sign, and the panel itself. What is in it
// says NativeMenu; the controller is route\drop.c's, the drawing route\hud.c's.
#nullable enable
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO.MemoryMappedFiles;
using System.Text;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    enum DropKey { Up = 1, Down, Left, Right, Yes, Back, Previous, Next, More, Pop }

    /// <summary>the memory shared with route\drop.c</summary>
    sealed partial class DropLink : IDisposable
    {
        const int Events = 32, Head = 64, Scene_ = Head + Events * 4, Vote = Scene_ + 32, TvWatch = Vote + 4, Size = TvWatch + 4;
        MemoryMappedFile? _file;
        MemoryMappedViewAccessor? _view;
        int _process, _seen, _close;
        long _again;

        public bool Attach(int process)
        {
            if (process != _process) { Dispose(); _process = process; _again = 0; }
            if (_view != null) return true;
            if (process == 0 || Environment.TickCount64 < _again) return false;
            _again = Environment.TickCount64 + 2000;
            try
            {
                _file = MemoryMappedFile.OpenExisting("Local\\osf_drop_" + process, MemoryMappedFileRights.ReadWrite);
                _view = _file.CreateViewAccessor(0, Size);
                if (_view.ReadInt32(0) != 0x3144534F) { Shut(); return false; }   // "OSD1"
                (_seen, _close) = (_view.ReadInt32(24), _view.ReadInt32(12));
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Shut(); return false; }
        }

        /// <param name="may">the - button opens it now</param>
        /// <param name="pass">it is open and waits for the keyboard</param>
        public void Beat(bool may, bool pass) { _view?.Write(8, may ? 1 : 0); _view?.Write(16, pass ? 1 : 0); _view?.Write(4, Environment.TickCount | 1); }
        public bool Open => _view is { } v && (v.ReadInt32(20) & 1) != 0;
        public void Close() => _view?.Write(12, ++_close);
        /// <summary>what it was opened for: 0 the - button, 1 the letter of the game's right panel, 2 ZL in an arena, 3 the My Arena tile</summary>
        public int Page => _view?.ReadInt32(36) ?? 0;
        /// <summary>the game's right panel is open, over the tiles</summary>
        public bool Panel => _view?.ReadInt32(44) is not null and not 0;
        /// <summary>ZL opens it too</summary>
        public void Rematch(bool ask) => _view?.Write(Vote, ask ? 1 : 0);
        /// <summary>full-screen TV watch mode: D-pad layout/swap, right stick pop-out, B back</summary>
        public void TvFull(bool on) => _view?.Write(TvWatch, on ? 1 : 0);
        public void Zl(bool on) => _view?.Write(40, on ? 1 : 0);
        public void Sound(int which) => _view?.Write(32, which);
        /// <summary>the main menu's first screen, where the game shows NEWS</summary>
        public bool Top => _view is { } v && v.ReadInt32(28) is not 0 and var at && unchecked(Environment.TickCount - at) < 300;
        public string Scene
        {
            get
            {
                if (_view is not { } v) return "";
                var name = new byte[32];
                v.ReadArray(Scene_, name, 0, 32);
                int end = Array.IndexOf(name, (byte)0);
                return Encoding.ASCII.GetString(name, 0, end < 0 ? 32 : end);
            }
        }
        public void Drain() { if (_view is { } v) _seen = v.ReadInt32(24); }
        public IEnumerable<DropKey> Keys()
        {
            if (_view is not { } v) yield break;
            int n = v.ReadInt32(24);
            if (unchecked(n - _seen) > Events) _seen = n - Events;
            for (; _seen != n; _seen++) yield return (DropKey)v.ReadInt32(Head + (int)((uint)_seen % Events) * 4);
        }
        void Shut() { _view?.Dispose(); _file?.Dispose(); _view = null; _file = null; }
        public void Dispose() { Shut(); _process = 0; }
    }

    /// <summary>its pictures and where they are, on a screen of 1920 x 1080 with 0, 0 in its middle</summary>
    sealed partial class DropPanel
    {
        internal const int First = HudLink.Quick, Tab = First, Badge = First + 1, Top = First + 2, Bottom = First + 3, Ring = First + 4, Rows = First + 5, Tile = HudLink.Images - 3, Menu = Tile + 1, Asks = Tile + 2, Kept = Tile - Rows, Seen = 5;
        internal const float Wide = 536, HeadHigh = 82, FootHigh = 52, Card = 86, Step = 98, PillHigh = 50, PillStep = 62, Edge = 21;
        static readonly Color Blue = Color.FromArgb(5, 160, 202), Ink = Color.FromArgb(52, 60, 70), Dim = Color.FromArgb(124, 130, 140), Paper = Color.FromArgb(228, 228, 230), White = Color.FromArgb(251, 251, 252);
        readonly HudLink _link;
        readonly NativeMenu _menu;
        readonly Func<string, bool, int, Bitmap?> _face;
        readonly string[] _drawn = new string[HudLink.Images];
        readonly long[] _used = new long[HudLink.Images];
        int _first;
        long _opened;
        bool _open;

        /// <param name="face">a friend's picture, its side in points; null: none</param>
        public DropPanel(HudLink link, NativeMenu menu, Func<string, bool, int, Bitmap?> face) { (_link, _menu, _face) = (link, menu, face); }
        public void Forget() { Array.Clear(_drawn); Array.Clear(_used); _open = false; }

        void Need(int slot, string what, Func<Bitmap> draw)
        {
            _used[slot] = Environment.TickCount64;
            if (_drawn[slot] == what) return;
            using var b = draw();
            _link.Picture(slot, b, slot >= Rows);
            _drawn[slot] = what;
        }
        // a row keeps its picture while it is seen; the one that was not needed for the longest time makes room
        int Row(string what, Func<Bitmap> draw)
        {
            int slot = Array.IndexOf(_drawn, what, Rows, Kept);
            if (slot < 0) { slot = Rows; for (int i = Rows; i < Rows + Kept; i++) if (_used[i] < _used[slot]) slot = i; }
            Need(slot, what, draw);
            return slot;
        }

        /// <summary>In the main menu: the tab beside NEWS, the picture on the My Arena tile (where the Vault had its chest: route\menu.lua), and
        /// how much waits at the letter of the game's right panel. In an arena: its two buttons, beside the game's own Message.</summary>
        public void Signs(List<HudSprite> to, bool top, bool arena, string pad, int waiting, bool panel = false)
        {
            if (arena)
            {
                string zl = GameHud.ZlOf(pad), minus = GameHud.MinusOf(pad).Word;
                Need(Menu, "a" + pad, () => ButtonOf("Arena Menu", minus.Length > 0 ? minus : "\u2212"));
                Need(Asks, "i" + pad, () => ButtonOf("Invite", zl));
                to.Add(Sign(Menu, 560, -342, 288, 62));
                to.Add(Sign(Asks, 820, -342, 216, 62));
                if (waiting > 0) Number(to, 560 + 132, -318, 34, waiting);
                return;
            }
            if (!top) return;
            Need(Tile, "ring", ArenaOf);
            if (!panel) to.Add(HudSprite.Still(Tile, 517, 92, 150, 112));
            Need(Tab, "t" + pad, () => TabOf(pad));
            to.Add(Sign(Tab, -960 + 443, 540 - 33, 264, 66));
            if (waiting <= 0) return;
            Number(to, -960 + 443 + 118, 540 - 18, 34, waiting);
            Number(to, 914, -66, 46, waiting);
        }
        /// <summary>Stage select red "Arena TV" above Randomize Music, and Select Music "TV" tile under "All"</summary>
        public void StageSign(List<HudSprite> to, string stageScreen, Tv tv)
        {
            if (tv.Place == TvPlace.Off) return;
            if (stageScreen == "select")
            {
                int slot = Row("stagetv|" + tv.Matches, () => ArenaTvOf(tv.Matches));
                to.Add(Sign(slot, -715, -335, 310, 54));
            }
            else if (stageScreen == "bgm")
            {
                int slot = Row("musictv|" + tv.Matches, () => MusicTvOf(tv.Matches));
                to.Add(Sign(slot, -720, 225, 240, 64));
            }
        }

        static Bitmap ArenaTvOf(bool on) => Sheet(310, 54, g =>
        {
            using var back = new SolidBrush(on ? Color.FromArgb(236, 214, 34, 42) : Color.FromArgb(224, 96, 36, 40));
            using var edge = new Pen(on ? Color.White : Color.FromArgb(200, 230, 230, 235), 2.5f);
            g.FillRectangle(back, 2, 2, 306, 50);
            g.DrawRectangle(edge, 2, 2, 306, 50);
            using var iconPen = new Pen(Color.White, 2.4f);
            g.DrawRectangle(iconPen, 16, 15, 28, 20);
            g.DrawLine(iconPen, 24, 39, 36, 39);
            g.DrawLine(iconPen, 23, 15, 19, 9);
            g.DrawLine(iconPen, 37, 15, 41, 9);
            using var font = Theme.Body(22, true);
            using var fmt = new StringFormat { LineAlignment = StringAlignment.Center };
            g.DrawString(on ? "Arena TV   ON" : "Arena TV   OFF", font, Brushes.White, new RectangleF(56, 0, 246, 54), fmt);
        });

        static Bitmap MusicTvOf(bool on) => Sheet(240, 64, g =>
        {
            using var back = new SolidBrush(on ? Color.FromArgb(240, 214, 34, 42) : Color.FromArgb(230, 38, 42, 52));
            using var edge = new Pen(on ? Color.White : Color.FromArgb(200, 180, 188, 200), 2.5f);
            g.FillRectangle(back, 2, 2, 236, 60);
            g.DrawRectangle(edge, 2, 2, 236, 60);
            using var iconPen = new Pen(Color.White, 2.6f);
            g.DrawRectangle(iconPen, 18, 19, 32, 22);
            g.DrawLine(iconPen, 27, 46, 41, 46);
            g.DrawLine(iconPen, 26, 19, 21, 11);
            g.DrawLine(iconPen, 42, 19, 47, 11);
            using var font = Theme.Body(24, true);
            using var fmt = new StringFormat { LineAlignment = StringAlignment.Center };
            g.DrawString(on ? "TV  \u2713" : "TV", font, Brushes.White, new RectangleF(64, 0, 168, 64), fmt);
        });

        void Number(List<HudSprite> to, float x, float y, float side, int n)
        {
            string text = n > 9 ? "9+" : n.ToString();
            Need(Badge, text, () => BadgeOf(text));
            to.Add(HudSprite.Still(Badge, x, y, side, side));
        }

        public void Show(List<HudSprite> to)
        {
            long now = Environment.TickCount64;
            if (!_open) { (_open, _opened, _first) = (true, now, 0); }
            var tiles = _menu.Tiles;
            // what fits: whole rows, and the chosen one is always there
            float room = _menu.InArena ? 760 : 640;
            float High(int i) => tiles[i].Look == TileLook.Card ? Step : tiles[i].Look == TileLook.Pill ? i + 1 < tiles.Count && tiles[i].Row >= 0 && tiles[i + 1].Row == tiles[i].Row ? 0 : PillStep : SaidHigh(tiles[i]) + 12;
            if (tiles.Count > 0)
            {
                int chosen = Math.Clamp(Scrolled ? _first : _menu.Chosen, 0, tiles.Count - 1);
                if (chosen < _first || _first >= tiles.Count) _first = chosen;
                float Sum(int a, int b) { float h = 0; for (int i = a; i <= b; i++) h += High(i); return h; }
                while (_first < chosen && Sum(_first, chosen) > room) _first++;
                while (_first > 0 && Sum(_first - 1, tiles.Count - 1) <= room) _first--;   // (no empty place below when there is more above)
            }
            else _first = 0;
            int last = _first;
            float used = 0;
            while (last < tiles.Count && used + High(last) <= room) used += High(last++);

            string message = _menu.Message;
            float notice = message.Length > 0 || _menu.Under.Length > 0 ? 44 : 0;
            if (message.Length > 44) notice = 72;
            float high = HeadHigh + 18 + notice + Math.Max(used, 90) + FootHigh;
            float x = _menu.InArena ? 960 - Wide / 2 - 48 : -960 + 578;
            float topY = _menu.InArena ? 440 : 466;
            // in from above, a little too far, and back: like something that hangs there
            float t = (now - _opened) / 330f, down = t >= 1 ? 0 : (float)(Math.Pow(2, -9 * t) * Math.Cos(t * 7.2) * (high + 90));
            topY += down;
            uint clear = 0xffffffff;
            void Put(int image, float px, float py, float wide, float h, uint colour = 0xffffffff) => to.Add(HudSprite.Still(image, px, py, wide, h, colour));
            string head = _menu.Tab + "|" + _menu.Title + "|" + (_menu.Tab >= 0 ? Math.Min(10, _menu.Waiting) : 0);
            Need(Top, head, () => HeadOf(_menu.Tab, _menu.Title, _menu.Tab >= 0 ? _menu.Waiting : 0, !_menu.InArena || _menu.Title != "Arena Menu"));
            bool more = tiles.Count > 0 && _menu.Chosen >= 0 && _menu.Chosen < tiles.Count && tiles[_menu.Chosen].More != null;
            string foot = _menu.Typing ? "Write with the game's keyboard" : (_menu.Chosen >= 0 && _menu.Chosen < tiles.Count && tiles[_menu.Chosen].Help is { Length: > 0 } h2 && !h2.StartsWith("X:") ? h2 : (more ? tiles[_menu.Chosen].Help.StartsWith("X:") ? tiles[_menu.Chosen].Help + "     " : "X: more     " : "") + (_menu.Tab >= 0 ? "L R: pages     " : "") + "B: back");
            Need(Bottom, foot, () => FootOf(foot));
            Put(Top, x, topY - HeadHigh / 2, Wide, HeadHigh);
            float bottomY = topY - high;
            MouseLayout(x, topY, high);
            Put(-1, x, (topY - HeadHigh + bottomY + FootHigh) / 2, Wide, high - HeadHigh - FootHigh + 1, 0xffe6e4e4);
            Put(Bottom, x, bottomY + FootHigh / 2, Wide, FootHigh);
            float y = topY - HeadHigh - 12;
            if (notice > 0)
            {
                string says = message.Length > 0 ? message : _menu.Under;
                Put(Row("s" + says, () => SaysOf(says, message.Length > 0)), x, y - notice / 2, Wide - 2 * Edge, notice);
                y -= notice;
            }
            y -= 6;
            for (int i = _first; i < last; i++)
            {
                var tile = tiles[i];
                bool on = i == _menu.Chosen && !_menu.Typing;
                if (tile.Look == TileLook.Said)
                {
                    float sh = SaidHigh(tile);
                    Put(Row("b" + tile.Mine + tile.Name + "|" + tile.Line, () => SaidOf(tile)), x, y - sh / 2, Wide - 2 * Edge, sh);
                    y -= sh + 12;
                }
                else if (tile.Look == TileLook.Pill)
                {
                    int a = i, n = 1;
                    while (tile.Row >= 0 && a > 0 && tiles[a - 1].Row == tile.Row) a--;
                    while (tile.Row >= 0 && a + n < tiles.Count && tiles[a + n].Row == tile.Row) n++;
                    float wide = n == 1 ? 300 : (Wide - 2 * Edge - 12 * (n - 1)) / n, px = n == 1 ? x : x - Wide / 2 + Edge + wide / 2 + (i - a) * (wide + 12);
                    int slot = Row("p" + (int)wide + tile.Name, () => PillOf(tile.Name, (int)wide));
                    MouseRow(i, px, y - PillHigh / 2, wide, PillHigh);
                    if (on) Frame(px, y - PillHigh / 2, wide, PillHigh);
                    Put(slot, px, y - PillHigh / 2, wide, PillHigh);
                    if (High(i) > 0) y -= PillStep;
                }
                else
                {
                    MouseRow(i, x, y - Card / 2, Wide - 2 * Edge, Card);
                    if (on) Frame(x, y - Card / 2, Wide - 2 * Edge, Card);
                    Put(Row("c" + tile.Name + "|" + tile.Line + "|" + tile.Button + "|" + tile.Dot + "|" + tile.Face, () => CardOf(tile, tile.Face.Length > 0 ? _face(tile.Face, tile.Dot == 2, 128) : null)), x, y - Card / 2, Wide - 2 * Edge, Card);
                    y -= Step;
                }
            }
            if (tiles.Count > last - _first && tiles.Count > 0)
            {   // (how far down in the list: a thin bar at the side)
                float way = high - HeadHigh - FootHigh - 24, part = Math.Max(30, way * (last - _first) / tiles.Count), at = (way - part) * _first / Math.Max(1, tiles.Count - (last - _first));
                Put(-1, x + Wide / 2 - 8, topY - HeadHigh - 12 - at - part / 2, 5, part, 0xffb4acaa);
            }
            void Frame(float px, float py, float wide, float h)
            {   // it breathes a little: what is chosen is alive
                Need(Ring, "ring", RingOf);
                float grow = 9 + 1.6f * MathF.Sin((now % 100000) / 260f);
                Put(Ring, px, py, wide + 2 * grow, h + 2 * grow, clear);
            }
        }
        public void Close() => _open = false;

        // ---- the drawings, at two points for each of the screen's 1080 lines where there is room

        static Bitmap Sheet(float wide, float high, Action<Graphics> draw)
        {
            float s = Math.Min(2, Math.Min(HudLink.Wide / wide, HudLink.High / high));
            var b = new Bitmap((int)MathF.Round(wide * s), (int)MathF.Round(high * s), PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(b);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.ScaleTransform(s, s);
            draw(g);
            return b;
        }
        static void Words(Graphics g, string text, float size, Color colour, RectangleF at, StringAlignment across = StringAlignment.Near, bool heavy = true, bool wrap = false)
        {
            using var how = new StringFormat { Alignment = across, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
            if (!wrap) how.FormatFlags = StringFormatFlags.NoWrap;
            using var brush = new SolidBrush(colour);
            for (float s = size; ; s -= 1)
            {   // (smaller first, cut only when it is as small as it may be)
                using var font = Theme.Body(s, heavy);
                if (s > size * .74f && (wrap ? g.MeasureString(text, font, (int)at.Width).Height > at.Height : g.MeasureString(text, font).Width > at.Width)) continue;
                g.DrawString(text, font, brush, at, how);
                return;
            }
        }
        static void Fill(Graphics g, Color c, float x, float y, float w, float h, float r) { using var p = Theme.RoundRect(x, y, w, h, r); using var b = new SolidBrush(c); g.FillPath(b, p); }

        internal static Bitmap TabOf(string pad) => Sheet(264, 66, g =>
        {
            using (var back = new SolidBrush(Color.FromArgb(240, 30, 31, 38))) g.FillPolygon(back, new PointF[] { new(0, 0), new(264, 0), new(243, 65), new(21, 65) });
            using (var red = new SolidBrush(Color.FromArgb(238, 60, 60))) g.FillPolygon(red, new PointF[] { new(0, 0), new(264, 0), new(262, 5), new(2, 5) });
            using var ring = new Pen(Color.FromArgb(70, 130, 240), 3.2f);
            string word = GameHud.MinusOf(pad).Word;
            float from = 84;
            if (word.Length == 0) { g.DrawEllipse(ring, 33, 15, 40, 40); using var line = new Pen(Color.FromArgb(70, 130, 240), 4.5f); g.DrawLine(line, 43, 35, 63, 35); }
            else { using var box = Theme.RoundRect(26, 19, 58, 32, 8); g.DrawPath(ring, box); Words(g, word, 16, Color.FromArgb(120, 168, 255), new RectangleF(24, 19, 62, 33), StringAlignment.Center); from = 90; }
            Words(g, "FRIENDS", 33, Color.FromArgb(232, 232, 234), new RectangleF(from, 8, 244 - from, 56));
        });

        // a boxing ring from its corner, in the white of the game's own tiles, with their shadow
        internal static Bitmap ArenaOf() => Sheet(150, 112, g =>
        {
            void Ring(Color c, float dx, float dy)
            {
                using var fill = new SolidBrush(c);
                using var rope = new Pen(c, 5.5f) { LineJoin = LineJoin.Round };
                PointF P(float x, float y) => new(x + dx, y + dy);
                g.FillPolygon(fill, new[] { P(75, 60), P(134, 78), P(75, 100), P(16, 78) });
                foreach (float up in new[] { 0f, 14f }) g.DrawPolygon(rope, new[] { P(75, 34 - up * .6f), P(134, 50 - up), P(75, 74 - up), P(16, 50 - up) });
                foreach (var (x, top, foot) in new[] { (75f, 14f, 60f), (134f, 24f, 84f), (75f, 44f, 106f), (16f, 24f, 84f) })
                    using (var post = Theme.RoundRect(x - 6 + dx, top + dy, 12, foot - top, 5)) g.FillPath(fill, post);
            }
            Ring(Color.FromArgb(70, 90, 0, 40), 3, 4);
            Ring(Color.FromArgb(255, 226, 236), 0, 0);
        });

        // as the arena's own Message button: a light bar, blue at the side of its button
        internal static Bitmap ButtonOf(string text, string key) => Sheet(text.Length > 8 ? 288 : 216, 62, g =>
        {
            float w = text.Length > 8 ? 288 : 216, side = key.Length > 2 ? 92 : 64;
            using (var all = Theme.RoundRect(2, 2, w - 4, 58, 8))
            {
                using (var light = new SolidBrush(Color.FromArgb(246, 248, 250))) g.FillPath(light, all);
                var old = g.Clip;
                g.SetClip(all);
                using (var blue = new SolidBrush(Blue)) g.FillPolygon(blue, new PointF[] { new(0, 0), new(side + 8, 0), new(side - 8, 62), new(0, 62) });
                g.Clip = old;
                using var edge = new Pen(Blue, 3.5f); g.DrawPath(edge, all);
            }
            float box = key.Length > 2 ? 68 : 40;
            Fill(g, Color.White, (side - box) / 2, 14, box, 34, 8);
            Words(g, key, key.Length > 2 ? 17 : 23, Blue, new RectangleF((side - box) / 2 - 6, 14, box + 12, 35), StringAlignment.Center);
            Words(g, text, 27, Ink, new RectangleF(side + 4, 2, w - side - 12, 58), StringAlignment.Center);
        });

        internal static Bitmap BadgeOf(string text) => Sheet(48, 48, g =>
        {
            g.FillEllipse(Brushes.White, 1, 1, 46, 46);
            using var red = new SolidBrush(Color.FromArgb(230, 32, 36));
            g.FillEllipse(red, 4, 4, 40, 40);
            Words(g, text, 27, Color.White, new RectangleF(0, 1, 48, 48), StringAlignment.Center);
        });

        internal static Bitmap HeadOf(int tab, string title, int waiting, bool back) => Sheet(Wide, HeadHigh, g =>
        {
            using (var p = Theme.RoundRect(0, 0, Wide, HeadHigh + 40, 22)) using (var blue = new SolidBrush(Blue)) g.FillPath(blue, p);
            if (tab < 0)
            {
                if (back) { using var pen = new Pen(Color.White, 6) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }; g.DrawLines(pen, new PointF[] { new(40, 27), new(27, 41), new(40, 55) }); }
                Words(g, title, 34, Color.White, new RectangleF(back ? 58 : 30, 2, Wide - 90, HeadHigh));
                return;
            }
            string[] names = { "Friends", "Recents", "Inbox" };
            for (int i = 0; i < 3; i++)
            {
                float w = (Wide - 28) / 3, x = 14 + i * w;
                if (i == tab) Fill(g, White, x + 3, 16, w - 6, 50, 25);
                Words(g, names[i], 29, i == tab ? Blue : Color.White, new RectangleF(x, 15, w, 53), StringAlignment.Center);
            }
            if (waiting <= 0) return;
            using var red = new SolidBrush(Color.FromArgb(230, 32, 36));
            g.FillEllipse(red, Wide - 42, 6, 32, 32);
            Words(g, waiting > 9 ? "9+" : waiting.ToString(), 19, Color.White, new RectangleF(Wide - 46, 7, 40, 32), StringAlignment.Center);
        });

        internal static Bitmap FootOf(string text) => Sheet(Wide, FootHigh, g =>
        {
            using (var p = Theme.RoundRect(0, -40, Wide, FootHigh + 40, 22)) using (var paper = new SolidBrush(Paper)) g.FillPath(paper, p);
            Words(g, text, 19, Dim, new RectangleF(22, 0, Wide - 44, FootHigh - 4), StringAlignment.Center, wrap: text.Length > 52);
        });

        internal static Bitmap SaysOf(string text, bool news) => Sheet(Wide - 2 * Edge, text.Length > 44 ? 72 : 44, g => Words(g, text, 22, news ? Blue : Dim, new RectangleF(8, 0, Wide - 2 * Edge - 16, text.Length > 44 ? 72 : 44), wrap: text.Length > 44));

        static readonly Color[] Dots = { Color.FromArgb(62, 200, 92), Color.FromArgb(244, 184, 40), Color.FromArgb(172, 174, 180), Color.FromArgb(230, 40, 44) };

        internal static Bitmap CardOf(NativeMenu.Tile t, Bitmap? face) => Sheet(Wide - 2 * Edge, Card, g =>
        {
            float w = Wide - 2 * Edge;
            using (var p = Theme.RoundRect(1, 1, w - 2, Card - 2, 16))
            {
                using var fill = new SolidBrush(Color.FromArgb(238, 238, 241)); g.FillPath(fill, p);
                using var line = new Pen(Color.FromArgb(172, 174, 182), 1.6f); g.DrawPath(line, p);
            }
            float x = 20, right = w - 18;
            if (face != null)
            {
                using (face) using (var round = new GraphicsPath()) { round.AddEllipse(12, 12, 62, 62); g.SetClip(round); g.DrawImage(face, new RectangleF(12, 12, 62, 62)); g.ResetClip(); }
                if (t.Dot >= 0) { g.FillEllipse(Brushes.White, 54, 54, 22, 22); using var dot = new SolidBrush(Dots[t.Dot]); g.FillEllipse(dot, 57, 57, 16, 16); }
                x = 88;
            }
            else if (t.Dot >= 0) { using var dot = new SolidBrush(Dots[t.Dot]); g.FillEllipse(dot, 20, Card / 2 - 9, 18, 18); x = 54; }
            if (t.Button == ">")
            {
                using var pen = new Pen(Blue, 5) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                g.DrawLines(pen, new PointF[] { new(right - 18, 30), new(right - 5, 43), new(right - 18, 56) });
                right -= 34;
            }
            else if (t.Button.Length > 0)
            {
                bool off = t.Button == "Off";
                Fill(g, off ? Color.FromArgb(150, 154, 162) : Blue, right - 124, 19, 124, 48, 24);
                Words(g, t.Button, 24, Color.White, new RectangleF(right - 122, 18, 120, 51), StringAlignment.Center);
                right -= 134;
            }
            if (t.Line.Length > 0)
            {
                Words(g, t.Name, 29, Ink, new RectangleF(x, 8, right - x, 40));
                Words(g, t.Line, 20, Dim, new RectangleF(x + 1, 46, right - x, 30));
            }
            else Words(g, t.Name, 29, Ink, new RectangleF(x, 1, right - x, Card - 2));
        });

        internal static Bitmap PillOf(string text, int wide) => Sheet(wide, PillHigh, g =>
        {
            using var p = Theme.RoundRect(1, 1, wide - 2, PillHigh - 2, PillHigh / 2 - 1);
            using var fill = new SolidBrush(Color.FromArgb(238, 238, 241)); g.FillPath(fill, p);
            using var line = new Pen(Color.FromArgb(172, 174, 182), 1.6f); g.DrawPath(line, p);
            Words(g, text, 24, Ink, new RectangleF(8, 0, wide - 16, PillHigh), StringAlignment.Center);
        });

        internal static float SaidHigh(NativeMenu.Tile t) => t.Line.Length > 0 ? 86 : t.Name.Length > 66 ? 100 : t.Name.Length > 30 ? 76 : 52;
        internal static Bitmap SaidOf(NativeMenu.Tile t) => Sheet(Wide - 2 * Edge, SaidHigh(t), g =>
        {
            float w = Wide - 2 * Edge, h = SaidHigh(t);
            if (t.Line.Length > 0)
            {   // (a page with nothing on it yet says so)
                Words(g, t.Name, 28, Ink, new RectangleF(0, 8, w, 40), StringAlignment.Center);
                Words(g, t.Line, 21, Dim, new RectangleF(0, 48, w, 32), StringAlignment.Center);
                return;
            }
            using var font = Theme.Body(24, true);
            float wide = Math.Min(w * .84f, g.MeasureString(t.Name, font, (int)(w * .84f) - 36).Width + 40), x = t.Mine ? w - wide : 0;
            Fill(g, t.Mine ? Blue : White, x, 0, wide, h, 22);
            Words(g, t.Name, 24, t.Mine ? Color.White : Ink, new RectangleF(x + 18, 0, wide - 30, h), wrap: h > 60);
        });

        internal static Bitmap RingOf() => Sheet(384, 80, g => { Fill(g, Color.FromArgb(255, 132, 10), 0, 0, 384, 80, 20); });
    }
}
