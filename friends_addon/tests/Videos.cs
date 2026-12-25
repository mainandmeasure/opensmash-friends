// SPDX-License-Identifier: GPL-3.0-or-later
// The Arena TV's pictures between PCs (core/VideoShare.cs): made-up frames over a made-up line that loses, turns round and doubles
// packets, with a clock of its own. Nothing real is captured, encoded or sent. (Windows' encoder: tests/video)
#nullable enable
using System.Net;
using OpenSmash.FriendsCore;

internal static class VideoTests
{
    public static int Run()
    {
        int bad = 0, all = 0;
        void Check(bool ok, string what) { all++; if (!ok) bad++; Console.WriteLine((ok ? "PASS " : "FAIL ") + what); }
        long clock = 1_000_000;
        var random = new Random(7);
        var at = Enumerable.Range(1, 6).Select(i => new IPEndPoint(IPAddress.Loopback, 6400 + i)).ToArray();
        var names = new[] { "A", "B", "C", "D", "E", "F" };
        var wire = new List<(int From, int To, byte[] Data)>();
        var pcs = new VideoShare[6];
        VideoShare Make(int i) => new((to, p) => wire.Add((i, Array.IndexOf(at, to), p)), false, () => clock);
        for (int i = 0; i < 6; i++) pcs[i] = Make(i);
        string Secret(int a, int b) => "pair " + Math.Min(a, b) + Math.Max(a, b);
        void Know(int me, IEnumerable<int> who) => pcs[me].Refresh(who.Where(o => o != me).ToDictionary(o => at[o], o => names[o]), to => Secret(me, Array.IndexOf(at, to)));
        for (int i = 0; i < 6; i++) Know(i, Enumerable.Range(0, 6));
        double loss = 0; bool shuffle = false; long carried = 0; int largest = 0;
        void Deliver()
        {
            var now = wire.ToArray(); wire.Clear();
            if (shuffle) random.Shuffle(now);
            foreach (var (from, to, data) in now)
            {
                carried += data.Length; largest = Math.Max(largest, data.Length);
                if (random.NextDouble() < loss) continue;
                pcs[to].Receive(at[from], data);
                if (shuffle && random.Next(10) == 0) pcs[to].Receive(at[from], data);   // (twice)
            }
        }
        void Step(int ms = 8) { clock += ms; foreach (var p in pcs) p.Tick(); Deliver(); }
        void Wait(int ms) { for (int i = 0; i < ms; i += 8) Step(); }
        Wait(4000);
        Check(pcs[1].Offers().Count == 0 && !pcs[1].Watch("A", VideoKind.Match), "nobody shows anything: there is nothing to watch");
        pcs[0].Offer(VideoKind.Match, true); Wait(400);
        Check(pcs[1].Offers() is [("A", VideoKind.Match, false)], "a friend in the ring is offered to the others at once");
        long before = carried; Wait(10000);
        Check(pcs[0].Watchers(VideoKind.Match) == 0 && carried - before < 30000, $"nobody watches: no picture leaves ({carried - before} bytes in 10 s between six PCs)");

        // what goes in, and what comes out
        uint ms = 0; int made = 0;
        var sent = new Dictionary<uint, byte[]>();
        var got = new List<VideoFrame>();
        pcs[1].Picture = f => got.Add(f);
        void Frame(bool key, int size = 0)
        {
            var f = new VideoFrame(new byte[size > 0 ? size : key ? 14000 : 3300 + random.Next(900)], key, ms += 33);
            random.NextBytes(f.Data); sent[ms] = f.Data; made++;
            pcs[0].Send(VideoKind.Match, f);
        }
        void Play(int frames) { for (int i = 0; i < frames; i++) { Frame(pcs[0].TakeKeyWanted() || made % 60 == 0); for (int k = 0; k < 4; k++) Step(); } }
        bool Right() => got.All(f => sent[f.Ms].AsSpan().SequenceEqual(f.Data)) && got.Zip(got.Skip(1)).All(x => x.First.Ms < x.Second.Ms) &&
            (got.Count == 0 || got[0].Key) && got.Zip(got.Skip(1)).All(x => x.Second.Key || x.Second.Ms - x.First.Ms == 33);
        Check(pcs[1].Watch("A", VideoKind.Match), "watching begins"); Wait(100);
        Check(pcs[0].WatcherNames(VideoKind.Match) is ["B"], "who shows knows who watches");
        before = carried; Play(300); Wait(300);
        Check(got.Count >= 298 && Right(), $"a clean line: {got.Count} of 300 pictures, whole and in order");
        Check(largest <= 1200, $"no packet above 1200 bytes ({largest})");
        Check((carried - before) * 8 / 10 is > 700_000 and < 1_300_000, $"one watcher: {(carried - before) * 8 / 10_000} kbit/s with everything around it");
        shuffle = true; got.Clear(); Play(300); Wait(300);
        Check(got.Count >= 290 && Right(), $"packets out of order and doubled: {got.Count} of 300 pictures, right");
        loss = .01; got.Clear(); Play(600); Wait(300); loss = 0;
        Check(got.Count is > 200 and < 600 && Right(), $"1% lost: {got.Count} of 600 pictures; after a gap it always goes on with a whole one");
        int rate = pcs[0].Rate;
        loss = .4; Play(900);
        Check(pcs[0].Rate < rate || pcs[0].Resting, $"40% lost: less is sent ({rate} to {pcs[0].Rate} bit/s{(pcs[0].Resting ? ", resting" : "")})");

        Check(pcs[0].Resting && pcs[0].Watchers(VideoKind.Match) == 0, "the line does not carry it at all: it stops by itself");
        loss = 0; shuffle = false; Wait(8000);
        Check(pcs[1].Watched.Name == "" && pcs[1].Offers().Count == 0, "and the watcher knows");
        Wait(60000);
        Check(pcs[1].Offers().Count == 1 && pcs[1].Watch("A", VideoKind.Match), "after a minute it is offered again"); Wait(200);

        // a queue that grows: far more than the line's share
        for (int i = 0; i < 40 && !pcs[0].Resting; i++) { Frame(true, 150_000); clock += 1; pcs[0].Tick(); wire.Clear(); pcs[0].TakeKeyWanted(); }
        Check(pcs[0].Resting, "a send queue that only grows ends the show");
        Wait(70000);

        // four want to see it: three may
        foreach (int i in new[] { 1, 2, 3 }) { pcs[i].Watch("A", VideoKind.Match); Wait(100); }
        Wait(3000);
        Check(pcs[0].Watchers(VideoKind.Match) == VideoShare.MostWatchers && pcs[4].Offers() is [(_, _, true)] && !pcs[4].Watch("A", VideoKind.Match), "three watchers at most, the next sees that it is full");
        Check(pcs[0].Rate <= 600_000, $"several watchers share the same upload ({pcs[0].Rate} bit/s each)");
        foreach (int i in new[] { 2, 3 }) pcs[i].Watch("", VideoKind.None);
        Wait(200);
        Check(pcs[0].Watchers(VideoKind.Match) == 1, "who switches away is not sent another picture");

        // hostile packets
        got.Clear(); Play(5); wire.Clear(); got.Clear();
        Frame(true); clock += 40; pcs[0].Tick();
        var real = wire.Where(w => w.To == 1).Select(w => w.Data).ToArray(); wire.Clear();
        Check(real.Length > 1, "(packets to change)");
        foreach (var p in real)
        {
            for (int i = 0; i < 20; i++) { var q = (byte[])p.Clone(); q[random.Next(q.Length)] ^= (byte)(1 << random.Next(8)); pcs[1].Receive(at[0], q); }
            pcs[1].Receive(at[0], p[..^1]); pcs[1].Receive(at[0], p.Concat(new byte[1]).ToArray());
            pcs[1].Receive(at[2], p); pcs[1].Receive(new IPEndPoint(IPAddress.Parse("127.9.9.9"), 5), p); pcs[2].Receive(at[0], p);
        }
        for (int i = 0; i < 20000; i++) { var p = new byte[random.Next(1400)]; random.NextBytes(p); if (p.Length > 4) "OSFT"u8.CopyTo(p); pcs[1].Receive(at[0], p); }
        Check(got.Count == 0, "changed, cut, longer, foreign and random packets: nothing comes of them");
        clock += 2000; pcs[1].Tick(); wire.Clear();

        // a friend's PC that is itself bad: it has the secret
        VideoShare evil = Make(5); pcs[5].Dispose(); pcs[5] = evil; Know(5, new[] { 1 }); wire.Clear(); Wait(5000);
        got.Clear(); evil.Offer(VideoKind.Match, true); evil.Offer(VideoKind.Screen, true); Wait(500);
        evil.Send(VideoKind.Match, new VideoFrame(new byte[5000], true, 1)); Wait(200);
        Check(got.Count == 0, "a friend whom this player does not watch gets no picture in");
        pcs[1].Watch("F", VideoKind.Match); Wait(200);
        evil.Send(VideoKind.Screen, new VideoFrame(new byte[5000], true, 1)); evil.SendSound(new byte[VoiceCodec.PacketMax]);
        evil.Send(VideoKind.Match, new VideoFrame(new byte[VideoShare.MostParts * VideoShare.PartMax + 1], true, 1)); Wait(200);
        Check(got.Count == 0, "another kind than the one watched, or a picture too large: nothing");
        long memory = GC.GetTotalMemory(true);
        for (int i = 0; i < 3000; i++) { evil.Send(VideoKind.Match, new VideoFrame(new byte[150_000], true, (uint)i)); evil.Tick(); clock += 2; foreach (var w in wire.ToArray()) if (w.To == 1 && random.Next(3) > 0) pcs[1].Receive(at[5], w.Data); wire.Clear(); }
        got.Clear();
        Check(GC.GetTotalMemory(true) - memory < 2 << 20, $"unfinished pictures without end: memory stays small ({(GC.GetTotalMemory(true) - memory) >> 10} KB)");
        Know(1, new[] { 0, 2, 3, 4 });
        Check(pcs[1].Watched.Name == "" && pcs[1].Offers().All(o => o.Name != "F"), "blocked or gone from the arena: their picture is gone at once");

        // the show ends
        Wait(70000); pcs[0].Offer(VideoKind.Match, true); Wait(500); pcs[1].Watch("A", VideoKind.Match); Wait(200);
        var heard = new List<byte[]>();
        pcs[1].Sound = heard.Add;
        int index = 0;
        var block = VideoSound.Pack(VideoKind.Match, 420, Enumerable.Repeat((short)9000, 1920).ToArray(), ref index);
        Check(block.Length * 50 * 8 <= 64000 && VideoSound.Time(block) == 420 && VideoSound.Decode(block)?[100] is > 8900 and < 9100, "timed independent audio within budget");
        var broken = block.ToArray(); broken[9] = 89;
        Check(VideoSound.Decode(broken) == null && VideoSound.Decode(block[..^1]) == null && !VideoSound.Fine(block, VideoKind.Screen), "bad state, size or channel refused");
        pcs[0].SendSound(VideoKind.Match, block);
        var sample = wire.First(w => w.To == 1 && w.Data.Length == block.Length + 57).Data;
        var changed = sample.ToArray(); changed[^1] ^= 1;
        pcs[1].Receive(at[0], changed); pcs[1].Receive(at[2], sample);
        Check(heard.Count == 0, "tampering or a different peer delivers no sound");
        Deliver(); pcs[1].Receive(at[0], sample);
        Check(heard.Count == 1 && heard[0].SequenceEqual(block), "live sound arrives once");
        for (int i = 0; i < 100; i++) pcs[0].SendSound(VideoKind.Match, block);
        Deliver(); Check(heard.Count == 60, "sound bursts are bounded");
        Wait(1100);
        pcs[0].Offer(VideoKind.Match, false); Wait(100);
        Check(pcs[1].Watched.Name == "" && pcs[0].Watchers(VideoKind.Match) == 0, "the match is over: the watcher's TV is free");
        pcs[0].Offer(VideoKind.Screen, true); Wait(100);
        int sounds = 0; pcs[1].Sound = _ => sounds++;
        pcs[1].Watch("A", VideoKind.Screen); Wait(100);
        for (int i = 0; i < 10; i++) pcs[0].SendSound(new byte[VoiceCodec.PacketMax]);
        Wait(50);
        Check(sounds == 10, "a shared screen's sound arrives");
        pcs[0].Dispose(); Deliver();
        Check(pcs[1].Offers().Count == 0 && pcs[1].Watched.Name == "", "who leaves takes the picture along");

        // the last seconds
        var tail = new VideoTail();
        tail.Add(new VideoFrame(new byte[10], false, 0));
        Check(tail.Copy().Length == 0, "a replay never begins in the middle");
        for (uint i = 0; i < 1800; i++) tail.Add(new VideoFrame(new byte[i % 60 == 0 ? 20000 : 3500], i % 60 == 0, i * 33));
        var kept = tail.Copy();
        Check(kept[0].Key && kept[^1].Ms - kept[0].Ms is >= 14900 and < 17100 && tail.Size is > 1_000_000 and < VideoTail.Most, $"the last {(kept[^1].Ms - kept[0].Ms) / 1000.0:0.0} s are kept, {tail.Size >> 10} KB");
        for (uint i = 1800; i < 2400; i++) tail.Add(new VideoFrame(new byte[100_000], i % 60 == 0, i * 33));
        Check(tail.Size <= VideoTail.Most, $"never more than 4 MB ({tail.Size >> 10} KB)");
        tail.Add(new VideoFrame(new byte[10], true, 5));
        Check(tail.Copy().Length == 1, "another match begins anew");

        // before the decoder
        // (baseline, 640x360: width 40 blocks, height 23, cut by 4 lines)
        string head = Convert.ToHexString(Sps(40, 23, 4)), pps = "0000000168CE3C80";
        VideoFrame F(string hex, bool key) => new(Convert.FromHexString(hex), key, 1);
        Check(VideoGuard.Fine(F(head + pps + "00000001658884", true)) && VideoGuard.Fine(F("00000001419A", false)), "plain pictures of the TV's size go to the decoder");
        Check(!VideoGuard.Fine(F(Convert.ToHexString(Sps(120, 68, 4)) + pps + "0000000165888400", true)) && !VideoGuard.Fine(F(Convert.ToHexString(Sps(0x3ffff, 2, 0)) + pps + "0000000165888400", true)), "larger ones do not");
        Check(!VideoGuard.Fine(F("00000001658884", true)) && !VideoGuard.Fine(F("00000001658884", false)) && !VideoGuard.Fine(F("000000016F00", false)) && !VideoGuard.Fine(F("1234", true)) && !VideoGuard.Fine(F("00000001", false)) && !VideoGuard.Fine(F("", false)), "no size, unknown pieces, nothing at all: neither");
        int odd = 0;
        for (int i = 0; i < 50000; i++) { var d = Convert.FromHexString(head + pps + "0000000165888400"); for (int k = random.Next(1, 5); k > 0; k--) d[random.Next(d.Length)] = (byte)random.Next(256); if (random.Next(4) == 0) d = d[..random.Next(d.Length)]; try { VideoGuard.Fine(new VideoFrame(d, true, 1)); } catch { odd++; } }
        Check(odd == 0, "50000 broken pictures are looked at without an error");
        foreach (var p in pcs) p.Dispose();
        Console.WriteLine($"Video: {all} checks, {bad} failed");
        return bad == 0 ? 0 : 1;
    }

    static byte[] Sps(uint wide, uint high, uint cut)
    {
        var bits = new List<int>();
        void U(uint v, int n) { for (int i = n - 1; i >= 0; i--) bits.Add((int)(v >> i & 1)); }
        void Ue(uint v) { v++; int n = 32 - System.Numerics.BitOperations.LeadingZeroCount(v); U(0, n - 1); U(v, n); }
        Ue(0); Ue(0); Ue(2); Ue(1); U(0, 1); Ue(wide - 1); Ue(high - 1); U(1, 1); U(1, 1); U(cut > 0 ? 1u : 0, 1);
        if (cut > 0) { Ue(0); Ue(0); Ue(0); Ue(cut); }
        U(0, 1); U(1, 1); while (bits.Count % 8 != 0) bits.Add(0);
        var made = new List<byte> { 0, 0, 0, 1, 0x67, 66, 0xC0, 30 };
        for (int i = 0; i < bits.Count; i += 8) made.Add((byte)Enumerable.Range(0, 8).Aggregate(0, (a, k) => a << 1 | bits[i + k]));
        return made.ToArray();
    }
}
