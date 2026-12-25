// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System.Collections.Concurrent;
using OpenSmash.FriendsCore;
using OpenSmash.Launcher;

sealed class FakeSound
{
    public int Open, Started, Faded;
    public readonly ConcurrentQueue<(long When, int Peak)> Heard = new();
    public IShareCapture Capture(nint window)
    {
        Interlocked.Increment(ref Open); Interlocked.Increment(ref Started);
        return new Source(this);
    }
    public ITvOutput Output() => new Sink(this);
    sealed class Source(FakeSound owner) : IShareCapture
    {
        long _next = Environment.TickCount64 + 20;
        public bool Read(short[] stereo)
        {
            if (Environment.TickCount64 < _next) return false;
            _next += 20;
            Array.Fill(stereo, (short)12000);
            return true;
        }
        public void Dispose() => Interlocked.Decrement(ref owner.Open);
    }
    sealed class Sink(FakeSound owner) : ITvOutput
    {
        public void Write(short[] samples)
        {
            if (samples[0] == 0 && samples[^1] == 0) owner.Faded++;
            owner.Heard.Enqueue((Environment.TickCount64, samples.Max(x => Math.Abs((int)x))));
        }
        public void Dispose() { }
    }

    public static bool Clip(byte[][] film, Action<bool, string> check)
    {
        using var encoder = VideoEncoder.Open(VideoGuard.Wide, VideoGuard.High, 900000, false)!;
        var frames = new List<VideoFrame>();
        for (int i = 0; i < 45; i++) encoder.Encode(film[i], (uint)(i * 33), i == 0, frames);
        int index = 0;
        var stereo = Enumerable.Range(0, 1920).Select(i => (short)(10000 * Math.Sin(i / 2 * Math.PI / 48))).ToArray();
        var sound = Enumerable.Range(0, 75).Where(i => i < 20 || i > 35).Select(i => VideoSound.Pack(VideoKind.Match, (uint)i * 20, stereo, ref index)).ToArray();
        string file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".mp4");
        try
        {
            var why = VideoClip.Save(file, frames, sound);
            check(why == null, "write MP4 with AAC " + why);
            var back = VideoAac.Load(file);
            check(back.Length > 50 && VideoClip.Load(file).Count == frames.Count, $"read pictures and {back.Length} audio blocks");
            int Peak(int i) => VideoSound.Decode(back[i])!.Max(x => Math.Abs((int)x));
            check(back.Length > 50 && Peak(10) > 1000 && Peak(28) < 100 && Peak(50) > 1000, "AAC preserves sound, gap and recovery");
            return true;
        }
        finally { File.Delete(file); }
    }

    public static void Timing(Action<bool, string> check)
    {
        var callback = new ShareActivated();
        nint handler = System.Runtime.InteropServices.Marshal.GetComInterfaceForObject(callback, typeof(IShareActivated));
        try
        {
            nint agile = Com.As(handler, typeof(IShareAgile).GUID);
            check(agile != 0 && System.Runtime.InteropServices.Marshal.SizeOf<ShareSound.Format>() == 18, "agile activation callback and packed wave format");
            Com.Free(ref agile);
        }
        finally { Com.Free(ref handler); }
        var fake = new FakeSound();
        int index = 0;
        byte[] Block(uint ms, short value) => VideoSound.Pack(VideoKind.Match, ms, Enumerable.Repeat(value, 1920).ToArray(), ref index);
        bool watch = true;
        using var player = new VideoPlayer(() => 25, fake.Output, () => watch);
        player.Put(Block(80, 16000)); player.Put(Block(0, 8000)); player.Put(Block(80, 16000));
        player.Put(Block(uint.MaxValue, 1000));
        long due = player.Picture(0);
        Thread.Sleep(220);
        player.Put(Block(0, 8000));
        Thread.Sleep(50);
        var got = fake.Heard.ToArray();
        check(got.Length == 2 && got[0].Peak is >= 1900 and <= 2100 && got[1].Peak is >= 3900 and <= 4100,
            "volume, reordered sound, no repeats across a gap or on late delivery");
        check(fake.Faded == 2, "both sides of loss fade to silence");
        check(got.Length == 2 && Math.Abs(got[0].When - due) < 100 && Math.Abs(got[1].When - due - 80) < 100,
            "both writes within 100 ms of their picture deadlines");
        watch = false;
        player.Put(Block(300, 16000)); Thread.Sleep(150);
        check(fake.Heard.Count == 2, "no more output when watching ends");
    }
}
