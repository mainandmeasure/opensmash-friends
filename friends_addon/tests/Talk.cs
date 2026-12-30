// Tests ... talk: messages, calls, their sound, and opening ports, between two made-up friends and a stand-in router on this PC.
// No microphone, speaker or real router is touched.
using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenSmash.FriendsCore;

static class TalkTests
{
    sealed class Shell : ITalkShell
    {
        public readonly List<(string Who, string Text)> Heard = new();
        public readonly List<CallState> Calls = new();
        public int Packets, Open;
        public Action<byte[]>? Send;
        public bool NoSound;
        public void Said(string friend, ChatLine line) => Heard.Add((friend, line.Text));
        public void ChatChanged() { }
        public void CallChanged(string friend, CallState state) => Calls.Add(state);
        public Action<byte[]>? OpenSound(Action<byte[]> send) { if (NoSound) return null; Open++; Send = send; return _ => Interlocked.Increment(ref Packets); }
        public void CloseSound() { if (Send != null) Open--; Send = null; }
    }

    static int _bad;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) _bad++; }
    static async Task<bool> Until(Func<bool> what, double seconds = 5) { for (int i = 0; i < seconds * 50; i++) { if (what()) return true; await Task.Delay(20); } return what(); }

    public static async Task<int> Run()
    {
        // ---- the sound
        var pcm = new short[VoiceCodec.Samples]; int index = 0; double at = 0, noise = 0, all = 0;
        for (int n = 0; n < 50; n++)
        {
            for (int i = 0; i < pcm.Length; i++) { at += 1; pcm[i] = (short)(7000 * Math.Sin(at * .12) + 3000 * Math.Sin(at * .41)); }
            var packet = VoiceCodec.Pack((ushort)n, pcm, ref index);
            VoiceCodec.Unpack(packet, out _, out var back);
            if (n > 1) for (int i = 0; i < pcm.Length; i++) { noise += Math.Pow(pcm[i] - back![i], 2); all += Math.Pow(pcm[i], 2); }
        }
        double db = 10 * Math.Log10(all / noise);
        Check(new VoiceTune().Near == 1 && VoiceTune.Read(null).Near == 1 && VoiceTune.Read("100,100,50,0,0").Near == 0,
              "proximity defaults on and remembers an explicit opt-out");
        var tune = VoiceTune.Read("150,60,80,86,0"); var loud = new short[] { 20000, -20000, 100 }; VoiceTune.Louder(loud, 300); var soft = new short[] { 1000 }; VoiceTune.Louder(soft, 60);
        Check(tune == new VoiceTune(150, 60, 80, 86, 0) && VoiceTune.Read(tune.ToString()) == tune && new[] { "", "1,2,3", "a,b,c,d,e", "-5,1,1,1,1" }.All(t => VoiceTune.Read(t) == new VoiceTune()) && VoiceTune.Read("9999,9999,9999,1,9") == new VoiceTune(300, 300, 100, 0), "volumes, sensitivity and the key to hold: kept, and nonsense is the usual setting");
        long Told(int kind, float apart) => (long)kind << 32 | (uint)BitConverter.SingleToInt32Bits(apart); double fade = 1; var voice = Enumerable.Repeat((short)10000, 320).ToArray(); VoiceTune.Fade(voice, ref fade, .05); double after1 = fade; for (int k = 0; k < 40; k++) VoiceTune.Fade(new short[320], ref fade, .05);
        Check(VoiceTune.Loudness(0) == 1 && VoiceTune.Loudness(80) == 1 && VoiceTune.Loudness(150) is > .4 and < .45 && VoiceTune.Loudness(190) is > .15 and < .2 && VoiceTune.Loudness(400) == .05 && VoiceTune.Loudness(double.NaN) == 1 && voice[0] == 10000 && voice[319] < 8200 && voice.Zip(voice.Skip(1)).All(p => p.First - p.Second is >= 0 and < 20) && after1 < .82 && fade == .05, "proximity voice: beside each other as always, quieter with the distance, without a click");
        Check(Near.Of(0x314e534f, 5000, Told(1, 50), 5100) == 1 && Near.Of(0x314e534f, 5000, Told(1, 400), 5100) == .05 && Near.Of(0x314e534f, 5000, Told(2, 400), 5100) == 1 && Near.Of(0x314e534f, 5000, Told(0, 400), 5100) == 1 && Near.Of(0x314e534f, 5000, Told(1, 400), 9000) == 1 && Near.Of(1, 5000, Told(1, 400), 5100) == 1, "no fight of two, or a game that says nothing more: as loud as always");
        Check(loud.SequenceEqual(new short[] { 32767, -32768, 300 }) && soft[0] == 600 && new VoiceTune().Gate(200) == 500 && new VoiceTune(Sense: 80).Gate(200) < 250 && new VoiceTune(Sense: 10).Gate(200) > 1000 && new VoiceTune(Sense: 100).Gate(200) < 0, "louder never overflows; more sensitive sends quieter speech");
        Check(db > 18, $"a voice comes back clearly ({db:0} dB above its noise) in {VoiceCodec.PacketMax} bytes for 20 ms");
        Check(!VoiceCodec.Unpack(new byte[7], out _, out _) && !VoiceCodec.Unpack(new byte[] { 0, 0, 0, 0, 200 }.Concat(new byte[160]).ToArray(), out _, out _) && VoiceCodec.Unpack(VoiceCodec.Quiet(9), out ushort q, out var none) && q == 9 && none == null, "broken packets are refused");
        string lobby = Path.GetTempFileName(); var crowd = new LobbyLog(); int then;
        void Log(string s) => File.AppendAllText(lobby, s + "\n");
        Log("[net] relay: Me joined room p-x as 10.13.0.2"); Check(crowd.Read(lobby, 7, true) && !crowd.Two, "alone in the lobby");
        Log("[net] relay: Bo joined room p-x as 10.13.0.3"); crowd.Read(lobby, 7, true); then = crowd.Changes; Check(crowd.Two, "two in the lobby");
        Log("[net] relay: Bo left room p-x"); Log("[net] relay: Cy joined room p-x as 10.13.0.4"); crowd.Read(lobby, 7, true); Check(crowd.Two && crowd.Changes != then, "another two: it is seen that it is not the same friend any more");
        Log("[net] relay: Di joined room p-x as 10.13.0.5"); crowd.Read(lobby, 7, true); Check(!crowd.Two, "three in the lobby");
        Log("[net] joined room p-y on (x) as 10.13.0.3 (2 players)"); crowd.Read(lobby, 7, true); Check(crowd.Two, "the next lobby has two");
        crowd.Read(lobby, 8, true); Check(!crowd.Read(lobby + ".none", 8, true) && !crowd.Read(lobby + ".none", 8), "no log: nothing is known"); File.Delete(lobby);
        var line = new VoiceQueue();
        short[] Mark(int v) => Enumerable.Repeat((short)v, VoiceCodec.Samples).ToArray();
        foreach (int n in new[] { 65534, 0, 65535, 1, 3 }) line.Put((ushort)n, Mark(n == 65534 ? 1 : n == 65535 ? 2 : n + 3));
        var got = Enumerable.Range(0, 6).Select(_ => line.Take()).ToList();
        Check(got[0]![9] == 1 && got[1]![9] == 2 && got[2]![9] == 3 && got[3]![9] == 4 && got[4]![0] == 4 && got[4]![^1] == 0 && got[5]![9] == 6, "packets out of order are put right, also over the number's end; a lost one fades");
        for (int n = 100; n < 160; n++) line.Put((ushort)n, Mark(n));
        Check(line.Take()![0] >= 149, "after a hold-up it catches up: never more than a fifth of a second late");

        // ---- OSN2: eight fighter coordinates and independent presence/death bits.
        float[] xy = new float[16]; xy[2] = 50; xy[4] = -150;
        var scene = new Near.Scene(0, 7, 7, 0, xy);
        var rightVoice = scene.Mix(1); var leftVoice = scene.Mix(2);
        Check(rightVoice.Gain == 1 && rightVoice.Pan == .5f && leftVoice.Gain is > .4f and < .45f && leftVoice.Pan == -1,
            "OSN2: signed relative fighter positions pan right/left and distance fades each peer independently");
        Check((scene with { Silent = 1 }).Mix(1) == (1f, 0f) && (scene with { Silent = 2 }).Mix(1) == (0f, 0f)
            && (scene with { Silent = 2, Spatial = false }).Mix(1) == (0f, 0f),
            "a dead local fighter still hears; a dead peer is silent even with proximity disabled");
        Check((scene with { Positioned = 1 }).Mix(1) == (1f, 0f) && (scene with { Local = -1 }).Mix(1) == (1f, 0f)
            && (scene with { Spatial = false }).Mix(2) == (1f, 0f), "unknown positions or local slot fall back to ordinary centered voice");
        var balanceR = new VoiceTune.Balance(); var balanceL = new VoiceTune.Balance();
        var signal = Enumerable.Repeat((short)10000, 320).ToArray(); int[] stereoR = new int[640], stereoL = new int[640];
        for (int n = 0; n < 35; n++) { Array.Clear(stereoR); Array.Clear(stereoL); balanceR.Add(signal, stereoR, 1, 1); balanceL.Add(signal, stereoL, .5f, -1); }
        Check(stereoR[638] < 100 && stereoR[639] == 10000 && stereoL[638] is >= 4900 and <= 5100 && stereoL[639] < 100,
            "stereo balance sends positive pan right, negative pan left, and preserves relative gain");
        Array.Clear(stereoR); balanceR.Add(signal, stereoR, 0, 0); Check(stereoR.All(v => v == 0), "dead-peer gain stops sound immediately without a smoothing tail");
        string fightLog = Path.GetTempFileName();
        try
        {
            File.WriteAllText(fightLog, "[rb] net mode: 3 players, this game player 2; rollback enabled\n[rb] mastery: a match's first fight: stage 1, 3 stocks each, ready\n");
            var fight = new LobbyLog(); fight.Read(fightLog, 91, true);
            Check(fight.Local == 1 && fight.Players == 3 && fight.Stocks, "fight log identifies local zero-based slot and stock rules");
            File.AppendAllText(fightLog, "[rb] mastery: a match's first fight: stage 1, timed match, ready\n"); fight.Read(fightLog, 91, true);
            Check(!fight.Stocks, "a timed match clears the previous stock rule");
            File.AppendAllText(fightLog, "[rb] mastery: a match's first fight: stage 1, 3 stocks each, ready\n[net] ldn: disconnected\n");
            fight.Read(fightLog, 91, true);
            Check(fight.Local == -1 && fight.Players == 0 && !fight.Stocks && !fight.Two, "disconnect discards fighter and lobby metadata before a rejoin");
            File.AppendAllText(fightLog, "[rb] net mode: 3 players, this game player 2; rollback enabled\n[rb] mastery: a match's first fight: stage 1, 3 stocks each, ready\n[net] joined room new (2 players)\n");
            fight.Read(fightLog, 91, true);
            Check(fight.Local == -1 && fight.Players == 0 && !fight.Stocks, "same-process room rejoin discards stale slot and stock metadata");
            File.AppendAllText(fightLog, "[rb] net mode: 2 players, this game player 1; rollback enabled\n[rb] mastery: a match's first fight: stage 1, 3 stocks each, ready\n");
            fight.Read(fightLog, 91, true);
            Check(fight.Local == 0 && fight.Players == 2 && fight.Stocks, "fresh rollback metadata identifies the new fighter and stock rules");
            File.AppendAllText(fightLog, "[rb] net mode (player 1): done\n");
            fight.Read(fightLog, 91, true);
            Check(fight.Local == -1 && !fight.Stocks, "finished match clears slot and stocks before spectating");
            const string three = "[rb] online: a Battle Arena match with 2 other players' games: left to the game's own netcode (rollback plays 2)\n[net] online step: state 0, delay 1 (base 2, flag 0), setting -1, call 1; relay role 0 (mode 20, flag 0), station 2, result 0, end 0/0\n[rb] mastery: a match's first fight: 3 players (fox, fox, fox), 3 stocks each, time limit 18000 frames\n";
            File.AppendAllText(fightLog, three); fight.Read(fightLog, 91, true); Check(fight.Local == -1 && !fight.Seats, "in no arena its lines say nothing");
            File.AppendAllText(fightLog, three); fight.Read(fightLog, 91, true, true); Check(fight.Seats && fight.Local == 2 && fight.Players == 8 && fight.Stocks, "an arena of three: the seat is the fighter's place");
            File.AppendAllText(fightLog, "[net] online step: the game's own netcode's match ended by its scene (code 1: the match done; 2 other games heard, the fight decided or timed out): counted as over\n[net] online step: state 5, delay 3 (base 3, flag 1), setting -1, call 7; relay role 0 (mode 20, flag 0), station 2, result 0, end 2/1\n");
            fight.Read(fightLog, 91, true, true); Check(!fight.Seats && fight.Local == -1 && !fight.Stocks, "and it is over with the match");
            File.AppendAllText(fightLog, "[rb] online: arena: this game is player 2;\n[rb] mastery: a match's first fight: stage, 3 stocks each, ready\n");
            fight.Read(fightLog, 91, true, true);
            File.AppendAllText(fightLog, "[rb] net mode: 2 players, this game player 2; ready\n");
            fight.Read(fightLog, 91, true, true);
            Check(fight.Local == 1 && fight.Stocks, "stock rule survives the later arena slot assignment");
            File.AppendAllText(fightLog, "[rb] results: ended\n");
            fight.Read(fightLog, 91, true);
            Check(fight.Local == -1 && !fight.Stocks, "private arena results reset the spectator perspective");
            File.AppendAllText(fightLog, "[rb] mastery: a match's first fight: stage, 3 stocks each, ready\n[rb] net mode: 2 players, this game player 1; ready\n");
            fight.Read(fightLog, 91, true);
            Check(fight.Local == 0 && fight.Stocks, "stock rule precedes slot in the same log read");
            File.AppendAllText(fightLog, "[rb] net mode: 2 players, this game player 2; ready\n");
            fight.Read(fightLog, 91, true);
            Check(fight.Local == 1 && !fight.Stocks, "new assignment alone cannot inherit old stocks");
        }
        finally { File.Delete(fightLog); }
        if (OperatingSystem.IsWindows())
        {
            int fakeProcess = int.MaxValue - Random.Shared.Next(1, 1000000);
            using var mapping = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew("Local\\osf_near_" + fakeProcess, 80);
            using var metadata = mapping.CreateViewAccessor(0, 80);
            void Frame(uint tick, int sequence = 2)
            {
                metadata.Write(0, 0x324e534fu); metadata.Write(4, sequence); metadata.Write(8, tick);
                metadata.Write(12, (byte)7); metadata.Write(13, (byte)7); metadata.Write(14, (byte)2); metadata.Write(15, (byte)4);
                metadata.WriteArray(16, xy, 0, 16);
            }
            Frame((uint)Environment.TickCount64);
            using var near2 = new Near(); var captured = near2.Capture(fakeProcess, 0, 3, true, true);
            Check(captured.Present == 7 && captured.Positioned == 7 && captured.Silent == 6 && captured.XY.Length == 16 && captured.XY[4] == -150 && captured.Mix(2).Gain == 0,
                "80-byte OSN2 layout reads masks at 12-15 and all sixteen coordinates at 16-79; stock-outs are silent");
            Check(near2.Capture(fakeProcess, 0, 3, false, true).Silent == 2, "stock-out bit is ignored in time rules, while KO bit stays silent");
            metadata.Write(12, (byte)3); metadata.Write(13, (byte)3); metadata.Write(14, (byte)2);
            Check(near2.Loudness(fakeProcess) == 1, "distance-only fallback never guesses that the silent second fighter is the remote speaker");
            metadata.Write(14, (byte)0); metadata.Write(24, 160f);
            Check(Math.Abs(near2.Loudness(fakeProcess) - VoiceTune.Loudness(160)) < .0001,
                "two positioned living fighters still get distance fading without assigned slots");
            Frame(unchecked((uint)Environment.TickCount64 - 5000)); Check(near2.Capture(fakeProcess, 0, 3, true, true) == Near.Scene.None, "stale OSN2 metadata is discarded");
            Frame((uint)Environment.TickCount64, 3); Check(near2.Capture(fakeProcess, 0, 3, true, true) == Near.Scene.None, "an unfinished OSN2 write is discarded");
        }

        // ---- messages
        Check(Talk.Clean(" a\r\nb\u0007\u202ec ") == "a bc" && Encoding.UTF8.GetByteCount(Talk.Clean(string.Concat(Enumerable.Repeat("👩‍🚒", 400)))) is <= Presence.TextMax and > 700 && Talk.Clean(string.Concat(Enumerable.Repeat("👩‍🚒", 400))).EndsWith("👩‍🚒"), "a message is one line, and a long one ends with a whole emoji");
        SynchronizationContext.SetSynchronizationContext(null);
        int pa = 43000 + Random.Shared.Next(1000), pb = pa + 1000;
        bool known = true;
        using var a = new Presence(pa, _ => known); using var b = new Presence(pb, _ => known);
        Shell sa = new(), sb = new();
        bool friend = true;
        Talk ta = new(sa, n => friend && n == "Bo" ? new IPEndPoint(IPAddress.Loopback, pb) : null, _ => friend ? "Bo" : "") { Line = a }, tb = new(sb, n => n == "Al" ? new IPEndPoint(IPAddress.Loopback, pa) : null, _ => "Al") { Line = b };
        object one = new();
        a.Heard += w => { lock (one) ta.Got(w); }; b.Heard += w => { lock (one) tb.Got(w); };
        await ta.Say("Bo", "gg 😂💀 get üsed to it");
        Check(sb.Heard.SequenceEqual(new[] { ("Al", "gg 😂💀 get üsed to it") }) && ta.Chat("Bo")[0].State == "" && tb.Unread("Al") == 1 && tb.LastFrom == "Al", "a message with emojis arrives, once, and the sender knows it");
        tb.Read("Al"); Check(tb.Unread("Al") == 0, "read");
        await ta.Say("Bo", string.Concat(Enumerable.Repeat("😈", 1000))); Check(sb.Heard.Count == 2 && sb.Heard[1].Text.Length == 400, "the longest message fits into one packet");
        using var raw = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        void Raw(string s) { var x = Encoding.UTF8.GetBytes(s); raw.Send(x, x.Length, new IPEndPoint(IPAddress.Loopback, pb)); }
        string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
        for (int i = 0; i < 3; i++) Raw("OSF3 msg 00000000000000AA " + B64("twice?"));
        await Until(() => sb.Heard.Count > 2, 2); await Task.Delay(200); Check(sb.Heard.Count == 3, "a repeated packet is one message");
        Raw("OSF3 msg 00000000000000AB !!"); Raw("OSF3 msg 00AB " + B64("x")); Raw("OSF3 msg 00000000000000AC " + Convert.ToBase64String(new byte[] { 0xff, 0xfe })); Raw("OSF3 msg 00000000000000AD " + new string('A', 1300)); Raw("OSF3 call 00000000000000AE " + B64("short"));
        await Task.Delay(300); Check(sb.Heard.Count == 3 && tb.State == CallState.None, "broken or too long ones are ignored");
        known = false; await ta.Say("Bo", "hm"); known = true;
        Check(ta.Chat("Bo")[^1].State == "not delivered" && sb.Heard.Count == 3, "who does not have me as a friend gets nothing, and I am told");
        tb.Forget("Al"); Check(tb.LastFrom == "" && tb.Chat("Al").Count == 0, "who was removed is not the one a quick answer goes to");
        await ta.Say("Cy", "hm"); Check(ta.Chat("Cy")[^1].State == "not delivered", "nor does a friend without an address");

        // ---- calls
        async Task Ring(Talk from, string to) { _ = from.Call(to); await Until(() => from.State != CallState.None); }
        await Ring(ta, "Bo");
        Check(await Until(() => tb.State == CallState.Ringing) && tb.With == "Al" && sa.Open + sb.Open == 0, "a call rings, and no microphone is on yet");
        lock (one) tb.Accept();
        Check(await Until(() => ta.State == CallState.On && tb.State == CallState.On) && sa.Open == 1 && sb.Open == 1, "taken: both are in it");
        index = 0; for (int n = 0; n < 20; n++) { var p = VoiceCodec.Pack((ushort)n, pcm, ref index); sa.Send!(p); sb.Send!(p); }
        Check(await Until(() => sa.Packets == 20 && sb.Packets == 20), "the sound goes both ways");
        int before = sb.Packets; raw.Send(Encoding.ASCII.GetBytes("OSFV\0\0\0\0\0\0\0\0").Concat(VoiceCodec.Pack(1, pcm, ref index)).ToArray(), 12 + VoiceCodec.PacketMax, new IPEndPoint(IPAddress.Loopback, pb)); await Task.Delay(200);
        Check(sb.Packets == before, "sound without this call's number is not played");
        Raw("OSF3 call 00000000000000BB " + B64("00000000000000CC")); await Task.Delay(200); Check(tb.State == CallState.On && tb.With == "Al", "a second call does not disturb it");
        Raw("OSF3 bye 00000000000000BD " + B64("00000000000000CC")); await Task.Delay(200); Check(tb.State == CallState.On, "nor does the end of another one");
        lock (one) ta.Hang(); Check(await Until(() => tb.State == CallState.None) && sa.Open == 0 && sb.Open == 0 && tb.Message.Contains("ended"), "hung up: both microphones are off");
        await Task.Delay(10500);   // (both PCs are one address here: what it sends in ten seconds is limited)
        await Ring(ta, "Bo"); await Until(() => tb.State == CallState.Ringing); lock (one) tb.Hang();
        Check(await Until(() => ta.State == CallState.None) && ta.Message.Contains("did not take") && sa.Open + sb.Open == 0, "not taken");
        await Ring(ta, "Bo"); await Until(() => tb.State == CallState.Ringing); lock (one) ta.Hang(); Check(await Until(() => tb.State == CallState.None), "the caller gives up: it stops ringing");
        lock (one) { _ = ta.Call("Bo"); _ = tb.Call("Al"); }
        Check(await Until(() => ta.State == CallState.On && tb.State == CallState.On) && sa.Open == 1 && sb.Open == 1, "both call at once: one call");
        sa.Packets = 0; sb.Send!(VoiceCodec.Quiet(1)); Check(await Until(() => sa.Packets == 1), "with one number for both");
        friend = false; lock (one) ta.Tick(); Check(ta.State == CallState.None && sa.Open == 0, "a friend removed or blocked meanwhile: the call ends"); friend = true;
        lock (one) tb.Hang(); await Task.Delay(100);
        sb.NoSound = true; await Ring(ta, "Bo"); await Until(() => tb.State == CallState.Ringing); lock (one) tb.Accept(); Check(await Until(() => ta.State == CallState.None && tb.State == CallState.None) && sa.Open == 0, "no sound device: the call ends on both sides");

        // ---- away
        a.State = "idle"; a.Away = true; a.Ping(new IPEndPoint(IPAddress.Loopback, pb)); Check(await Until(() => b.AwayOf(IPAddress.Loopback) && b.StateOf(IPAddress.Loopback) == "idle"), "nobody at the PC: away");
        a.Away = false; a.Ping(new IPEndPoint(IPAddress.Loopback, pb)); Check(await Until(() => !b.AwayOf(IPAddress.Loopback)), "back again");
        a.Port = "open"; a.Ping(new IPEndPoint(IPAddress.Loopback, pb)); Check(await Until(() => b.PortOf(IPAddress.Loopback) == "open"), "a friend's port: open");
        a.Port = "shut"; a.Ping(new IPEndPoint(IPAddress.Loopback, pb)); Check(await Until(() => b.PortOf(IPAddress.Loopback) == "shut") && b.PortOf(IPAddress.Parse("9.9.9.9")) == "-", "then shut; of nobody else anything");
        Check(PortMark.Of("open", "open") == 1 && PortMark.Of("open", "shut") == 2 && PortMark.Of("shut", "-") == 2 && PortMark.Of("open", "-") == 0 && PortMark.Of("-", "-") == 0, "the mark: open only when both are, shut when one is, else not known");
        Check(Near.Fights(0x314e534f, 1000, 1L << 32, 1100) && !Near.Fights(0x314e534f, 1000, 0, 1100) && Near.Fights(0x314e534f, 1000, 0, 9000) && Near.Fights(0, 0, 0, 0), "it is never said in a fight, nor when that is not known");

        // ---- by OpenSmash folder: what was decided about updates; and what Steam's own entry starts
        var minds = new Friends { UpdateFailed = "3.1.0", UpdateTries = 2 }; minds.UpdatesOf(@"C:\A\friends_addon"); bool kept = minds.UpdateFailed == "3.1.0" && minds.UpdateFor.StartsWith(@"C:\A");
        minds.UpdatesOf(@"C:\B\friends_addon"); bool fresh = minds.UpdateFailed == "" && minds.UpdateTries == 0; minds.UpdateLater = "3.2.0"; minds.UpdateLaterUntil = DateTime.MaxValue;
        minds = System.Text.Json.JsonSerializer.Deserialize<Friends>(System.Text.Json.JsonSerializer.Serialize(minds))!; minds.UpdatesOf(@"c:\a\friends_addon\"); bool again3 = minds.UpdateFailed == "3.1.0" && minds.UpdateTries == 2 && minds.UpdateLater == "" && minds.UpdateLaterUntil == null;
        minds.UpdatesOf(@"C:\B\friends_addon"); Check(kept && fresh && again3 && minds.UpdateLater == "3.2.0" && minds.UpdateLaterUntil == DateTime.MaxValue && minds.UpdateOthers.Count == 1, "another OpenSmash folder in between: LATER and what did not work are still known for each");
        string steam = Path.Combine(Path.GetTempPath(), "friends entry " + Guid.NewGuid().ToString("N")[..6]), prog = Path.Combine(steam, "OpenSmash-Steam.exe"); Directory.CreateDirectory(Path.Combine(steam, "userdata", "7", "config")); File.WriteAllText(prog, ""); File.WriteAllText(Path.Combine(steam, "other.exe"), "");
        byte[] Entry(uint id, string exe) => Encoding.UTF8.GetBytes("\0" + "0\0\u0002appid\0").Concat(BitConverter.GetBytes(id)).Concat(Encoding.UTF8.GetBytes("\u0001AppName\0X\0\u0001Exe\0" + exe + "\0\0tags\0\u0001" + "0\0x\0\b\b")).ToArray();
        byte[] List(params byte[][] all) => Encoding.UTF8.GetBytes("\0shortcuts\0").Concat(all.SelectMany(x => x)).Concat(new byte[] { 8, 8 }).ToArray();
        string? wasSteam = Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_STEAM"); Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_STEAM", steam + "|7");
        bool Goes(byte[] list) { File.WriteAllBytes(Path.Combine(steam, "userdata", "7", "config", "shortcuts.vdf"), list); return SteamEntry.Starts(((ulong)0x90000001 << 32) | 0x02000000, "OpenSmash-Steam", "7"); }
        string quoted = "\"" + prog + "\"", other = "\"" + Path.Combine(steam, "other.exe") + "\""; var good = List(Entry(5, other), Entry(0x90000001, quoted));
        Check(Goes(good) && Goes(List(Entry(0x90000001, prog))) && !Goes(List(Entry(0x90000001, other), Entry(5, quoted))) && !Goes(List(Entry(0x90000001, quoted + " x"))) && !Goes(List(Entry(0x90000001, quoted.Replace("OpenSmash-", "gone\\OpenSmash-")))) && !Goes(List(Entry(5, quoted)))
            && !Goes(List(Entry(0x90000001, quoted), Entry(0x90000001, other))) && !Goes(good[..^9]) && !Goes(Array.Empty<byte>()) && !SteamEntry.Starts(1, "OpenSmash-Steam", "8"), "Steam's entry is only opened while it still starts OpenSmash's own program");
        Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_STEAM", wasSteam); Directory.Delete(steam, true);

        // ---- the router
        using var router = new Router();
        Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_ROUTER", "127.0.0.1:" + router.Port);
        var ports = new Ports(39420, 39421);
        Check(ports.Open() == PortState.Open && router.Maps.Count == 2 && router.Maps["39420"] is { Client: "127.0.0.1", Lease: "7200" } own && System.Text.RegularExpressions.Regex.IsMatch(own.Text, "^OpenSmash Friends [0-9A-F]{8}$") && router.Maps.ContainsKey("39421"), "both ports are opened, for two hours");
        Check(ports.Open() == PortState.Open && router.Adds == 3, "only the companion lease is renewed while the game entry is valid");
        router.Id = "uuid:another-router"; ports.Dispose(); Check(router.Maps.Count == 2, "another router at the same address by then (another network): nothing is closed there"); router.Id = Router.First; router.Maps.Clear(); ports = new Ports(39420, 39421); ports.Open();
        router.Outside = "100.70.1.1"; Check(ports.Open() == PortState.Shared, "an address that the provider shares is told apart"); router.Outside = "203.0.113.9";
        ports.Dispose(); Check(router.Maps.Count == 0, "closed at the end");
        router.Maps["39420"] = ("127.0.0.9", "LUMINA Play", "0");
        ports = new Ports(39420);
        var repairs = router.Adds;
        Check(ports.Open() == PortState.Open && router.Maps["39420"].Client == "127.0.0.1" &&
              ports.Open() == PortState.Open && router.Adds == repairs+1, "repair a stale launcher address only once");
        ports.Dispose();
        router.GenericCopies = 2;
        router.Unknown = 401;
        router.Maps["39420"] = ("127.0.0.9", "OpenSmash Friends 11111111", "0");
        repairs = router.Adds;
        Check(ports.Open() == PortState.Open && router.Adds == repairs+1 && router.GenericCopies == 1 &&
            router.Maps["39420"].Client == "127.0.0.1", "generic-only router replaces duplicate stale entries once");
        router.Unknown = 714;
        ports.Dispose();
        router.GenericCopies = 0;
        router.Maps["39420"] = ("127.0.0.9", "other", "0"); ports = new Ports(39420, 39421);
        Check(ports.Open() == PortState.Taken && router.Maps["39420"].Client == "127.0.0.9", "another device's port is not taken over"); ports.Dispose(); Check(router.Maps.Count == 1, "nor closed");
        router.Maps["39420"] = ("127.0.0.1", "mine by hand", "0"); ports = new Ports(39420, 39421); var hand = ports.Open(); ports.Dispose();
        Check(hand == PortState.Open && router.Maps["39420"].Text == "mine by hand", "the player's own entry is used and stays"); router.Maps.Clear();
        router.Maps["39420"] = ("127.0.0.1", "OpenSmash Friends 00000001", "7200"); ports = new Ports(39420, 39421); router.Adds = 0; hand = ports.Open(); bool left = router.Adds == 1 && ports.Open() == PortState.Open && router.Adds == 2; ports.Dispose();
        Check(hand == PortState.Open && left && router.Maps.Count == 1 && router.Maps["39420"].Text == "OpenSmash Friends 00000001", "an entry of a like name with another number is another Friends': used, not replaced, not closed"); router.Maps.Clear();
        router.Maps["39420"] = ("127.0.0.1", "OpenSmash Friends 00000001", "600"); ports = new Ports(39420, 39421); ports.Open(); Check(ports.Renew == TimeSpan.FromSeconds(605), "one with an end that is not ours: looked at again right after it"); ports.Dispose(); router.Maps.Clear();
        string crash = Path.Combine(Path.GetTempPath(), "friends ports " + Guid.NewGuid().ToString("N")[..6] + ".txt"); new Ports(39420, 39421) { Notes = crash }.Open(); router.Adds = 0; ports = new Ports(39420, 39421) { Notes = crash }; ports.Open(); bool again = router.Adds == 1; ports.Dispose();
        Check(again && router.Maps.Count == 0, "a Friends that was ended by force and started again knows its own entries: reused, and closed at the end");
        router.Cut = 20; ports = new Ports(39420, 39421); ports.Open(); router.Adds = 0; ports.Open(); again = router.Adds == 1; ports.Dispose(); Check(again && router.Maps.Count == 0, "a router that cuts the name short: still reused and closed"); router.Cut = 99;
        router.Fault = 718; ports = new Ports(39420, 39421); Check(ports.Open() == PortState.ByHand, "a rule that the router does not show counts as made by hand"); ports.Dispose(); router.Fault = 0;
        router.Unknown = 501; ports = new Ports(39420, 39421); int adds = router.Adds; Check(ports.Open() == PortState.None && router.Adds == adds, "a router that does not say whether a port is free: nothing is opened"); ports.Dispose(); router.Unknown = 714;
        string notes = Path.Combine(Path.GetTempPath(), "friends ports " + Guid.NewGuid().ToString("N")[..6] + ".txt");
        router.Grant = 600; ports = new Ports(39420, 39421); ports.Open(); Check(ports.Renew == TimeSpan.FromSeconds(300), "a router that grants less than was asked for: asked again after half of that"); ports.Dispose(); router.Grant = 7200;
        router.OnlyForever = true; router.Cut = 20; ports = new Ports(39420, 39421) { Notes = notes }; ports.Open(); ports.Dispose(); bool shut = router.Maps.Count == 0 && !File.Exists(notes);
        ports = new Ports(39420, 39421) { Notes = notes }; ports.Open(); var after = new Ports(39420, 39421) { Notes = notes }; router.Adds = 0; after.Open(); bool known2 = router.Adds == 2; new Ports(39420, 39421) { Notes = notes }.Tidy();
        Check(shut && known2 && router.Maps.Count == 0 && !File.Exists(notes), "one that knows no end and cuts the name short: closed at the end, and after a stop by force known again and closed"); router.Cut = 99; router.Maps.Clear(); File.Delete(notes);
        router.OnlyForever = true; ports = new Ports(39420, 39421); Check(ports.Open() == PortState.None && router.Maps.Count == 0, "a router that knows no end, and no place to note it: nothing is opened"); ports.Dispose();
        ports = new Ports(39420, 39421) { Notes = notes }; Check(ports.Open() == PortState.Open && router.Maps["39421"].Lease == "0" && File.ReadAllLines(notes) is { Length: 2 } two && two.All(l => System.Text.RegularExpressions.Regex.IsMatch(l, "^3942[01]\\|" + Router.First + "\\|127\\.0\\.0\\.1\\|OpenSmash Friends [0-9A-F]{8}$")) && two.Any(l => l.EndsWith("|" + router.Maps["39420"].Text)), "a router that knows no end: open, and noted with the router, this PC and the entry's own name"); ports.Dispose(); Check(router.Maps.Count == 0 && !File.Exists(notes), "closed there too, and the note is gone");
        ports = new Ports(39420, 39421) { Notes = notes }; ports.Open(); router.Maps["39420"] = ("127.0.0.1", "mine by hand", "0");   // (this Friends is ended by force, and the player makes a rule of their own)
        var next = new Ports(39420, 39421) { Notes = notes }; next.Tidy(); Check(router.Maps.Count == 1 && router.Maps["39420"].Text == "mine by hand" && !File.Exists(notes), "what a Friends that was ended by force left open is closed at the next start, and only that"); next.Dispose(); router.Maps.Clear();
        ports = new Ports(39420, 39421) { Notes = notes }; ports.Open(); string written = File.ReadAllText(notes); router.Id = "uuid:another-router"; next = new Ports(39420, 39421) { Notes = notes }; next.Tidy();
        Check(router.Maps.Count == 2 && File.ReadAllText(notes) == written, "left open in one router, and another one answers at its address: its ports stay, and so does the note"); router.Id = Router.First; next.Tidy(); Check(router.Maps.Count == 0 && !File.Exists(notes), "back in the first network: closed"); next.Dispose();
        foreach (string odd in new[] { "39420", "39420|" + Router.First + "|127.0.0.1|something else", "nonsense|x|y|z" })
        {
            File.WriteAllText(notes, odd); ports = new Ports(39420, 39421) { Notes = notes }; ports.Tidy(); var with = ports.Open(); ports.Dispose();
            Check(with == PortState.None && router.Maps.Count == 0 && File.ReadAllText(notes) == odd, "notes that cannot be read (" + odd.Length + " signs): nothing without an end is opened, and they are not written over"); router.Maps.Clear();
        }
        File.Delete(notes); router.Id = ""; ports = new Ports(39420, 39421) { Notes = notes }; Check(ports.Open() == PortState.None && router.Maps.Count == 0 && !File.Exists(notes), "a router that knows no end and does not say which one it is: nothing is opened"); ports.Dispose(); router.OnlyForever = false;
        ports = new Ports(39420, 39421); Check(ports.Open() == PortState.Open && router.Maps["39420"].Lease == "7200", "with an end it may stay nameless"); ports.Dispose(); router.Maps.Clear(); router.Id = Router.First;
        byte[] Pmp(int inside, int outside, uint life) => new byte[] { 0, 129, 0, 0, 0, 0, 0, 1, (byte)(inside >> 8), (byte)inside, (byte)(outside >> 8), (byte)outside, (byte)(life >> 24), (byte)(life >> 16), (byte)(life >> 8), (byte)life };
        Check(Ports.ReadPmp(Pmp(39420, 39420, 7200), 39420) == (39420, 7200) && Ports.ReadPmp(Pmp(39420, 50000, 600), 39420) == (50000, 600) && Ports.ReadPmp(Pmp(39420, 39420, uint.MaxValue), 39420) == (39420, 7200)
            && Ports.ReadPmp(Pmp(39421, 39420, 7200), 39420) == (0, 0) && Ports.ReadPmp(Pmp(39420, 39420, 0), 39420) == (0, 0) && Ports.ReadPmp(new byte[12], 39420) == (0, 0) && Ports.ReadPmp(null, 39420) == (0, 0), "NAT-PMP: the port and the time the router really granted; an answer for another port, for no time, or a short one is worth nothing");
        Check(Ports.Half(7200) == TimeSpan.FromHours(1) && Ports.Half(40) == TimeSpan.FromSeconds(20) && Ports.Half(1) == TimeSpan.FromSeconds(5), "asked again after half of what was granted, also when that is short");
        router.Elsewhere = true; router.Adds = 0; ports = new Ports(39420, 39421); Check(ports.Open() == PortState.None && router.Adds == 0, "an answer that points to another address is not followed"); ports.Dispose();
        Console.WriteLine(_bad == 0 ? "ALL PASS" : _bad + " FAILED");
        return _bad == 0 ? 0 : 1;
    }

    // UPnP as routers speak it, on 127.0.0.1
    sealed class Router : IDisposable
    {
        readonly UdpClient _udp = new(new IPEndPoint(IPAddress.Loopback, 0));
        readonly TcpListener _tcp = new(IPAddress.Loopback, 0);
        public int Port => ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Client, string Text, string Lease)> Maps = new();
        public const string First = "uuid:0f1e2d3c-0000-1111-2222-333344445555";
        public string Outside = "203.0.113.9", Id = First;
        public int GenericCopies;
        public int Adds, Fault, Unknown = 714, Cut = 99, Grant = 7200;
        public bool OnlyForever, Elsewhere;

        public Router()
        {
            _tcp.Start();
            int web = ((IPEndPoint)_tcp.LocalEndpoint).Port;
            _ = Task.Run(async () => { while (true) try { var q = await _udp.ReceiveAsync(); var r = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nST: x\r\nLOCATION: http://" + (Elsewhere ? "127.0.0.2" : "127.0.0.1") + ":" + web + "/d.xml\r\n\r\n"); _udp.Send(r, r.Length, q.RemoteEndPoint); } catch (ObjectDisposedException) { return; } catch (SocketException) { } });
            _ = Task.Run(async () => { while (true) { TcpClient c; try { c = await _tcp.AcceptTcpClientAsync(); } catch (Exception) { return; } _ = Task.Run(() => Serve(c)); } });
        }

        void Serve(TcpClient c)
        {
            using (c)
            {
                var s = c.GetStream(); s.ReadTimeout = 3000;
                var all = new StringBuilder(); var buffer = new byte[8192];
                try
                {
                    while (true)
                    {
                        int n = s.Read(buffer); if (n == 0) break;
                        all.Append(Encoding.UTF8.GetString(buffer, 0, n));
                        string t = all.ToString(); int end = t.IndexOf("\r\n\r\n");
                        if (end < 0) continue;
                        var m = System.Text.RegularExpressions.Regex.Match(t, @"Content-Length: (\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        if (t.Length - end - 4 >= (m.Success ? int.Parse(m.Groups[1].Value) : 0)) break;
                    }
                    string q = all.ToString(), body; int code = 200;
                    string Part(string name) { var m = System.Text.RegularExpressions.Regex.Match(q, "<" + name + ">([^<]*)<"); return m.Success ? m.Groups[1].Value : ""; }
                    string Ok(string x) => "<s:Envelope xmlns:s=\"e\"><s:Body><r>" + x + "</r></s:Body></s:Envelope>";
                    string No(int n) { code = 500; return Ok("<errorCode>" + n + "</errorCode>"); }
                    string port = Part("NewExternalPort");
                    if (q.StartsWith("GET")) body = "<root xmlns=\"urn:schemas-upnp-org:device-1-0\"><device>" + (Id.Length > 0 ? "<UDN>" + Id + "</UDN>" : "") + "<serviceList><service><serviceType>urn:schemas-upnp-org:service:WANIPConnection:1</serviceType><controlURL>/ctl</controlURL></service></serviceList></device></root>";
                    else if (q.Contains("#GetSpecific")) body = Unknown == 714 && Maps.TryGetValue(port, out var e) ? Ok("<NewInternalPort>" + port + "</NewInternalPort><NewInternalClient>" + e.Client + "</NewInternalClient><NewPortMappingDescription>" + e.Text + "</NewPortMappingDescription><NewLeaseDuration>" + e.Lease + "</NewLeaseDuration>") : No(Unknown);
                    else if (q.Contains("#GetGeneric") && GenericCopies > 0)
                    {
                        body = int.Parse(Part("NewPortMappingIndex")) < GenericCopies && Maps.TryGetValue("39420",out var item)
                            ? Ok("<NewExternalPort>39420</NewExternalPort><NewProtocol>UDP</NewProtocol><NewInternalPort>39420</NewInternalPort><NewInternalClient>" + item.Client + "</NewInternalClient><NewPortMappingDescription>" + item.Text + "</NewPortMappingDescription><NewLeaseDuration>" + item.Lease + "</NewLeaseDuration>")
                            : No(713);
                    }
                    else if (q.Contains("#AddPort"))
                    {
                        Adds++;
                        if (Fault != 0) body = No(Fault); else if (OnlyForever && Part("NewLeaseDuration") != "0") body = No(725);
                        else { Maps[port] = (Part("NewInternalClient"), Part("NewPortMappingDescription") is var d && d.Length > Cut ? d[..Cut] : d, Math.Min(Grant, int.Parse(Part("NewLeaseDuration"))).ToString()); body = Ok(""); }
                    }
                    else if (q.Contains("#DeletePort")) { if (GenericCopies > 1) GenericCopies--; else Maps.TryRemove(port, out _); body = Ok(""); }
                    else body = Ok("<NewExternalIPAddress>" + Outside + "</NewExternalIPAddress>");
                    var b = Encoding.UTF8.GetBytes(body);
                    s.Write(Encoding.ASCII.GetBytes("HTTP/1.1 " + code + " X\r\nContent-Type: text/xml\r\nContent-Length: " + b.Length + "\r\nConnection: close\r\n\r\n")); s.Write(b); s.Flush();
                }
                catch (IOException) { }
            }
        }
        public void Dispose() { _udp.Dispose(); _tcp.Stop(); }
    }
}
