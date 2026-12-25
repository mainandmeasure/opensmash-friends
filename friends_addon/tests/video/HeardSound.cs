// SPDX-License-Identifier: GPL-3.0-or-later
// "heard": the real way of the TV's sound on this PC. A tone far too quiet to be heard goes out as the TV plays it (VideoOutput), is taken
// again as a shared game window's sound is (ShareSound), and packed and unpacked as on its way to a friend. Nothing is kept.
using OpenSmash.FriendsCore;
using OpenSmash.Launcher;

static class HeardSound
{
    const double Hz = 700;

    // how much of the tone is in there, beside how much of everything around it
    static (double Tone, double Near) Look(List<short> s, double rate)
    {
        double At(double hz) { double a = 0, b = 0; for (int i = 0; i < s.Count; i++) { double t = 2 * Math.PI * hz * i / rate; a += s[i] * Math.Cos(t); b += s[i] * Math.Sin(t); } return 2 * Math.Sqrt(a * a + b * b) / Math.Max(1, s.Count); }
        return (At(Hz), new[] { 430.0, 570, 910, 1130 }.Max(At));
    }

    public static int Run()
    {
        int bad = 0;
        void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) bad++; }
        using var form = new System.Windows.Forms.Form(); nint window = form.Handle;
        bool end = false;
        var play = new Thread(() =>
        {
            using var o = new VideoOutput(); double turn = 0; var block = new short[VideoSound.Frames];
            for (long n = 0; !Volatile.Read(ref end); n++) { for (int i = 0; i < block.Length; i++) { block[i] = (short)Math.Round(60 * Math.Sin(turn)); turn += 2 * Math.PI * Hz / 48000; } o.Write(block); Thread.Sleep(19); }
        }) { IsBackground = true };
        play.Start(); Thread.Sleep(400);
        List<short> Take(nint of)
        {
            var all = new List<short>(); using var c = new ShareSound(of); var two = new short[VideoSound.Frames * 2]; var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 2500) { if (!c.Read(two)) { Thread.Sleep(4); continue; } for (int i = 0; i < two.Length; i += 2) all.Add(two[i]); }
            return all;
        }
        var own = Take(window); var others = Take(0);
        Volatile.Write(ref end, true); play.Join();
        var (tone, rest) = Look(own, 48000); Check(own.Count > 48000 && tone > 5 && tone > 5 * rest, $"the TV's sound comes out, and a game window's sound is taken: tone {tone:0.0} beside {rest:0.0}");
        var (left, _) = Look(others, 48000); Check(left < tone / 5, "a shared screen does not send Friends' own sound back: " + (left < tone / 5 ? "none of it" : $"{left:0.0}"));
        int index = 0; var there = new List<short>(); var block2 = new short[VideoSound.Frames * 2]; double gain = 8000 / Math.Max(1, tone);
        for (int at = 0; at + VideoSound.Frames <= own.Count; at += VideoSound.Frames)
        {
            for (int i = 0; i < VideoSound.Frames; i++) block2[2 * i] = block2[2 * i + 1] = (short)Math.Clamp(own[at + i] * gain, -32000, 32000);
            if (VideoSound.Decode(VideoSound.Pack(VideoKind.Match, (uint)(at / 48), block2, ref index)) is { } pcm) there.AddRange(pcm);
        }
        var (far, noise) = Look(there, 48000); Check(there.Count > 48000 && far > 3000 && far > 5 * noise, $"at the friend it is the same tone: {far:0} beside {noise:0}");
        return bad == 0 ? 0 : 1;
    }
}
