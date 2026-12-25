// Tests ... reports: what a report says and never says, and its way from one made-up player's PC to another's. Both are the real
// engine with a folder of its own; what the one sends is carried to the other as it came off the wire. No router, no Steam, no window.
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenSmash.FriendsCore;

static class ReportTests
{
    internal sealed class Home : SynchronizationContext
    {
        readonly BlockingCollection<Action> _todo = new();
        public Home() { var t = new Thread(() => { SetSynchronizationContext(this); foreach (var a in _todo.GetConsumingEnumerable()) try { a(); } catch (Exception e) { Broke = e.ToString(); } }) { IsBackground = true }; t.Start(); }
        public string Broke = "";
        public override void Post(SendOrPostCallback d, object s) => _todo.Add(() => d(s));
        public T Get<T>(Func<T> what) { var t = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously); Post(_ => { try { t.SetResult(what()); } catch (Exception e) { t.SetException(e); } }, null); return t.Task.Result; }
        public void Do(Func<Task> what) { var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); Post(async _ => { try { await what(); t.SetResult(); } catch (Exception e) { t.SetException(e); } }, null); t.Task.Wait(); }
    }

    internal sealed class Shell : IFriendsShell
    {
        public readonly List<string> Asked = new(); public string Copied = "";
        public void AsksReport(string friend, string code) => Asked.Add(friend); public void EndReport(string friend) => Asked.Add("-" + friend);
        public (string, bool, bool) Health() => ("none", true, true); public void OpenVoice() { }
        public void CopyPrivate(string text) => Copied = text; public readonly List<string> Bugs = new(); public void BugCame(string from, string folder) => Bugs.Add(from + "|" + folder);
        public void OpenChat(string f) { } public void Asks(string a, string b, string c, string d, string e, string f, string g) { } public void Renamed(string a, string b) { } public void EndAsk(string s) { } public void CloseChat(string f) { }
        public void Changed() { } public string ReadClipboard() => ""; public void Open(string url) { } public void Notify(Invite i) { } public readonly List<string> Came = new(); public void CameOnline(string f) => Came.Add(f); public void EndNotice(string id) { } public void Listen(bool c) { } public void GameStarted(int p) { }
        public void Offer(string v, string h, string n, bool a) { } public bool InUse() => false; public bool Away() => false;
        public void Said(string f, ChatLine l) { } public void ChatChanged() { } public void CallChanged(string f, CallState s) { } public Action<byte[]> OpenSound(Action<byte[]> send) => null; public void CloseSound() { }
    }

    internal sealed class Front : IFriendsFront
    {
        public string Text = "";
        public Task<(bool, bool)> Ask(FriendsAsk ask) { Text = ask.Text; return Task.FromResult((true, false)); }
        public bool CanPublic => false; public Task<int> StartPublic() => Task.FromResult(0);
    }

    static int _bad;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) _bad++; }
    static bool Until(Func<bool> what, double seconds = 6) { for (int i = 0; i < seconds * 20; i++) { if (what()) return true; Thread.Sleep(50); } return what(); }

    public static int Run()
    {
        // ---- what is taken out
        string[] names = { "Zed Player", "Ann", "MYPC", "someuser" };
        string Clean(string s) => Reports.Clean(s, names);
        string secret = new Friends().LobbyKey(false), code = Friends.RoomCode(IPAddress.Parse("203.0.113.7"), 39420);
        foreach (var (line, never) in new[] { ("no answer from 203.0.113.7:39420 today", "203.0"), ("no answer from [2001:db8::17:2a] today", "db8"), ("room " + secret + " is full", secret[3..]), ("code " + code + " is wrong", code), ("code " + code.ToLowerInvariant() + " is wrong", code.ToLowerInvariant()),
            ("zed player left, then ANN", "zed"), ("zed player left, then ANN", "ANN"), (@"C:\Users\Some One\AppData\x.txt is missing", "Some"), ("c:/users/someone/x is missing", "someone"), ("wrote to somebody@example.org", "example"),
            ("see https://example.org/a?key=1", "example"), ("token=abc123 was refused", "abc123"), ("ticket: 99aa was refused", "99aa"), ("eyJhbGciOiJIUzI1NiJ9eyJzdWIiOiIx was refused", "eyJ"), ("account 76561198000000001 is offline", "7656"), ("on MYPC\\someuser", "someuser") })
            Check(!Clean(line).Contains(never), "not in a report: " + line.Replace(secret, "p-...") + "  ->  " + Clean(line));
        Check(Clean("Annual at 12:30:45: error CS0103 in Engine.cs(12,5)") == "Annual at 12:30:45: error CS0103 in Engine.cs(12,5)", "what helps stays: words that only contain a name, times, error numbers");
        var game = Reports.Game(new[] { "[net] the relay refused: sign in to OpenSmash (the launcher) to play online", "[net] the relay refused: sign in to OpenSmash (the launcher) to play online", "[net] a chat of Zed Player: hello there", "[net] ldn: cannot join (203.0.113.7 did not answer Ann)",
            "[rb] net mode: DESYNC with player 1 at logic frame 200 (ours 1, theirs 2)", "[rb] net mode: DESYNC with player 1 at logic frame 900 (ours 3, theirs 2)", "*** last chance (main): exception 0xc0000005 (access violation) at ssbu.exe +0x12", "[status] renderer: 8 draws drawn, 0 skipped", "" }, names);
        Check(game.SequenceEqual(new[] { "Smash's online menu: refused: sign in to OpenSmash (the launcher) to play online (2 times)", "Joining a lobby failed: (address) did not answer (name)", "The two games ran apart during a match (desync) (2 times)", "The game crashed: exception 0xc0000005 (access violation)" }), "the game's log: only its known problems, each once: " + string.Join(" / ", game));
        Check(Reports.Setup(new[] { "2026-12-22T09:00:00 FAILED: error CS1002", "2026-12-22T09:10:00 companion installed", "2026-12-22T09:10:00 tab installed on 0.6.3" }, names) == "" && Reports.Setup(new[] { "2026-12-22T09:10:00 companion installed", @"2026-12-22T09:00:00 FAILED: C:\Users\someuser\x" }, names) == "FAILED: (folder)", "the setup's last word counts");
        foreach (var (line, left) in new[] { (@"Could not find file 'D:\Mark's own\Private Things\x.txt'.", "Could not find file '(folder)"), (@"at C:\Program Files (x86)\My Name\a.cs(12,3): error CS1002: ; expected", "at (folder): error CS1002: ; expected"),
            ("\"E:/Some One/b\" is gone", "\"(folder)\" is gone"), (@"from \\server\share\a b to F:\c d\e", "from (folder)"), (@"C:\Cases (12,3)\Private\O' Some\f.txt: denied", "(folder): denied"), ("ratio 3:4, 10:20:30", "ratio 3:4, 10:20:30") })
            Check(Reports.Clean(line, names) == left, "a whole path goes, wherever it is: " + Reports.Clean(line, names));
        var junk = new Random(1); string noise = string.Concat(Enumerable.Range(0, 20000).Select(_ => (char)junk.Next(0x4e00, 0x9000)));
        Check(Reports.Pack(noise).Length <= Reports.Part * Reports.PartsMax && Reports.Unpack(Reports.Pack("! a\nb ü")) == "! a\nb ü" && Reports.Unpack(new byte[] { 1, 2, 3 }) == null && Reports.Unpack(Bomb()) == null, "any report fits; what is broken, or far too long when unpacked, is refused");

        // ---- from one PC to another
        foreach (var (k, v) in new[] { ("ROUTER", "off"), ("STEAM", "off"), ("REPORTS", "0") }) Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_" + k, v);
        string box = Path.Combine(Path.GetTempPath(), "friends reports " + Guid.NewGuid().ToString("N")[..6]);
        int port = 45000 + Random.Shared.Next(1000);
        string him = Friends.RoomCode(IPAddress.Parse("127.0.0.2"), 39420), her = Friends.RoomCode(IPAddress.Parse("127.0.0.3"), 39420);
        void Put(string file, string text) { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, text); }
        string player = Path.Combine(box, "player"), maker = Path.Combine(box, "maker");
        foreach (string p in new[] { player, maker }) { Put(Path.Combine(p, "game", "version.txt"), "0.6.3"); Put(Path.Combine(p, "game", "config", "version.ini"), "1"); }
        Put(Path.Combine(player, "game", "config", "online_name.txt"), "Playername"); Put(Path.Combine(player, "game", "build", "cache", "online_pass.txt"), "TOPSECRETTICKET");
        Put(Path.Combine(player, "game", "build", "play.log"), "[net] the relay refused: sign in to OpenSmash (the launcher) to play online\n[net] room " + secret + " at 203.0.113.7\n[net] chat Maker One: hello\n");
        void List(string dir, string name, string address, string more) => Put(Path.Combine(dir, "data", "friends.json"), "{\"Version\":2,\"Ports\":false,\"List\":[{\"Name\":\"" + name + "\",\"Code\":\"" + address + "\"}]" + more + "}");
        List(player, "Maker One", him, ",\"History\":[{\"Name\":\"Third Person\"}]"); List(maker, "Player Two", her, "");

        var peer = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"), port));   // (stands for the maker's PC beside the player's, then for the player's beside the maker's)
        var said = new List<(string Kind, string Id, string Text, string Raw)>(); var answers = new Dictionary<string, string>(); bool over = false, silent = false;
        void Listen(UdpClient u) => Task.Run(async () => { while (!over) try { var r = await u.ReceiveAsync(); string raw = Encoding.UTF8.GetString(r.Buffer); var t = raw.Split(' '); if (t[0] != "OSF3" || t.Length < 4) continue;
            if (t[1] == "got") { lock (said) answers[t[2]] = t[3]; continue; }
            lock (said) said.Add((t[1], t[2], Encoding.UTF8.GetString(Convert.FromBase64String(t[3])), raw)); if (!silent && t[1] == "rep") u.Send(Encoding.UTF8.GetBytes("OSF3 got " + t[2] + " ok"), r.RemoteEndPoint); } catch (Exception e) when (e is SocketException) { } catch (ObjectDisposedException) { return; } });
        Listen(peer);
        var me = new IPEndPoint(IPAddress.Loopback, port); int ids = 0;
        void Raw(UdpClient u, string s) => u.Send(Encoding.UTF8.GetBytes(s), me);
        string Tell(UdpClient u, string kind, string text) { string id = (0xB000 + ++ids).ToString("X16"); Raw(u, "OSF1 ping idle"); Raw(u, "OSF3 " + kind + " " + id + " " + Convert.ToBase64String(Encoding.UTF8.GetBytes(text))); Until(() => { lock (said) return answers.ContainsKey(id); }, 1.5); lock (said) return answers.GetValueOrDefault(id, ""); }
        string[] Heard(string kind) { lock (said) return said.Where(s => s.Kind == kind).Select(s => s.Text).Distinct().ToArray(); }

        Arrivals.Away = TimeSpan.Zero;
        var home = new Home(); var shell = new Shell(); var front = new Front();
        var a = home.Get(() => new Engine(Path.Combine(player, "game"), Path.Combine(player, "data"), shell, port) { Net = new NetCheck { Result = "ok" } });
        home.Get(() => { a.Tick(); return 0; });
        Check(Tell(peer, "ask", "-") == "wait" && shell.Asked.SequenceEqual(new[] { "Maker One" }) && Heard("rep").Length == 0 && home.Get(() => a.View().ReportAsk) == "Maker One", "the player is asked first, and nothing goes out before their yes");
        Check(Tell(peer, "ask", "-") == "wait" && shell.Asked.Count == 1, "asked once only");
        home.Get(() => { a.Tick(); a.Tick(); return 0; });
        Check(shell.Came.SequenceEqual(new[] { "Maker One" }), "a friend who comes online is announced, once");
        home.Do(() => a.Do(new FriendsCommand { Op = "reports", Name = "Maker One" }, front));
        Check(Tell(peer, "ask", "-") == "no" && Heard("rep").Length == 0 && home.Get(() => a.View()) is { ReportAsk: "" } no && no.Friends[0].Sends == "no", "after a no nothing goes out");
        home.Do(() => a.Do(new FriendsCommand { Op = "reports", Name = "Maker One", Code = her, Yes = true }, front));
        Check(home.Get(() => a.Data.List[0].Sends) == "no", "a yes that was meant for another address counts for nobody");
        home.Do(() => a.Do(new FriendsCommand { Op = "reports", Name = "Maker One", Code = a.Data.List[0].Code, Yes = true }, front));
        Check(Tell(peer, "ask", "-") == "yes" && Until(() => Heard("rep").Length > 0) && Until(() => Whole(Heard("rep")).Length > 0), "after a yes the report comes by itself");
        string text = Whole(Heard("rep"));
        Console.WriteLine("     | " + text.Replace("\n", "\n     | "));
        Check(text.StartsWith("! Windows' privacy settings keep Friends from the microphone\n! Smash's online menu: refused: sign in") && text.Contains("Signed in for Smash's online menu: yes") && text.Contains("Microphone: none") && text.Contains("OpenSmash 0.6.3"), "it says what is wrong first, then how things stand");
        Check(new[] { "TOPSECRET", "Playername", "Maker One", "Third Person", "203.0.113", secret, him, her, "hello", Environment.UserName, Environment.MachineName, "127.0.0" }.All(x => !text.Contains(x, StringComparison.OrdinalIgnoreCase)), "no name, address, code, message or account file is in it");
        string hash = Reports.Hash(text); int before = Heard("rep").Length;
        Check(Tell(peer, "ask", hash) == "yes" && !Until(() => Heard("rep").Length > before, 1), "nothing new: nothing is sent");
        var crash = typeof(Engine).GetMethod("IsCrash", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        bool Crash(uint code) => (bool)crash.Invoke(null, new object[] { code })!;
        Check(Crash(0xC0000005) && Crash(0xC0000409) && !Crash(0xFFFFFFFF) && !Crash(0xC000013A) && !Crash(0) && !Crash(1), "a game that was closed, also by force, is no crash; Windows' error codes are");
        home.Get(() => { a.Fault("The game crashed (0xC0000005)"); return 0; });
        lock (said) said.Clear();
        Check(Tell(peer, "ask", hash) == "yes" && Until(() => Whole(Heard("rep")).Contains("! The game crashed (0xC0000005), ")), "something new: it is sent");
        string[] parts = Heard("rep");
        home.Do(() => a.Do(new FriendsCommand { Op = "reportcopy" }, front));
        Check(shell.Copied.EndsWith(Whole(parts)) && shell.Copied.StartsWith("OpenSmash Friends report, "), "COPY REPORT gives the player the very same text");
        home.Do(() => a.Do(new FriendsCommand { Op = "save", Old = "Maker One", Name = "Maker One", Code = her }, front));
        Check(home.Get(() => a.Data.List[0].Sends) == "", "another address typed for them: the yes was not for whoever is there");
        home.Get(() => { a.Dispose(); return 0; }); over = true; peer.Dispose(); over = false;

        // ---- the one who collects
        using var two = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.3"), port)); using var stranger = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.9"), port));
        lock (said) said.Clear(); Listen(two);
        var b = home.Get(() => new Engine(Path.Combine(maker, "game"), Path.Combine(maker, "data"), shell, port) { Net = new NetCheck { Result = "ok" } });
        void Ticks() { Raw(two, "OSF1 ping idle"); Thread.Sleep(80); home.Get(() => { b.Tick(); return 0; }); }
        home.Get(() => { b.Tick(); return 0; }); Ticks();
        Check(!Until(() => { Ticks(); return Heard("ask").Length > 0; }, 1) && Tell(two, "rep", parts[0]) == "no" && home.Get(() => b.View().Friends[0].Report) == "", "who does not collect asks nobody, and takes nothing");
        home.Do(() => b.Do(new FriendsCommand { Op = "collect" }, front));
        Check(Until(() => { Ticks(); return Heard("ask").Contains("-"); }), "who collects asks by itself");
        string asks; lock (said) asks = said.Last(s => s.Kind == "ask").Id; Raw(two, "OSF3 got " + asks + " wait");
        Check(Until(() => home.Get(() => b.View().Friends[0].Report) == "ASKED FOR REPORTS"), "it shows that the friend was asked");
        Raw(stranger, "OSF3 rep 00000000000000F1 " + Convert.ToBase64String(Encoding.UTF8.GetBytes(parts[0])));
        foreach (string p in parts.Reverse()) Check(Tell(two, "rep", p) == "ok", "a part is taken");
        var row = home.Get(() => b.View().Friends[0]); int problems = Reports.Problems(Whole(parts));
        Check(row.Report == problems + " PROBLEMS" && row.ReportBad && row.ReportOpens && problems == 3, "the row says how many problems there are: " + row.Report);
        home.Do(() => b.Do(new FriendsCommand { Op = "report", Name = "Player Two" }, front));
        Check(front.Text.StartsWith("Player Two: 3 problems, ") && front.Text.Contains("\u26a0 Smash's online menu") && front.Text.Contains("\u26a0 The game crashed"), "a click shows it");
        lock (said) said.Clear();
        Check(Until(() => { Ticks(); return Heard("ask").Contains(Reports.Hash(Whole(parts))); }), "the next question names the report that is here");
        foreach (string bad in new[] { "x", "00000000.0.0.AAAA", "00000000.5.2.AAAA", "00000000.0.99.AAAA", "00000000.0.1.!!!!" }) Tell(two, "rep", bad);
        Tell(two, "rep", "00000000.0.1.AAAA"); Tell(two, "rep", "00000000.0.1." + Convert.ToBase64String(Bomb()[..500]));
        Check(home.Get(() => b.View().Friends[0].Report) == "3 PROBLEMS" && home.Broke == "", "broken ones change nothing");
        Check(Directory.GetFiles(Path.Combine(maker, "data", "reports")).Length == 1, "one file for a friend");
        home.Do(() => b.Do(new FriendsCommand { Op = "collect" }, front));
        Check(home.Get(() => b.View().Friends[0].Report) == "" && Directory.GetFiles(Path.Combine(maker, "data", "reports")).Length == 0, "switched off: the reports are gone");
        over = true; home.Get(() => { b.Dispose(); return 0; });
        Directory.Delete(box, true);
        Console.WriteLine(_bad == 0 ? "reports: all passed" : "reports: " + _bad + " FAILED");
        return _bad == 0 ? 0 : 1;
    }

    static byte[] Bomb() { using var to = new MemoryStream(); using (var z = new System.IO.Compression.DeflateStream(to, System.IO.Compression.CompressionLevel.Optimal, true)) z.Write(new byte[3_000_000]); return to.ToArray(); }

    static string Whole(string[] parts)
    {
        foreach (var g in parts.Select(p => p.Split('.', 4)).GroupBy(p => p[0]).Reverse())
        {
            var all = g.GroupBy(p => int.Parse(p[1])).OrderBy(p => p.Key).Select(p => Convert.FromBase64String(p.First()[3])).ToList();
            if (all.Count == int.Parse(g.First()[2])) return Reports.Unpack(all.SelectMany(x => x).ToArray()) ?? "";
        }
        return "";
    }
}
