// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpenSmash.FriendsCore;

static class TennisTests
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string link, string target, IntPtr security);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle file, uint op, byte[] data, int length,
        IntPtr output, int size, out int written, IntPtr overlapped);

    // A junction needs no symbolic-link privilege and no shell process.
    static void Junction(string link, string target)
    {
        Directory.CreateDirectory(link);
        using var handle = CreateFileW(link, 0x40000000, FileShare.None, IntPtr.Zero, FileMode.Open, 0x02200000, IntPtr.Zero);
        byte[] substitute = System.Text.Encoding.Unicode.GetBytes(@"\??\" + target);
        byte[] display = System.Text.Encoding.Unicode.GetBytes(target);
        using var stream = new MemoryStream();
        using var buffer = new BinaryWriter(stream);
        buffer.Write(0xA0000003u); // IO_REPARSE_TAG_MOUNT_POINT
        buffer.Write((ushort)(12 + substitute.Length + display.Length));
        buffer.Write((ushort)0);
        buffer.Write((ushort)0);
        buffer.Write((ushort)substitute.Length);
        buffer.Write((ushort)(substitute.Length + 2));
        buffer.Write((ushort)display.Length);
        buffer.Write(substitute);
        buffer.Write((ushort)0);
        buffer.Write(display);
        buffer.Write((ushort)0);
        if (!DeviceIoControl(handle, 0x900A4, stream.ToArray(), (int)stream.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    // Observe the launch request without starting any process or opening a card.
    public class Shell : DispatchProxy
    {
        public readonly List<string> Notices = new(), Starts = new();
        public readonly List<string> Ended = new();
        public Action<bool> Respond;
        protected override object Invoke(MethodInfo method, object[] args)
        {
            if (method.Name == "KartNotice") return true;
            if (method.Name == "EndNotice") Ended.Add((string)args[0]);
            if (method.Name == "TennisNotice")
            {
                Notices.Add((string)args[1]);
                Respond = (Action<bool>)args[3];
                return true;
            }
            if (method.Name == "StartTennis")
            {
                Starts.Add((string)args[0]);
                return Process.GetCurrentProcess(); // a live handle, never a new process
            }
            if (method.ReturnType == typeof(void)) return null;
            if (method.ReturnType == typeof(string)) return "";
            return method.ReturnType.IsValueType ? Activator.CreateInstance(method.ReturnType) : null;
        }
    }

    // Each receiver has one UDP reader. Run its posted handlers in order, and
    // wait for the receiver's acknowledgement before inspecting its state.
    sealed class Inbox : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object state) => callback(state);
    }

    public static async Task<int> Run()
    {
        int count = 0, failed = 0;
        void Check(bool ok, string label)
        {
            count++;
            if (!ok) { failed++; Console.WriteLine("FAIL " + label); }
        }
        var root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "friends-tennis-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            await TennisGuards.Run(Check, root);
            const string id = "0123456789ABCDEF", other = "AAAAAAAAAAAAAAAA";
            long now = 10000;
            string dir = Path.Combine(root, "tennis"), exe = Path.Combine(root, "mtf-recomp.exe");
            string FileOf(string key) => Path.Combine(dir, key + ".txt");
            var t = new Tennis(dir, () => now);
            Check(!t.Poll() && !Directory.Exists(dir), "no mod creates nothing");
            Directory.CreateDirectory(dir);
            void Game(string body) { File.WriteAllText(FileOf("game"), body); t.Poll(); }
            void Ask(long at, string nonce = id) => File.WriteAllText(FileOf("ask"), $"TENNIS1\ntime={at}\nn={nonce}\nto={id}\n");
            foreach (string bad in new[] { "KART1\ntime=10000\nroom=1", "TENNIS1\ntime=10001\nroom=1",
                "TENNIS1\ntime=9989\nroom=1", "TENNIS1\ntime=10000\nroom=yes", "TENNIS1\ntime=10000\nroom=1\n" + new string('a',16384) })
            { Game(bad); Check(!t.Running, "wrong header, time, room or size"); }
            Game($"TENNIS1\ntime=9990\nname=Tes|\tt\nserver=play.test\ngame=1.1.1\nroom=1\navailable=1\nexe={exe}\nunknown=1\n");
            Check(t.Current == new Tennis.Game("Test","play.test","1.1.1",true,exe,true), "heartbeat at ten seconds");
            Ask(now - 31); Check(t.Take() == null && !File.Exists(FileOf("ask")), "consume stale request");
            Ask(now - 30); Check(t.Take() == new Tennis.Request(id,id) && !File.Exists(FileOf("ask")), "consume once");
            Ask(now,id.ToLowerInvariant()); Check(t.Take() == null, "nonce replay");
            Ask(now,"x"); Check(t.Take() == null, "invalid nonce");
            Check(!Tennis.Executable("mtf-recomp.exe") && !Tennis.Executable(Path.Combine(root,"mkw.exe")) &&
                !Tennis.Executable(@"\\host\path\mtf-recomp.exe") && !Tennis.Executable(@"C:\..\mtf-recomp.exe") &&
                !Tennis.Executable(exe + " --play") && Tennis.Executable(exe), "local Tennis executable only");
            foreach (string flag in new[] { "", "available=0\n", "available=yes\n" })
            {
                Game($"TENNIS1\ntime={now}\nroom=1\n{flag}");
                Ask(now,other);
                Check(t.Current is { Room:true, Available:false } && t.Take() == null && !File.Exists(FileOf("ask")),
                    "private membership alone never permits an invite");
            }
            Game($"TENNIS1\ntime={now}\nroom=1\navailable=1\n");
            Ask(now,other);
            File.WriteAllText(FileOf("game"), $"TENNIS1\ntime={now}\nroom=1\navailable=0\n");
            Check(t.Take() == null, "availability lost between poll and consumption");
            Game($"TENNIS1\ntime=9990\nname=Test\nserver=play.test\ngame=1.1.1\nroom=1\navailable=1\nexe={exe}\n");
            File.Copy(typeof(TennisTests).Assembly.Location, exe);
            using (var fake = File.OpenWrite(exe)) fake.SetLength(22004224); // match the supported length, wrong bytes
            // tests.ps1 uses t37/tests and native/build. A separate output
            // directory can point at the same read-only fixture explicitly.
            var dev = new DirectoryInfo(AppContext.BaseDirectory);
            while (dev != null && dev.Name != "Friends_Tennis_Dev") dev = dev.Parent;
            string installed = Environment.GetEnvironmentVariable("TENNIS_TEST_IMAGE");
            if (string.IsNullOrEmpty(installed) && dev?.Parent != null)
            {
                string reference = Path.Combine(dev.Parent.FullName, "PC Recompilations", "MarioTennisFever_InfinityMP",
                    "setup", "MTF-Recomp-v1.1.0-Windows-x64", "mtf-recomp.exe");
                if (File.Exists(reference)) installed = reference;
            }
            if (!string.IsNullOrEmpty(installed))
            {
                using var verified = Tennis.VerifiedImage(installed);
                Check(verified != null && !Tennis.RunningImage(t.Current with { Pid = Environment.ProcessId, Exe = installed }),
                    "supported image verified read-only, unrelated live PID rejected");
                string runtime = Path.GetDirectoryName(installed);
                string game = Path.Combine(runtime, "mtf-game.dll"), config = Path.Combine(runtime, "mtf.ini");
                string build = Environment.GetEnvironmentVariable("MTFMP_BUILD_DIR") ?? Path.Combine(dev?.FullName ??
                    throw new InvalidOperationException("Set MTFMP_BUILD_DIR to the staged plugin build."), "mtfmp", "native", "build");
                string mod = Path.Combine(build, "mods", "mtfmp");
                var inspect = typeof(TennisInstall).GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic);
                TennisInstall Inspect(string dll, string ini, string folder) =>
                    (TennisInstall)inspect.Invoke(null, new object[] { installed, dll, ini, folder });
                using var approved = Inspect(game, config, mod);
                Check(approved != null, "installed runtime and game DLL with exact staged Friends plugin and updater");
                using (var stock = TennisInstall.Open(installed))
                    Check(stock == null, "the installed stock plugin cannot qualify as the staged Friends build");
                var start = approved?.StartInfo();
                Check(start != null && !start.UseShellExecute && start.FileName == installed && start.WorkingDirectory == runtime &&
                    start.Arguments == "" && start.Environment["MTF_MODS"] == "mtfmp" &&
                    start.Environment["MTF_MODS_DIR"] == Path.Combine(runtime,"mods") && !start.Environment.ContainsKey("MTF_CONFIG")
                    && !start.Environment.ContainsKey("MTF_INSTANCE"), "no inherited config or plugin redirection");
                string untrusted = Directory.CreateDirectory(Path.Combine(root, "untrusted")).FullName;
                // Keep the runtime substitutions outside the mod directory. A
                // leftover game DLL beside the updater must invalidate it too.
                string badDll = Path.Combine(root, "mtf-game.dll"), badIni = Path.Combine(root, "mtf.ini");
                File.WriteAllText(badDll, "substitute");
                using (var changedGame = Inspect(badDll, config, mod))
                    Check(changedGame == null, "genuine executable cannot load an untrusted game DLL");
                foreach (string settings in new[] { "MODS = mtfmp,extra", "MTF_MODS=extra\rMODS=mtfmp",
                    "MODS=mtfmp\nmods_dir=elsewhere", "MODS=mtfmp\nMTF_MODS_DIR=elsewhere", "MODS=mtfmp\0\nMODS=extra" })
                {
                    File.WriteAllText(badIni, settings);
                    using var changedConfig = Inspect(game, badIni, mod);
                    Check(changedConfig == null, "genuine runtime rejects redirected or ambiguous plugin settings");
                }
                string plugins = Directory.CreateDirectory(Path.Combine(untrusted, "plugin")).FullName;
                string dll = Path.Combine(plugins,"mtfmp.dll");
                File.Copy(Path.Combine(mod,"mtfmp-updater.exe"), Path.Combine(untrusted,"mtfmp-updater.exe"));
                File.WriteAllText(dll, "substitute");
                using (var replaced = Inspect(game, config, untrusted))
                    Check(replaced == null, "untrusted plugin under the right name");
                File.Copy(Path.Combine(mod,"plugin","mtfmp.dll"), dll, true);
                var layout = typeof(TennisInstall).GetMethod("SafeLayout", BindingFlags.Instance | BindingFlags.NonPublic);
                bool Safe(TennisInstall copy) => copy != null && (bool)layout.Invoke(copy, null);
                var control = Inspect(game, config, untrusted);
                using (control)
                {
                    Check(control != null, "same plugin folder with the approved DLL");
                    bool locked = false;
                    try { using var write = File.Open(dll, FileMode.Open, FileAccess.Write, FileShare.ReadWrite); }
                    catch (IOException) { locked = true; }
                    Check(locked && Safe(control), "verified DLL is pinned and the startup layout is valid");
                    string adjacent = Path.Combine(untrusted, "side.DLL");
                    File.WriteAllText(adjacent, "extra");
                    Check(!Safe(control), "unexpected DLL beside the mod updater fails the last startup check");
                    File.Delete(adjacent);
                    Check(Safe(control), "startup check accepts the original layout again");
                    File.WriteAllText(Path.Combine(plugins,"side.DLL"), "extra");
                    Check(!Safe(control), "new DLL after verification fails the last startup check");
                }
                using (var extra = Inspect(game, config, untrusted))
                    Check(extra == null, "additional DLL in an enabled plugin folder");
                File.Delete(Path.Combine(plugins,"side.DLL"));
                Check(!Safe(control), "a disposed verification cannot be reused");
                Console.WriteLine("Checked the installed 1.1.0 runtime read-only against the staged Friends build.");
            }
            else Console.WriteLine("SKIP installed runtime checks (set TENNIS_TEST_IMAGE and MTFMP_BUILD_DIR).");
            using (var image = Tennis.VerifiedImage(exe))
                Check(image == null && !Tennis.RunningImage(t.Current with { Pid = Environment.ProcessId }),
                    "unrelated executable with correct filename fails process and launch verification");
            var f = new Friend { Name = "S|\tam", Code = "private", TennisId = id, TennisTag = "play.test|Sam" };
            Check(t.Update(f.Code,new(true,true,"Sam")) && !t.Update(f.Code,new(true,true,"Sam")), "one room edge");
            t.Publish(new[] { (f,true) });
            Check(File.ReadAllText(FileOf("friends")) == $"TENNIS1\ntime=10000\nfriend={id}|1|1|1|Sam|Sam\ntag={id}|play.test|Sam\n", "opaque list, no address");
            for (int i = 0; i < 10; i++)
            {
                t.Said(i.ToString("X16"),"sent");
                t.Invited(f,now + 900,"Sam","play.test","1.1.1");
                t.Opened(f,"Sam");
            }
            var lines = File.ReadAllLines(FileOf("told"));
            Check(lines.Length == 25 && lines[1] == "said=0000000000000002|sent" &&
                lines[9] == $"invite={id}|10900|Sam|play.test|1.1.1|Sam" && lines[^1] == $"opened={id}|10000|Sam|Sam", "last eight of each");
            Check(!Directory.EnumerateFiles(dir,"*.tmp").Any() && !Directory.Exists(Path.Combine(root,"kart")), "atomic and separate");
            string sandbox = Directory.CreateDirectory(Path.Combine(root, "links")).FullName;
            string linked = Directory.CreateDirectory(Path.Combine(sandbox, "tennis")).FullName;
            string sentinel = Path.Combine(sandbox, "sentinel");
            File.WriteAllText(sentinel, "unchanged");
            foreach (var leaf in new[] { "friends.txt.tmp", "told.txt.tmp", "friends.txt", "told.txt" })
                Check(CreateHardLinkW(Path.Combine(linked, leaf), sentinel, IntPtr.Zero), "plant hard link " + leaf);
            File.Copy(FileOf("game"), Path.Combine(linked,"game.txt"));
            var safe = new Tennis(linked, () => now);
            safe.Poll();
            safe.Publish(new[] { (f,true) });
            Check(File.ReadAllText(sentinel) == "unchanged" &&
                File.ReadAllText(Path.Combine(linked,"friends.txt")).Contains("friend=" + id) &&
                File.ReadAllText(Path.Combine(linked,"told.txt")) == "TENNIS1\n" &&
                Directory.GetFiles(linked, "*.tmp").Length == 2, "replace hard-linked destinations without touching old temporary links");
            string away = Path.Combine(sandbox, "away");
            Directory.Move(linked, away);
            File.WriteAllText(Path.Combine(away,"ask.txt"), $"TENNIS1\ntime={now}\nn={id}\nto={id}\n");
            Junction(linked, away);
            try
            {
                safe.Said(id,"sent");
                safe.Publish(Array.Empty<(Friend,bool)>());
                Check(safe.Take() == null && safe.ReadGame() == null && File.Exists(Path.Combine(away,"ask.txt")) &&
                    File.ReadAllText(Path.Combine(away,"friends.txt")).Contains("friend=" + id) &&
                    File.ReadAllText(Path.Combine(away,"told.txt")) == "TENNIS1\n" && File.ReadAllText(sentinel) == "unchanged",
                    "a junction substituted after polling cannot redirect reads, consumption or either writer");
            }
            finally { Directory.Delete(linked); }
            now += 4;
            t.Publish(new[] { (f,true) });
            Check(File.ReadAllLines(FileOf("friends"))[1] == "time=10004", "four second refresh");
            t.Publish(Enumerable.Range(0,500).Select(i => (new Friend { TennisId = i.ToString("X16"), Code = "never", Name = new string('x',80) }, true)));
            Check(new FileInfo(FileOf("friends")).Length <= 16384 && !File.ReadAllText(FileOf("told")).Contains("invite="), "size cap, removed invite cleared");
            var crowd = Enumerable.Range(1, 65).Select(i => (new Friend { TennisId = i.ToString("X16"), Code = "c" + i, Name = "Player" + i }, true)).ToArray();
            t.Publish(crowd);
            Check(File.ReadAllLines(FileOf("friends")).Last().EndsWith("|Player65"), "inviter originally outside the native 64");
            t.Invited(crowd[^1].Item1, now + 600, "Tag", "play.test", "1.1.1");
            t.Publish(crowd);
            string wire = string.Concat(Enumerable.Range(1,64).Prepend(65).Select(i => $"friend={i:X16}|1|0|0||Player{i}\n"));
            Check(File.ReadAllText(FileOf("friends")) == $"TENNIS1\ntime={now}\n" + wire &&
                File.ReadAllLines(FileOf("told")).Contains($"invite=0000000000000041|{now+600}|Tag|play.test|1.1.1|Player65"),
                "same promoted inviter and wire rows as the native bridge reader");
            t.Dismiss(crowd[^1].Item1, now + 600);
            t.Publish(crowd);
            Check(File.ReadAllLines(FileOf("friends")).Last().EndsWith("|Player65") && !File.ReadAllText(FileOf("told")).Contains("invite="),
                "dismissal releases the reserved slot");
            var full = Enumerable.Range(1, 500).Select(i => (new Friend { TennisId = i.ToString("X16"),
                Code = "c" + i, Name = i == 500 ? "||" : new string('界',32) }, true)).ToArray();
            t.Publish(full);
            Check(!File.ReadAllText(FileOf("friends")).Contains(full[^1].Item1.TennisId), "last friend initially beyond the byte limit");
            foreach (var (inviter, _) in full.TakeLast(8))
                t.Invited(inviter,now + 600,"Tag","play.test","1.1.1");
            t.Publish(full);
            var top = File.ReadAllLines(FileOf("friends")).Skip(2).Take(8).ToArray();
            Check(new FileInfo(FileOf("friends")).Length <= 16384 &&
                top.Select(row => row.Split('|')[0]).SequenceEqual(full.TakeLast(8).Select(x => "friend=" + x.Item1.TennisId)) &&
                top.Last().EndsWith("||Friend") && File.ReadAllLines(FileOf("told")).Count(row => row.StartsWith("invite=")) == 8,
                "all eight inviters survive both limits, including a nickname stripped by the bridge");
            Check(Updates.RepoOf(new GameEntry { Name = "Mario Tennis Fever" }) == "InfinityMP/mtf-recompiled", "Tennis update discovery fallback agrees with port manifest");
            t.Poll(); Check(!t.Running, "heartbeat expires");
            Game($"TENNIS1\ntime={now}\nroom=0\nserver={IPAddress.Loopback}\nexe=mkw.exe\n");
            Ask(now,other); Check(t.Take() == null && t.Current is { Exe:"", Server:"" }, "outside a private room, no addresses");
            now += 60;
            Check(!t.State(f.Code).Plays && t.Notice("one") && !t.Notice("one"), "state expiry and cooldown");
            Check(Tennis.ParseState("1|1|Tag")?.Room == true && Tennis.ParseState("0|1|") == null &&
                Tennis.ParseState("1|1|Tag\n") == null, "state validation");
            bool Valid(string s) => t.ValidInvite(s,out _,out _);
            Check(Valid($"{now+900}|Tag|play.test|1.1.1") && !Valid($"{now}|Tag|play.test|1.1.1") &&
                !Valid($"{now+1201}|Tag|play.test|1.1.1") && !Valid($"{now+1}|Tag|{IPAddress.Loopback}|1.1.1") &&
                !Valid($"{now+1}|Tag|play.test|bad") && !Valid($"{now+1}|bad name|play.test|1.1.1"), "invite limits");
            Check(t.ValidInvite($"{now+960}|Tag|play.test|1.1.1",out long until,out _) && until == now + 900, "clock skew capped");

            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            bool known = true;
            using var peer = new Presence(0, ip => known && IPAddress.IsLoopback(ip));
            var udp = (System.Net.Sockets.UdpClient)typeof(Presence).GetField("_udp",flags).GetValue(peer);
            var to = new IPEndPoint(IPAddress.Loopback, ((IPEndPoint)udp.Client.LocalEndPoint).Port);
            using var sender = new Presence(0, IPAddress.IsLoopback);
            Check(await sender.TennisAsync(to,"test",()=>true,100) == "old", "legacy peer");
            void Answer(Presence.Word w) => peer.Answer(w,w.Kind switch { "tennischeck" => "tennis1", "tennis" => "shown", _ => "sent" });
            peer.Heard += Answer;
            Check(await sender.TennisAsync(to,"test",()=>true,100) == "shown", "Tennis handshake and receipt");
            known = false;
            Check(await sender.TennisAsync(to,"test",()=>true,100) == "noanswer", "unknown peer");
            known = true;
            Check(await sender.TennisAsync(to,"test",()=>false,100) == "refused", "revoked");

            peer.Heard -= Answer;
            IPEndPoint Endpoint(Presence p) => new(IPAddress.Loopback,
                ((IPEndPoint)((System.Net.Sockets.UdpClient)typeof(Presence).GetField("_udp",flags).GetValue(p)).Client.LocalEndPoint).Port);
            var shell = DispatchProxy.Create<IFriendsShell,Shell>();
            var seen = (Shell)shell;
            Engine Make(string folder, Presence line, int port = 0, IFriendsShell target = null, bool addFriend = true)
            {
                var old = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(new Inbox());
                Engine e;
                try { e = new Engine(folder,folder,target ?? shell,port == 0 ? to.Port : port); }
                finally { SynchronizationContext.SetSynchronizationContext(old); }
                // Attach the real production subscriptions without Tick (router, Steam, updates).
                typeof(Engine).GetMethod("BindPresence",flags).Invoke(e,new object[] { line });
                e.Data.Online = true;
                if (addFriend) e.Data.List.Add(new Friend { Name = "Test", Code = Friends.RoomCode(IPAddress.Loopback,39420) });
                return e;
            }
            async Task<string> Send(Presence dest, string kind, string text, int tries = 2)
                => await peer.TellAsync(Endpoint(dest),kind,text,()=>true,tries,200);
            using var engine = Make(root,sender);
            var remoteShell = DispatchProxy.Create<IFriendsShell,Shell>();
            using var remote = Make(Path.Combine(root,"peer"),peer,Endpoint(sender).Port,remoteShell);
            var friend = engine.Data.List.Single();
            now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string offer = $"{now+899}|Tag|play.test|1.1.1";
            string Heartbeat(int available) => $"TENNIS1\ntime={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}\nroom=1\navailable={available}\npid={Environment.ProcessId}\nexe={exe}\nserver=play.test\nname=Test\ngame=1.1.1\n";
            Game(Heartbeat(1));
            File.Delete(FileOf("told"));
            string savedPath = Path.Combine(root,"selected","mtf-recomp.exe");
            engine.Data.TennisExe = savedPath;
            friend.By = "pending";
            Check(await Send(sender,"tennis",offer,1) == "" && !File.Exists(FileOf("told")) && seen.Notices.Count == 0,"unconfirmed");
            friend.By = "";
            Check(await Send(sender,"tennis",offer) == "sent" && await Send(sender,"tennis",offer) == Presence.Again,
                "production receiver handles an offer and resend");
            Check(File.ReadAllLines(FileOf("told")).Length == 2 && seen.Notices.Count == 0, "one in-game invite, no desktop duplicate");
            Check(await Send(sender,"tennistag","play.test|Tag") == "ok" &&
                await Send(sender,"tennistag","invalid|bad tag",1) == "", "production tag dispatch");
            Check(await Send(sender,"tennisstate","1|1|Tag") == "sent" && await Send(sender,"tennisstate","1|1|Tag") == "sent"
                && await Send(sender,"tennischeck","1") == "tennis1", "production activity dispatch");
            engine.PollTennis();
            var saved = Friends.Open(root);
            Check(Kart.Hex(friend.TennisId) && saved.List.Single().TennisId == friend.TennisId &&
                saved.List.Single().TennisTag == "play.test|Tag" && saved.TennisExe == savedPath && saved.TennisMe == "play.test|Test" &&
                saved.KartExe == "" && friend.KartId == "", "durable identity, forged heartbeat cannot overwrite saved launch path");
            Check(File.ReadAllText(FileOf("friends")).Contains($"tag={friend.TennisId}|play.test|Tag") &&
                File.ReadAllLines(FileOf("told")).Count(x => x.StartsWith("opened=")) == 1, "tag and room notice");
            File.WriteAllText(FileOf("ask"), $"TENNIS1\ntime={now}\nn={other}\nto={friend.TennisId}\n");
            engine.PollTennis();
            for (int i = 0; i < 40 && !File.ReadAllText(FileOf("told")).Contains($"said={other}|shown"); i++) await Task.Delay(50);
            Check(File.ReadAllText(FileOf("told")).Contains($"said={other}|shown") &&
                ((Shell)remoteShell).Notices.Count(x => x.StartsWith("tennis ")) == 2 &&
                remote.Data.List.Single().TennisTag == "play.test|Test" && remote.View().Friends.Single().Game == "Mario Tennis Fever",
                "two production engines on loopback, activity, tag, room notice, invite and receipt");
            engine.Data.Online = false;
            engine.PollTennis();
            Check(!File.ReadAllText(FileOf("friends")).Contains("friend=") && !File.ReadAllText(FileOf("told")).Contains("invite="), "offline clears pending offers and tags");
            engine.Data.Online = true;
            engine.PollTennis();
            Check(File.ReadAllText(FileOf("friends")).Contains("friend="), "back online restores the list");
            using var blockLine = new Presence(0, IPAddress.IsLoopback);
            string blockRoot = Path.Combine(root,"block");
            string blockDir = Directory.CreateDirectory(Path.Combine(blockRoot,"tennis")).FullName;
            File.WriteAllText(Path.Combine(blockDir,"game.txt"),Heartbeat(1));
            using var blocked = Make(blockRoot,blockLine);
            var blockFriend = blocked.Data.List.Single();
            bool Pending(string folder) => File.ReadAllText(Path.Combine(folder,"told.txt")).Contains("invite=");
            Check(await Send(blockLine,"tennis",offer) == "sent" && Pending(blockDir), "offer pending immediately before block");
            blocked.Data.Block(blockFriend.Name,blockFriend.Code);
            blocked.PollTennis();
            Check(!File.ReadAllText(Path.Combine(blockDir,"friends.txt")).Contains("friend=") && !Pending(blockDir),
                "blocking alone clears pending invite");

            // Delivery has begun. Withhold the first receipt and change only availability.
            using var stall = new Presence(0,IPAddress.IsLoopback);
            using var sending = new Presence(0,IPAddress.IsLoopback);
            string retryRoot = Path.Combine(root,"retry");
            string retryDir = Directory.CreateDirectory(Path.Combine(retryRoot,"tennis")).FullName;
            using var retry = Make(retryRoot,sending,Endpoint(stall).Port);
            int deliveries = 0;
            stall.Heard += w =>
            {
                if (w.Kind == "tennis")
                {
                    Interlocked.Increment(ref deliveries);
                    File.WriteAllText(Path.Combine(retryDir,"game.txt"),Heartbeat(0));
                }
                else stall.Answer(w,w.Kind == "tennischeck" ? "tennis1" : "sent");
            };
            Check(await stall.TellAsync(Endpoint(sending),"tennischeck","1",()=>true,2,200) == "tennis1", "peer reachable before retry");
            File.WriteAllText(Path.Combine(retryDir,"game.txt"),Heartbeat(1));
            retry.PollTennis();
            File.WriteAllText(Path.Combine(retryDir,"ask.txt"), $"TENNIS1\ntime={now}\nn={id}\nto={retry.Data.List.Single().TennisId}\n");
            retry.PollTennis();
            bool Refused() => File.ReadAllText(Path.Combine(retryDir,"told.txt")).Contains($"said={id}|refused");
            for (int i = 0; i < 90 && !Refused(); i++) await Task.Delay(50);
            Check(deliveries == 1 && Refused(), "waiting to full or playing cancels retries while room stays private");

            using var line = new Presence(0, IPAddress.IsLoopback);
            using var desktop = Make(Path.Combine(root,"desktop"),line);
            desktop.Data.TennisExe = exe;
            Check(desktop.TennisForInvite(exe) == null && desktop.View().TennisExe == "", "a saved path alone cannot select an installation");
            Check(await Send(line,"tennis",offer) == "shown" && await Send(line,"tennis",offer) == Presence.Again, "desktop receipt and resend");
            Check(seen.Notices.Count == 1 && seen.Starts.Count == 0, "one desktop offer, no launch before consent");
            var firstAnswer = seen.Respond;
            using (var current = Process.GetCurrentProcess())
                Check((bool)typeof(TennisInstall).GetMethod("Running", BindingFlags.Static | BindingFlags.NonPublic)
                    .Invoke(null, new object[] { current.ProcessName }), "process discovery works independently of any heartbeat");
            var secondAddress = IPAddress.Parse("127.0.0.2");
            desktop.Data.List.Add(new Friend { Name = "Second", Code = Friends.RoomCode(secondAddress, 39420) });
            using (var second = new System.Net.Sockets.UdpClient(new IPEndPoint(secondAddress, 0)))
            {
                var packet = System.Text.Encoding.ASCII.GetBytes($"OSF3 tennis {other} " +
                    Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(offer)));
                second.Send(packet, packet.Length, Endpoint(line));
                var reply = await second.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(2));
                Check(System.Text.Encoding.ASCII.GetString(reply.Buffer) == $"OSF3 got {other} shown" &&
                    seen.Notices.Count == 2 && seen.Respond != firstAnswer, "second confirmed friend has an independent acceptance");
            }
            firstAnswer(true);
            firstAnswer(true);
            Check(seen.Starts.SequenceEqual(new[] { exe }), "accept asks shell once, no process started");
            desktop.PollTennis();
            seen.Respond(true);
            Check(seen.Starts.SequenceEqual(new[] { exe }) && !File.Exists(Path.Combine(root,"desktop","tennis","game.txt")),
                "two accepted friends before the first heartbeat share one launch");
            using var ambiguousLine = new Presence(0, IPAddress.IsLoopback);
            using var ambiguous = Make(Path.Combine(root, "ambiguous"), ambiguousLine);
            ambiguous.Data.List.Add(new Friend { Name = "Same address", Code = Friends.RoomCode(IPAddress.Loopback, 39421) });
            Check(await Send(ambiguousLine, "tennistag", "play.test|Test",1) == "" &&
                await Send(ambiguousLine, "tennisstate", "1|1|Test",1) == "" && await Send(ambiguousLine, "tennis", offer,1) == "" &&
                ambiguous.Data.List.All(x => x.TennisTag == "") && ambiguous.View().Friends.All(x => x.Game != "Mario Tennis Fever"),
                "an ambiguous address cannot select either friend for a tag, room or invite");
            var twin = ambiguous.Data.List.Last();
            ambiguous.Data.List.Remove(twin);
            Check(await Send(ambiguousLine,"tennis",offer) == "shown", "unique address can receive a desktop offer");
            ambiguous.Data.List.Add(twin);
            seen.Respond(true);
            Check(seen.Starts.Count == 1, "an address that became ambiguous before acceptance cannot launch Tennis");
            using var line2 = new Presence(0, IPAddress.IsLoopback);
            using var revoked = Make(Path.Combine(root,"revoked"),line2);
            Check(await Send(line2,"tennis",offer) == "shown", "revocable desktop offer");
            revoked.Data.Online = false;
            seen.Respond?.Invoke(true);
            Check(seen.Starts.Count == 1, "offline before acceptance");
            using var line3 = new Presence(0, IPAddress.IsLoopback);
            string declinedRoot = Path.Combine(root,"declined");
            using var declined = Make(declinedRoot,line3);
            Check(await Send(line3,"tennis",offer) == "shown", "declinable desktop offer");
            seen.Respond?.Invoke(false);
            string bridge = Directory.CreateDirectory(Path.Combine(declinedRoot,"tennis")).FullName;
            File.Copy(FileOf("game"),Path.Combine(bridge,"game.txt"));
            declined.PollTennis();
            Check(seen.Starts.Count == 1 && !File.ReadAllText(Path.Combine(bridge,"told.txt")).Contains("invite="), "declined invite stays dismissed on next game start");

            // Exact retry with the same wire ID must repeat the original receipt,
            // independently of the cooldown for the same invite with a new ID.
            using var dupLine = new Presence(0,IPAddress.IsLoopback);
            using var duplicate = Make(Path.Combine(root,"duplicate"),dupLine);
            using (var raw = new System.Net.Sockets.UdpClient(new IPEndPoint(IPAddress.Loopback,0)))
            {
                var message = System.Text.Encoding.ASCII.GetBytes($"OSF3 tennis {id} " +
                    Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(offer)));
                int was = seen.Notices.Count;
                for (int i = 0; i < 2; i++)
                {
                    raw.Send(message,message.Length,Endpoint(dupLine));
                    var receipt = await raw.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(2));
                    Check(System.Text.Encoding.ASCII.GetString(receipt.Buffer) == $"OSF3 got {id} shown",
                        "identical offer ID gets original receipt");
                }
                Check(seen.Notices.Count == was + 1, "wire retry never duplicates the card");
            }

            using var swappedLine = new Presence(0,IPAddress.IsLoopback);
            string swapRoot = Path.Combine(root,"swap");
            string swapDir = Directory.CreateDirectory(Path.Combine(swapRoot,"tennis")).FullName;
            File.WriteAllText(Path.Combine(swapDir,"game.txt"),Heartbeat(1));
            using var swapped = Make(swapRoot,swappedLine);
            var prior = swapped.Data.List.Single();
            Check(await Send(swappedLine,"tennistag","play.test|Guest") == "ok" &&
                await Send(swappedLine,"tennis",offer) == "sent" &&
                await Send(swappedLine,"tennisstate","1|1|Guest") == "sent" &&
                await Send(swappedLine,"tennischeck","1") == "tennis1" && Pending(swapDir) &&
                File.ReadAllText(Path.Combine(swapDir,"told.txt")).Contains("opened="), "old identity has an invite and notice");
            string oldId = prior.TennisId;
            File.WriteAllText(Path.Combine(swapDir,"ask.txt"), $"TENNIS1\ntime={now}\nn={id}\nto={oldId}\n");
            void Replace(Engine e, Friend who) => typeof(Engine).GetMethod("Settle",flags).Invoke(e,
                new object[] { who, Friends.RoomCode(IPAddress.Parse("127.0.0.2"),39420) });
            Replace(swapped,prior);
            Check(prior.TennisId == "" && prior.TennisTag == "", "reassignment drops tennis identity");
            swapped.PollTennis();
            string after = File.ReadAllText(Path.Combine(swapDir,"told.txt"));
            Check(Kart.Hex(prior.TennisId) && prior.TennisId != oldId && !after.Contains(oldId) &&
                after.Contains($"said={id}|refused") && !File.ReadAllText(Path.Combine(swapDir,"friends.txt")).Contains(oldId),
                "replacement cannot inherit requests, offers or room notices");
            using var cardLine = new Presence(0,IPAddress.IsLoopback);
            using var card = Make(Path.Combine(root,"swap-card"),cardLine);
            Check(await Send(cardLine,"tennis",offer) == "shown", "active card before replacement");
            string cardId = seen.Notices.Last();
            Replace(card,card.Data.List.Single());
            seen.Respond(true);
            Check(seen.Ended.Contains(cardId) && seen.Starts.Count == 1, "replacement invalidates desktop acceptance");

            foreach (string collision in new[] { id, id.ToLowerInvariant() })
            {
                string variant = collision == id ? "exact" : "case";
                string home = Path.Combine(root, variant);
                string folder = Directory.CreateDirectory(Path.Combine(home, "tennis")).FullName;
                string PathOf(string leaf) => Path.Combine(folder, leaf + ".txt");
                string dataFile = Path.Combine(home, "friends.json");
                var roster = new Friends();
                roster.List.Add(new Friend { Name = "First", Code = Friends.RoomCode(secondAddress,39420), TennisId = id });
                roster.List.Add(new Friend { Name = "Second", Code = Friends.RoomCode(IPAddress.Loopback,39420), TennisId = collision });
                roster.List.Add(new Friend { Name = "Stable", TennisId = other, By = "pending" });
                roster.Save(dataFile);
                var destination = typeof(Friends).GetMethod("TennisDestination", flags);
                Check(destination.Invoke(roster, new object[] { id }) == null, variant + " ambiguous lookup fails closed");
                File.WriteAllText(PathOf("game"), Heartbeat(1));
                var direct = new Tennis(folder, () => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                direct.Poll();
                direct.Invited(roster.List[1],now+600,"Guest","play.test","1.1.1");
                direct.Publish(roster.List.Take(2).Select(x => (x,true)));
                Check(!File.ReadAllText(PathOf("friends")).Contains("friend=") && !Pending(folder),
                    variant + " duplicate publication excludes both owners and the ambiguous invitation");
                using var collisionLine = new Presence(0,IPAddress.IsLoopback);
                using var repaired = Make(home, collisionLine, addFriend:false);
                var first = repaired.Data.List[0];
                var secondFriend = repaired.Data.List[1];
                var ids = repaired.Data.List.Select(x => x.TennisId).ToArray();
                Check(ids.All(Kart.Hex) && ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 3 &&
                    !ids.Contains(id,StringComparer.OrdinalIgnoreCase) && ids[2] == other,
                    variant + " saved roster retires both conflicting IDs and keeps unrelated IDs");
                File.WriteAllText(PathOf("ask"), $"TENNIS1\ntime={now}\nn={id}\nto={collision}\n");
                repaired.PollTennis();
                Check(File.ReadAllText(PathOf("told")).Contains($"said={id}|refused") &&
                    Friends.Load(dataFile).List.Select(x => x.TennisId).SequenceEqual(ids) &&
                    File.ReadAllLines(PathOf("friends")).Count(x => x.StartsWith("friend=")) == 2 &&
                    destination.Invoke(repaired.Data, new object[] { ids[1].ToLowerInvariant() }) == secondFriend,
                    variant + " stale ask refused, repairs persisted and second row selects only its own friend");
                Check(await Send(collisionLine,"tennis",offer) == "sent" &&
                    File.ReadAllLines(PathOf("told")).Any(x => x.StartsWith("invite=" + ids[1] + "|") && x.EndsWith("|Second")),
                    variant + " incoming offer belongs to the second friend");
                // Introduce another conflict after an offer is pending, with
                // one owner now outside the published roster.
                first.By = "pending";
                first.TennisId = variant == "case" ? ids[1].ToLowerInvariant() : ids[1];
                File.WriteAllText(PathOf("ask"), $"TENNIS1\ntime={now}\nn={other}\nto={ids[1]}\n");
                repaired.PollTennis();
                Check(!Pending(folder) && File.ReadAllText(PathOf("told")).Contains($"said={other}|refused") &&
                    !repaired.Data.List.Any(x => ids[1].Equals(x.TennisId,StringComparison.OrdinalIgnoreCase)),
                    variant + " hidden collision invalidates outstanding requests and offers");

                using var pendingLine = new Presence(0,IPAddress.IsLoopback);
                using var pendingCard = Make(Path.Combine(home,"card"), pendingLine);
                pendingCard.Data.List[0].TennisId = id;
                Check(await Send(pendingLine,"tennis",offer) == "shown", variant + " desktop card pending before collision");
                pendingCard.Data.List.Add(new Friend { Name = "Other", Code = Friends.RoomCode(secondAddress,39420), TennisId = collision });
                seen.Respond(true);
                Check(seen.Starts.Count == 1, variant + " collision before desktop acceptance cannot launch Tennis");
            }

            // Introduce an ambiguity after actual transmission, without a
            // roster poll. The retry must independently recheck the ID.
            using var unanswered = new Presence(0,IPAddress.IsLoopback);
            using var outgoing = new Presence(0,IPAddress.IsLoopback);
            string changing = Path.Combine(root,"changing");
            string changingDir = Directory.CreateDirectory(Path.Combine(changing,"tennis")).FullName;
            using var midFlight = Make(changing,outgoing,Endpoint(unanswered).Port);
            midFlight.Data.List[0].TennisId = id;
            int sent = 0;
            unanswered.Heard += w =>
            {
                if (w.Kind == "tennis")
                {
                    if (Interlocked.Increment(ref sent) == 1)
                        midFlight.Data.List.Add(new Friend { Name = "Collision", Code = Friends.RoomCode(secondAddress,39420), TennisId = id.ToLowerInvariant() });
                }
                else unanswered.Answer(w,w.Kind == "tennischeck" ? "tennis1" : "sent");
            };
            Check(await unanswered.TellAsync(Endpoint(outgoing),"tennischeck","1",()=>true,2,200) == "tennis1",
                "destination reachable before ID change");
            File.WriteAllText(Path.Combine(changingDir,"game.txt"),Heartbeat(1));
            midFlight.PollTennis();
            File.WriteAllText(Path.Combine(changingDir,"ask.txt"), $"TENNIS1\ntime={now}\nn={id}\nto={id}\n");
            midFlight.PollTennis();
            bool Stopped() => File.ReadAllText(Path.Combine(changingDir,"told.txt")).Contains($"said={id}|refused");
            for (int i = 0; i < 90 && !Stopped(); i++) await Task.Delay(50);
            Check(sent == 1 && Stopped(), "a new case-only duplicate stops delivery before retry");

            foreach (bool kart in new[] { true, false })
            {
                using var crossLine = new Presence(0,IPAddress.IsLoopback);
                using var cross = Make(Path.Combine(root,kart ? "kart-next" : "smash-next"),crossLine);
                Check(await Send(crossLine,"tennis",offer) == "shown", "Tennis immediately before another game");
                int malformed = 0;
                crossLine.Heard += w => { if (w.Kind == "tennis" && w.Text == "bad") Interlocked.Increment(ref malformed); };
                // Exceed the packet budget as well as the old receipt-cache capacity.
                for (int i = 0; i < 205; i++)
                {
                    byte[] bytes = System.Text.Encoding.ASCII.GetBytes($"OSF3 tennis {i:X16} YmFk");
                    udp.Send(bytes,bytes.Length,Endpoint(crossLine));
                }
                if (kart)
                    Check(await peer.KartAsync(Endpoint(crossLine),offer,()=>true,200) == "shown",
                        "Kart still received after Tennis invitation and malformed traffic");
                else
                    Check(await peer.InviteAsync(Endpoint(crossLine),"p-" + new string('A',20),Friends.NewEnd(),()=>true,3,200) == "shown"
                        && cross.Invites.Count == 1, "Smash still received after Tennis invitation and malformed traffic");
                int Count(string name) => ((System.Collections.IDictionary)typeof(Engine).GetField(name,flags).GetValue(cross)).Count;
                Check(malformed > 0 && malformed <= 99 && Count("_told") == 1 && Count("_tennisReceipts") == 1, "only valid receipts stored, in separate caches");
            }
        }
        finally { Directory.Delete(root,true); }
        Console.WriteLine($"Tennis: {count} checks, {failed} failed");
        return failed == 0 ? 0 : 1;
    }
}
