// Tests ... news [sound]: what 3.2 added. The sound of voices in a fight, voice in arenas by the game's log, the maker's proof and
// session logs, being added and asking to come in: the real engine beside made-up PCs on 127.0.0.x. No device, window or router.
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OpenSmash.FriendsCore;

static class NewsTests
{
    sealed class Home : SynchronizationContext
    {
        readonly BlockingCollection<Action> _todo = new();
        public string Broke = "";
        public Home() => new Thread(() => { SetSynchronizationContext(this); foreach (var a in _todo.GetConsumingEnumerable()) try { a(); } catch (Exception e) { Broke = e.ToString(); } }) { IsBackground = true }.Start();
        public override void Post(SendOrPostCallback d, object s) => _todo.Add(() => d(s));
        public T Get<T>(Func<T> what) { var t = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously); Post(_ => { try { t.SetResult(what()); } catch (Exception e) { t.SetException(e); } }, null); return t.Task.Result; }
        public void Do(Func<Task> what) { var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); Post(async _ => { try { await what(); t.SetResult(); } catch (Exception e) { t.SetException(e); } }, null); t.Task.Wait(); }
    }
    internal sealed class Shell : IFriendsShell
    {
        public readonly List<string> Got = new(); public string Copied = "";
        public bool KartNotice(string f, string id, int seconds, Action<bool> answer) { Got.Add(id); return true; }
        public void Added(string f, string c) => Got.Add("added " + f);
        public void AsksReport(string f, string c) { } public void EndReport(string f) { } public (string, bool, bool) Health() => ("none", true, true); public void OpenVoice() { } public void CopyPrivate(string t) => Copied = t;
        public void OpenChat(string f) { } public void Asks(string a, string b, string c, string d, string e, string f, string g) => Got.Add("asks " + d); public void Renamed(string a, string b) { } public void EndAsk(string s) { } public void CloseChat(string f) { }
        public void GameStarted(int id) { } public void Listen(bool on) { }
        public void Changed() { } public string Clip = ""; public string ReadClipboard() => Clip; public void Open(string url) => Got.Add("open " + url); public readonly List<Invite> Invites = new(); public void Notify(Invite i) => Invites.Add(i); public void CameOnline(string f) { } public void EndNotice(string id) { }
        public void Offer(string v, string h, string n, bool a) { } public bool InUse() => false; public bool Away() => false;
        public void Said(string f, ChatLine l) { } public void ChatChanged() { } public void CallChanged(string f, CallState s) { } public Action<byte[]> OpenSound(Action<byte[]> send) => null; public void CloseSound() { }
    }
    sealed class Front : IFriendsFront { public string Asked = ""; public Task<(bool, bool)> Ask(FriendsAsk ask) { Asked = ask.Text; return Task.FromResult((true, false)); } public bool CanPublic => false; public Task<int> StartPublic() => Task.FromResult(0); public bool Can; public int Arenas; public bool Host; public bool StartArena(bool host) { Host = host; if (Can) Arenas++; return Can; } }

    static int _bad;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) _bad++; }
    static bool Until(Func<bool> what, double seconds = 6) { for (int i = 0; i < seconds * 20; i++) { if (what()) return true; Thread.Sleep(50); } return what(); }

    static readonly float[] Zone = { -240, 240, 192, -140 };
    static Near.Scene At(float x, float y = 0, byte stocks = 3, int silent = 0, int players = 2, byte others = 3)
    {
        var xy = new float[16]; xy[2] = x; xy[3] = y;
        int all = (1 << players) - 1;
        return new Near.Scene(0, all, all, silent, xy, true, Zone, Enumerable.Range(0, 8).Select(i => i >= players ? (byte)255 : i == 1 ? stocks : others).ToArray());
    }

    static short[] Tone(ref double turn, double hz) { var p = new short[VoiceCodec.Samples]; for (int i = 0; i < p.Length; i++) { p[i] = (short)(8000 * Math.Sin(turn)); turn += 2 * Math.PI * hz / VoiceCodec.Rate; } return p; }
    // how high a sound is: its strongest frequency
    static double Pitch(List<short> s, double from = 150, double to = 900)
    {
        double best = 0, at = 0;
        for (double hz = from; hz <= to; hz += 2)
        {
            double re = 0, im = 0;
            for (int i = 0; i < s.Count; i++) { double w = 2 * Math.PI * hz * i / VoiceCodec.Rate, win = .5 - .5 * Math.Cos(2 * Math.PI * i / s.Count); re += win * s[i] * Math.Cos(w); im += win * s[i] * Math.Sin(w); }
            double p = re * re + im * im;
            if (p > best) (best, at) = (p, hz);
        }
        return at;
    }

    public static int Run(bool soundOnly)
    {
        // ---- higher towards the blast zone
        double turn = 0; long now = 1000;
        (double Hz, VoiceFx Fx) Heard(Func<int, Near.Scene> scene, int level = VoiceFx.Some, int frames = 60)
        {
            var fx = new VoiceFx(); var kept = new List<short>();
            for (int i = 0; i < frames; i++) { now += 20; fx.Look(scene(i), 1, level, now); var pcm = Tone(ref turn, 300); fx.Apply(pcm); if (i >= frames - 25) kept.AddRange(pcm); }
            return (Pitch(kept), fx);
        }
        var middle = At(0); var near = At(200); var edge = At(239.9f); var top = At(0, 191.9f);
        double a = Heard(_ => middle).Hz, b = Heard(_ => near).Hz, c = Heard(_ => edge).Hz, d = Heard(_ => top).Hz;
        Check(Math.Abs(a - 300) <= 2, "in the middle of the stage a voice is as it is: " + a);
        Check(b > a + 25 && c > b + 25 && Math.Abs(c - 300 * Math.Pow(2, VoiceFx.Highest / 12)) < 14 && Math.Abs(d - c) < 14, $"nearer to the edge it is higher, at every side: {a} {b} {c} {d}");
        Check(Math.Abs(Heard(_ => edge, VoiceFx.Off).Hz - 300) <= 2, "FUNNY VOICES off: never");
        var plain = new VoiceFx(); var tone = Tone(ref turn, 300); var same = (short[])tone.Clone(); now += 20; plain.Look(Near.Scene.None, -1, VoiceFx.All, now); plain.Apply(same);
        Check(same.SequenceEqual(tone), "outside a fight not one sample is changed");
        Check(At(239).Rise(1) > .9f && At(0).Rise(1) == 0 && new Near.Scene(0, 3, 3, 0, new float[16]).Rise(1) == 0 && At(float.NaN).Rise(1) == 0, "a game that does not tell its borders, or nonsense, changes nothing");

        // ---- the jokes
        var j = new VoiceFx(); var seen = new List<VoiceFx.Joke>();
        void Pass(Near.Scene s, int frames, int level = VoiceFx.All) { for (int i = 0; i < frames; i++) { now += 20; j.Look(s with { }, 1, level, now); var pcm = Tone(ref turn, 300); j.Apply(pcm); if (seen.Count == 0 || seen[^1] != j.Now) seen.Add(j.Now); } }
        Pass(At(0), 5); Pass(At(0, silent: 2), 20); Pass(At(0, stocks: 2), 140);
        Check(seen.SequenceEqual(new[] { VoiceFx.Joke.None, VoiceFx.Joke.Broadcast, VoiceFx.Joke.Arcade, VoiceFx.Joke.None }), "back from a lost stock: " + string.Join(" ", seen));
        seen.Clear(); j = new VoiceFx(); Pass(At(0), 5); Pass(At(0, others: 0), 200); Check(seen.Contains(VoiceFx.Joke.Megaphone) && j.Now == VoiceFx.Joke.None, "who wins sounds like an announcer for three seconds: " + string.Join(" ", seen));
        seen.Clear(); j = new VoiceFx(); for (int i = 0; i < 60; i++) Pass(At(i % 10 < 5 ? i % 5 * 20 : 100 - i % 5 * 20), 3); Check(seen.Contains(VoiceFx.Joke.Panic), "running to and fro: panic, on ALL: " + string.Join(" ", seen.Distinct()));
        seen.Clear(); j = new VoiceFx(); for (int i = 0; i < 60; i++) Pass(At(i % 10 < 5 ? i % 5 * 20 : 100 - i % 5 * 20), 3, VoiceFx.Some); Check(!seen.Contains(VoiceFx.Joke.Panic), "not on ON");
        seen.Clear(); j = new VoiceFx(); Pass(At(0, stocks: 1, players: 4), 30); Check(seen[^1] == VoiceFx.Joke.Walkie, "the last stock of three or more: walkie-talkie, on ALL");
        // (what they say comes later than what happened)
        seen.Clear(); j = new VoiceFx(); Pass(At(0), 5); Pass(At(0, silent: 2), 20);
        for (int i = 0; i < 250; i++) { now += 20; j.Look(At(0, stocks: 2) with { }, 1, VoiceFx.All, now); }
        Check(j.Now == VoiceFx.Joke.None, "silent after a lost stock: nothing is used up"); Pass(At(0, stocks: 2), 10); Check(j.Now == VoiceFx.Joke.Broadcast, "the first words after it, five seconds later, have the joke");
        j = new VoiceFx(); seen.Clear(); Pass(At(0), 5); now += 20; j.Look(At(0, others: 0), 1, VoiceFx.All, now); for (int i = 0; i < 150; i++) { now += 20; j.Look(Near.Scene.None, 1, VoiceFx.All, now); }
        Pass(Near.Scene.None, 5); Check(j.Now == VoiceFx.Joke.Megaphone, "who wins has the announcer's voice also when they speak at the results");
        List<VoiceFx.Joke> Talks(int level, int frames, Near.Scene s, int luck) { j = new VoiceFx(new Random(luck)); seen.Clear(); Pass(s, frames, level); return seen.Where(x => x != VoiceFx.Joke.None).ToList(); }
        int[] all = Enumerable.Range(1, 20).Select(n => Talks(VoiceFx.All, 3000, At(0), n).Count).ToArray(), some = Enumerable.Range(1, 20).Select(n => Talks(VoiceFx.Some, 3000, At(0), n).Count).ToArray();
        Check(all.Min() >= 2 && all.Max() <= 5 && some.Min() >= 1 && some.Max() <= 2, $"a minute of talk in a fight: {all.Min()} to {all.Max()} surprises on ALL, {some.Min()} to {some.Max()} on ON");
        Check(Enumerable.Range(1, 20).SelectMany(n => { var t = Talks(VoiceFx.All, 6000, At(0), n); Check(t.Zip(t.Skip(1)).All(x => x.First != x.Second), "never the same surprise twice in a row"); return t; }).Distinct().Count() == 6, "every surprise comes up");
        Check(Talks(VoiceFx.Off, 3000, At(0), 1).Count == 0 && Talks(VoiceFx.All, 3000, Near.Scene.None, 1).Count == 0, "no surprises when it is off, and none outside a fight");
        j = new VoiceFx(new Random(5)); double low = 1000, high = 0; var part = new List<short>();
        for (int i = 0; i < 60000; i++) { now += 20; j.Look(At(0) with { }, 1, VoiceFx.All, now); var pcm = Tone(ref turn, 300); j.Apply(pcm); if (j.Now is VoiceFx.Joke.Tiny or VoiceFx.Joke.Giant && Math.Abs(j.Semitones) > 6.9) part.AddRange(pcm); else if (part.Count > 8000) { double hz = Pitch(part); (low, high) = (Math.Min(low, hz), Math.Max(high, hz)); part.Clear(); } else part.Clear(); }
        Check(low is > 185 and < 215 && high is > 450 and < 500, $"a tiny and a giant voice: 300 becomes {high} and {low}");
        bool loud = true; j = new VoiceFx(); var random = new Random(3);
        for (int i = 0; i < 800; i++) { now += 20; j.Look(At(random.Next(-260, 260), random.Next(-160, 220), (byte)random.Next(0, 4), random.Next(4) == 0 ? 2 : 0), 1, VoiceFx.All, now); var pcm = new short[VoiceCodec.Samples]; Array.Fill(pcm, i % 2 == 0 ? short.MaxValue : short.MinValue); try { j.Apply(pcm); } catch (Exception e) { loud = false; Console.WriteLine(e); break; } }
        Check(loud, "the loudest sound in a wild fight breaks nothing");
        var clock = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 2000; i++) { now += 20; j.Look(edge, 1, VoiceFx.All, now); j.Apply(Tone(ref turn, 300)); }
        Check(clock.Elapsed.TotalMilliseconds / 2000 < 1, $"it takes {clock.Elapsed.TotalMilliseconds / 2000:0.000} ms of each 20");
        Check(VoiceTune.Read("150,60,80,0,1") is { Funny: VoiceFx.Some, Microphone: 150 } && VoiceTune.Read("100,100,50,0,1,0").Funny == 0 && VoiceTune.Read(new VoiceTune(Funny: 2).ToString()).Funny == 2, "settings of an earlier Friends are kept");

        // ---- who is who in an arena, by the game's log
        string file = Path.GetTempFileName(); var log = new LobbyLog();
        File.WriteAllText(file, "[rb] online: ranked or arena: this game is player 2; the rest\n"); log.Read(file, 7, true, true);
        Check(log.Local == 1 && log.Players == 2, "an arena's fight: which fighter is this player's");
        File.AppendAllText(file, "[rb] results: won\n"); log.Read(file, 7, true, true); Check(log.Local == -1, "after it nobody's, until the next");
        File.Delete(file);

        // ---- the maker's proof, and what a session log says
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); var q = key.ExportParameters(false).Q; string known = Convert.ToBase64String(new byte[8].Concat(q.X!).Concat(q.Y!).ToArray());
        string sign = Maker.Sign(key, "AB", "127.0.0.2"); using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Check(Maker.Is(known, "AB", "127.0.0.2", sign) && !Maker.Is(known, "AC", "127.0.0.2", sign) && !Maker.Is(known, "AB", "127.0.0.9", sign) && !Maker.Is(known, "AB", "127.0.0.2", Maker.Sign(other, "AB", "127.0.0.2")) && !Maker.Is(Maker.Public, "AB", "127.0.0.2", sign) && !Maker.Is(known, "AB", "127.0.0.2", "!"),
            "the maker's signature: for that number and address, by that key only");
        string lines = Engine.SessionLines(Enumerable.Range(0, 2000).Select(i => i % 4 == 0 ? "[net] ping " + i : i % 4 == 1 ? "[net] ping " + i * 3 : "[x" + i % 7 + (char)('a' + i % 26) + "] Alex at 203.0.113.7").Append("plain words that no line of the game begins with"), new[] { "Alex" }, 100, true);
        Check(lines.Split('\n').Length <= 101 && lines.Contains("times)") && !lines.Contains("Alex") && !lines.Contains("203.0") && !lines.Contains("plain words"), "a session log: short, repeated lines once, no names, addresses or free text");
        string[] who = { "[net] relay: Q joined room p-ABC as 10.13.1.1", "[net] relay: Q left room p-ABC", "[net] relay: refused Q in room p-ABC: full", "[net] ldn: network created by Q joined room (2 players at most)", "[net] ldn: MR.X joined as node 1", "[net] ldn: joining Q's network: ok",
            "[net] lan: found Q's room p-A on this network at 10.0.0.1; joining", "[net] lan: heard Q's room p-A (2 players) at 10.0.0.1:5", "[net] match: Q's room is open", "[net] Q speaks netplay version 2: joining it in version 2", "[rb] name tags: this game's player plays with tag \"Q \"x\"\" (slot 1): sent with its choice" };
        var bare = who.Select(l => Engine.SessionLines(new[] { l }, Array.Empty<string>(), 9, true)).ToArray();
        Check(bare.All(l => !Regex.IsMatch(l, "Q|MR|X\\b") && l.Contains("(name)")), "the game's lines about players never known here hold no name: " + bare.FirstOrDefault(l => Regex.IsMatch(l, "Q|MR") || !l.Contains("(name)")));
        string[] kept = { "[net] ldn: state 1 -> 2", "[rb] handshake: this game (player 1) proposes the match seed", "[net] ldn: cannot join (timeout)", "[rb] online: agreed after 1.2 s" };
        Check(!Engine.Unnamed("[net] Q joined room 1 on x as Q").Contains('Q') && !Engine.Unnamed("[net] joined room 1 as Q").Contains('Q') && Engine.Unnamed("[net] some new line about Q") == "[net] (another line)", "a line of a kind not known yet says nothing");
        Check(kept.All(l => Engine.Unnamed(l) == l), "its other lines stay as they are");
        // ---- a PC that vanishes from an arena
        IPEndPoint left = new(IPAddress.Parse("127.0.0.2"), 1), rightPc = new(IPAddress.Parse("127.0.0.3"), 1); LobbyVoice va = null, vb = null; bool cut = false;
        va = new LobbyVoice((_, p) => { if (!cut) vb?.Receive(left, p); }); vb = new LobbyVoice((_, p) => { if (!cut) va.Receive(rightPc, p); });
        void Beat() { va.Refresh(new() { [rightPc] = "B" }, true, new() { [rightPc] = "s" }); if (!cut) vb.Refresh(new() { [left] = "A" }, true, new() { [left] = "s" }); }
        for (int i = 0; i < 4; i++) Beat(); bool met = va.Names == "B" && va.Gone(200, 5000).Count == 0; cut = true; Thread.Sleep(260); Beat();
        Check(met && va.Gone(200, 5000) is [{ Met: true }] && new LobbyVoice((_, _) => { }).Gone(0, 0).Count == 0, "arena voice: who vanished without a word is known by their silence"); va.Dispose(); vb.Dispose();

        // ---- the game's own Friends' Arenas
        string one = "[net] joined the lobby on 203.0.113.5:5 as 10.13.0.7 (lobby code smash)\n", two = "[net] joined the lobby on 203.0.113.6:5 as 10.13.0.7 (lobby code smash)\n";
        Check(SmashList.LobbyOf("") == "" && SmashList.LobbyOf(one).Length == 16 && SmashList.LobbyOf(one) == SmashList.LobbyOf("x\n" + one.Replace("0.7", "0.9")) && SmashList.LobbyOf(one + two) == SmashList.LobbyOf(two) && SmashList.LobbyOf(one) != SmashList.LobbyOf(two)
            && SmashList.LobbyOf(one) != SmashList.LobbyOf(one.Replace("smash)", "other)")), "arenas: the lobby server and code of a game, by its log; the last one counts");
        Check(SmashList.Read("65536|" + SmashList.LobbyOf(one)) is (65536, _) && new[] { "", "-", "0|" + SmashList.LobbyOf(one), "99999999999|0123456789ABCDEF", "1|0123456789abcdef", "1|0123456789ABCDEF\n", "-1|0123456789ABCDEF" }.All(w => SmashList.Read(w) == null), "arenas: only a whole message counts");
        string shown = SmashList.Text(new[] { ("Al", 2, 65536u), ("Bo\nf 1", 0, 0u) }), al = SmashList.IdOf("al").ToString("x16");
        Check(shown == $"f {al} 2 Al\na {al} 65536\nf {SmashList.IdOf("Bo\nf 1"):x16} 0 Bo f 1\n" && Encoding.UTF8.GetByteCount(SmashList.Text(Enumerable.Range(0, 400).Select(i => (new string('é', 24) + i, 2, uint.MaxValue)))) < SmashList.Room, "arenas: the list for the game, one line each, and it fits");
        if (OperatingSystem.IsWindows())
        {
            int no = 900000 + Random.Shared.Next(90000);
            Check(!SmashList.Write(no, shown), "arenas: a game without the list is left alone");
            using var map = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew("Local\\osf_list_" + no, 65536); using var see = map.CreateViewAccessor();
            see.Write(0, 0x314C534F);
            Check(SmashList.Write(no, shown) && SmashList.Write(no, shown) && see.ReadInt32(4) == 4 && see.ReadInt32(12) == Encoding.UTF8.GetByteCount(shown) && see.ReadByte(20) == 'f', "arenas: written whole");
        }

        if (soundOnly) { Console.WriteLine(_bad == 0 ? "news: all passed" : "news: " + _bad + " FAILED"); return _bad == 0 ? 0 : 1; }

        // ---- one PC and others beside it
        foreach (var (k, v) in new[] { ("ROUTER", "off"), ("STEAM", "off"), ("REPORTS", "0") }) Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_" + k, v);
        string box = Path.Combine(Path.GetTempPath(), "friends news " + Guid.NewGuid().ToString("N")[..6]), data = Path.Combine(box, "data"); int port = 46000 + Random.Shared.Next(1000);
        void Put(string f, string text) { Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); }
        string Code(int last) => Friends.RoomCode(IPAddress.Parse("127.0.0." + last), 39420);
        Put(Path.Combine(box, "game", "version.txt"), "0.6.3"); Put(Path.Combine(box, "game", "config", "version.ini"), "1"); Put(Path.Combine(box, "game", "config", "online_name.txt"), "Me");
        Put(Path.Combine(data, "friends.json"), "{\"Version\":2,\"Ports\":false,\"GuideSeen\":true,\"List\":[{\"Name\":\"Maker\",\"Code\":\"" + Code(2) + "\"},{\"Name\":\"Later\"}],\"Blocked\":[\"Rude\"]}");
        string text = "OpenSmash Friends report\n" + string.Concat(Enumerable.Range(0, 900).Select(i => "[x] line " + Convert.ToHexString(SHA256.HashData(BitConverter.GetBytes(i)))[..20] + "\n"));
        Put(Path.Combine(data, "sessions", "20261223-101500.txt"), text);
        var peers = new Dictionary<int, UdpClient>(); var said = new List<(int Peer, string Kind, string Text)>(); var answers = new Dictionary<string, string>(); int ids = 0; bool hears = true;
        UdpClient Peer(int n)
        {
            if (peers.TryGetValue(n, out var have)) return have;
            var u = peers[n] = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0." + n), port));
            Task.Run(async () => { while (true) try { var r = await u.ReceiveAsync(); string raw = Encoding.UTF8.GetString(r.Buffer); var t = raw.Split(' '); if (t[0] != "OSF3" || t.Length < 4) continue;
                if (t[1] == "got") { lock (said) answers[t[2]] = t[3]; continue; }
                lock (said) said.Add((n, t[1], Encoding.UTF8.GetString(Convert.FromBase64String(t[3])))); if (t[1] is "ses" or "knock" || t[1] == "msg" && hears) u.Send(Encoding.UTF8.GetBytes("OSF3 got " + t[2] + (t[1] is "ses" or "msg" ? " ok" : " none")), r.RemoteEndPoint); } catch (SocketException) { } catch (ObjectDisposedException) { return; } });
            return u;
        }
        string Tell(int n, string kind, string what)
        {
            string id = (0xC000 + ++ids).ToString("X16"); var to = new IPEndPoint(IPAddress.Loopback, port); var u = Peer(n);
            u.Send(Encoding.UTF8.GetBytes("OSF1 ping idle"), to); u.Send(Encoding.UTF8.GetBytes("OSF3 " + kind + " " + id + " " + Convert.ToBase64String(Encoding.UTF8.GetBytes(what))), to);
            Until(() => { lock (said) return answers.ContainsKey(id); }, 1); lock (said) return answers.GetValueOrDefault(id, "");
        }
        string[] Sent(int n, string kind) { lock (said) return said.Where(s => s.Peer == n && s.Kind == kind).Select(s => s.Text).Distinct().ToArray(); }
        var home = new Home(); var shell = new Shell(); var front = new Front();
        var e1 = home.Get(() => new Engine(Path.Combine(box, "game"), data, shell, port) { Net = new NetCheck { Result = "ok" }, MakerKey = known });
        home.Get(() => { e1.Tick(); return 0; });
        FriendsView View() => home.Get(() => e1.View());
        void Do(FriendsCommand cmd) => home.Do(() => e1.Do(cmd, front));

        // session logs
        Check(Tell(2, "own", "1") == "off" && Sent(2, "ses").Length == 0, "before the player was told of session logs none goes out");
        Do(new() { Op = "logstold" });
        string number = Tell(2, "own", "1"); string Proof(ECDsa k, string n, string from) => n[2..] + "." + Convert.ToBase64String(Encoding.ASCII.GetBytes(from)) + "." + Maker.Sign(k, n[2..], from);
        Check(number.Length == 34 && Tell(2, "own", Proof(other, number, "127.0.0.2")) == "no" && Sent(2, "ses").Length == 0, "a friend who is not the maker gets none");
        number = Tell(2, "own", "1"); string right = Proof(key, number, "127.0.0.2");
        Check(Tell(5, "own", "1") == "" && Tell(5, "own", right) == "", "who is no friend gets no answer");
        Check(Tell(2, "own", right) == "yes" && Until(() => !File.Exists(Path.Combine(data, "sessions", "20261223-101500.txt")), 20), "the maker gets it by itself, and it is deleted here");
        var parts = Sent(2, "ses").Select(p => p.Split('.')).OrderBy(p => int.Parse(p[2])).ToArray();
        Check(parts.Length == int.Parse(parts[0][3]) && Reports.Unpack(parts.SelectMany(p => Convert.FromBase64String(p[4])).ToArray(), 60000) == text, "whole: " + parts.Length + " parts");
        Do(new() { Op = "logs" }); Put(Path.Combine(data, "sessions", "20261223-111500.txt"), text); lock (said) said.Clear();
        Check(!View().Logs && Tell(2, "own", "1") == "off" && Sent(2, "ses").Length == 0, "SESSION LOGS off: nothing goes out");

        // one adds, both have each other
        Tell(3, "add", "Nora\n0"); Check(Until(() => View().Friends.Any(f => f.Name == "Nora" && f.Code == Code(3))) && shell.Got.Contains("added Nora"), "who adds this player is on the list, by itself: " + string.Join(", ", shell.Got));
        Tell(4, "add", "Later\n0"); FriendRow Asks4() => View().Recent.FirstOrDefault(r => r.Code == Code(4) && r.Ask.Length > 0);
        Check(Until(() => Asks4() != null) && View().Friends.Single(f => f.Name == "Later").Code == "", "somebody with the name of a friend without an address does not take that place: it is asked");
        Do(new() { Op = "befriend", Name = "Later", Code = Code(4), Id = Asks4()?.Ask ?? "" }); Check(View().Friends.Count(f => f.Name == "Later") == 1 && View().Friends.Single(f => f.Name == "Later").Code == Code(4), "one YES, and the address is there: nobody types it");
        Tell(6, "add", "Rude\n0"); Tell(7, "add", "Nora\n0"); Thread.Sleep(300); Check(View().Friends.Count == 3 && View().Friends.Single(f => f.Name == "Nora").Code == Code(3), "a blocked name is not added, and nobody takes a friend's place by saying their name: " + string.Join(", ", View().Friends.Select(f => f.Name + " " + f.Code)));
        Do(new() { Op = "remove", Name = "Nora", Code = Code(3) }); Tell(3, "add", "Nora\n0"); Thread.Sleep(300);
        Check(View().Friends.All(f => f.Name != "Nora"), "removed: they do not come back by themselves");

        // asking to come in while no lobby is open
        Check(Tell(2, "knock", "1") == "none" && Tell(9, "knock", "1") == "", "JOIN LOBBY without a lobby says so; a stranger learns nothing");
        // a friend in a Battle Arena, and no game here: one press
        Tell(2, "room", "65536|" + SmashList.LobbyOf(one)); Check(Until(() => home.Get(() => e1.InArena(Code(2)))), "a friend's arena is known");
        Do(new() { Op = "join", Name = "Maker" }); Check(Until(() => View().Message.Contains("press PLAY")) && front.Arenas == 0, "a window that cannot start PLAY's game says the way: " + View().Message);
        front.Can = true; Do(new() { Op = "join", Name = "Maker" }); Check(Until(() => front.Arenas == 1) && View().Message.Contains("goes there by itself"), "from the launcher the game starts and goes there: " + View().Message);
        // INVITE without a lobby: it arrives as an invite with Join and Decline, and the own arena opens
        lock (said) said.Clear(); front.Arenas = 0;
        Do(new() { Op = "invite", Name = "Maker" });
        Check(Until(() => front.Arenas == 1) && front.Host && Sent(2, "msg").SequenceEqual(new[] { Engine.ComePlay }) && View().Message.Contains("Maker is invited"), "INVITE without a lobby: they are told, and an own arena opens: " + View().Message);
        Do(new() { Op = "invite", Name = "Maker" }); Thread.Sleep(300); Check(front.Arenas == 1, "pressed again at once: one invite");
        hears = false; Thread.Sleep(2100); Do(new() { Op = "invite", Name = "Maker" });
        Check(Until(() => View().Message.Contains("did not get the invite"), 20) && front.Arenas == 1, "it did not arrive: that is said, and no game starts for nobody: " + View().Message); hears = true;
        front.Can = false; Thread.Sleep(2100); Do(new() { Op = "invite", Name = "Maker" }); Check(Until(() => View().Message.Contains("Press PLAY")), "a window that cannot start the game says what to press: " + View().Message); front.Can = true;
        // ... and one that comes in (a friend's 3.6.1 sends the same words)
        int unread = View().Friends.Single(f => f.Name == "Maker").Unread; shell.Invites.Clear();
        Check(Tell(2, "msg", Engine.ComePlay) == "ok" && Until(() => View().InviteFrom == "Maker") && shell.Invites.Count == 1 && View().Friends.Single(f => f.Name == "Maker") is { Open: true } m1 && m1.Unread == unread, "a friend's invite is shown with Join and Decline, not as a chat message");
        string first = View().InviteId; Tell(2, "msg", Engine.ComePlay); Check(View().InviteId == first && shell.Invites.Count == 1, "sent twice: shown once");
        Check(Tell(9, "msg", Engine.ComePlay) == "" && shell.Invites.Count == 1, "a stranger invites nobody");
        lock (said) said.Clear(); front.Arenas = 0; Do(new() { Op = "accept", Id = first });
        Check(Until(() => front.Arenas == 1) && !front.Host && View().InviteId == "" && Until(() => Sent(2, "msg").Contains("On my way!")), "Join: the game starts and goes to their arena, and they hear it: " + View().Message);
        Tell(2, "msg", Engine.ComePlay); Until(() => View().InviteId != ""); lock (said) said.Clear(); Do(new() { Op = "notnow", Id = View().InviteId });
        Check(View().InviteId == "" && front.Arenas == 1 && Until(() => Sent(2, "msg").Contains("Can't play right now")), "Decline: it is gone, no game, and they hear it");
        Tell(2, "msg", Engine.ComePlay); Until(() => View().InviteId != ""); Do(new() { Op = "join", Name = "Maker" }); Check(Until(() => front.Arenas == 2) && !front.Host && View().InviteId == "", "Join on the friend's own picture takes the invite too");
        front.Can = false; Tell(2, "msg", Engine.ComePlay); Until(() => View().InviteId != ""); Do(new() { Op = "accept", Id = View().InviteId }); Check(View().InviteId != "" && View().Message.Contains("press PLAY"), "Join where no game can be started: the invite stays, and it is said: " + View().Message); front.Can = true;
        Do(new() { Op = "notnow", Id = View().InviteId });
        Peer(2).Send(Encoding.UTF8.GetBytes("OSF2 invite 00000000000000F1 p-ABCDEFGHJKMNPQRSTVWX " + DateTimeOffset.UtcNow.AddMinutes(20).ToUnixTimeSeconds()), new IPEndPoint(IPAddress.Loopback, port)); Until(() => View().InviteId != ""); string lobbyId = View().InviteId;
        Tell(2, "msg", Engine.ComePlay); Check(Until(() => home.Get(() => e1.Invites.Count) == 2) && home.Get(() => e1.Invites.Any(i => i.Id == lobbyId && i.Room.Length > 0)), "an invite to a private lobby stays when an arena invite comes after it");
        foreach (var i in home.Get(() => e1.Invites.ToArray())) Do(new() { Op = "notnow", Id = i.Id });
        for (int i = 0; i < 7; i++) Tell(2, "msg", "quick " + i);
        Tell(2, "msg", Engine.ComePlay); Check(Until(() => home.Get(() => e1.Invites.Any(i => i.Room.Length == 0))), "an invite after a lot of quick messages still comes");
        foreach (var i in home.Get(() => e1.Invites.ToArray())) Do(new() { Op = "notnow", Id = i.Id });
        Do(new() { Op = "notnow", Id = lobbyId }); Check(View().InviteId == "" && View().Message.Contains("over"), "Decline on one that is gone already says so");
        Tell(2, "room", "-"); Check(Until(() => !home.Get(() => e1.InArena(Code(2)))), "the friend's arena is over"); front.Arenas = 0; Thread.Sleep(2100);
        Do(new() { Op = "join", Name = "Maker" }); Check(Until(() => front.Arenas == 1) && front.Host && front.Asked.Contains("Invite them"), "Join with nothing to join: one YES invites them instead: " + View().Message);
        Do(new() { Op = "voiceauto", Yes = true }); Do(new() { Op = "funny" }); var set = View();
        Check(set.AutoVoice && set.Funny == VoiceFx.All, "voice chat is on for good, and FUNNY VOICES goes on to ALL");
        Do(new() { Op = "guide" }); home.Get(() => { e1.Dispose(); return 0; });
        var e2 = home.Get(() => new Engine(Path.Combine(box, "game"), data, shell, port) { Net = new NetCheck { Result = "ok" } });
        Check(home.Get(() => e2.View()) is { AutoVoice: true, Funny: VoiceFx.All, GuideSeen: true, Logs: false } && home.Broke == "", "all of it is still so after a restart " + home.Broke);
        home.Get(() => { e2.Dispose(); return 0; });

        // ---- a friend request through the Steam chat: one Add here, one Approve there
        const ulong Account = 76561197960265728UL; string steam = Path.Combine(box, "Steam"), site = "8.8.4.4";
        Put(Path.Combine(steam, "userdata", "1000", "config", "localconfig.vdf"), "\"UserLocalConfigStore\"\n{\n\t\"friends\"\n\t{\n\t\t\"PersonaName\"\t\t\"Me On Steam\"\n\t\t\"2001\"\n\t\t{\n\t\t\t\"name\"\t\t\"Cousin\"\n\t\t}\n\t\t\"2002\"\n\t\t{\n\t\t\t\"name\"\t\t\"Pal\"\n\t\t}\n\t}\n}\n");
        var stun = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));   // (stands in for the server that says which address it sees)
        Task.Run(async () => { while (true) try { var r = await stun.ReceiveAsync(); var a = new byte[32]; a[0] = 1; a[1] = 1; a[3] = 12; Array.Copy(r.Buffer, 4, a, 4, 16); a[21] = 0x20; a[23] = 8; a[25] = 1;
            var ip = IPAddress.Parse(site).GetAddressBytes(); byte[] cookie = { 0x21, 0x12, 0xA4, 0x42 }; for (int i = 0; i < 4; i++) a[28 + i] = (byte)(ip[i] ^ cookie[i]); stun.Send(a, a.Length, r.RemoteEndPoint); } catch (Exception) { return; } });
        Environment.SetEnvironmentVariable("SSBU_ONLINE_STUN", "127.0.0.1:" + ((IPEndPoint)stun.Client.LocalEndPoint).Port); Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_STEAM", steam + "|1000");
        Put(Path.Combine(box, "game", "netplay_address.txt"), ""); lock (said) said.Clear(); shell.Got.Clear();
        var e3 = home.Get(() => new Engine(Path.Combine(box, "game"), data, shell, port) { Net = new NetCheck { Result = "ok" } });
        FriendsView Now() => home.Get(() => e3.View()); void Press(FriendsCommand c) => home.Do(() => e3.Do(c, front)); void Copy(string t) { shell.Clip = t; home.Get(() => { e3.ClipboardChanged(); return 0; }); }
        home.Get(() => { e3.Tick(); return 0; }); Check(Until(() => Now().Steam.Count == 2), "the Steam friends are listed");
        Press(new() { Op = "save", Name = "Cousin", SteamId = Account + 2001 }); Press(new() { Op = "steamcard", Name = "Cousin", SteamId = Account + 2001 });
        var sent = Friends.ReadRequest(shell.Copied);
        Check(sent is { Name: "Me On Steam", Steam: Account + 1000, Number.Length: 16 } && sent.Code == Friends.RoomCode(IPAddress.Parse(site), 39420) && shell.Got.Contains("open steam://friends/message/" + (Account + 2001)), "ADD on a Steam friend: the request is copied and their chat opens, also when the router does not tell the address: " + shell.Copied);
        Check(Friends.ReadRequest("Cousin, 20:14\n" + shell.Copied + "\n") == sent && Friends.ReadRequest(shell.Copied + shell.Copied).Code == "" && Friends.ReadRequest(shell.Copied.Replace("[OSF", "[OS")).Code == "", "it is read with what Steam puts around it; two at once, or half of one, are not");
        Tell(11, "add", "Cousin\n0\n" + new string('A', 16)); Thread.Sleep(300);
        Check(Now().Friends.Single(f => f.Name == "Cousin").Code == "", "a number that was made up opens nothing");
        shell.Got.Clear(); Tell(11, "add", "Anything\n0\n" + sent.Number);
        Check(Until(() => Now().Friends.Single(f => f.Name == "Cousin").Code == Code(11)) && shell.Got.Contains("added Cousin") && Now().Recent.All(r => r.Code != Code(11)), "they approved: they are a friend here at once, by the name in the list, and nothing is asked: " + string.Join(", ", shell.Got));
        Tell(12, "add", "Thief\n0\n" + sent.Number); Thread.Sleep(300); Check(Now().Friends.Single(f => f.Name == "Cousin").Code == Code(11), "the number counts once");

        shell.Got.Clear(); lock (said) said.Clear(); Peer(13);
        Copy(Friends.Request("Whatever", Code(13), Account + 2002, "0123456789ABCDEF", ""));
        FriendRow Wants() => Now().Recent.FirstOrDefault(r => r.Code == Code(13) && r.Ask.Length > 0);
        Check(shell.Got.Contains("asks " + Code(13)) && Wants()?.Name == "Pal" && Now().Friends.All(f => f.Name != "Pal"), "their request was copied: it is asked, by the name on Steam, and nobody is added before the yes: " + string.Join(", ", shell.Got));
        Press(new() { Op = "befriend", Name = "Pal", Code = Code(13), Id = Wants()?.Ask ?? "" }); home.Get(() => { e3.Tick(); return 0; });
        Check(Now().Friends.Single(f => f.Name == "Pal") is { SteamId: Account + 2002 } pal && pal.Code == Code(13) && Until(() => Sent(13, "add").Any(t => t == "Me On Steam\n" + (Account + 1000) + "\n0123456789ABCDEF")), "APPROVE: they are a friend here, and their PC is told with the number: " + string.Join("|", Sent(13, "add")));
        shell.Got.Clear(); Copy(Friends.Request("Whatever", Code(13), Account + 2002, "0123456789ABCDEF", "")); Copy(shell.Copied); Check(shell.Got.Count == 0, "copied again, or the player's own: nothing is asked");
        Copy(Friends.Request("Stranger", Code(14), 0, "0123456789ABCDEF", "")); Press(new() { Op = "refuse", Name = "Stranger", Code = Code(14), Id = Now().Recent.First(r => r.Code == Code(14)).Ask });
        Check(Now().Friends.All(f => f.Code != Code(14)) && Now().Recent.All(r => r.Code != Code(14)) && Sent(14, "add").Length == 0, "NO: nobody is added and nothing goes out");
        Check(home.Broke == "", "nothing broke " + home.Broke); home.Get(() => { e3.Dispose(); return 0; }); stun.Dispose(); Environment.SetEnvironmentVariable("SSBU_ONLINE_STUN", null); Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_STEAM", "off");
        foreach (var u in peers.Values) u.Dispose();
        Directory.Delete(box, true);
        Console.WriteLine(_bad == 0 ? "news: all passed" : "news: " + _bad + " FAILED");
        return _bad == 0 ? 0 : 1;
    }
}
