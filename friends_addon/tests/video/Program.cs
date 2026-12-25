// The Arena TV's pictures through Windows' own encoder, packets that get lost, and the decoder: a made-up moving picture.
// Nothing of the screen is captured. Run it through apart.py. "software": without the graphics card's encoder.
using System.Diagnostics;
using System.Net;
using OpenSmash.FriendsCore;
using OpenSmash.Launcher;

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
Console.WriteLine($"Video coder: {all} checks, {bad} failed");
return bad == 0 ? 0 : 1;
