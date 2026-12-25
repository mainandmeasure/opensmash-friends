// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using OpenSmash.FriendsCore;

static class KartTests
{
    // the app's side with its real files, for the mod's test_invites: one friend, the first request is answered, then an invite and an opened room come
    public static int App(string folder)
    {
        long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var k = new Kart(folder, Now);
        var f = new Friend { KartId = "00000000000000AC", Name = "Gil from Smash", Code = "test" };
        bool asked = false;
        for (int i = 0; i < 100; i++, Thread.Sleep(200))
        {
            bool was = k.Running;
            k.Poll();
            if (was && !k.Running && asked) return 0;
            k.Update(f.Code, new(true, true, "Gil"));
            k.Publish(new[] { (f, true) }, true);
            if (asked || k.Take() is not { } ask || ask.To != f.KartId) continue;
            asked = true;
            k.Said(ask.N, "shown");
            k.Invited(f, Now() + 900, "Gil", "", k.Current.Version);
            k.Opened(f, "Gil");
        }
        return 1;
    }

    public static async Task<int> Run()
    {
        int count = 0, failed = 0;
        void Check(bool ok, string label)
        {
            count++;
            if (!ok) { failed++; Console.WriteLine("FAIL " + label); }
        }
        string root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "friends-kart-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            long now = 10000;
            string folder = Path.Combine(root, "kart");
            string FileOf(string file) => Path.Combine(folder, file + ".txt");
            var k = new Kart(folder, () => now);
            Check(!k.Poll() && !Directory.Exists(folder), "no mod, no folder created");
            Directory.CreateDirectory(folder);
            void Game(string text) { File.WriteAllText(FileOf("game"), text); k.Poll(); }
            Game("KART2\ntime=10000\n");
            Check(!k.Running, "unknown header");
            Game("KART1\ntime=10000\n" + new string('x', 16384));
            Check(!k.Running, "oversize");
            Game("KART1\ntime=10001\n");
            Check(!k.Running, "future");
            Game("KART1\ntime=9990\nname=a|\tb\nroom=1\nextra=1\nbad\n");
            Check(k.Current is { Room: true, Name: "ab" }, "fresh at 10, ignore unknown fields");
            const string id = "0123456789ABCDEF";
            const string mine = "AAAAAAAAAAAAAAAA", ana = "BBBBBBBBBBBBBBBB", bo = "CCCCCCCCCCCCCCCC";
            Game($"KART1\ntime={now}\nroom=0\nme={mine}\nwith={ana},{bo}\n");
            Check(k.Current is { } race && race.Me == mine && race.Shares(ana) && race.Shares(bo) && !race.Shares(mine) && !race.Shares("DDDDDDDDDDDDDDDD") && !race.Shares(""), "who shares the race");
            foreach (var (said, volume) in new[] { ("", 100), ("volume=40\n", 40), ("volume=0\n", 0), ("volume=101\n", 100), ("volume=-5\n", 100), ("volume=x\n", 100) })
            { Game($"KART1\ntime={now}\nroom=0\nme={mine}\nwith={ana}\n{said}"); Check(k.Current?.Volume == volume, "friends' volume " + volume); }
            Game($"KART1\ntime={now}\nroom=1\nme={mine}\nwith={ana}\n");
            Check(k.Current is { Me: "", With: "" }, "a friend room has the server's own voice");
            Game($"KART1\ntime={now}\nroom=0\nme={mine}\nwith={ana},x\n");
            Check(k.Current is { Me: "", With: "" }, "damaged marks are none");
            Game($"KART1\ntime={now}\nroom=0\nme=short\nwith={ana}\n");
            Check(k.Current is { Me: "" }, "a damaged own mark is none");
            Game("KART1\ntime=9990\nname=a|\tb\nroom=1\nextra=1\nbad\n");
            void Ask(long at) => File.WriteAllText(FileOf("ask"), $"KART1\ntime={at}\nn={id}\nto={id}\n");
            Ask(now - 31);
            Check(k.Take() == null && !File.Exists(FileOf("ask")), "stale request consumed");
            Ask(now - 30);
            Check(k.Take() == new Kart.Request(id, id) && !File.Exists(FileOf("ask")), "one request");
            Ask(now);
            Check(k.Take() == null, "nonce replay");
            var f = new Friend { KartId = id, Name = "x|\ty", Code = "test" };
            Check(k.Update(f.Code, new(true,true,"tag")) && !k.Update(f.Code, new(true,true,"tag")), "room edge");
            k.Publish(new[] { (f, true) });
            Check(File.ReadAllText(FileOf("friends")) == $"KART1\ntime={now}\nfriend={id}|1|1|1|tag|xy\n", "friends format");
            k.Publish(new[] { (f, true) }, true);
            Check(File.ReadAllText(FileOf("friends")).StartsWith($"KART1\ntime={now}\nsound=1\nfriend="), "sounds are on");
            k.Publish(new[] { (f, false) });
            Check(File.ReadAllText(FileOf("friends")).Contains("|0|1|1|"), "changed immediately");
            for (int i = 0; i < 10; i++)
            {
                k.Said(i.ToString("X16"), "sent");
                k.Invited(f, now+900,"tag","host.test","1.0.0");
                k.Opened(f,"tag");
            }
            var told = File.ReadAllLines(FileOf("told"));
            Check(told.Length == 25 && told[1] == "said=0000000000000002|sent" &&
                told[9] == $"invite={id}|10900|tag|host.test|1.0.0|xy" && told[^1] == $"opened={id}|10000|tag|xy", "last eight each");
            Check(!Directory.EnumerateFiles(folder,"*.tmp").Any(), "atomic replacements completed");
            Check(k.Notice("test") && !k.Notice("test"), "notice cooldown");
            now++;
            k.Poll();
            Check(!k.Running, "stale at 11");
            Game($"KART1\ntime={now}\nroom=0\n");
            k.Publish(new[] { (f, false) });
            now += 4;
            k.Publish(new[] { (f, false) });
            Check(File.ReadAllLines(FileOf("friends"))[1] == $"time={now}", "friends heartbeat within five seconds");
            now -= 4;
            Ask(now);
            Check(k.Take() == null && !File.Exists(FileOf("ask")), "not in private room");
            File.WriteAllText(FileOf("ask"), $"KART1\ntime={now}\nn=00000000000000F1\nto={id}\nkind=hop\n");
            Check(k.Take() is { Hop: true, To: id }, "hopping in needs no room of one's own");
            k.Publish(new[] { (f, true) });
            k.Hopping(f, now + 90, "tag", "host.test", "1.0.0"); k.Hopping(f, now + 80, "tag", "host.test", "1.0.0");
            Check(File.ReadAllLines(FileOf("told")).Count(l => l.StartsWith("hop=")) == 1 && File.ReadAllText(FileOf("told")).Contains($"hop={id}|{now + 80}|tag|host.test|1.0.0|xy\n"), "one friend hops in once, the newest counts");
            Check(k.Go(f, "tag", "host.test", false) && File.ReadAllText(FileOf("go")) == $"KART1\nhop={id}|{now + 300}|tag|host.test|xy\n", "Hop In on a friend without a room says so to the game");
            Check(k.Go(f, "tag", "host.test") && File.ReadAllText(FileOf("go")) == $"KART1\njoin={id}|{now + 300}|tag|host.test|xy\n" && !k.Go(f, "", "host.test"), "Join in the app is left for the game");
            File.Delete(FileOf("go"));
            now += 59;
            Check(!k.State("test").Room, "state stale at 60");
            now += 540;
            Check(k.Notice("test"), "notice allowed after ten minutes");
            bool Valid(string text) => k.ValidInvite(text, out _, out _);
            Check(Valid($"{now+900}|tag|host.test|1.0.0") && !Valid($"{now}|tag|host.test|1.0.0") &&
                !Valid($"{now+1201}|tag|host.test|1.0.0"), "invite lifetime");
            Check(k.ValidInvite($"{now+960}|tag|host.test|1.0.0", out long until, out _) && until == now + 900, "a clock that is ahead");
            foreach (string bad in new[] { "a|b|host.test|1.0.0", "a\n|host.test|1.0.0", "a|https://host.test|1.0.0",
                $"a|{IPAddress.Loopback}|1.0.0", "a|host.test|bad", new string('x',33)+"|host.test|1.0.0" })
                Check(!Valid($"{now+1}|{bad}"), "reject malformed invite");
            Check(Kart.ParseState("0|1|") == null && Kart.ParseState("1|1|a\n") == null && Kart.ParseState("1|0|a")?.Plays == true, "state flags");
            Check(!Kart.Executable("mkw.exe") && !Kart.Executable(Path.Combine(root,"other.exe")) &&
                Kart.Executable(Path.Combine(root,"mkw.exe")), "only full mkw.exe path");

            int port = Random.Shared.Next(43000,44000);
            var to = new IPEndPoint(IPAddress.Loopback, port);
            using var sender = new Presence(0, ip => IPAddress.IsLoopback(ip));
            bool known = true;
            using var receiver = new Presence(port, ip => known && IPAddress.IsLoopback(ip));
            Check(await sender.KartAsync(to,"test",()=>true,100) == "old", "legacy peer ignores unknown words but answers ping");
            receiver.Heard += w => receiver.Answer(w, w.Kind == "kartcheck" ? "kart1" : "shown");
            Check(await sender.KartAsync(to,"test",()=>true,100) == "shown", "OSF3 handshake and answer");
            Check(await sender.KartAsync(to,"test",()=>true,100,"karthop") == "shown", "hopping in goes the same way");
            known = false;
            Check(await sender.KartAsync(to,"test",()=>true,100) == "noanswer", "unknown sender ignored");
            Check(await sender.KartAsync(to,"test",()=>false,100) == "refused", "revoked before send");

            // Drive the real receive path without starting the engine's router, game or update checks.
            var shell = new NewsTests.Shell();
            var old = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
            using var engine = new Engine(root, root, shell, port);
            SynchronizationContext.SetSynchronizationContext(old);
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            typeof(Engine).GetField("_presence",flags).SetValue(engine,receiver);
            engine.Data.Online = true;
            var friend = new Friend { Name = "test", Code = Friends.RoomCode(IPAddress.Loopback,39420), By = "pending" };
            engine.Data.List.Add(friend);
            File.WriteAllText(FileOf("game"), $"KART1\ntime={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}\nroom=0\n");
            var end = DateTimeOffset.UtcNow.ToUnixTimeSeconds()+899;
            void Receive(string key) => typeof(Engine).GetMethod("HearKart",flags).Invoke(engine,
                new object[] { new Presence.Word(to,"kart",key,$"{end}|tag|host.test|1.0.0") });
            File.Delete(FileOf("told"));
            Receive(id);
            Check(!File.Exists(FileOf("told")), "unconfirmed");
            friend.By = "";
            Receive(id); Receive(id); Receive("AAAAAAAAAAAAAAAA");
            Check(File.ReadAllLines(FileOf("told")).Length == 2 && shell.Got.Count == 0, "one invite, no card in Kart, retries and flood held");
            Check(Kart.Hex(friend.KartId) && Friends.Open(root).List.SingleOrDefault()?.KartId == friend.KartId, "opaque id saved");
            // ---- who a friend is in Mario Kart, told by their own PC and kept
            Check(Kart.Tag("play.example.net|Gil_1") != "" && Kart.Tag("play.example.net|Gi") == "" && Kart.Tag("|Gil") == "" && Kart.Tag("play.example.net|Gil|x") == "" && Kart.Tag("play.example.net|G l") == "", "a gamertag with its server");
            Do("HearKart", new Presence.Word(to,"karttag","4444444444444444","play.example.net|Gil_1"));
            engine.PollKart();
            Check(Friends.Open(root).List.SingleOrDefault()?.KartTag == "play.example.net|Gil_1" && File.ReadAllText(FileOf("friends")).Contains($"tag={friend.KartId}|play.example.net|Gil_1\n"), "the gamertag is kept and the game told");
            Do("HearKart", new Presence.Word(to,"karttag","5555555555555555","play.example.net|bad name"));
            Check(friend.KartTag == "play.example.net|Gil_1", "a damaged gamertag changes nothing");
            // ---- a confirmed friend hops in: the game is told, nobody is asked; once, and not from anybody else
            string Told() => File.ReadAllText(FileOf("told"));
            void Hop(string key, string who = "tag") => Do("HearKart", new Presence.Word(to,"karthop",key,$"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()+90}|{who}|host.test|1.0.0"));
            File.WriteAllText(FileOf("game"), $"KART1\ntime={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}\nroom=0\n");
            friend.By = "pending"; Hop("6666666666666666");
            Check(!Told().Contains("hop="), "who is not confirmed does not hop in");
            friend.By = ""; Hop("7777777777777777"); Hop("7777777777777777"); Hop("8888888888888888", "a|b");
            Check(Told().Split("\nhop=").Length == 2 && Told().Contains($"hop={friend.KartId}|") && shell.Got.Count == 0, "a friend hops in: one line, no card");
            // ---- voice in a race: with a confirmed friend of the same lobby, without Smash and without a room
            object Do(string what, params object[] with) => typeof(Engine).GetMethods(flags).Single(m => m.Name == what && !m.IsStatic && m.GetParameters().Length == with.Length && m.GetParameters().Zip(with).All(x => x.First.ParameterType.IsInstanceOfType(x.Second))).Invoke(engine,with);
            string Field(string what) => (string)typeof(Engine).GetField(what,flags).GetValue(engine);
            void Race(string with) { File.WriteAllText(FileOf("game"), $"KART1\ntime={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}\nroom=0\n" + (with.Length > 0 ? $"me={mine}\nwith={with}\n" : "")); engine.PollKart(); }
            bool Talks(out string secret)
            {
                var secrets = new Dictionary<IPEndPoint,string>();
                bool yes = (bool)Do("Together", to, secrets);
                secret = secrets.GetValueOrDefault(to, "");
                return yes;
            }
            engine.Data.AutoVoice = true;
            Race(ana + "," + bo);
            Do("LookAtArena");
            Check(Field("_arena") == mine && Field("_arenaKey").Length == 32, "the race is what friends are told");
            Check(!Talks(out _), "a friend who said nothing is not heard");
            string theirs = new string('1', 32);
            Do("Arena", new Presence.Word(to,"arena","1111111111111111",ana + "|" + theirs));
            Check(Talks(out string secret) && secret.StartsWith(mine + "|") && secret.Contains(theirs) && secret.Contains(Field("_arenaKey")), "a friend of the same race, a secret of both halves");
            Do("Arena", new Presence.Word(to,"arena","2222222222222222","DDDDDDDDDDDDDDDD|" + theirs));
            Check(!Talks(out _), "a friend in another race is not heard");
            Do("Arena", new Presence.Word(to,"arena","3333333333333333",ana + "|" + theirs));
            Race(bo);
            Check(!Talks(out _), "a friend who left the race is not heard");
            Race("");
            Do("LookAtArena");
            Check(Field("_arena") == "" && Field("_arenaKey") == "" && !Talks(out _), "out of the race nothing goes on");
            engine.Data.AutoVoice = false;
            Race(ana);
            Do("LookAtArena");
            Check(Field("_arena") == "", "voice turned off stays off");
            engine.Data.AutoVoice = true;
            engine.Data.Block(friend.Name,friend.Code);
            engine.PollKart();
            Check(!File.ReadAllText(FileOf("friends")).Contains("friend=") && !File.ReadAllText(FileOf("told")).Contains("invite="), "blocked entry and pending invite excluded");
            File.Delete(FileOf("game"));
            engine.PollKart();
            engine.Data.Unblock(friend.Name);
            engine.Data.List.Add(friend);
            var room = new Presence.Word(to,"kartstate","CCCCCCCCCCCCCCCC","1|1|tag");
            var hear = typeof(Engine).GetMethod("HearKart",flags);
            hear.Invoke(engine,new object[] { room });
            hear.Invoke(engine,new object[] { room });
            Check(shell.Got.Count == 1 && shell.Got[0].StartsWith("opened "), "one room card for a repeated state");
            Check(engine.Data.KartNotes, "room notices enabled by default");
            var next = new Friend { Name = "second", Code = Friends.RoomCode(IPAddress.Loopback,39420) };
            // A new engine has no previous offers from the test peer.
            using var other = new Presence(0, _ => true);
            SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
            using var desktop = new Engine(root,Path.Combine(root,"desktop"),shell,port);
            SynchronizationContext.SetSynchronizationContext(old);
            typeof(Engine).GetField("_presence",flags).SetValue(desktop,other);
            desktop.Data.Online = true;
            desktop.Data.List.Add(next);
            var invite = new Presence.Word(to,"kart",id,$"{end}|tag|host.test|1.0.0");
            hear.Invoke(desktop,new object[] { invite });
            hear.Invoke(desktop,new object[] { invite });
            Check(shell.Got.Count == 2 && shell.Got.Last().StartsWith("kart "), "one desktop invite, no mod folder");
        // ---- Mario Kart's friends mod: its versions, and the way back. The updater is a stand-in: a program that ends with 0 or not
        {
            string game = Path.Combine(root, "game"), mod = Path.Combine(game, "mods", "mkwmp"), backup = Path.Combine(game, ".mkwmp-update", "backup"), exe = Path.Combine(game, "mkw.exe");
            Directory.CreateDirectory(mod); Directory.CreateDirectory(backup); File.WriteAllText(exe, "");
            var games = new[] { new GameEntry { File = exe, Folder = game } };
            var real = Updates.Ask; string tag = "friends-v2.0.21.10"; int asks = 0;
            Updates.Ask = repo => { asks++; return Task.FromResult(repo == KartMod.Repo ? tag : ""); };
            async Task<KartMod> Mod(string version) { File.WriteAllText(Path.Combine(mod, "mod.json"), "{\n  \"version\": \"" + version + "\"\n}"); return await KartMod.Look(games); }
            Check(await Mod("2.0.21") == null && await Mod("2.0.21+others.3") == null && asks == 0, "another maker's mod is left alone");
            Check(await Mod("2.0.21+friends.9") is { Newer: true, Here: "2.0.21.9", Out: "2.0.21.10", Back: "", Left: false } m9 && m9.Words().Says == "New", "ten comes after nine");
            Check(await Mod("2.0.21+friends.10") is { Newer: false } m10 && m10.Words().Says == "Up to date" && asks == 1, "up to date, asked once");
            File.WriteAllText(Path.Combine(backup, "manifest.txt"), "mkwmp-update 1\nfrom 2.0.21+friends.9\nto 2.0.21+friends.10\nR m mod.json\n");
            File.WriteAllText(Path.Combine(mod, "mkwmp-updater.exe"), "x");
            Check(await Mod("2.0.21+friends.10") is { Back: "" }, "an unfinished update is no way back");
            File.AppendAllText(Path.Combine(backup, "manifest.txt"), "done\n");
            Check(await Mod("2.0.21+friends.10") is { Back: "2.0.21.9" } and var last && last.GoBack().Length > 0, "the way back, and a broken updater is told");
            Check(await Mod("2.0.21+friends.11") is { Back: "" }, "another version is here meanwhile: no way back");
            File.Move(Path.Combine(backup, "manifest.txt"), Path.Combine(backup, "manifest.txt.undone"));
            Check(await Mod("2.0.21+friends.9") is { Newer: true, Left: true, Back: "" }, "gone back: it does not come again by itself");
            KartMod.Forget(); tag = "path-fix-1";
            Check(await Mod("2.0.21+friends.9") is { Out: "", Newer: false } none && none.Words().Says == "Can't check", "no answer is said");
            if (Environment.GetEnvironmentVariable("KART_UPDATER") is { Length: > 0 } updater)   // (the mod's real one: it puts the files back, itself too)
            {
                File.Copy(updater, Path.Combine(mod, "mkwmp-updater.exe"), true);
                Directory.CreateDirectory(Path.Combine(backup, "m"));
                File.WriteAllText(Path.Combine(backup, "m", "mod.json"), "{\"version\": \"2.0.21+friends.9\"}"); File.WriteAllText(Path.Combine(backup, "m", "mkwmp-updater.exe"), "older");
                File.WriteAllText(Path.Combine(backup, "manifest.txt"), "mkwmp-update 1\nfrom 2.0.21+friends.9\nto 2.0.21+friends.10\nR m mod.json\nR m mkwmp-updater.exe\ndone\n");
                KartMod.Forget(); tag = "friends-v2.0.21.10";
                string said = (await Mod("2.0.21+friends.10"))!.GoBack();
                Check(said == "" && File.ReadAllText(Path.Combine(mod, "mkwmp-updater.exe")) == "older" && await KartMod.Look(games) is { Here: "2.0.21.9", Left: true, Back: "" }, "the real updater goes back " + said);
            }
            Updates.Ask = real; KartMod.Forget();
        }
        }
        finally { Directory.Delete(root,true); }
        Console.WriteLine($"Kart: {count} checks, {failed} failed");
        return failed == 0 ? 0 : 1;
    }
}
