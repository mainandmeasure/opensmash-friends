// SPDX-License-Identifier: GPL-3.0-or-later
// What Friends shows inside the game's own picture, over its menus and in a match: the game draws it itself (route\hud.c), there
// is no window. Here is what it draws: up to 64 sprites, each a place, a size, a colour and one of 16 pictures, with their moves.
#nullable enable
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    /// <summary>places: the middle of the sprite, from the middle of a screen of 1920 x 1080, up is more. Times: Environment.TickCount</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct HudSprite
    {
        public float FromX, FromY, ToX, ToY, Wide, High;
        public uint At, Ms, Shown, Gone, Colour;   // 0xAABBGGRR, times the picture's own
        public int Image;                          // -1: a plain area
        public float FromAlpha, ToAlpha;

        public static HudSprite Still(int image, float x, float y, float wide, float high, uint colour = 0xffffffff, float alpha = 1) =>
            new() { FromX = x, ToX = x, FromY = y, ToY = y, Wide = wide, High = high, Colour = colour, Image = image, FromAlpha = alpha, ToAlpha = alpha };
    }

    sealed unsafe class HudLink : IDisposable
    {
        public const int Images = 71, Quick = 46, Shared = 16, Sprites = 64, Wide = 768, High = 240;
        const int Head = 64, One = 56, Image = 16 + Wide * High * 4;
        MemoryMappedFile? _file;
        MemoryMappedViewAccessor? _view;
        int _process, _turn;
        readonly int[] _turns = new int[Images];
        long _again;

        public bool Attach(int process)
        {
            if (process != _process) { Dispose(); _process = process; _again = 0; }
            if (_view != null) return true;
            if (process == 0 || Environment.TickCount64 < _again) return false;
            _again = Environment.TickCount64 + 2000;
            try
            {
                _file = MemoryMappedFile.OpenExisting("Local\\osf_hud_" + process, MemoryMappedFileRights.ReadWrite);
                _view = _file.CreateViewAccessor(0, Head + Sprites * One + Images * Image);
                int mark = _view.ReadInt32(0);
                if (mark is not (0x3148534F or 0x3248534F)) { Close(); return false; }   // "OSH1", "OSH2"
                Buttons = mark == 0x3148534F;
                _turn = _view.ReadInt32(4) & ~1;
                for (int i = 0; i < Images; i++) _turns[i] = _view.ReadInt32(Head + Sprites * One + (long)i * Image) & ~1;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Close(); return false; }
        }

        /// <summary>whether the game's side can read a button at all</summary>
        public bool Buttons { get; private set; }
        public void Beat() => _view?.Write(12, Environment.TickCount);
        /// <summary>0 no match, 1 it is about to begin, 2 the fight, 3 it is over</summary>
        public int Phase => _view?.ReadInt32(20) ?? 0;
        /// <summary>a page of the game's own lies over its screen (Message in an arena, a question): nothing of ours belongs there</summary>
        public bool Paged => PagedFor(400);
        /// <summary>matches route\tv.c's 1000 ms native suppression window while a game-owned page is over the screen</summary>
        public bool TvPaged => PagedFor(1000);
        bool PagedFor(int ms) => _view?.ReadInt32(56) is { } at && at != 0 && unchecked((int)((uint)Environment.TickCount - (uint)at)) < ms;
        public int Presses => _view?.ReadInt32(32) ?? 0;
        public bool Held => _view is { } v && v.ReadInt32(36) != 0;
        /// <summary>which button of the game's is listened to, as its bit there: 0 none, 0x800 the - button</summary>
        public void Listen(int button) => _view?.Write(28, button);

        /// <summary>a picture of 32 bits with alpha, not multiplied. other: of another thing than the one before in this place, which is not drawn for it meanwhile</summary>
        public void Picture(int slot, Bitmap b, bool other = false)
        {
            if (_view == null || slot is < 0 or >= Images || b.Width > Wide || b.Height > High) return;
            long at = Head + Sprites * One + (long)slot * Image;
            _view.Write(at, _turns[slot] + 1);
            Thread.MemoryBarrier();
            _view.Write(at + 4, b.Width); _view.Write(at + 8, b.Height); _view.Write(at + 12, other ? 1 : 0);
            var bits = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var line = new byte[b.Width * 4];
            for (int y = 0; y < b.Height; y++)
            {
                Marshal.Copy(bits.Scan0 + y * bits.Stride, line, 0, line.Length);
                for (int i = 0; i < line.Length; i += 4) (line[i], line[i + 2]) = (line[i + 2], line[i]);
                _view.WriteArray(at + 16 + (long)y * line.Length, line, 0, line.Length);
            }
            b.UnlockBits(bits);
            Thread.MemoryBarrier();
            _view.Write(at, _turns[slot] += 2);
        }

        public void Show(IReadOnlyList<HudSprite> all)
        {
            if (_view == null) return;
            int n = Math.Min(all.Count, Sprites);
            _view.Write(4, _turn + 1);
            Thread.MemoryBarrier();
            for (int i = 0; i < n; i++) { var s = all[i]; _view.Write(Head + (long)i * One, ref s); }
            _view.Write(8, n);
            Thread.MemoryBarrier();
            _view.Write(4, _turn += 2);
        }

        void Close() { _view?.Dispose(); _file?.Dispose(); _view = null; _file = null; }
        public void Dispose() { if (_view != null) try { Listen(0); Show(Array.Empty<HudSprite>()); } catch (Exception e) when (e is IOException or ObjectDisposedException) { } Close(); _process = 0; }
    }

    /// <summary>all of it for the game that runs, asked 16 times a second and only while one does</summary>
    sealed partial class GameHud : IDisposable
    {
        const int Minus = 0x800, PanelImage = 0;
        const float PanelWide = 600, PanelHigh = 150, PanelY = 262;
        static readonly string Stand = Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_DISCORDMIC") ?? "";   // (tests: the program that is taken for Discord)
        readonly HudLink _link = new();
        readonly System.Windows.Forms.Timer _timer = new() { Interval = 60 };
        readonly DiscordMute? _mute;
        readonly Func<int> _game;
        readonly Func<string> _mode;
        readonly Action<string> _keep;
        readonly Func<bool> _talks;
        readonly Func<int, bool, List<(string Name, int Level, int Slot)>> _rows;
        readonly Func<int> _present;
        readonly Func<string> _pad;
        readonly string?[] _labels = new string?[HudLink.Shared];
        int _process;
        MutePanel _shown;
        List<HudSprite> _panel = new();
        readonly QuickLink _quick = new();
        readonly DropLink _dropped = new();
        DropPanel? _drop;
        bool _dropShown, _signs, _inArena;   // (_inArena: in one, not in its match)
        /// <summary>the friends' drop-down (the - button in the menus); null: not in this one</summary>
        public NativeMenu? Friends { get; init; }
        public MatchMic? Badge { get; set; }
        /// <summary>the big screen of an arena; null: not in this one</summary>
        public Tv? Tv { get; init; }
        public Func<string, bool, int, Bitmap?> Face { get; init; } = (_, _, _) => null;
        QuickPanel? _menu;
        bool _menuSeen;
        long _since;
        /// <summary>Start held for two seconds opens the quick menu; null: not in this one</summary>
        public IQuickHost? Quick { get; init; }
        /// <summary>now and then while no game runs</summary>
        public Action? NoGame { get; init; }
        long _noGame;
        /// <summary>it was opened by this player before: how to is not shown any more</summary>
        public string Learned { get; init; } = "";
        bool _changed = true;

        /// <param name="talks">this player is in the friends' voice chat</param>
        public GameHud(string folder, bool quiet, Func<int> game, Func<string> mode, Action<string> keep, Func<bool> talks, Func<int, bool, List<(string Name, int Level, int Slot)>> rows, Func<int> present, Func<string> pad)
        {
            (_present, _pad) = (present, pad);
            _rows = rows;
            (_game, _mode, _keep, _talks) = (game, mode, keep, talks);
            if (!quiet || Stand.Length > 0) _mute = new DiscordMute(Stand.Length == 0 ? new DiscordMic() : new DiscordMic(id => { try { using var p = System.Diagnostics.Process.GetProcessById(id); return p.ProcessName == Stand; } catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; } }), Path.Combine(folder, "discord-muted.txt"));
            _timer.Tick += (_, _) => Tick();
            _timer.Start();
        }

        void Tick()
        {
            int game = _game();
            if (_process != game)
            {
                _process = game;
                _since = Environment.TickCount64;
                _menu?.Forget();
                _drop?.Forget();
                Badge?.Reset();
                Array.Clear(_labels);
                _shown = MutePanel.None;
                _panel.Clear();
                _changed = true;
            }
            if (game == 0 && NoGame != null && Environment.TickCount64 >= _noGame) { _noGame = Environment.TickCount64 + 15000; NoGame(); }
            else if (game != 0) _noGame = 0;
            bool on = _link.Attach(game);
            _timer.Interval = on || _mute?.Holds == true ? 60 : 1000;
            if (on) _link.Beat();
            if (_mute != null)
            {
                string mode = _mode(), now = _mute.Step(on ? game : 0, on ? _link.Phase : 0, on ? _link.Buttons ? _link.Presses : -1 : 0, on && _link.Held, mode, Environment.TickCount64);
                if (now != mode) _keep(now);
                if (on) { _link.Listen(_mute.Panel == MutePanel.Ask ? Minus : 0); if (_mute.Panel != _shown) Slide(_mute.Panel); }
            }
            Tv?.Step(on ? game : 0, _inArena, on ? _link.Phase : 0);
            if (!on) { _shown = MutePanel.None; _panel.Clear(); _changed = true; return; }
            Tell(game);
            if (Menu(game)) { _dropped.TvFull(false); _dropped.Drain(); _dropped.Target(0); Badge?.Close(); return; }
            if (Drop(game) || TripCard()) return;
            bool signs = (_dropped.Top || _inArena && !_link.Paged) && _link.Phase == 0 && Friends != null;
            if (signs != _signs) { _signs = signs; _changed = true; }
            if (_panel.RemoveAll(s => s.Gone != 0 && unchecked((int)((uint)Environment.TickCount - s.Gone)) > 0) > 0) _changed = true;
            int phase = _link.Phase;
            if ((phase is 0 or 2 ? _rows(game, phase == 0) : null) is { } rows && (rows.Count > 0 || _signs || phase == 2 && Badge != null))
            {
                var sprites = new List<HudSprite>();
                if (_signs)
                {
                    _drop!.Signs(sprites, _dropped.Top, _inArena, _pad(), Friends!.Waiting, _dropped.Panel);
                    if (_inArena && Tv != null && Friends.StageScreen.Length > 0) _drop.StageSign(sprites, Friends.StageScreen, Tv);
                }
                else if (Friends != null && (!_inArena || phase != 0)) Friends.ClearStageScreen();
                sprites.AddRange(_panel);
                int line = 0;
                const int Speaking = 14, Muted = 15;
                int present = phase == 2 ? _present() : 0;
                if (phase == 2) Badge?.Show(_link, _dropped, sprites);
                foreach (var (name, level, seat) in rows)
                {
                    if (name.Length == 0 || phase == 0 && level == 0) continue;
                    if (level > 0 && Icon(present, seat) is { } at)
                    {   // (who speaks in a match is seen on their own fighter, not in the corner)
                        Wave(sprites, at, level, seat);
                        continue;
                    }
                    // Keep each speaker's picture when the order changes. hud.c throttles texture replacements.
                    int slot = Array.IndexOf(_labels, name, 1, MatchMic.First - 1);
                    if (slot < 0) slot = Array.IndexOf(_labels, null, 1, MatchMic.First - 1);
                    if (slot < 0)
                        for (int i = 1; i < MatchMic.First; i++)
                            if (!rows.Any(r => r.Name == _labels[i])) { slot = i; break; }
                    if (slot < 0) break;
                    float y = 490 - 42 * line++;
                    if (_labels[slot] != name)
                    {
                        using var b = Label(name);
                        _link.Picture(slot, b);
                        _labels[slot] = name;
                    }
                    sprites.Add(HudSprite.Still(slot, -795, y, 300, 40));
                    if (phase == 0)
                    {
                        int icon = level < 0 ? Muted : Speaking;
                        if (_labels[icon] == null)
                        {
                            using var mic = Microphone(level < 0);
                            _link.Picture(icon, mic);
                            _labels[icon] = "";
                        }
                        sprites.Add(HudSprite.Still(icon, -698, y, 34, 34));
                    }
                    else if (level > 0)
                    {
                        float width = Math.Clamp(MathF.Sqrt(level), 6, 68);
                        sprites.Add(HudSprite.Still(-1, -735 + width / 2, y, width, 6, 0xff78ef40));
                    }
                }
                _link.Show(sprites);
                _changed = true;
            }
            else if (_changed) { _changed = false; _link.Show(_panel); }
        }

        // true: the quick menu has the picture
        bool Menu(int game)
        {
            if (Quick is not { } host || !_quick.Attach(game)) return false;
            _quick.Beat(host.QuickLabels);
            _menu ??= new QuickPanel(_link, host);
            var sprites = new List<HudSprite>();
            bool open = _quick.Open;
            foreach (var key in _quick.Keys())
                if (_menuSeen && !_menu.Press(key)) { _quick.Close(); open = false; }
            float held = _quick.Held;
            if (open)
            {
                if (!_menuSeen) { _menu.Begin(_link.Phase != 0); Learn(); }
                _menu.Show(sprites, _link.Phase != 0);
            }
            else if (held > 0) _menu.Holding(sprites, held, 2000, _link.Phase != 0);
            else if (Teaches()) { _menu.Teach(sprites); sprites.AddRange(_panel); }
            _menuSeen = open;
            _timer.Interval = open || held > 0 ? 25 : 60;
            if (sprites.Count == 0)
            {
                if (_menuShown) { _menuShown = false; _menu.Close(); _changed = true; }
                if (_link.Phase == 0 && Environment.TickCount64 - _since > 4000 && _menu.Ready(sprites)) { sprites.AddRange(_panel); _link.Show(sprites); _changed = true; }
                return false;
            }
            _menuShown = true;
            _link.Show(sprites);
            return true;
        }
        // true: the friends' drop-down has the picture
        bool Drop(int game)
        {
            if (Friends is not { } menu || !_dropped.Attach(game)) { _inArena = false; return false; }
            string scene = _dropped.Scene;
            bool main = scene == MainMenu, arena = Arenas.Contains(scene), may = _link.Phase == 0 && !_quick.Open && (main || arena || Others.Contains(scene));
            _inArena = arena && _link.Phase == 0;
            _dropped.Zl(arena);
            menu.AtMenu = main || scene == ArenaDoor;
            menu.CanWalk ??= () => menu.Game == _process && _process != 0 && _link.Phase == 0 && !_quick.Open && _dropped.Scene is MainMenu or ArenaDoor;
            menu.Scene = scene;
            _dropped.Beat(may, menu.Typing);
            _dropped.Rematch(menu.ArenaTick(game, _link.Phase, arena && may));
            _drop ??= new DropPanel(_link, menu, Face);
            if (!_dropShown) { menu.Sound = _dropped.Sound; menu.Leave = _dropped.Close; }
            bool open = _dropped.Open && _link.Phase == 0;
            bool tvFull = !open && _inArena && _link.Phase == 0 && !_link.TvPaged && Tv is { Place: TvPlace.Full, On: true };
            bool arenaSigns = arena && _inArena && _link.Phase == 0 && !_link.Paged;
            bool stageVisible = !open && arenaSigns && Tv is { Place: not TvPlace.Off } && menu.StageScreen is "select" or "bgm";
            _dropped.TvFull(tvFull);
            if (_link.Phase != 2 || Badge == null) { Badge?.Close(); _drop.Mouse(_dropped, open, arenaSigns, may, stageVisible); }
            foreach (var key in _dropped.Keys())
            {
                if (menu.Open)
                {
                    if (!_drop.Pad(key)) { _dropped.Close(); open = false; }
                }
                else if (tvFull && Tv is { Place: TvPlace.Full, On: true } tv)
                {
                    switch (key)
                    {
                        case DropKey.Left: tv.Around(-1); _dropped.Sound(1); break;
                        case DropKey.Right: tv.Around(1); _dropped.Sound(1); break;
                        case DropKey.Up: tv.Swap(); _dropped.Sound(4); break;
                        case DropKey.Pop: tv.PopOut(); _dropped.Sound(2); break;
                        case DropKey.Back: tv.Move(TvPlace.Wall); _dropped.Sound(3); break;
                    }
                }
            }
            if (open && scene.Length > 0 && !main && !arena && !Others.Contains(scene)) { _dropped.Close(); open = false; }   // (the game went on to another screen)
            if (open && !_dropShown) { menu.Pressed(new[] { "open", Opens(_dropped.Page, arena, menu.Waiting) }); _dropped.Sound(2); }
            if (!open)
            {
                if (_dropShown) { menu.Pressed(new[] { "close" }); _drop.Close(); _dropShown = false; _changed = true; }
                return false;
            }
            _dropShown = true;
            _timer.Interval = 25;
            var sprites = new List<HudSprite>();
            if (_dropped.Top) _drop.Signs(sprites, true, false, _pad(), menu.Waiting, _dropped.Panel);
            _drop.Show(sprites);
            _link.Show(sprites);
            return true;
        }
        /// <summary>the page it opens at: DropLink.Page says which button it was</summary>
        internal static string Opens(int button, bool arena, int waiting) => button switch { 1 => "inbox", 2 when arena => "invite", 3 when !arena => "myarena", 4 when !arena => "friends", _ => arena ? "arena" : waiting > 0 ? "inbox" : "friends" };
        // the game's own names of its scenes (route\drop.c)
        const string MainMenu = "MainMenuScene", ArenaDoor = "OnlineMeleeRoomTopScene";
        static readonly string[] Arenas = { "OnlineMeleeRoomScene" }, Others = { ArenaDoor };
        bool _menuShown;
        int _taught = -1;   // the game that was told, by its number

        // Once in a game, in its menus, for some seconds; never again when it was opened once
        bool Teaches()
        {
            long there = Environment.TickCount64 - _since;
            if (Learned.Length == 0 || _taught == _process || there < 25000 || _link.Phase != 0) return false;
            if (there > 32000 || File.Exists(Learned)) { _taught = _process; return false; }
            return true;
        }
        void Learn() { if (Learned.Length > 0 && !File.Exists(Learned)) try { File.WriteAllText(Learned, "opened"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

        // The game's own places for the players' pictures at the bottom (ui/layout/info/info_melee: its animation "player", a frame for
        // each number of players, and in each panel the pane set_rep_00): the middle, and how wide the picture's plate is.
        static readonly float[][] Panels =
        {
            new float[] { -390, 350 }, new float[] { -644, -20, 604 }, new float[] { -610, -202, 206, 614 },
            new float[] { -832, -415, 2, 420, 837 }, new float[] { -832, -498, -164, 169, 503, 837 },
            new float[] { -832, -554, -275, 2, 280, 559, 837 }, new float[] { -832, -594, -355, -117, 121, 359, 598, 837 }
        };

        /// <summary>the picture of the fighter with that number; null when it is not in this match</summary>
        internal static (float X, float Y, float Wide)? Icon(int present, int seat)
        {
            int players = System.Numerics.BitOperations.PopCount((uint)present);
            if (seat is < 0 or > 7 || (present & (1 << seat)) == 0 || players is < 2 or > 8) return null;
            float x = Panels[players - 2][System.Numerics.BitOperations.PopCount((uint)present & ((1u << seat) - 1))];
            return players <= 4 ? (x - 104, -427, 120) : (x - 66, -452, 78);
        }

        // Green bars across the picture, that jump with the voice
        static void Wave(List<HudSprite> sprites, (float X, float Y, float Wide) at, int level, int seat)
        {
            const int Bars = 7;
            float loud = Math.Clamp(MathF.Sqrt(level) / 68, .18f, 1), step = at.Wide * .8f / Bars, wide = step * .56f, now = Environment.TickCount64 % 100000 / 1000f;
            for (int i = 0; i < Bars && sprites.Count + 2 <= HudLink.Sprites; i++)
            {
                float middle = 1 - MathF.Abs(i - 3) / 5f, move = .55f + .45f * MathF.Sin(now * (9 + 2.3f * (i * 3 % 5)) + i * 1.9f + seat);
                float x = at.X + (i - 3) * step, high = Math.Max(wide, at.Wide * .62f * loud * middle * move);
                sprites.Add(HudSprite.Still(-1, x, at.Y, wide + 4, high + 4, 0xff000000, .55f));
                sprites.Add(HudSprite.Still(-1, x, at.Y, wide, high, 0xff78ef40));
            }
        }

        internal static string Connection(int ping, int port)
        {
            string mark = port switch { 1 => "Open Port", 2 => "Port closed", _ => "" };
            return ping < 0 ? mark : ping + " ms" + (mark.Length > 0 ? "   " + mark : "");
        }

        static Bitmap Microphone(bool muted)
        {
            var b = new Bitmap(64, 64, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(b);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(muted ? Color.White : Color.FromArgb(64, 239, 120), 5)
                { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(pen, 13, 10, 38, 36, 0, 180);
            g.DrawLine(pen, 32, 46, 32, 56);
            g.DrawLine(pen, 22, 56, 42, 56);
            pen.Width = 18;
            g.DrawLine(pen, 32, 14, 32, 28);
            if (muted)
            {
                pen.Color = Color.Black;
                pen.Width = 11;
                g.DrawLine(pen, 8, 8, 56, 56);
                pen.Color = Color.FromArgb(255, 52, 60);
                pen.Width = 6;
                g.DrawLine(pen, 8, 8, 56, 56);
            }
            return b;
        }

        static Bitmap Label(string name)
        {
            var b = new Bitmap(450, 60, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(b);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            using var back = new SolidBrush(Color.FromArgb(224, 22, 22, 26));
            g.FillPolygon(back, new Point[] { new(0, 2), new(450, 2), new(430, 58), new(0, 58) });
            g.FillRectangle(Brushes.Red, 0, 2, 9, 56);
            using var font = Theme.Body(27, true);
            using var fit = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(name, font, Brushes.White, new RectangleF(17, 0, 295, 60), fit);
            return b;
        }

        // In from the right edge, and out there again. What it says can change while it stays.
        // ---- notices, drawn by the game at the top right: in its menus and arenas. A new picture makes the game stand still for a
        // moment, so none comes in a match: it waits until that is over, and is left out when it is old by then
        const float BannerWide = 640, BannerHigh = 200, BannerX = 960 - BannerWide / 2 - 6, BannerY = 540 - BannerHigh / 2 - 14;
        const int BannerMs = 5000, OldMs = 180000;
        readonly List<(Func<Bitmap> Draw, Func<bool> Still, Action Sound, long At, int Game)> _notices = new();
        long _noticeEnds;

        /// <summary>false: this game's drawing cannot be reached, it is to be said in another way. still: whether it counts when its turn comes</summary>
        public bool Notice(Func<Bitmap> draw, Func<bool> still, Action sound)
        {
            int game = _game();
            if (game == 0 || !_link.Attach(game)) return false;
            if (_notices.Count >= 4) _notices.RemoveAt(0);
            _notices.Add((draw, still, sound, Environment.TickCount64, game));
            return true;
        }

        void Tell(int game)
        {
            long now = Environment.TickCount64;
            if (_link.Phase != 0) { if (_noticeEnds > now) { _noticeEnds = 0; if (_shown == MutePanel.None) { _panel.Clear(); _changed = true; } } return; }
            if (_shown != MutePanel.None || _menuShown || _dropShown || now < _noticeEnds + 420) return;
            _notices.RemoveAll(n => n.Game != game || now - n.At > OldMs || !n.Still());
            if (_notices.Count == 0) return;
            var next = _notices[0];
            _notices.RemoveAt(0);
            using (var b = next.Draw()) _link.Picture(PanelImage, b);
            uint at = (uint)Environment.TickCount | 1;
            float outside = 960 + BannerWide / 2 + 20;
            var come = HudSprite.Still(PanelImage, BannerX, BannerY, BannerWide, BannerHigh);
            (come.FromX, come.At, come.Ms, come.Gone) = (outside, at, 380, at + BannerMs);
            var go = HudSprite.Still(PanelImage, BannerX, BannerY, BannerWide, BannerHigh);
            (go.ToX, go.At, go.Ms, go.Shown, go.Gone) = (outside, at + BannerMs, 280, at + BannerMs, at + BannerMs + 300);
            _panel = new() { come, go };
            _noticeEnds = now + BannerMs + 300;
            _changed = true;
            next.Sound();
        }

        void Slide(MutePanel to)
        {
            uint now = (uint)Environment.TickCount | 1;
            float inside = 960 - PanelWide / 2, outside = 960 + PanelWide / 2 + 20;
            var s = HudSprite.Still(PanelImage, inside, PanelY, PanelWide, PanelHigh);
            if (to != MutePanel.None)
            {
                using var b = Draw(to, _talks(), to == MutePanel.Ask ? _pad() : "");
                _link.Picture(PanelImage, b);
                if (_shown == MutePanel.None) (s.FromX, s.At, s.Ms) = (outside, now, 420);
            }
            else (s.ToX, s.At, s.Ms, s.Gone) = (outside, now, 300, now + 320);
            _panel = new() { s };
            _shown = to;
            _changed = true;
        }

        /// <summary>what the - button of the game is on that kind of controller (the names of SDL, as in the game's log), as it is printed
        /// there ("": a minus), and where it is</summary>
        internal static (string Word, string Where) MinusOf(string pad) => pad switch
        {
            "xbox360" => ("BACK", "Back, left of the Xbox button"),
            "xboxone" => ("VIEW", "View, left of the Xbox button"),
            "ps3" => ("SELECT", "Select, left of the PS button"),
            "ps4" => ("SHARE", "Share, left of the touchpad"),
            "ps5" => ("CREATE", "Create, left of the touchpad"),
            "keyboard" => ("BKSP", "Backspace"),
            _ => ("", "\u2212, the small button at the upper left")
        };

        /// <summary>what is on the ZL button of that controller</summary>
        internal static string ZlOf(string pad) => pad switch { "xbox360" or "xboxone" => "LT", "ps3" or "ps4" or "ps5" => "L2", "keyboard" => "Q", _ => "ZL" };

        /// <summary>what is on the + button of that controller</summary>
        internal static string PlusOf(string pad) => pad switch
        {
            "xbox360" => "Start", "xboxone" => "Menu", "ps3" => "Start", "ps4" or "ps5" => "Options", "keyboard" => "Enter", "" => "Start", _ => "+"
        };

        /// <summary>the kind of player 1's controller by the game's log: the last one that connected</summary>
        internal static string PadOf(string log)
        {
            var all = System.Text.RegularExpressions.Regex.Matches(log, @"^\[input\] player 1: "".*"" \((\w+), GUID ", System.Text.RegularExpressions.RegexOptions.Multiline);
            return all.Count > 0 ? all[^1].Groups[1].Value : "";
        }

        /// <summary>in the manner of the game's own: a dark bar with a slanted end and a red edge</summary>
        internal static Bitmap Draw(MutePanel what, bool talks, string pad = "")
        {
            const int w = HudLink.Wide, h = 192;   // (4 : 1, as it is shown)
            var (title, line, button, edge) = what switch
            {
                MutePanel.Ask => ("Mute Discord?", "Press " + MinusOf(pad).Where, "Hold: always", Color.FromArgb(230, 0, 18)),
                MutePanel.Muted => ("Discord is muted", "On again when the match is over", "", Color.FromArgb(34, 170, 90)),
                MutePanel.Always => ("Muted in every match", "On again after it. Hold Start to change it", "", Color.FromArgb(34, 170, 90)),
                MutePanel.Failed => ("Discord still hears you", "It could not be muted. Mute it in Discord", "", Color.FromArgb(240, 150, 0)),
                _ => ("Discord hears you", "Your microphone is on again", "", Color.FromArgb(40, 120, 230))
            };
            var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(b);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            PointF[] Bar(float left) => new PointF[] { new(left + 54, 8), new(w + 2, 8), new(w + 2, h - 8), new(left, h - 8) };
            using (var red = new SolidBrush(edge)) g.FillPolygon(red, Bar(6));
            using (var back = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(250, 22, 22, 26), Color.FromArgb(250, 52, 50, 60), 90f)) g.FillPolygon(back, Bar(26));
            using var big = Theme.Display(66);
            using var small = Theme.Body(28, true);
            using var white = new SolidBrush(Color.White);
            using var dim = new SolidBrush(Color.FromArgb(206, 206, 214));
            using var mid = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            float x = 92;
            if (what == MutePanel.Ask)
            {
                using var dark = new SolidBrush(Color.FromArgb(24, 24, 28));
                if (MinusOf(pad).Word is { Length: > 0 } word)
                {
                    g.FillRectangle(white, x - 8, 48, 94, 50);
                    using var key = Theme.Body(23, true);
                    g.DrawString(word, key, dark, new RectangleF(x - 14, 48, 106, 52), mid);
                }
                else
                {
                    g.FillEllipse(white, x, 34, 78, 78);
                    g.FillRectangle(dark, x + 20, 68, 38, 10);
                }
                g.DrawString(button, small, white, x + 100, 122 + 6);
                g.DrawString(title, big, white, x + 92, 8);
                using var tiny = Theme.Body(25);
                g.DrawString(line, tiny, dim, x + 100, 98);
                return b;
            }
            g.DrawString(title, big, white, x - 8, 14);
            g.DrawString(line, small, dim, x, 120);
            return b;
        }

        public void Dispose() { _timer.Dispose(); _mute?.Restore(); Tv?.Dispose(); _dropped.Dispose(); _link.Dispose(); }
    }
}
