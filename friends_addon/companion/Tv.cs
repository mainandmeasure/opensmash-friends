// SPDX-License-Identifier: GPL-3.0-or-later
// The big screen of an arena: where it hangs and how it moves, which channel is on, and its remote. The game draws it (route\tv.c).
// It is there only in an arena and never in a match: then nothing of it runs, no channel, no browser, no thread.
#nullable enable
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Media;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    enum TvPlace { Off, Wall, Full, Corner }
    /// <summary>over the whole screen: one channel, or two at once</summary>
    enum TvBoth { One, Beside, Stacked, PopOut }

    sealed class Tv : IDisposable
    {
        /// <summary>of a hundred: voices are always at their full, so what is here is under them at any setting</summary>
        internal const int Loudest = 50;
        const int StaticMs = 420, MoveMs = 520;
        const float WallX = -57, ScreenWide = 416, ScreenHigh = 234, ScreenY = 415, RoomWide = 640, RoomHigh = 300, RoomY = 390;

        readonly TvLink _link = new();
        readonly List<ITvSource> _channels = new();
        readonly Func<(uint Arena, Near.Scene Scene, IReadOnlyDictionary<int, string> Names)> _who;
        readonly Func<string> _clipboard;
        readonly bool _quiet;
        readonly Action<string> _tell;
        readonly AutoResetEvent _wake = new(false);
        readonly TvYouTube _tube;
        TvSprite[] _sprites = Array.Empty<TvSprite>();
        Thread? _pump;
        volatile bool _runs;
        // whose pictures are shown now, by film: the channel's is film _film, the second one's is the other. null: static. (one object, so that the pictures' thread never sees half of a change)
        sealed record Seen(ITvSource? Film0, ITvSource? Film1, bool Two, int Gen) { public ITvSource? At(int film) => film == 0 ? Film0 : Film1; }
        volatile Seen _seen = new(null, null, false, 0);
        int _film;
        long _staticUntil, _static2Until, _offAt, _tick, _aloneGraceUntil;
        const long TrackGraceMs = 4500;
        int _game, _turn;
        bool _drawn, _on, _alone;       // (_alone: it is heard and not seen, in a match)
        int _music = 100;
        uint _arena;
        SoundPlayer? _noise;

        public TvShow Show { get; }
        public TvScores Scores { get; } = new();
        public TvPlace Place { get; private set; } = TvPlace.Wall;
        TvPlace _back = TvPlace.Wall;
        public ITvSource Channel { get; private set; }
        public IReadOnlyList<ITvSource> Channels => _channels;
        /// <summary>0 to 100, of this player's TV alone</summary>
        public int Volume { get; private set; } = 40;
        /// <summary>0 to 100, of all that the game itself plays: under the game's own options, which stay as they are</summary>
        public int Game { get; private set; } = 100;
        /// <summary>what plays on it goes on in a match, instead of the match's music</summary>
        public bool Matches { get; private set; } = true;
        /// <summary>what was chosen, as it was kept</summary>
        public void Begin(int volume, int game, bool matches) => (Volume, Game, Matches) = (Math.Clamp(volume, 0, 100), Math.Clamp(game, 0, 100), matches);
        /// <summary>the player chose another loudness, or what matches sound like</summary>
        public Action Chosen { get; set; } = () => { };
        /// <summary>something the remote shows is another now</summary>
        public Action Changed { get; set; } = () => { };
        /// <summary>it is seen now</summary>
        public bool On => _on;
        internal bool Showing => _seen.At(_film) != null;

        /// <param name="page">opens the unseen browser with that page: null when this build has none</param>
        public Tv(bool quiet, Action<string> tell, Func<string> clipboard, Func<(uint, Near.Scene, IReadOnlyDictionary<int, string>)> who, Func<string, Func<int>, Action<string>, ITvPage?> page, Func<long>? clock = null)
        {
            (_quiet, _clipboard, _who, _tell) = (quiet, clipboard, who, tell);
            Show = new TvShow(tell, clock);
            _tube = new TvYouTube(Show, heard => page(TvYouTube.Page, () => _on ? _link.Told.EveryMs : 1000, heard));
            _channels.Add(Scores); _channels.Add(_tube);
            Channel = Scores;
        }

        /// <summary>one more channel: a live match, a friend's screen, a replay</summary>
        public void Add(ITvSource source) { if (!_channels.Contains(source)) _channels.Add(source); Changed(); }
        public void Remove(ITvSource source)
        {
            if (source == Scores || source == _tube || !_channels.Remove(source)) return;
            var before = Now;
            if (Channel == source) Tune(Scores);
            if (Second == source)
            {
                Take(Others().FirstOrDefault());
                if (Second == null && Both != TvBoth.One) { Both = TvBoth.One; _film = 0; Look(Environment.TickCount64); if (_drawn) Arrange(before); }
            }
            source.Stop();
            Changed();
        }

        // ---- the remote

        /// <summary>that channel, after a moment of static</summary>
        public void Tune(ITvSource to)
        {
            if (to == Channel || !_channels.Contains(to)) return;
            if (to == Second) { Swap(); return; }
            var before = Now;
            _byItself = false;
            Channel.Stop();
            Channel = to;
            Hear();
            if (_on) { Static(); to.Start(); }
            if (Second is { Line: true } && to.Line)
            {
                Take(Others().FirstOrDefault());
                if (Second == null && Both != TvBoth.One) { Both = TvBoth.One; _film = 0; Look(Environment.TickCount64); if (_drawn) Arrange(before); }
            }
            Changed();
        }
        /// <summary>a friend's match, or the screen that they share, that can be watched now: it comes on by itself where the scoreboard was, and goes when it is over</summary>
        public Func<ITvSource?> Fight { get; set; } = () => null;
        /// <summary>the player's own name on the scoreboard</summary>
        public Func<string> Me { get; set; } = () => "";
        int _said; long _saidAt;
        ITvSource? _fight; bool _byItself, _secondAuto;
        void LookToFight()
        {
            var now = Fight();
            if (now != null && now != _fight && Second is { } two && now != Channel && now != two && (two == Scores || two.Line) && !Channel.Line) { _secondAuto = true; Take(now); }   // (two at once: the match goes beside what is on)
            else if (now == null && _secondAuto && Second is { } oldSec && oldSec == _fight)
            {
                _secondAuto = false;
                var before = Now;
                var fallback = Others().FirstOrDefault(c => c != oldSec);
                Take(fallback);
                if (Second == null && Both != TvBoth.One) { Both = TvBoth.One; _film = 0; Look(Environment.TickCount64); if (_drawn) Arrange(before); }
                Changed();
            }
            else if (now == null || now != Second) if (now != null && Place != TvPlace.Off && (_fight == null && Channel == Scores || _byItself && now != _fight && Channel == _fight)) { Tune(now); _byItself = true; }
            else if (now == null && _byItself) { _byItself = false; if (Channel == _fight) Tune(Scores); }
            _fight = now ?? (_byItself || _secondAuto ? _fight : null);
        }
        public void Next() => Tune(_channels[(_channels.IndexOf(Channel) + 1) % _channels.Count]);

        /// <summary>the copied YouTube link: what became of it, in a few words</summary>
        public string Paste()
        {
            string id = TvLinks.Read(_clipboard());
            if (id.Length == 0) return "Copy a YouTube link first.";
            int at = Show.Add(id);
            Tune(_tube);
            Changed();
            return at switch { 0 => "It starts now.", -1 => "It is on the list already.", -2 => "The list is full.", _ => "Up next: number " + at + "." };
        }
        public void PlayPause() { Show.PlayPause(); Changed(); }
        public void Skip() { Show.Skip(); Changed(); }
        public bool Tube => Channel == _tube || Second == _tube;
        public string Title => Tube ? _tube.Title : "";
        public void Louder(int by) { Volume = Math.Clamp(Volume + by, 0, 100); Hear(); Chosen(); Changed(); }
        public void GameLouder(int by) { Game = Math.Clamp(Game + by, 0, 100); Chosen(); Changed(); }
        public void InMatches(bool on) { Matches = on; Chosen(); Changed(); }
        /// <summary>whether a specific stage was picked (false = unpicked/random stage: uses Arena TV only while custom arena music plays)</summary>
        public bool StagePicked { get; private set; }
        public void StageSelect(bool picked) { if (StagePicked == picked) return; StagePicked = picked; Changed(); }
        /// <summary>custom arena music (YouTube track actively playing)</summary>
        public bool CustomMusic => Place != TvPlace.Off && Channel == _tube && Show.Now.Id.Length > 0 && Channel.Plays;
        internal bool MatchUsesTv => Place != TvPlace.Off && Matches && CustomMusic;
        bool MatchKeepsSession(long now) => MatchUsesTv || (Place != TvPlace.Off && Matches && Channel == _tube && !_tube.Troubled && Show.Now.Id.Length > 0 && Show.Now.Playing && now <= _aloneGraceUntil);
        void Hear() { Channel.Volume = Heard(Volume); if (Second is { } two) two.Volume = 0; }   // (only one of two is heard)
        internal static int Heard(int volume) => volume * Loudest / 100;

        public void Move(TvPlace to)
        {
            if (to == Place && Both == TvBoth.One) return;
            var was = Place;
            var before = Now;
            var two = Second;
            (Place, Both, Second, _film) = (to, TvBoth.One, null, 0);
            if (two != null) Quit(two); else Look(Environment.TickCount64);
            if (to != TvPlace.Off) _back = to == TvPlace.Full ? TvPlace.Wall : to;   // (after a match it does not cover the arena)
            if (_arena != 0 && _drawn) { Arrange(before); if (to == TvPlace.Off) { _offAt = Environment.TickCount64 + MoveMs; Channel.Stop(); } else if (was == TvPlace.Off) { Static(); Channel.Start(); } }
            Changed();
        }

        // ---- two at once: over the whole screen, beside each other, one above the other, or one in the corner of the other

        public TvBoth Both { get; private set; }
        /// <summary>the other one of two: seen, and not heard. null: there is one only</summary>
        public ITvSource? Second { get; private set; }
        TvBoth _bothLast = TvBoth.One;

        IEnumerable<ITvSource> Others() => Others(Fight(), true);
        IEnumerable<ITvSource> Others(ITvSource? fight, bool hasFight)   // (what can be beside the channel, the best first)
        {
            if (!hasFight) fight = Fight();
            return _channels.Where(c => c != Channel && !(c.Line && Channel.Line))
                .OrderBy(c => c == fight ? 0 : c == _tube && Show.Now.Id.Length > 0 ? 1 : c == Scores ? 2 : 3);
        }
        /// <summary>over the whole screen, as it was watched last</summary>
        public void Watch() { if (Place != TvPlace.Full) Move(TvPlace.Full); Arranged(_bothLast); }
        /// <summary>the next way to see them, or the one before</summary>
        public void Around(int by) => Arranged((TvBoth)(((int)Both + by + 4) % 4));
        /// <summary>pop-out on or off (right stick while watching full screen)</summary>
        public void PopOut() => Arranged(Both == TvBoth.PopOut ? TvBoth.One : TvBoth.PopOut);
        public void Arranged(TvBoth to)
        {
            if (to == Both || Place != TvPlace.Full) return;
            var before = Now;
            _bothLast = Both = to;
            if (to == TvBoth.One) { var two = Second; Second = null; _film = 0; _secondAuto = false; if (two != null) Quit(two); else Look(Environment.TickCount64); }
            else if (Second == null)
            {
                var fight = Fight();
                var picked = Others(fight, true).FirstOrDefault();
                Take(picked);
                if (Second == null) Both = TvBoth.One;
                else if (fight != null && picked == fight) { _secondAuto = true; _fight = picked; }
            }
            if (_drawn) Arrange(before);
            Changed();
        }
        /// <summary>they change their places, and the other one is heard. Neither of them begins anew</summary>
        public void Swap()
        {
            if (Second is not { } two) return;
            var before = Now;
            _byItself = false; _secondAuto = false;
            (Second, Channel, _film) = (Channel, two, 1 - _film);
            (_staticUntil, _static2Until) = (_static2Until, _staticUntil);
            Hear();
            if (_drawn) Arrange(before);
            Changed();
        }
        /// <summary>something else beside the channel</summary>
        public void NextSecond()
        {
            if (Second is not { } two) return;
            var all = _channels.Where(c => c != Channel && !(c.Line && Channel.Line)).ToList();
            if (all.Count == 0) return;
            var to = all[(all.IndexOf(two) + 1) % all.Count];
            _secondAuto = false;
            if (to != two) Take(to);
            Changed();
        }
        void Take(ITvSource? two)
        {
            if (two == Second) return;
            Second?.Stop();
            Second = two;
            if (two == null) { Look(Environment.TickCount64); return; }
            two.Volume = 0;
            _static2Until = Environment.TickCount64 + StaticMs;
            Look(Environment.TickCount64);
            if (_on) two.Start();
        }
        void Quit(ITvSource two) { two.Stop(); Look(Environment.TickCount64); }
        void Look(long now)
        {
            ITvSource? one = now >= _staticUntil ? Channel : null, two = now >= _static2Until ? Second : null;
            bool hasTwo = Second != null;
            bool wasTwo = _seen.Two;
            if (!hasTwo && wasTwo) _link.OneFilm();
            var next = _film == 0 ? new Seen(one, two, hasTwo, _link.Gen) : new Seen(two, one, hasTwo, _link.Gen);
            if (next == _seen) return;
            _seen = next;
            _wake.Set();
        }

        /// <summary>a friend says that they have just won here</summary>
        public Action<string> Won { get; set; } = _ => { };
        /// <summary>a friend in this arena said something about it</summary>
        public void Heard(string friend, string text)
        {
            if (text.StartsWith("2 ", StringComparison.Ordinal)) { if (text.Length is 3 or 4 or 5 && int.TryParse(text.AsSpan(2), System.Globalization.NumberStyles.None, null, out int wins) && Scores.Told(friend, wins)) Won(friend); return; }
            if (!_there) return;
            string before = Show.Now.Id;
            Show.Hear(friend, text);
            if (Place != TvPlace.Off && Show.Now.Id.Length > 0 && before != Show.Now.Id && Channel == Scores) Tune(_tube);   // (somebody put it on: it is one TV for all)
        }

        // ---- when it is there

        bool _there;
        /// <summary>16 times a second and more, on the window's thread. there: in an arena, and in no match</summary>
        public void Step(int game, bool there, int phase)
        {
            if (game != _game) { if (_on || _alone) Leave(); _game = game; }
            if (game == 0) { if (_there || _on || _alone) { Leave(); Show.Clear(); } _there = false; _arena = 0; return; }
            long now = Environment.TickCount64;
            if (there || phase != 0) { var (arena, scene, names) = _who(); if (arena != 0 && arena != _arena) { _arena = arena; Show.Clear(); } if (now >= _tick || phase != 0) Scores.Watch(arena, phase, scene, names); }
            _there = there && phase == 0;
            bool wanted = _there && (Place != TvPlace.Off || now < _offAt);
            bool linked = _link.Attach(game);
            if (!wanted || !linked)
            {
                if (MatchUsesTv) _aloneGraceUntil = now + TrackGraceMs;
                if (linked && !_there && (_on || _alone) && MatchKeepsSession(now) && _who().Arena is not 0 and var room && room == _arena) { if (_on) Alone(); }
                else if (_on || _alone) Leave();
                if (_there || _alone) Late(now);
                Loud();
                return;
            }
            if (!_on) Come();
            _link.Beat();
            Late(now);
            Loud();
            if (Show.Turn != _turn) { _turn = Show.Turn; Changed(); }
            if (Place == TvPlace.Off) return;
            Look(now);
        }
        void Late(long now)   // (four times a second)
        {
            if (now < _tick) return;
            _tick = now + 250;
            Show.Tick();
            if (_there && Me() is { Length: > 0 } me && Scores.Wins.GetValueOrDefault(me) is > 0 and < 1000 and var wins && (wins != _said || now - _saidAt >= 10000)) { (_said, _saidAt) = (wins, now); _tell("2 " + wins); }
            if (_on) LookToFight();
            if ((_on || _alone) && Tube && Place != TvPlace.Off) _tube.Tick();
        }

        void Come()
        {
            _on = true;
            StagePicked = false;
            Place = Place == TvPlace.Off ? TvPlace.Off : _back;
            if (!_drawn) { using var b = Around(); _link.Picture(1, b); _drawn = true; }
            Arrange((TvPlace.Off, TvBoth.One, _film));
            if (!_alone) { Static(); Hear(); Channel.Start(); }   // (else it plays already)
            _alone = false;
            _runs = true;
            _pump = new Thread(Pump) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "arena TV" };
            _pump.Start();
            _link.On(true);
        }

        /// <summary>a match begins: its pictures go, its sound stays, and the match has no music of its own</summary>
        void Alone()
        {
            _alone = true;
            Unseen();
        }
        /// <summary>the game's music gives way to what plays here, in a moment and not at once</summary>
        void Loud()
        {
            bool mute = _on ? Place != TvPlace.Off && Channel.Plays : _alone && MatchUsesTv;
            int to = mute ? 0 : 100;
            _music = to < _music ? Math.Max(to, _music - 20) : Math.Min(to, _music + 10);
            _link.Loud(_music, Game);
        }

        void Leave()
        {
            _alone = false;
            StagePicked = false;
            if (_byItself) { _byItself = false; Channel.Stop(); Channel = Scores; }
            _fight = null;
            Unseen();
            Channel.Stop();
        }
        void Unseen()
        {
            _on = false; _runs = false;
            _wake.Set();
            _pump?.Join(500);
            _pump = null;
            _link.On(false);
            Second?.Stop();
            (Second, Both, _film, _secondAuto) = (null, TvBoth.One, 0, false);   // (after a match it is on the wall again, and one; StagePicked preserved for Alone() until Come/Leave)
            _seen = new(null, null, false, _link.Gen); _drawn = false; _offAt = 0;   // (the game's side may be another one next time: the frame is said again)
            StopNoise();
        }

        // ---- its places

        static (float X, float Y, float Wide, float High, float Around, float RoomY) At(TvPlace p) => p switch
        {
            TvPlace.Full => (0, 0, 1920, 1080, 0, RoomY + 340),
            TvPlace.Corner => (728, -200, 400, 225, 0, RoomY + 340),
            TvPlace.Wall => (WallX, ScreenY, ScreenWide, ScreenHigh, 1, RoomY),
            _ => (WallX, ScreenY + 340, ScreenWide, ScreenHigh, 1, RoomY + 340)
        };

        (TvPlace Place, TvBoth Both, int Film) Now => (Place, Both, _film);

        /// <summary>where a film is: its middle and its size</summary>
        internal static (float X, float Y, float Wide, float High) Where((TvPlace Place, TvBoth Both, int Film) at, int film)
        {
            var p = At(at.Place);
            bool main = film == at.Film;
            return at.Both switch
            {
                TvBoth.Beside => (main ? -480 : 480, 0, 944, 531),
                TvBoth.Stacked => (0, main ? 270 : -270, 944, 531),
                TvBoth.PopOut when !main => (690, -372, 480, 270),
                _ => main ? (p.X, p.Y, p.Wide, p.High) : (1240, -372, 480, 270)   // (out at the right side)
            };
        }

        void Arrange((TvPlace Place, TvBoth Both, int Film) from)
        {
            uint now = (uint)Environment.TickCount;
            var to = Now;
            var (a, b) = (At(from.Place), At(to.Place));
            bool two = from.Both != TvBoth.One || to.Both != TvBoth.One;
            uint swing = to.Place == TvPlace.Full && !two ? 0u : 1u;   // (over the whole screen nothing swings: its edge would be seen. Two have something dark behind them)
            TvSprite One(int image, uint colour, float ax, float ay, float aw, float ah, float bx, float by, float bw, float bh) => new()
            { FromX = ax, FromY = ay, FromWide = aw, FromHigh = ah, ToX = bx, ToY = by, ToWide = bw, ToHigh = bh, At = now, Ms = MoveMs, Swing = swing, Colour = colour, Image = image, FromAlpha = 1, ToAlpha = 1 };
            TvSprite Film(int film, int image, uint colour, float more) { var (f, t) = (Where(from, film), Where(to, film)); return One(image, colour, f.X, f.Y, f.Wide + more, f.High + more, t.X, t.Y, t.Wide + more, t.High + more); }
            int main = to.Film, other = 1 - main;
            int Image(int film) => film == 0 ? 0 : TvLink.Stills + 1;
            const uint Dark = 0xff281c16, Gold = 0xff30a0ff, Black = 0xff000000, White = 0xffffffff;
            var all = new List<TvSprite>
            {
                two ? One(-1, Dark, 0, 0, 2200, 1240, 0, 0, 2200, 1240) : One(-1, Dark, a.X, a.Y, a.Wide + 14, a.High + 14, b.X, b.Y, b.Wide + 14, b.High + 14),
                Film(main, -1, Gold, 8), Film(main, -1, Black, 0), Film(main, Image(main), White, 0),
                One(1, White, WallX, a.RoomY, RoomWide, RoomHigh, WallX, b.RoomY, RoomWide, RoomHigh)
            };
            if (two && to.Place != TvPlace.Full) { var d = all[0]; (d.ToX, d.ToY, d.ToWide, d.ToHigh) = (b.X, b.Y, b.Wide + 14, b.High + 14); all[0] = d; }
            if (two) { all.Add(Film(other, -1, Gold, 8)); all.Add(Film(other, -1, Black, 0)); all.Add(Film(other, Image(other), White, 0)); }
            _sprites = all.ToArray();
            _link.Show(_sprites);
        }

        /// <summary>the stand it is on: two loudspeakers, the frame, and the row of lights under it (docs: arena-v6)</summary>
        internal static Bitmap Around()
        {
            const float s = 1.2f, L = (RoomWide - ScreenWide) / 2, T = RoomY + RoomHigh / 2 - ScreenY - ScreenHigh / 2, R = L + ScreenWide, B = T + ScreenHigh;
            var b = new Bitmap((int)(RoomWide * s), (int)(RoomHigh * s), PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(b);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(s, s);
            PointF[] Screen(float o) => new PointF[] { new(L - o, T - o), new(R + o, T - o), new(R - 9 + o, B + o), new(L + 9 - o, B + o) };
            void Fill(Color a, Color z, float angle, params PointF[] shape)
            {
                float x0 = shape.Min(p => p.X), y0 = shape.Min(p => p.Y);
                using var brush = new LinearGradientBrush(new RectangleF(x0 - 1, y0 - 1, shape.Max(p => p.X) - x0 + 2, shape.Max(p => p.Y) - y0 + 2), a, z, angle);
                g.FillPolygon(brush, shape);
            }
            void Soft(float x, float y, float wide, float high, int dark)   // (a shadow without an edge)
            {
                for (int i = 0; i < 8; i++) { using var one = new SolidBrush(Color.FromArgb(dark / 8, 0, 6, 16)); g.FillEllipse(one, x + i * wide / 40, y + i * high / 18, wide - i * wide / 20, high - i * high / 9); }
            }
            // The light comes from above, and it is seen from a little above too: every part has its top, its front and a side that is in the dark.
            Soft(8, B + 30, RoomWide - 16, 26, 200);
            Fill(Color.FromArgb(70, 112, 150), Color.FromArgb(30, 58, 88), 90, new(44, B + 4), new(RoomWide - 44, B + 4), new(RoomWide - 26, B + 18), new(26, B + 18));   // (the stage: its top)
            Soft(L - 90, B + 3, R - L + 180, 14, 170);
            Fill(Color.FromArgb(24, 52, 80), Color.FromArgb(5, 14, 28), 90, new(26, B + 18), new(RoomWide - 26, B + 18), new(RoomWide - 32, B + 40), new(32, B + 40));   // (its front)
            using (var edge = new Pen(Color.FromArgb(200, 150, 205, 235), 1.4f)) g.DrawLine(edge, 27, B + 18, RoomWide - 27, B + 18);
            using (var glow = new SolidBrush(Color.FromArgb(60, 60, 210, 255))) g.FillRectangle(glow, 36, B + 21, RoomWide - 72, 13);
            for (int i = 0; i < 20; i++)
            {
                using var light = new LinearGradientBrush(new RectangleF(0, B + 23, 1, 9), Color.FromArgb(235, 255, 255), Color.FromArgb(70, 190, 235), 90f);
                g.FillRectangle(light, 42 + i * 28.2f, B + 24, 20, 7);
            }
            foreach (bool left in new[] { true, false })
            {
                const float top = 100, wide = 60;
                float x = left ? L - 78 : R + 18, inner = left ? x + wide : x, far = inner + (left ? 11 : -11);
                Fill(Color.FromArgb(24, 30, 44), Color.FromArgb(8, 11, 20), 90, new(inner, top), new(far, top - 7), new(far, B + 4), new(inner, B + 12));   // (the side that looks at the screen)
                Fill(Color.FromArgb(150, 172, 200), Color.FromArgb(98, 118, 148), 90, new(x, top), new(x + wide, top), left ? new(far, top - 7) : new(x + wide - 8, top - 7), left ? new(x + 8, top - 7) : new(far, top - 7));
                Fill(Color.FromArgb(82, 98, 124), Color.FromArgb(26, 32, 48), 90, new(x, top), new(x + wide, top), new(x + wide, B + 12), new(x, B + 12));
                using (var lit = new Pen(Color.FromArgb(150, 205, 222, 245), 1.3f)) g.DrawLines(lit, new PointF[] { new(x + .7f, B + 11), new(x + .7f, top + .7f), new(x + wide, top + .7f) });
                foreach (var (y, r) in new[] { (122f, 11f), (160f, 17f), (209f, 21f) })
                {
                    float cx = x + wide / 2;
                    RectangleF Round(float o, float down = 0) => new(cx - o, y - o + down, 2 * o, 2 * o);
                    using (var under = new SolidBrush(Color.FromArgb(110, 0, 0, 0))) g.FillEllipse(under, Round(r + 2, 2.5f));
                    using (var ring = new LinearGradientBrush(Round(r + 2), Color.FromArgb(255, 212, 130), Color.FromArgb(150, 66, 12), 90f)) g.FillEllipse(ring, Round(r + 1.5f));
                    using (var hole = new GraphicsPath())   // (the cone goes in: dark above, where its edge throws a shadow)
                    {
                        hole.AddEllipse(Round(r - 1.5f));
                        using var cone = new PathGradientBrush(hole) { CenterPoint = new(cx, y + r * .35f), CenterColor = Color.FromArgb(84, 98, 122), SurroundColors = new[] { Color.FromArgb(8, 10, 18) } };
                        g.FillPath(cone, hole);
                    }
                    using (var cap = new GraphicsPath())
                    {
                        cap.AddEllipse(Round(r * .36f));
                        using var ball = new PathGradientBrush(cap) { CenterPoint = new(cx - r * .12f, y - r * .16f), CenterColor = Color.FromArgb(226, 236, 250), SurroundColors = new[] { Color.FromArgb(72, 86, 112) } };
                        g.FillPath(ball, cap);
                    }
                }
            }
            // (the box behind the frame: what of its sides and its underside is seen, and never over the picture)
            var whole = g.Save();
            using (var pane = new GraphicsPath()) { pane.AddPolygon(Screen(1)); g.SetClip(pane, CombineMode.Exclude); }
            Fill(Color.FromArgb(110, 46, 8), Color.FromArgb(48, 18, 6), 90, new(L - 15, 0), new(R + 15, 0), new(R + 9, B + 15), new(L - 9, B + 15));
            Fill(Color.FromArgb(76, 28, 6), Color.FromArgb(28, 10, 4), 90, new(L - 4, B + 9), new(R + 4, B + 9), new(R + 9, B + 15), new(L - 9, B + 15));
            g.Restore(whole);
            // (the frame, with its middle cut out: a little narrower below, and it covers the corners of the picture)
            using (var way = new GraphicsPath(FillMode.Alternate))
            {
                way.AddPolygon(new PointF[] { new(L - 10, 0), new(R + 10, 0), new(R + 4, B + 9), new(L - 4, B + 9) });
                way.AddPolygon(Screen(0));
                using var gold = new LinearGradientBrush(new RectangleF(0, 0, RoomWide, B + 12), Color.FromArgb(255, 206, 116), Color.FromArgb(196, 88, 14), 90f);
                g.FillPath(gold, way);
            }
            using (var lit = new Pen(Color.FromArgb(230, 255, 240, 206), 1.6f)) g.DrawLines(lit, new PointF[] { new(L - 3.6f, B + 8), new(L - 9.4f, .8f), new(R + 9.4f, .8f) });
            using (var dim = new Pen(Color.FromArgb(200, 120, 48, 6), 1.6f)) g.DrawLines(dim, new PointF[] { new(R + 9.4f, 1), new(R + 3.6f, B + 8.4f), new(L - 3.6f, B + 8.4f) });
            // (the glass lies deeper: the frame's shadow on it, most of it above, and a light that slides over it)
            var glass = g.Save();
            using (var pane = new GraphicsPath())
            {
                pane.AddPolygon(Screen(0));
                g.SetClip(pane, CombineMode.Intersect);
                Fill(Color.FromArgb(150, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), 90, new(L, T), new(R, T), new(R, T + 15), new(L, T + 15));
                Fill(Color.FromArgb(110, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), 0, new(L, T), new(L + 11, T), new(L + 20, B), new(L + 9, B));
                Fill(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(80, 0, 0, 0), 0, new(R - 9, T), new(R, T), new(R - 9, B), new(R - 18, B));
                Fill(Color.FromArgb(46, 255, 255, 255), Color.FromArgb(4, 255, 255, 255), 90, new(L + 40, T), new(L + 150, T), new(L + 62, B), new(L - 48, B));
                Fill(Color.FromArgb(30, 255, 255, 255), Color.FromArgb(2, 255, 255, 255), 90, new(L + 164, T), new(L + 188, T), new(L + 100, B), new(L + 76, B));
            }
            g.Restore(glass);
            using (var inside = new Pen(Color.FromArgb(235, 52, 20, 4), 2)) g.DrawPolygon(inside, Screen(0));
            var hole2 = Screen(1.6f);
            using (var lip = new Pen(Color.FromArgb(210, 255, 226, 170), 1.3f)) g.DrawLines(lip, new[] { hole2[1], hole2[2], hole2[3] });
            return b;
        }

        // ---- the pictures

        void Pump()
        {
            var last = new object?[2];
            var serial = new int[2];
            uint dice = 0x2545F491;
            var snow = new byte[160 * 90 * 4];
            while (_runs)
            {
                var (_, _, every) = _link.Told;
                var seen = _seen;
                bool snows = false;
                for (int film = 0; film < 2; film++)
                {
                    if (!seen.Two && film != _film) { last[film] = null; continue; }
                    var from = seen.At(film);
                    if (from == null) { Snow(snow, ref dice); _link.Film(new TvPicture(snow, 160, 90, 0), film, seen.Gen); last[film] = null; snows = true; }
                    else if (from.Newest is { } p && (last[film] != from || p.Serial != serial[film])) { (last[film], serial[film]) = (from, p.Serial); _link.Film(p, film, seen.Gen); }
                }
                _wake.WaitOne(snows ? Math.Max(45, every) : Math.Max(12, every / 2));
            }
        }

        /// <summary>what a TV shows between two channels: grey noise, and a bright bar that rolls through</summary>
        internal static void Snow(byte[] to, ref uint dice)
        {
            int bar = (int)(dice % 90);
            for (int y = 0, i = 0; y < 90; y++)
            {
                int more = Math.Max(0, 60 - 8 * Math.Abs(y - bar));
                for (int x = 0; x < 160; x++, i += 4)
                {
                    dice ^= dice << 13; dice ^= dice >> 17; dice ^= dice << 5;
                    to[i] = to[i + 1] = to[i + 2] = (byte)Math.Min(255, (dice >> 24) * 3 / 4 + more); to[i + 3] = 255;
                }
            }
        }

        void Static()
        {
            _staticUntil = Environment.TickCount64 + StaticMs;
            Look(Environment.TickCount64);
            if (_quiet || Volume == 0) return;
            StopNoise();
            _noise = new SoundPlayer(new MemoryStream(Noise(Heard(Volume) / 100f)));
            try { _noise.Play(); } catch (Exception e) when (e is InvalidOperationException or TimeoutException) { }
        }
        void StopNoise() { if (_noise is not { } n) return; _noise = null; n.Stop(); n.Dispose(); }

        /// <summary>made here: a click, then a hiss that fades. A WAV</summary>
        internal static byte[] Noise(float loud)
        {
            const int Rate = 22050, N = Rate * StaticMs / 1000;
            var m = new MemoryStream();
            using var w = new BinaryWriter(m);
            w.Write("RIFF"u8); w.Write(36 + N * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(N * 2);
            uint dice = 0x9E3779B9;
            float low = 0;
            for (int i = 0; i < N; i++)
            {
                dice ^= dice << 13; dice ^= dice >> 17; dice ^= dice << 5;
                float t = (float)i / N, hiss = (int)dice / 2147483648f;
                low += (hiss - low) * .45f;
                float click = i < 500 ? MathF.Sin(i * .055f) * (1 - i / 500f) : 0;
                w.Write((short)(Math.Clamp((low * .5f * MathF.Min(1, t * 12) * (1 - t) + click * .4f) * loud * .45f, -1, 1) * 32767));
            }
            w.Flush();
            return m.ToArray();
        }

        public void Dispose() { if (_on || _alone) Leave(); Channel.Stop(); _link.Dispose(); _runs = false; _wake.Set(); }
    }
}
