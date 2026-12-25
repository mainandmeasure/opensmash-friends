// "window", without apart.py: a window of the test's own is captured, far outside every screen (Windows draws none on a hidden desktop).
// The Arena TV's pictures through Windows' own encoder, packets that get lost, and the decoder: a made-up moving picture.
// Nothing of the screen is captured. Run it through apart.py. "software": without the graphics card's encoder.
using System.Diagnostics;
using System.Net;
using OpenSmash.FriendsCore;
using OpenSmash.Launcher;

if (args.Contains("window")) return OwnWindow.Run();
if (args.Contains("heard")) return HeardSound.Run();
int bad = 0, all = 0;
void Check(bool ok, string what) { all++; if (!ok) bad++; Console.WriteLine((ok ? "PASS " : "FAIL ") + what); }
const int W = VideoGuard.Wide, H = VideoGuard.High;
var random = new Random(3);
var noise = new byte[W * H]; for (int i = 0; i < noise.Length; i++) noise[i] = (byte)random.Next(24);
// a background that glides, two boxes that run and jump, some grain
byte[] Made(int t)
{
    var p = new byte[W * H * 3 / 2];
    Array.Fill(p, (byte)128, W * H, W * H / 2);
    for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) p[y * W + x] = (byte)(50 + ((x + 2 * t) / 40 + y / 40) % 2 * 50 + noise[(y * W + x + t * 7919) % noise.Length]);
    foreach (var (bx, by, l, u, v) in new[] { (100 + (int)(90 * Math.Sin(t / 12.0)), 150 + (int)(90 * Math.Sin(t / 7.0)), 90, 90, 240), (440 + (int)(120 * Math.Sin(t / 9.0)), 160 + (int)(100 * Math.Cos(t / 8.0)), 150, 200, 60) })
        for (int y = by & ~1; y < (by & ~1) + 80; y++) for (int x = bx & ~1; x < (bx & ~1) + 60; x++) { p[y * W + x] = (byte)l; int c = W * H + y / 2 * W + (x & ~1); p[c] = (byte)u; p[c + 1] = (byte)v; }
    return p;
}
double Like(byte[] a, byte[] b) { double s = 0; for (int i = 0; i < a.Length; i++) if (i % 4 != 3) { double d = a[i] - b[i]; s += d * d; } s /= a.Length * .75; return s == 0 ? 99 : 10 * Math.Log10(255 * 255 / s); }
var film = Enumerable.Range(0, 300).Select(Made).ToArray();
var truth = new byte[W * H * 4];

if (args.Contains("aac")) return FakeSound.Clip(film, Check) && bad == 0 ? 0 : 1;
FakeSound.Timing(Check);
if (!args.Contains("sound"))
{
foreach (bool hardware in args.Contains("software") ? new[] { false } : new[] { true, false })
{
    using var encoder = VideoEncoder.Open(W, H, 900_000, hardware);
    if (encoder == null) { Check(false, "an encoder"); continue; }
    if (hardware && !encoder.Hardware) { Console.WriteLine("note: this PC gave no hardware encoder"); continue; }
    string kind = encoder.Hardware ? "hardware" : "software";
    Console.WriteLine($"note: {kind}: {encoder.Name}");
    using var decoder = VideoDecoder.Open()!;
    var frames = new List<VideoFrame>(); var ready = new List<VideoFrame>();
    var me = Process.GetCurrentProcess();
    var cpu = me.TotalProcessorTime; var clock = Stopwatch.StartNew();
    for (int i = 0; i < 300; i++)
    {
        encoder.Encode(film[i], (uint)(i * 33), i == 100, ready); frames.AddRange(ready); ready.Clear();
        int left = (int)(i * 33.3 - clock.ElapsedMilliseconds); if (left > 0) Thread.Sleep(left);
    }
    for (int i = 0; i < 20; i++) { Thread.Sleep(5); encoder.Rest(frames); }
    me.Refresh(); double spent = (me.TotalProcessorTime - cpu).TotalMilliseconds;
    long bytes = frames.Sum(f => (long)f.Data.Length);
    Console.WriteLine($"note: {kind}: 10 s of 640x360 at 30: {spent:0} ms of processor time ({spent / clock.ElapsedMilliseconds * 100:0.0}% of one core), {bytes >> 10} KB, {bytes * 8 / 10_000} kbit/s, largest {frames.Max(f => f.Data.Length)} bytes");
    Check(frames.Count >= 290, $"{kind}: {frames.Count} of 300 pictures encoded");
    Check(frames[0].Key && frames.Count(f => f.Key) >= 5 && frames.Any(f => f.Key && f.Ms is >= 3300 and <= 3366), $"{kind}: whole pictures every 2 s and when asked ({string.Join(" ", frames.Where(f => f.Key).Select(f => f.Ms))})");
    Check(frames.All(VideoGuard.Fine), $"{kind}: every one passes the look before the decoder");
    Check(bytes * 8 / 10 < 1_300_000, $"{kind}: about 1 Mbit/s");
    cpu = me.TotalProcessorTime; clock.Restart();
    double worst = 99, sum = 0; int shown = 0;
    foreach (var f in frames) if (decoder.Decode(f)) shown++;
    me.Refresh(); spent = (me.TotalProcessorTime - cpu).TotalMilliseconds;
    Console.WriteLine($"note: decoding the same 10 s: {spent:0} ms of processor time ({spent / 100:0.0}% of one core)");
    Check(shown >= frames.Count - 2 && decoder.Wide == W && decoder.High == H, $"{kind}: {shown} pictures decoded, {decoder.Wide}x{decoder.High}");
    Check(encoder.SetRate(300_000), $"{kind}: the rate changes while it runs");

    // through VideoShare with losses, by a clock of its own
    foreach (double loss in new[] { 0, .005 })
    {
        long now = 1_000_000; var wire = new List<(bool ToB, byte[] P)>();
        var atA = new IPEndPoint(IPAddress.Loopback, 1); var atB = new IPEndPoint(IPAddress.Loopback, 2);
        using var a = new VideoShare((_, p) => wire.Add((true, p)), false, () => now); using var b = new VideoShare((_, p) => wire.Add((false, p)), false, () => now);
        a.Refresh(new() { [atB] = "B" }, _ => "s"); b.Refresh(new() { [atA] = "A" }, _ => "s");
        void Step() { now += 8; a.Tick(); b.Tick(); var w = wire.ToArray(); wire.Clear(); if (loss > 0) random.Shuffle(w); foreach (var (toB, p) in w) if (random.NextDouble() >= loss) { if (toB) b.Receive(atA, p); else a.Receive(atB, p); } }
        a.Offer(VideoKind.Match, true); for (int i = 0; i < 600; i++) Step();
        using var seen = VideoDecoder.Open()!; using var fresh = VideoEncoder.Open(W, H, 900_000, hardware)!;
        int got = 0; worst = 99; sum = 0;
        b.Picture = f =>
        {
            if (!VideoGuard.Fine(f) || !seen.Decode(f)) return;
            VideoDecoder.ToBgra(film[f.Ms / 33], W, H, W, H, truth);
            double like = Like(seen.Pixels, truth); worst = Math.Min(worst, like); sum += like; got++;
        };
        b.Watch("A", VideoKind.Match); for (int i = 0; i < 60; i++) Step();
        for (int i = 0; i < 300; i++)
        {
            fresh.Encode(film[i], (uint)(i * 33), a.TakeKeyWanted(), ready);
            if (fresh.Hardware) { Thread.Sleep(6); fresh.Rest(ready); }
            foreach (var f in ready) a.Send(VideoKind.Match, f); ready.Clear();
            for (int k = 0; k < 4; k++) Step();
        }
        for (int i = 0; i < 60; i++) Step();
        Check(got > (loss == 0 ? 285 : 120) && worst > 22, $"{kind}, {loss * 100:0.0}% of the packets lost and out of order: {got} of 300 pictures seen, like the original {sum / Math.Max(1, got):0.0} dB, the worst {worst:0.0} dB");
    }

    // a clip on the disk, and back
    string folder = Path.Combine(Path.GetTempPath(), "friends clip " + Guid.NewGuid().ToString("N")[..6]), file = Path.Combine(folder, "clip.mp4");
    try
    {
        string? why = VideoClip.Save(file, frames);
        Check(why == null && File.Exists(file), $"{kind}: a clip is saved ({why ?? (new FileInfo(file).Length >> 10) + " KB"})");
        var back = VideoClip.Load(file);
        using var again = VideoDecoder.Open()!;
        Check(back.Count == frames.Count && back[0].Key && back.Count(f => again.Decode(f)) >= frames.Count - 2, $"{kind}: and plays again ({back.Count} pictures)");
        File.WriteAllBytes(file, new byte[5000]);
        Check(VideoClip.Load(file).Count == 0 && VideoClip.Load(file + "x").Count == 0 && Directory.GetFiles(folder).Length == 1, $"{kind}: a damaged or missing clip plays nothing, and no half file stays");
    }
    finally { try { Directory.Delete(folder, true); } catch { } }
}
try
{   // the graphics card makes it small: a made-up wide picture, red above and blue below, never one of the screen
    using var scaler = new VideoScaler(W, H);
    const int BW = 2560, BH = 1080; var big = new byte[BW * BH * 4];
    for (int i = 0; i < big.Length; i += 4) { bool top = i < big.Length / 2; big[i] = (byte)(top ? 20 : 230); big[i + 1] = 40; big[i + 2] = (byte)(top ? 230 : 20); big[i + 3] = 255; }
    nint picture = scaler.Make(new VideoScaler.Texture { Wide = BW, High = BH, Mips = 1, Array = 1, Format = 87, Samples = 1, Bind = 0x28 }, big);
    var small = new byte[W * H * 3 / 2]; int took = 0;
    var me = Process.GetCurrentProcess(); var cpu = me.TotalProcessorTime; var clock = Stopwatch.StartNew(); double longest = 0;
    for (int i = 0; i < 300; i++)
    {
        double from = clock.Elapsed.TotalMilliseconds;
        scaler.Put(picture, BW, BH, new VideoScaler.Rect { Right = BW, Bottom = BH }); if (scaler.Take(small)) took++;
        longest = Math.Max(longest, i < 5 ? 0 : clock.Elapsed.TotalMilliseconds - from);
        int left = (int)(i * 33.3 - clock.ElapsedMilliseconds); if (left > 0) Thread.Sleep(left);
    }
    me.Refresh(); Console.WriteLine($"note: making 10 s of 2560x1080 small: {(me.TotalProcessorTime - cpu).TotalMilliseconds:0} ms of processor time, the longest call {longest:0.0} ms");
    var seen = new byte[W * H * 4]; VideoDecoder.ToBgra(small, W, H, W, H, seen);
    bool Is(int x, int y, int r, int g, int b) { int i = (y * W + x) * 4; return Math.Abs(seen[i] - b) < 12 && Math.Abs(seen[i + 1] - g) < 12 && Math.Abs(seen[i + 2] - r) < 12; }
    Check(took > 280 && Is(320, 100, 230, 40, 20) && Is(320, 250, 20, 40, 230) && Is(320, 10, 0, 0, 0) && Is(320, 350, 0, 0, 0), $"the graphics card's small picture: right colours, black bars above and below ({took} of 300)");
    Com.Free(ref picture);
}
catch (VideoException e) { Check(false, "the graphics card: " + e.Message); }
{   // what passes the look but is broken inside must not end the program
    using var encoder = VideoEncoder.Open(W, H, 900_000, false)!; var ready = new List<VideoFrame>();
    for (int i = 0; i < 60; i++) encoder.Encode(film[i], (uint)(i * 33), false, ready);
    int let = 0, threw = 0;
    var d = VideoDecoder.Open()!;
    for (int i = 0; i < 1500; i++)
    {
        var f = ready[random.Next(3) == 0 ? 0 : random.Next(ready.Count)]; var data = (byte[])f.Data.Clone();
        for (int k = random.Next(1, 30); k > 0; k--) data[random.Next(data.Length)] = (byte)random.Next(256);
        if (!VideoGuard.Fine(f with { Data = data })) continue;
        let++;
        try { d.Decode(f with { Data = data }); } catch (VideoException) { threw++; d.Dispose(); d = VideoDecoder.Open()!; }
    }
    int fine = 0; d.Dispose(); d = VideoDecoder.Open()!; foreach (var f in ready) if (d.Decode(f)) fine++;
    d.Dispose();
    Check(let > 100 && fine >= ready.Count - 2, $"{let} broken pictures in the decoder ({threw} refused by it), and it goes on");
}
}
{   // two PCs with everything but the game and the real screen, in real time
    string folder = Path.Combine(Path.GetTempPath(), "friends clips " + Guid.NewGuid().ToString("N")[..6]);
    var atA = new IPEndPoint(IPAddress.Loopback, 1); var atB = new IPEndPoint(IPAddress.Loopback, 2);
    VideoShare a = null!, b = null!; long bytes = 0; int lost = 0, blocks = 0;
    var post = new System.Collections.Concurrent.BlockingCollection<Action>();   // (as a network does: later, and never from inside a send)
    var carrier = new Thread(() => { foreach (var one in post.GetConsumingEnumerable()) one(); }) { IsBackground = true }; carrier.Start();
    a = new VideoShare((_, p) => post.Add(() => { bytes += p.Length; if (p.Length == VideoSound.Bytes + 57 && ++blocks <= 250 && blocks % 7 == 0) lost++; else b.Receive(atA, p); })); b = new VideoShare((_, p) => post.Add(() => a.Receive(atB, p)));
    a.Refresh(new() { [atB] = "B" }, _ => "s"); b.Refresh(new() { [atA] = "A" }, _ => "s");
    int grabs = 0, open = 0; VideoShare? lineA = a;
    var audio = new FakeSound();
    using var fighter = new ArenaShare(() => lineA, () => 1, folder, w => { open++; return new Film(film, () => grabs++, () => open--); }, audio.Capture, audio.Output); using var watcher = new ArenaShare(() => b, () => 0, folder, capture: audio.Capture, output: audio.Output);
    var ring = new Near.Scene(0, 3, 3, 0, new float[16]);
    bool fights = false;
    void Go(int ms) { for (int i = 0; i < ms; i += 50) { Thread.Sleep(50); fighter.Pulse(fights ? ring : Near.Scene.None); watcher.Pulse(Near.Scene.None); } }
    ITvSource live = watcher.Channels[0], screen = watcher.Channels[1], replay = watcher.Channels[2], best = watcher.Channels[3];
    Check(string.Join(", ", watcher.Channels.Select(c => c.Name)) == "Live Match, Screen Share, Instant Replay, Highlights" && live.Newest == null, "the four channels");
    live.Volume = screen.Volume = replay.Volume = best.Volume = 25;
    fights = true; Go(3500);
    Check(audio.Started == 0, "no audience, no sound capture");
    Check(grabs == 0 && open == 0 && bytes < 3000, $"a fight that nobody watches: no picture is even taken ({bytes} bytes)");
    live.Start(); var card = live.Newest; int pictures = 0, serial = 0;
    var me = Process.GetCurrentProcess(); var cpu = me.TotalProcessorTime; bytes = 0; var clock = Stopwatch.StartNew();
    for (int i = 0; i < 600; i++) { Thread.Sleep(10); if (i % 5 == 0) Go(0); if (i % 5 == 0) { fighter.Pulse(ring); watcher.Pulse(Near.Scene.None); } if (live.Newest is { } p && p != card && p.Serial != serial) { serial = p.Serial; pictures++; } }
    me.Refresh();
    Console.WriteLine($"note: one shows, one watches, both in this process: {(me.TotalProcessorTime - cpu).TotalMilliseconds / clock.ElapsedMilliseconds * 100:0.0}% of one core, {bytes * 8 / clock.ElapsedMilliseconds} kbit/s");
    Check(card is { Wide: W, High: H } && pictures > 130 && live.Newest is { Wide: W, High: H }, $"a friend in the ring is on the TV by itself: {pictures} pictures in {clock.ElapsedMilliseconds / 1000.0:0.0} s");
    Check(audio.Open == 1 && audio.Heard.Count > 150 && lost > 10, $"live sound ({audio.Heard.Count} blocks, {lost} dropped)");
    live.Stop(); Go(500); Check(audio.Open == 0, "last watcher stops capture"); Check(open == 0 && live.Newest == null, "the TV is off: the other PC stops at once"); live.Start(); Go(3000);
    fights = false; Go(2500);
    Check(open == 0 && watcher.HasReplay && fighter.HasReplay, "the match is over: nothing is taken any more, and both have its end");
    live.Stop(); audio.Heard.Clear(); replay.Start(); Thread.Sleep(700); int first = replay.Newest!.Serial; Thread.Sleep(500);
    Check(replay.Newest!.Serial > first + 5, "Instant Replay runs"); replay.Stop(); Check(audio.Heard.Count > 20, "replay sound");
    string Rows() => string.Join(" / ", watcher.Rows().Select(r => r.Name + " [" + r.Button + "]"));
    Check(Rows() == "Share Screen [Share] / Show My Matches [On] / Last Match [Keep]", "the remote's lines: " + Rows());
    watcher.Keep(); for (int i = 0; i < 60 && !(Directory.Exists(folder) && Directory.GetFiles(folder, "Match*.mp4").Length == 1); i++) Thread.Sleep(50);
    audio.Heard.Clear(); best.Start(); Thread.Sleep(900); first = best.Newest!.Serial; Thread.Sleep(500);
    Check(best.Newest!.Serial > first + 5, "Keep writes the clip, and Highlights plays it"); best.Stop(); Check(audio.Heard.Count > 20 && audio.Heard.Any(b => b.Peak > 100), "Highlights decodes saved AAC");
    screen.Start(); Go(1000); Check(open == 0 && !fighter.ScreenOn, "no screen is shared by itself");
    audio.Heard.Clear();
    var waiting = screen.Newest;
    fighter.Screen(true);
    for (int i = 0; i < 60 && screen.Newest == waiting; i++) Go(50);
    Check(open == 1 && fighter.ScreenOn && screen.Newest != waiting && fighter.Rows().First().Line == "1 friend watches", "a shared picture replaces the waiting card");
    Go(1000);
    Check(audio.Open == 1 && audio.Heard.Count > 20, $"shared screen sound ({audio.Heard.Count} blocks, {audio.Open} capture)");
    watcher.Pulse(ring); Thread.Sleep(150); int before = audio.Heard.Count; Thread.Sleep(300);
    Check(before == audio.Heard.Count, "a watcher in a match hears nothing");
    fighter.Rows().First().Go(); Go(500); Check(open == 0 && !fighter.ScreenOn, "Stop ends it");
    fighter.Screen(true); Go(1200); lineA = null; fighter.Gone(); Go(500); lineA = a; Go(500);
    Check(open == 0 && !fighter.ScreenOn, "who left the arena or voice chat shares nothing, and it does not come back by itself");
    fighter.ShareMatch = false; screen.Stop(); live.Start(); fights = true; Go(2000);
    Check(open == 0 && b.Offers().Count == 0, "switched off, a match is not offered");
    a.Dispose(); b.Dispose(); post.CompleteAdding();
    try { Directory.Delete(folder, true); } catch { }
}
Console.WriteLine($"Video coder: {all} checks, {bad} failed");
return bad == 0 ? 0 : 1;

/// <summary>made-up pictures in place of the game's window</summary>
sealed class Film(byte[][] all, Action took, Action closed) : IVideoGrab
{
    int _at;
    public bool Next(byte[] nv12) { took(); all[_at++ % all.Length].CopyTo(nv12, 0); return true; }
    public void Dispose() => closed();
}

static class OwnWindow
{
    // (never in front, never on a screen, no button in the taskbar)
    sealed class Unseen : System.Windows.Forms.Form
    {
        protected override bool ShowWithoutActivation => true;
        protected override System.Windows.Forms.CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000080; return p; } }
    }
    public static int Run()
    {
        if (GameStart.Running()) { Console.WriteLine("a game is running: not tested"); return 3; }
        using var w = new Unseen { Text = "picture test", BackColor = System.Drawing.Color.FromArgb(200, 40, 30), ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Bounds = new System.Drawing.Rectangle(-20000, -20000, 900, 600) };
        w.Show(); System.Windows.Forms.Application.DoEvents();
        try
        {
            using var grab = new VideoGrab(w.Handle, VideoGuard.Wide, VideoGuard.High);
            var small = new byte[VideoGuard.Wide * VideoGuard.High * 3 / 2]; int pictures = 0;
            for (int i = 0; i < 100; i++) { System.Windows.Forms.Application.DoEvents(); Thread.Sleep(20); if (grab.Next(small)) pictures++; }
            bool got = pictures > 0;
            // (Windows lets nobody paint a window that is on no screen: that it opens, without the coloured line, and gives a picture is all this shows)
            Console.WriteLine(got ? $"PASS Windows Graphics Capture opens for a window and gives a picture ({pictures}); what is on it was not looked at" : "FAIL no picture came");
            return got ? 0 : 1;
        }
        catch (VideoException e) { Console.WriteLine("FAIL " + e.Message); return 1; }
    }
}
