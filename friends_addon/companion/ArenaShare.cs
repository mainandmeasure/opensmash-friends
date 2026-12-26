// SPDX-License-Identifier: GPL-3.0-or-later
// Pictures for and from the friends in this arena (core\VideoShare.cs), as channels of the Arena TV: Live Match, Screen Share, Instant
// Replay and Highlights. Who fights is shown by itself while somebody watches, and only then; a screen only after the player says so.
#nullable enable
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    sealed class ArenaShare : IDisposable
    {
        /// <summary>one line of the TV Remote</summary>
        public sealed record Row(string Key, string Name, string Line, string Help, string Button, Action Go);

        readonly Func<VideoShare?> _line;
        readonly Func<nint> _game;
        readonly Func<nint, IVideoGrab> _grab;
        readonly string _clips;
        readonly VideoTail _tail = new();
        readonly LiveChannel _live, _screen;
        readonly ReplayChannel _replay, _highlights;
        Thread? _sender;
        volatile bool _end, _fights, _screenOn, _shareMatch = true;
        volatile VideoTrack _last = new([], []);
        readonly SoundTail _sound = new();
        readonly Func<nint, IShareCapture> _capture;
        readonly Func<ITvOutput> _output;
        public Func<LobbyVoice?> Voice { get; init; } = () => null;
        public bool Quiet { get; init; }
        public Func<bool> Showing { get; init; } = () => true;
        int _generation;

        VideoPlayer Listen(Func<int> volume, Func<bool> on)
        {
            var speakers = new List<(string, int, int)>();
            int Level()
            {
                if (!Showing()) return 0;
                speakers.Clear();
                Voice()?.Speakers(speakers);
                return volume() / (speakers.Count == 0 ? 1 : 3);
            }
            return new VideoPlayer(Level, _output, () => !Quiet && !_fights && on());
        }
        long _foughtAt, _next, _brokenUntil, _saidUntil;
        volatile string _said = "";
        volatile bool _saving;
        bool _ended = true;

        /// <summary>something the remote shows is another now</summary>
        public Action Changed { get; set; } = () => { };
        /// <summary>Live Match, Screen Share, Instant Replay, Highlights: for Tv.Add</summary>
        /// <summary>what comes on by itself: the live match's channel while a friend here fights and shows it, otherwise the screen that a friend shares</summary>
        public ITvSource? Fight => _line()?.Offers() is { Count: > 0 } all ? all.Any(o => o.Kind == VideoKind.Match) ? _live : _screen : null;
        public ITvSource[] Channels => new ITvSource[] { _live, _screen, _replay, _highlights };
        /// <summary>the friends see this player's matches (kept in the settings by whoever sets it)</summary>
        public bool ShareMatch { get => _shareMatch; set => _shareMatch = value; }
        /// <summary>this PC's screen is shared: the sign for it must be seen</summary>
        public bool ScreenOn => _screenOn;
        int _eyes;
        /// <summary>the last match's end is there to be played or kept</summary>
        public bool HasReplay => _last.Pictures.Length > 0;

        /// <param name="line">null whenever this player is with no friends in an arena or left voice chat</param>
        /// <param name="game">the game's window, 0: none</param>
        /// <param name="clips">the folder for kept clips</param>
        public ArenaShare(Func<VideoShare?> line, Func<nint> game, string clips, Func<nint, IVideoGrab>? grab = null, Func<nint, IShareCapture>? capture = null, Func<ITvOutput>? output = null)
        {
            (_line, _game, _clips) = (line, game, clips);
            _capture = capture ?? (window => new ShareSound(window));
            _output = output ?? (() => new VideoOutput());
            _grab = grab ?? (window => new VideoGrab(window, VideoGuard.Wide, VideoGuard.High));
            _live = new LiveChannel("Live Match", VideoKind.Match, line, "NO MATCH NOW", "It starts by itself", _tail.Add, _sound, Listen);
            _screen = new LiveChannel("Screen Share", VideoKind.Screen, line, "NOBODY SHARES", "Share yours with the remote", null, null, Listen);
            _replay = new ReplayChannel("Instant Replay", () => new[] { _last }, "NO REPLAY YET", "Watch a match first", Listen);
            _highlights = new ReplayChannel("Highlights", Kept, "NO HIGHLIGHTS YET", "Keep a replay first", Listen);
        }

        // ---- on the window's thread

        /// <summary>as often as the voice looks at the fight. scene: who fights in this PC's game</summary>
        public void Pulse(Near.Scene scene)
        {
            long now = Environment.TickCount64;
            if (scene.Local >= 0 && scene.Present != 0) _foughtAt = now;
            bool fights = _foughtAt != 0 && now - _foughtAt < 1500;   // (the last blow and a moment after it belong to it)
            if (fights == _fights && now < _next) return;
            _next = now + 250;
            if (fights != _fights) { _fights = fights; if (fights) Over(); _ended = false; }
            if (_line() is not { } line) { Gone(); return; }
            line.Offer(VideoKind.Match, fights && _shareMatch && now >= _brokenUntil);
            line.Offer(VideoKind.Screen, _screenOn && !fights && now >= _brokenUntil);   // (in a match only the match: one picture at a time)
            _live.Look(); _screen.Look();
            if (_screenOn && line.Watchers(VideoKind.Screen) is var eyes && eyes != _eyes) { _eyes = eyes; Changed(); }   // (the remote says how many watch)
            if (!fights && !_live.Shows && !_ended) Over();
            if (_live.Shows) _ended = false;
            if (_sender == null && Wanted(line) != VideoKind.None) { _end = false; (_sender = new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "arena TV sender" }).Start(); }
        }

        // a match is over: its end is what Instant Replay shows
        void Over()
        {
            _ended = true;
            var all = _tail.Copy(); _tail.Clear();
            var sound = _sound.Finish(all);
            if (all.Length < VideoEncoder.Fps) return;
            _last = new(all, sound); Changed();
        }

        /// <summary>no friends here any more: nothing is shared, and a screen does not come back by itself</summary>
        public void Gone()
        {
            _end = true;
            if (!_ended) Over();
            _live.Look(); _screen.Look();
            if (_screenOn) { _screenOn = false; Changed(); }
        }

        /// <summary>the player shares this PC's screen, or ends it</summary>
        public void Screen(bool on)
        {
            on = on && _line() != null;
            if (_screenOn == on) return;
            _screenOn = on; _eyes = 0; _brokenUntil = 0; _next = 0;
            if (!on) _line()?.Offer(VideoKind.Screen, false);
            Changed();
        }

        /// <summary>keeps the last match's end on this PC</summary>
        public void Keep()
        {
            var all = _last;
            if (all.Pictures.Length == 0 || _saving) return;
            _saving = true;
            new Thread(() =>
            {
                string? why = VideoClip.Save(Path.Combine(_clips, "Match " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss") + ".mp4"), all.Pictures, all.Sound);
                (_said, _saidUntil, _saving) = (why ?? "Kept in Videos", Environment.TickCount64 + 6000, false);
                Changed();
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "save TV clip" }.Start();
        }

        /// <summary>the lines for the TV Remote, in this order</summary>
        public IEnumerable<Row> Rows()
        {
            if (_line() is { } line)
            {
                int eyes = line.Watchers(VideoKind.Screen);
                yield return new("tvscreen", _screenOn ? "You share your screen" : "Share Screen", !_screenOn ? "" : eyes == 0 ? "Nobody watches now" : eyes == 1 ? "1 friend watches" : eyes + " friends watch", _screenOn ? "" : "Friends see and hear your PC", _screenOn ? "Stop" : "Share", () => Screen(!_screenOn));
                yield return new("tvmatch", "Show My Matches", "", "Friends here can watch you fight", _shareMatch ? "On" : "Off", () => { _shareMatch = !_shareMatch; _next = 0; Changed(); });
            }
            if (HasReplay) yield return new("tvkeep", "Last Match", Environment.TickCount64 < _saidUntil ? _said : "", "Its last 15 seconds", _saving ? "..." : "Keep", Keep);
        }

        IEnumerable<VideoTrack> Kept()
        {
            string[] files;
            try { files = new DirectoryInfo(_clips) is { Exists: true } d ? d.GetFiles("Match *.mp4").OrderByDescending(f => f.LastWriteTimeUtc).Take(10).Select(f => f.FullName).ToArray() : Array.Empty<string>(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }
            foreach (string f in files)
            {
                var frames = VideoClip.Load(f).ToArray();
                if (frames.Length > 1) yield return new(frames, VideoAac.Load(f));
            }
        }

        // ---- the sender's thread: only while somebody watches

        VideoKind Wanted(VideoShare line) => Environment.TickCount64 < _brokenUntil ? VideoKind.None : _fights ? _shareMatch && line.Watchers(VideoKind.Match) > 0 ? VideoKind.Match : VideoKind.None
            : _screenOn && line.Watchers(VideoKind.Screen) > 0 ? VideoKind.Screen : VideoKind.None;

        void Work()
        {
            IVideoGrab? grab = null; VideoEncoder? encoder = null;
            VideoShare? to = null; var kind = VideoKind.None;
            var small = new byte[VideoGuard.Wide * VideoGuard.High * 3 / 2]; var ready = new List<VideoFrame>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double busy = 0; int every = 1000 / VideoEncoder.Fps, counted = 0; long due = 0;
            bool whole = false, any = false; long moved = 0;
            try
            {
                while (!_end)
                {
                    if (_line() is not { } line) break;
                    var now = Wanted(line);
                    if (now == VideoKind.None) break;
                    if (line != to || now != kind || encoder == null)
                    {
                        grab?.Dispose(); grab = null; encoder?.Dispose(); encoder = null;
                        (to, kind, any) = (line, now, false);
                        nint window = kind == VideoKind.Match ? _game() : 0;
                        if (kind == VideoKind.Match && window == 0) throw new VideoException("no game window", -1);
                        encoder = VideoEncoder.Open(VideoGuard.Wide, VideoGuard.High, line.Rate) ?? throw new VideoException("no encoder", -1);
                        grab = _grab(window);
                        int generation = Interlocked.Increment(ref _generation);
                        if (now == VideoKind.Match) _sound.Clear();
                        if (!Quiet) ShareSound.Send(() => _capture(window),
                            () => !_end && generation == Volatile.Read(ref _generation) && _line() == line && Wanted(line) == now,
                            clock, now, p => { line.SendSound(now, p); if (now == VideoKind.Match) _sound.Add(p); });
                    }
                    double from = clock.Elapsed.TotalMilliseconds;
                    whole |= line.TakeKeyWanted();
                    bool fresh = grab!.Next(small);
                    if (fresh) { any = true; moved = clock.ElapsedMilliseconds; }
                    // (a screen on which nothing moves gives no new picture: the old one again, twice a second or for who has none yet)
                    if (fresh || any && (whole || clock.ElapsedMilliseconds - moved >= 500))
                    {
                        if (!fresh) moved = clock.ElapsedMilliseconds;
                        if (!encoder.SetRate(line.Rate)) { encoder.Dispose(); encoder = VideoEncoder.Open(VideoGuard.Wide, VideoGuard.High, line.Rate) ?? throw new VideoException("no encoder", -1); }
                        encoder.Encode(small, (uint)clock.ElapsedMilliseconds, whole, ready); whole = false;
                    }
                    else encoder.Rest(ready);
                    foreach (var f in ready) { line.Send(kind, f); if (kind == VideoKind.Match) _tail.Add(f); }
                    ready.Clear();
                    busy += clock.Elapsed.TotalMilliseconds - from;
                    if (++counted == 60)
                    {   // (a PC that has too much to do already shows fewer pictures, then none)
                        if (busy / counted > every * .5) { if (every > 40) throw new VideoException("too slow", -1); every = 66; }
                        busy = 0; counted = 0;
                    }
                    due = Math.Max(due + every, clock.ElapsedMilliseconds - every);
                    int left = (int)(due - clock.ElapsedMilliseconds);
                    if (left > 0) Thread.Sleep(left);
                }
            }
            catch (Exception e) when (e is VideoException or OutOfMemoryException or DllNotFoundException or EntryPointNotFoundException or SEHException)
            { _brokenUntil = Environment.TickCount64 + 60000; }   // (offered again after a minute; a match does not notice)
            finally { Interlocked.Increment(ref _generation); grab?.Dispose(); encoder?.Dispose(); _sender = null; }
        }

        public void Dispose()
        {
            _end = true;
            _sender?.Join(1000);
            foreach (var c in Channels) { c.Stop(); (c as IDisposable)?.Dispose(); }
        }
    }

    /// <summary>decoded pictures in turn; each is left alone for a quarter of a second after the next ones came, longer than the TV looks at it</summary>
    sealed class Reel : IDisposable
    {
        const int Many = 8;
        readonly byte[][] _all = new byte[Many][];
        VideoDecoder? _decoder;
        int _turn;
        static int _serial;
        public static int Serial => Interlocked.Increment(ref _serial);
        /// <summary>null: it gave no picture</summary>
        public TvPicture? Next(VideoFrame f)
        {
            _decoder ??= VideoDecoder.Open() ?? throw new VideoException("no decoder", -1);
            if (!_decoder.Decode(f)) return null;
            int i = _turn++ % Many;
            if (_all[i]?.Length != _decoder.Pixels.Length) _all[i] = new byte[_decoder.Pixels.Length];
            _decoder.Pixels.CopyTo(_all[i], 0);
            return new TvPicture(_all[i], _decoder.Wide, _decoder.High, Serial);
        }
        public void Anew() { _decoder?.Dispose(); _decoder = null; }
        public void Dispose() => Anew();

        /// <summary>a still picture with a few words, while there is nothing to show</summary>
        public static TvPicture Card(string big, string small)
        {
            using var b = new Bitmap(VideoGuard.Wide, VideoGuard.High, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b))
            using (var back = new LinearGradientBrush(new Rectangle(0, 0, b.Width, b.Height), Color.FromArgb(18, 34, 96), Color.FromArgb(8, 120, 160), 60f))
            using (var one = new Font(FontFamily.GenericSansSerif, 48, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var two = new Font(FontFamily.GenericSansSerif, 26, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var soft = new SolidBrush(Color.FromArgb(210, 228, 240)))
            using (var how = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.FillRectangle(back, 0, 0, b.Width, b.Height);
                g.DrawString(big, one, Brushes.White, new RectangleF(10, 90, 620, 90), how);
                g.DrawString(small, two, soft, new RectangleF(10, 190, 620, 80), how);
            }
            var bits = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var all = new byte[b.Width * b.Height * 4];
            Marshal.Copy(bits.Scan0, all, 0, all.Length);
            b.UnlockBits(bits);
            return new TvPicture(all, b.Width, b.Height, Serial);
        }
    }

    /// <summary>what a friend's PC sends now</summary>
    sealed class LiveChannel : ITvSource, IDisposable
    {
        readonly VideoKind _kind;
        readonly Func<VideoShare?> _line;
        readonly Action<VideoFrame>? _keep;
        readonly SoundTail? _keepSound;
        readonly Func<Func<int>, Func<bool>, VideoPlayer> _listen;
        volatile VideoPlayer? _player;
        readonly string _big, _small;
        readonly ConcurrentQueue<VideoFrame> _came = new();
        readonly AutoResetEvent _wake = new(false);
        readonly Dictionary<string, long> _refused = new();
        volatile TvPicture? _newest;
        TvPicture? _card;
        volatile bool _on, _bad;
        volatile Thread? _thread;
        VideoShare? _at;
        string _friend = "";

        public LiveChannel(string name, VideoKind kind, Func<VideoShare?> line, string big, string small, Action<VideoFrame>? keep,
            SoundTail? keepSound, Func<Func<int>, Func<bool>, VideoPlayer> listen) =>
            (Name, _kind, _line, _big, _small, _keep, _keepSound, _listen) = (name, kind, line, big, small, keep, keepSound, listen);
        public string Name { get; }
        public bool Line => true;
        public bool Plays => _keepSound != null && _on && _at != null;
        public TvPicture? Newest => _newest;
        public int Volume { get; set; }
        /// <summary>a friend's picture is on it</summary>
        public bool Shows => _friend.Length > 0;

        public void Start()
        {
            if (_on) return;
            _on = true;
            _newest = _card ??= Reel.Card(_big, _small);
            Look();
        }
        public void Stop() { _on = false; Look(); _newest = null; _wake.Set(); }

        /// <summary>finds who shows something, and notices when they end. On the window's thread, a few times a second</summary>
        public void Look()
        {
            var line = _line();
            if (!_on || line == null || line != _at || _bad)
            {
                if (_friend.Length > 0)
                {
                    if (_bad) _refused[_friend] = Environment.TickCount64 + 60000;   // (their pictures cannot be shown: not asked for again at once)
                    if (_at is { } old && old.Watched == (_friend, _kind)) { old.Watch("", VideoKind.None); old.Picture = null; old.Sound = null; }
                    End();
                }
                (_at, _bad) = (line, false);
                if (!_on || line == null) return;
            }
            if (_friend.Length > 0) { if (line.Watched == (_friend, _kind)) return; End(); }
            foreach (var (name, kind, full) in line.Offers())
            {
                if (kind != _kind || full || _refused.TryGetValue(name, out long until) && Environment.TickCount64 < until) continue;
                _came.Clear();
                line.Picture = f => { if (_came.Count < 90) _came.Enqueue(f); _wake.Set(); };   // (three seconds behind at most, then a gap: see Work)
                if (!line.Watch(name, _kind)) continue;
                _friend = name;
                _keepSound?.Clear();
                var player = _player = _listen(() => Volume, () => _on && line.Watched == (name, _kind));
                line.Sound = p =>
                {
                    if (player != _player || !VideoSound.Fine(p, _kind)) return;
                    player.Put(p);
                    _keepSound?.Add(p);
                };
                if (_thread == null) (_thread = new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "arena TV picture" }).Start();
                return;
            }
        }
        void End() { _player?.Dispose(); _player = null; _came.Clear(); _friend = ""; if (_on) _newest = _card; _wake.Set(); }

        void Work()
        {
            using var reel = new Reel();
            uint last = 0; bool whole = false; long idle = Environment.TickCount64;
            while (_on)
            {
                if (!_came.TryDequeue(out var f)) { if (Environment.TickCount64 - idle > 10000) break; _wake.WaitOne(250); continue; }
                idle = Environment.TickCount64;
                if (_came.Count > 45 && !f.Key) { whole = false; continue; }   // (this PC is too slow for it: on to the next whole one)
                if (f.Key) whole = true; else if (!whole) continue;
                try
                {
                    if (!VideoGuard.Fine(f)) { _bad = true; whole = false; continue; }
                    if (f.Ms < last) reel.Anew();   // (another friend's, or begun anew)
                    last = f.Ms;
                    _keep?.Invoke(f);
                    var player = _player;
                    if (reel.Next(f) is { } p && player != null)
                    {
                        long left = player.Picture(f.Ms) - Environment.TickCount64;
                        if (left > 0) Thread.Sleep((int)Math.Min(150, left));
                        if (_on && player == _player) _newest = p;
                    }
                }
                catch (Exception e) when (e is VideoException or OutOfMemoryException) { reel.Anew(); _bad = true; whole = false; }
            }
            _thread = null;
        }
        public void Dispose() { Stop(); _thread?.Join(500); }
    }

    /// <summary>encoded pictures that are there already, one row after another, over and over</summary>
    sealed class ReplayChannel : ITvSource, IDisposable
    {
        readonly Func<IEnumerable<VideoTrack>> _all;
        readonly string _big, _small;
        readonly AutoResetEvent _wake = new(false);
        volatile TvPicture? _newest;
        TvPicture? _card;
        volatile Thread? _thread;
        volatile int _run;

        readonly Func<Func<int>, Func<bool>, VideoPlayer> _listen;
        public ReplayChannel(string name, Func<IEnumerable<VideoTrack>> all, string big, string small, Func<Func<int>, Func<bool>, VideoPlayer> listen)
            => (Name, _all, _big, _small, _listen) = (name, all, big, small, listen);
        public string Name { get; }
        public TvPicture? Newest => _newest;
        public int Volume { get; set; }

        public void Start()
        {
            if (_thread != null) return;
            _newest = _card ??= Reel.Card(_big, _small);
            int run = ++_run;
            (_thread = new Thread(() => Work(run)) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "arena TV replay" }).Start();
        }
        public void Stop() { _run++; _thread = null; _wake.Set(); _newest = null; }

        void Work(int run)
        {
            using var reel = new Reel();
            while (run == _run)
            {
                bool any = false;
                foreach (var (frames, sound) in _all())
                {
                    if (run != _run) return;
                    if (frames.Length < 2) continue;
                    any = true;
                    reel.Anew();
                    using var player = _listen(() => Volume, () => run == _run);
                    int at = 0;
                    foreach (var f in frames)
                    {
                        if (run != _run || f.Ms < frames[0].Ms || f.Ms - frames[0].Ms > 60000) break;
                        try
                        {
                            var p = reel.Next(f);
                            long due = player.Picture(f.Ms);
                            while (at < sound.Length && VideoSound.Time(sound[at]) <= f.Ms + 240L) player.Put(sound[at++]);
                            while (run == _run && due > Environment.TickCount64) _wake.WaitOne((int)Math.Clamp(due - Environment.TickCount64, 1, 100));
                            if (p != null && run == _run) _newest = p;
                        }
                        catch (Exception e) when (e is VideoException or OutOfMemoryException) { break; }
                    }
                    for (int i = 0; i < 10 && run == _run; i++) _wake.WaitOne(100);   // (the last picture stands for a second)
                }
                if (!any) { if (run == _run) _newest = _card; _wake.WaitOne(1000); }
            }
        }
        public void Dispose() => Stop();
    }
}
