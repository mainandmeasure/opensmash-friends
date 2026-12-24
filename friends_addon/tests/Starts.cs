// The part "starts" of the tests (Program.cs): what happens between a press and a running game, who may ask the companion for
// what, and which game is closed. A companion of its own on a made-up OpenSmash folder, with the stand-in game. Run it through
// apart.py: "starts" has a clipboard and a desktop of its own; "starts close", the part that closes a game's window, needs
// "apart.py desktop ..." (it copies nothing).
using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using OpenSmash.FriendsCore;

static class Starts
{
    static int bad;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) bad++; }
    static async Task<bool> Until(Func<bool> what, double seconds = 15) { for (int i = 0; i < seconds * 20; i++) { if (what()) return true; await Task.Delay(50); } return what(); }
    static string Secret(char c) => "p-" + new string(c, 20);

    public static async Task<int> Run(string built, string fake, string part)
    {
        string box = Path.Combine(Path.GetTempPath(), "friends starts " + Guid.NewGuid().ToString("N")[..6]), root = Path.Combine(box, "Open Smash"), data = Path.Combine(box, "data"), app = Path.Combine(box, "app"), other = Path.Combine(box, "Another OpenSmash");
        string P(params string[] parts) => Path.Combine(new[] { root }.Concat(parts).ToArray());
        void Put(string file, string text) { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, text); }
        void Copy(string from, string to) { foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) { string t = Path.Combine(to, Path.GetRelativePath(from, f)); Directory.CreateDirectory(Path.GetDirectoryName(t)!); File.Copy(f, t, true); } }
        int port = 41000 + Random.Shared.Next(2000);
        Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_DIR", data);
        Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_PORT", port.ToString());
        Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_QUIET", "1");
        Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_TICK", "1000");
        foreach (var k in new[] { "SSBU_MODS", "SSBU_CHARACTERS", "OSF_ROUTE" }) Environment.SetEnvironmentVariable(k, null);
        bool Part(string name) => part == name || part.Length == 0 && name != "close";
        var procs = new List<Process>();
        Process Companion(int late = 0)
        {
            Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_LATE", late > 0 ? late.ToString() : null);
            var psi = new ProcessStartInfo("dotnet") { UseShellExecute = false };
            foreach (var a in new[] { Path.Combine(app, "OpenSmash.Friends.dll"), "--root", root, "--addon", box }) psi.ArgumentList.Add(a);
            var p = Process.Start(psi)!; procs.Add(p); return p;
        }
        FriendsClient tab = null; bool hold = false;
        // (the launcher's side of a public start: how often it was asked, and what it then does)
        int publicAsked = 0; Action<int> publicStart = null;
        FriendsClient Tab() { FriendsClient t = null; int seen = 0; t = new FriendsClient(() => new FriendsCommand { Op = "hello", Root = root, Silence = publicStart != null, Id = publicStart != null ? "public" : "" }, () => { if (t?.View.PublicStart is { } n && n != seen) { seen = n; if (n > 0) { publicAsked++; publicStart?.Invoke(n); } } if (!hold && t?.View.Ask is { } a) t.Send(new FriendsCommand { Op = "answer", Id = a.Id.ToString(), Yes = true }); }); return t; }
        void Do(string op, string name = "", string id = "", string code = "", string old = "", string room = "", string note = "") => tab.Send(new FriendsCommand { Op = op, Name = name, Id = id, Code = code, Old = old, Room = room, Note = note });
        // the game started from this folder by somebody else: the launcher, or a double click
        Process ByHand() { var p = Process.Start(new ProcessStartInfo(P("build", "ssbu.exe")) { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!; procs.Add(p); return p; }
        void Named(int request, int pid) => tab.Send(new FriendsCommand { Op = "public", Id = request.ToString(), Note = pid.ToString() });
        string Saved() { try { return File.ReadAllText(Path.Combine(data, "friends.json")) + File.ReadAllText(Path.Combine(data, "friends.json.bak")); } catch (IOException) { return "busy p-"; } }
        string Log() { try { using var s = new StreamReader(new FileStream(P("build", "play.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite)); return s.ReadToEnd().Replace("\r", ""); } catch (IOException) { return ""; } }
        string Env(string key) => Log().Split('\n').FirstOrDefault(l => l.StartsWith("ENV " + key + "="))?[(5 + key.Length)..] ?? "";
        async Task End() { Put(P("stop"), ""); await Until(() => !GameStart.Running()); await Task.Delay(300); File.Delete(P("stop")); await Until(() => !tab.View.Playing); }
        Process[] Games() => Process.GetProcessesByName("ssbu");
        string alex = Friends.RoomCode(IPAddress.Parse("127.0.0.2"), 39420), moved = Friends.RoomCode(IPAddress.Parse("127.0.0.5"), 39420);
        long Unix(double seconds) => new DateTimeOffset(DateTime.UtcNow.AddSeconds(seconds)).ToUnixTimeSeconds();

        // Alex's PC, and the one whose address is written over his
        using var peer = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"), port));
        using var peer2 = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.5"), port));
        var me = new IPEndPoint(IPAddress.Loopback, port);
        var heard = new List<string>(); int ids = 0;
        bool mute = false;   // (Alex's PC does not answer)
        void Clip(string text) { using var p = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -STA -Command \"Add-Type -AssemblyName System.Windows.Forms; [Windows.Forms.Clipboard]::SetText('" + text + "')\"") { UseShellExecute = false, CreateNoWindow = true })!; p.WaitForExit(); }
        foreach (var u in new[] { peer, peer2 })
            _ = Task.Run(async () => { while (true) try { var r = await u.ReceiveAsync(); string t = Encoding.UTF8.GetString(r.Buffer); if (t.StartsWith("OSF2 invite")) { lock (heard) heard.Add(t); if (!mute) u.Send(Encoding.UTF8.GetBytes("OSF2 ack " + t.Split(' ')[2] + " shown"), me); } } catch (ObjectDisposedException) { return; } catch (SocketException) { } });
        int Heard() { lock (heard) return heard.Count; }
        async Task<string> Bring(string room, double seconds)
        {
            for (int i = 0; i < 40; i++)
            {   // (another lobby within 30 s of the last is held back)
                peer.Send(Encoding.UTF8.GetBytes("OSF2 invite " + (++ids).ToString("X16") + " " + room + " " + Unix(seconds)), me);
                if (await Until(() => tab.View.InviteId.Length > 0, 1)) return tab.View.InviteId;
            }
            return "";
        }
        try
        {
            Copy(built, app); Copy(fake, P("build")); Copy(fake, Path.Combine(other, "build"));
            foreach (var r in new[] { root, other }) Put(Path.Combine(r, "OpenSmash.exe"), "x");
            Put(P("config", "version.ini"), "1"); Put(P("config", "launcher.ini"), "[opensmash]\nupnp_warn = off\n"); Put(P("config", "online_name.txt"), "Marky");

            void Fresh(string last) { tab?.Dispose(); foreach (var p in procs.Where(p => !p.HasExited)) p.Kill(); Put(Path.Combine(data, "friends.json"), "{\"Version\":2,\"Tray\":true,\"List\":[{\"Name\":\"Alex\",\"Code\":\"" + alex + "\",\"Room\":\"den\"}],\"LastHost\":false,\"LastCode\":\"" + alex + "\"" + last + "}"); }
            async Task Meet() { Companion(); tab = Tab(); await Until(() => tab.Connected && tab.View.Friends.Count == 1, 20); await Until(() => tab.View.NetState != FriendsState.Checking, 60); }
            string discord = P("config", "discord_join.txt"); int started;
            if (Part("slow"))
            {
                // ---- the folder of the add-in that walks the menus: every .dll in it is loaded by the game
                string route = Path.Combine(app, "route"), dll = Path.Combine(route, GameStart.RouteFile), list = Path.Combine(app, "built.txt");
                Put(dll, "the route");
                string line = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dll))) + " route\\osf_route.dll";
                Put(list, "stamp\nAA x.dll\nwhole\n"); bool unlisted = GameStart.Walks(route);
                Put(list, "stamp\n" + line + "\nwhole\n"); bool whole = GameStart.Walks(route);
                Put(Path.Combine(route, "another.dll"), "x"); bool extra = GameStart.Walks(route); File.Delete(Path.Combine(route, "another.dll"));
                Put(dll, "changed"); bool changed = GameStart.Walks(route); Put(dll, "the route");
                Environment.SetEnvironmentVariable("SSBU_MODS", "x"); bool own = GameStart.Walks(route); Environment.SetEnvironmentVariable("SSBU_MODS", null);
                Check(whole && !unlisted && !extra && !changed && !own && GameStart.Walks(route), "the menu walk is used only when it is the setup's own, alone in its folder and unchanged, and no mods folder of the player's is set");

                // ---- a Join from Discord that waits, as the game reads it
                var now = DateTime.UtcNow;
                bool Waits(string text) { Put(discord, text); return GameStart.DiscordJoin(root, now) != null; }
                Check(Waits("r auto - 10.13.0.2 " + Unix(-60)) && Waits("a eu lobby1 XY12 " + Unix(-600) + "\n") && !Waits("r auto - 10.13.0.2 " + Unix(-1000)) && !Waits("x auto - y " + Unix(0)) && !Waits("r auto - y") && !Waits("") && !Waits("r auto - y soon"), "a Join from Discord counts for 15 minutes, a damaged one never");
                now = DateTime.UnixEpoch.AddSeconds(1_800_000_000.9);   // (most of a second gone: the game reckons in whole ones)
                Check(Waits("r auto - y 1799999101") && Waits("r auto - y 1799999100") && !Waits("r auto - y 1799999099"), "to the second as the game does: 899 and 900 seconds old it is taken, 901 it is not");

                // ---- a friend's list from the version before: a lobby whose invite is over is not kept
                Put(Path.Combine(data, "friends.json"), "{\"Version\":2,\"Tray\":true,\"List\":[{\"Name\":\"Alex\",\"Code\":\"" + alex + "\",\"Room\":\"den\"}],\"LastHost\":false,\"LastCode\":\"" + alex + "\",\"LastRoom\":\"" + Secret('Q') + "\",\"LastAt\":\"" + DateTime.UtcNow.AddMinutes(-50).ToString("o") + "\"}");
                Companion(4); tab = Tab();
                Check(await Until(() => tab.Connected && tab.View.Friends.Count == 1, 20) && !tab.View.CanAgain && await Until(() => !Saved().Contains("p-"), 5), "a lobby kept for REJOIN without an end, or past it, is dropped from the list and its backup");

                // ---- who may ask for what
                async Task<(string Said, bool Closed)> Line(params string[] says)
                {
                    using var pipe = new NamedPipeClientStream(".", FriendsPlace.Name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.ConnectAsync(5000);
                    var said = new StringBuilder(); var buffer = new byte[65536]; bool closed = false;
                    var reading = Task.Run(async () => { try { int n; while ((n = await pipe.ReadAsync(buffer)) > 0) lock (said) said.Append(Encoding.UTF8.GetString(buffer, 0, n)); } catch (IOException) { } catch (ObjectDisposedException) { return; } closed = true; });
                    try { foreach (var s in says) { await pipe.WriteAsync(Encoding.UTF8.GetBytes(s + "\n")); await Task.Delay(400); } } catch (IOException) { closed = true; }
                    await Until(() => closed, 1);
                    lock (said) return (said.ToString(), closed);
                }
                string Json(string s) => System.Text.Json.JsonSerializer.Serialize(s);
                bool Bare(string s) => !s.Contains("Alex") && !s.Contains(alex) && !s.Contains("den") && !s.Contains("127.0.0");
                var who = await Line("{\"Op\":\"who\"}");
                Check(who.Said.Contains("\"Root\":" + Json(root)) && who.Said.Contains("\"Free\":false") && Bare(who.Said) && !who.Closed, "a second start is told the folder and whether it is free, and no friend, address or room");
                var then = await Line("{\"Op\":\"who\"}", "{\"Op\":\"host\"}");
                Check(then.Closed && Bare(then.Said) && !GameStart.Running(), "it steers nothing: a command ends its line");
                var claims = await Line("{\"Op\":\"who\"}", "{\"Op\":\"hello\",\"Root\":" + Json(root) + "}");
                Check(claims.Closed && Bare(claims.Said), "nor does it become a launcher afterwards");
                var wrong = await Line("{\"Op\":\"hello\",\"Root\":" + Json(other) + "}", "{\"Op\":\"who\"}");
                Check(wrong.Closed && wrong.Said.Contains("another OpenSmash folder") && Bare(wrong.Said) && wrong.Said.Split('\n').Length == 2, "another folder's launcher gets the reason, and its next command ends the line");
                bool all = true; foreach (var op in new[] { "host", "busy", "answer", "export", "enter", "nothing" }) { var got = await Line("{\"Op\":\"" + op + "\"}"); all &= got.Closed && got.Said == ""; }
                Check(all && !GameStart.Running(), "who has not said what it is gets nothing and steers nothing");
                var heap = await Line("{\"Op\":\"who\"}\n{\"Op\":\"host\"}\n{\"Op\":\"tell\",\"Root\":" + Json(root) + ",\"Name\":\"x\",\"Note\":\"LATER\"}");
                Check(heap.Closed && !GameStart.Running() && !tab.View.StateWhy.Contains("LATER"), "commands sent in one go: none after the one that ended the line is carried out");
                var quit = await Line("{\"Op\":\"tell\",\"Silence\":true,\"Root\":" + Json(other) + "}");
                Check(quit.Closed && !procs[0].HasExited, "another folder's Friends cannot end one that is in use");

                // ---- a game that takes its time (4 s here)
                string first = await Bring(Secret('A'), 1200); started = tab.View.Started;
                Do("accept", id: first); await Until(() => tab.View.Message.Contains("Starting the game"), 10); await Task.Delay(1500);
                Do("accept", id: first); Do("host"); Do("join", "Alex"); await Task.Delay(700);
                Check(!GameStart.Running() && tab.View.Started == started && tab.View.InviteId == first && tab.View.Recent.Count == 0 && !tab.View.CanAgain, "until the game runs: nothing is called started, the invite stays, nobody is in recent players");
                Check(await Until(() => tab.View.Started == started + 1, 10) && Games().Length == 1 && tab.View.InviteId == "" && tab.View.Recent.Any(r => r.Name == "Alex") && tab.View.CanAgain, "it runs: one game, the invite is used, the friend is in recent players");
                await Task.Delay(5000); Check(Games().Length == 1, "the presses made meanwhile started no second one");
                Check(Env("OSF_ROUTE") == "join" && Env("SSBU_NET_ROOM") == Secret('A') && Env("SSBU_MODS") == route && !Log().Contains("OPENSMASH_"), "an invite's lobby: the walk goes to the one room there");
                await End();

                // the host of an accepted invite blocked, then removed, while the game starts
                foreach (string how in new[] { "block", "remove" })
                {
                    string gone = await Bring(Secret(how == "block" ? 'G' : 'H'), 1200); int before = tab.View.Started;
                    Do("accept", id: gone); await Until(() => tab.View.Message.Contains("Starting the game"), 10); await Task.Delay(500); Do(how, "Alex");
                    bool ran = await Until(() => tab.View.Started == before + 1, 15); await Task.Delay(300); string note = tab.View.Message;
                    bool kept = tab.View.CanAgain || Saved().Contains(Secret(how == "block" ? 'G' : 'H'));
                    Check(ran && !kept && note.Contains("close the game if you don't"), "the host was " + how + "ed while the game started: their lobby is not kept for REJOIN, and it is said: " + note);
                    await End(); if (how == "block") Do("unblock", "Alex"); await Task.Delay(200); Do("save", "Alex", code: alex, room: "den"); await Until(() => tab.View.Friends.Count == 1);
                }

                // INVITE with no game running, then with the friend changed while the game starts
                lock (heard) heard.Clear();
                Do("invite", "Alex");
                Check(await Until(() => tab.View.Message.Contains("received it"), 30) && Games().Length == 1 && tab.View.Running == "private", "INVITE with no game: a private lobby is hosted, then the friend's PC is told: " + tab.View.Message);
                string sent; lock (heard) sent = heard[0];
                Check(sent.Split(' ')[3] == Env("SSBU_NET_ROOM") && Env("OSF_ROUTE") == "host" && Env("SSBU_NET_HOST") == "1", "with the very room the game was started with");
                await End(); lock (heard) heard.Clear();
                Do("invite", "Alex"); await Until(() => tab.View.Message.Contains("Starting the game"), 10); Do("save", "Alex", code: moved, old: "Alex");
                Check(await Until(() => tab.View.Message.Contains("nothing was sent"), 20) && Heard() == 0, "the friend's address was changed meanwhile: nothing is sent, neither to the old nor to the new one");
                await End(); Do("save", "Alex", code: alex, old: "Alex", room: "den"); await Task.Delay(300);
                Do("invite", "Alex"); await Until(() => tab.View.Message.Contains("Starting the game"), 10); Do("block", "Alex");
                await Until(() => tab.View.Message.Contains("nothing was sent"), 20); await Task.Delay(500);
                Check(tab.View.Message.Contains("nothing was sent") && Heard() == 0, "nor to one who was blocked meanwhile");
                await End(); Do("unblock", "Alex"); await Task.Delay(200); Do("save", "Alex", code: alex, room: "den"); await Until(() => tab.View.Friends.Count == 1);
            }

            if (Part("card"))
            {   // the card, somebody who asks there, and a Join: the whole companion against a stand-in for the Discord app
                string pipes = "osf-test-" + Guid.NewGuid().ToString("N")[..8] + "-";
                using var enough = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                using var fakeDiscord = new DiscordTests.FakeDiscord(pipes, enough.Token);
                tab?.Dispose(); foreach (var p in procs.Where(p => !p.HasExited && p.ProcessName == "dotnet")) { p.Kill(); p.WaitForExit(); }
                Put(P("build", "discord.txt"), "# x\nApplicationId=123456789012345678\n");
                Put(Path.Combine(box, "update_source.json"), "{\"repo\": \"some/where\", \"keys\": []}");
                Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_DISCORD", pipes);
                Companion(); tab = Tab(); await Until(() => tab.Connected);
                fakeDiscord.Accept(); fakeDiscord.ReadJson(0);
                fakeDiscord.Json(new { evt = "READY", data = new { user = new { id = "345678901234567890", username = "me" } } });
                fakeDiscord.Command("SUBSCRIBE"); fakeDiscord.Command("SUBSCRIBE");
                Check(DiscordTests.Activity(fakeDiscord.Command("SET_ACTIVITY")).ValueKind == System.Text.Json.JsonValueKind.Null, "no game: Discord is shown nothing");
                Do("host"); await Until(() => tab.View.Running == "private", 20);
                var shown = fakeDiscord.Command("SET_ACTIVITY"); fakeDiscord.Json(new { cmd = "SET_ACTIVITY", evt = (string)null, nonce = shown.GetProperty("nonce").GetString() }); var card = DiscordTests.Activity(shown); string room = Env("SSBU_NET_ROOM");
                Check(card.GetProperty("details").GetString() == "Private lobby with friends" && shown.GetProperty("args").GetProperty("pid").GetInt32() == Games()[0].Id && card.GetProperty("secrets").GetProperty("join").GetString()!.EndsWith("|" + room) && card.ToString().Split(room).Length == 2 && Env("SSBU_DISCORD") == "0",
                    "a private lobby: one card, for the game's process, with the way in where only Discord reads it; the game shows none itself");
                fakeDiscord.Json(new { evt = "ACTIVITY_JOIN_REQUEST", data = new { user = new { id = "11", username = "Robin" } } });
                Check(await Until(() => tab.View.DiscordAsk.StartsWith("11.") && tab.View.DiscordAskName == "Robin"), "who asks there waits for the host's answer");
                string robin = tab.View.DiscordAsk; Do("discordyes", id: "11"); Do("discordyes", id: "11.99"); await Task.Delay(300); bool still = tab.View.DiscordAsk == robin; Do("discordyes", id: robin);
                Check(still && fakeDiscord.Command("SEND_ACTIVITY_JOIN_INVITE").GetProperty("args").GetProperty("user_id").GetString() == "11" && await Until(() => tab.View.DiscordAsk == ""), "the yes is for that one only");
                fakeDiscord.Json(new { evt = "ACTIVITY_JOIN_REQUEST", data = new { user = new { id = "13", username = "Sam" } } });
                await Until(() => tab.View.DiscordAsk.StartsWith("13.")); Do("discordno", id: tab.View.DiscordAsk);
                bool refused = fakeDiscord.Command("CLOSE_ACTIVITY_REQUEST").GetProperty("args").GetProperty("user_id").GetString() == "13";
                fakeDiscord.Json(new { evt = "ACTIVITY_JOIN_REQUEST", data = new { user = new { id = "13", username = "Sam" } } });
                Check(refused && fakeDiscord.Command("CLOSE_ACTIVITY_REQUEST").GetProperty("args").GetProperty("user_id").GetString() == "13" && tab.View.DiscordAsk == "", "a no is a no, also when asked again at once");
                await End();
                Check(DiscordTests.Activity(fakeDiscord.Command("SET_ACTIVITY")).ValueKind == System.Text.Json.JsonValueKind.Null, "the game is closed: the card goes");
                fakeDiscord.Json(new { evt = "ACTIVITY_JOIN", data = new { secret = DiscordWords.Secret(alex, Secret('D')) } });
                Check(await Until(() => tab.View.InviteId.Length > 0) && Games().Length == 0, "a Join is offered as an invite, and starts nothing by itself: " + tab.View.InviteFrom);
                fakeDiscord.Json(new { evt = "ACTIVITY_JOIN", data = new { secret = "os2|a|1.2.3.4:5||K7Q2P" } });
                Check(await Until(() => File.Exists(P("config", "discord_join.txt"))) && File.ReadAllText(P("config", "discord_join.txt")).StartsWith("a 1.2.3.4:5 - K7Q2P "), "a Join of the official lobby waits for the game's next start");
                File.Delete(P("config", "discord_join.txt"));
                Do("discordcard"); Check(await Until(() => !tab.View.Discord) && fakeDiscord.Closed(), "switched off: the link is closed");
                Do("discordcard"); await Task.Delay(300); Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_DISCORD", null);
            }

            if (Part("fail"))
            {
                // ---- the rest with a game that starts at once
                Fresh(",\"History\":[{\"Name\":\"Alex\",\"Code\":\"" + alex + "\",\"How\":\"private\",\"Seen\":\"2026-12-02T20:00:00Z\"}]"); await Meet();
                Put(P("fail"), "");
                string second = await Bring(Secret('B'), 1200); started = tab.View.Started; string saved = Saved(); int recent = tab.View.Recent.Count; string at = tab.View.Recent[0].Detail;
                Do("accept", id: second);
                Check(await Until(() => tab.View.Message.Contains("did not start"), 15) && tab.View.Started == started && tab.View.InviteId == second && tab.View.Recent.Count == recent && tab.View.Recent[0].Detail == at && !Saved().Contains(Secret('B')), "a game that fails to start: it is said, the invite can be used again, nothing is noted as played");
                Do("host"); await Until(() => tab.View.Message.Contains("Starting the game"), 10);
                Check(await Until(() => tab.View.Message.Contains("did not start"), 15) && tab.View.Running == "" && !Saved().Contains("\"Key\": \"p-"), "a lobby that fails to start: none is said to run, its secret is gone");
                File.Delete(P("fail"));

                // ---- an update of the game begins while a question is open; what was pressed is not what is there any more
                string update = P("config", "update-game-build.pending");
                hold = true; Do("join", "Alex", code: alex); bool asked = await Until(() => tab.View.Ask != null, 15); Put(update, "x");
                tab.Send(new FriendsCommand { Op = "answer", Id = tab.View.Ask!.Id.ToString(), Yes = true }); hold = false;
                Check(asked && await Until(() => tab.View.Message.Contains("update is not finished"), 10) && !GameStart.Running(), "an update begins while a question is open: no game is started into it");
                File.Delete(update);
                Do("again", note: "private"); await Task.Delay(4000);
                Check(!GameStart.Running() && tab.View.Message.Contains("changed just now"), "REJOIN or HOST AGAIN pressed as another one than it is by now: nothing is done");
                Do("join", "Alex", code: FriendsCommand.NoCode); await Task.Delay(3000);
                Check(!GameStart.Running() && tab.View.Message.Contains("changed just now"), "JOIN on a row shown without an address, which has one by now: nothing is done");
                Do("join", "Alex", code: moved); bool look = await Until(() => tab.View.Message.Contains("changed just now")); Do("invite", "Alex", code: moved); await Task.Delay(300); Do("host", note: "public"); await Task.Delay(700);
                Check(look && !GameStart.Running() && tab.View.Message.Contains("changed just now"), "JOIN, INVITE or HOST pressed on what the page no longer shows: nothing is done");

                // ---- Discord's own Join waits
                Put(discord, "r auto - 10.13.0.2 " + Unix(-30));
                Do("accept", id: second);
                Check(await Until(() => tab.View.Message.Contains("Join pressed in Discord"), 15) && !GameStart.Running() && File.Exists(discord) && tab.View.InviteId == second, "a Join from Discord waits: no private join goes the wrong way, the file is left to the game: " + tab.View.Message);
                Do("host"); Check(await Until(() => GameStart.Running(), 15), "hosting is not touched by it: the game reads it only when it joins"); await Until(() => !tab.View.Message.Contains("Starting")); await End();
                File.Delete(discord);

                // ---- the friend is changed while a question is open (his invites go with the old address)
                string Played() { foreach (var h in System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(data, "friends.json")))!["History"]!.AsArray()) if ((string)h!["Name"]! == "Alex") return h["Code"] + " " + h["How"] + " " + h["Seen"]; return "none"; }
                string played = Played();
                Clip(alex); hold = true; Do("paste"); asked = await Until(() => tab.View.Ask != null, 15); Do("save", "Alex", code: moved, old: "Alex"); await Until(() => tab.View.Friends[0].Code == moved);
                tab.Send(new FriendsCommand { Op = "answer", Id = tab.View.Ask!.Id.ToString(), Yes = true }); hold = false; await Task.Delay(3000);
                Check(asked && !GameStart.Running() && played == Played(), "a saved friend's copied address, and the friend is changed while the question is open: nothing is joined: " + tab.View.Message);
                // blocked from recent players, where he still has the address of before
                Do("block", "Alex", code: moved); await Task.Delay(400); bool untouched = tab.View.Friends.Count == 1 && tab.View.Message.Contains("changed just now");
                Do("block", "Alex", code: alex); await Until(() => tab.View.Friends.Count == 0); string codes = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(data, "friends.json")))!["BlockedCodes"]!.ToJsonString();
                Check(played.StartsWith(alex) && untouched && codes.Contains(alex) && codes.Contains(moved), "BLOCK on a recent player whose friend entry has another address by now: both addresses are blocked");
                Do("save", "Alex", code: alex, old: "Alex"); await Task.Delay(400); bool gone1 = tab.View.Friends.Count == 0 && tab.View.Message.Contains("nothing was saved");
                Do("save", "Alex", code: alex); await Task.Delay(400);
                Check(gone1 && tab.View.Friends.Count == 0 && tab.View.Blocked.Count == 1 && tab.View.Message.Contains("UNBLOCK"), "an edit that was open meanwhile, or adding him again, does not undo the block: " + tab.View.Message);
                Do("unblock", "Alex"); await Task.Delay(200); Do("save", "Alex", code: alex, room: "den"); await Until(() => tab.View.Friends.Count == 1);
                hold = true; Do("join", "Alex"); asked = await Until(() => tab.View.Ask != null, 15); Put(P("config", "online_rollback.txt"), "off");
                tab.Send(new FriendsCommand { Op = "answer", Id = tab.View.Ask!.Id.ToString(), Yes = true }); hold = false; await Task.Delay(2500);
                Check(asked && !GameStart.Running() && tab.View.Message.Contains("Rollback was turned off"), "rollback is turned off while another question is open: no start with delay netcode that nobody agreed to");
                File.Delete(P("config", "online_rollback.txt"));

                // ---- an invite goes on being repeated only while its lobby runs; its end is its end, not a minute before
                Do("host"); await Until(() => tab.View.Running == "private", 15); await Task.Delay(1500); mute = true; lock (heard) heard.Clear();
                Do("invite", "Alex"); await Until(() => Heard() > 0, 15); await End(); await Task.Delay(300); int sentThen = Heard(); await Task.Delay(4000);
                Check(sentThen is > 0 and < 5 && Heard() == sentThen && tab.View.Message.Contains("no more is sent"), "the lobby closes while its invite is repeated: no more of it is sent (" + Heard() + "): " + tab.View.Message);
                Do("host"); await Until(() => tab.View.Running == "private", 15); await Task.Delay(1500); mute = false;
                tab.Dispose(); procs.Last(p => !p.HasExited).Kill(); await Task.Delay(700);
                string list = Path.Combine(data, "friends.json"); long end = Unix(45);
                var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(list))!; json["KeyUntil"] = DateTimeOffset.FromUnixTimeSeconds(end).UtcDateTime.ToString("o"); json["LastHost"] = false; json["LastCode"] = alex; json["LastRoom"] = Secret('W'); json["LastUntil"] = DateTime.UtcNow.AddSeconds(900).ToString("o"); File.WriteAllText(list, json.ToJsonString());
                Companion(); tab = Tab(); await Until(() => tab.Connected && tab.View.Running == "private", 20); lock (heard) heard.Clear();
                Do("invite", "Alex"); await Until(() => Heard() > 0, 15); string last45; lock (heard) last45 = heard.FirstOrDefault() ?? "";
                Check(last45.EndsWith(" " + end) && GameStart.Running(), "an invite with less than a minute left is still sent, with the same end, also by a companion started anew: " + tab.View.Message); await End();
                bool had = Saved().Contains(Secret('W')); Do("host"); await Until(() => tab.View.Running == "private" && tab.View.LastHost, 15); await Task.Delay(300);
                Check(had && !Saved().Contains(Secret('W')), "another lobby takes the place of one kept for REJOIN: its secret is in neither the list nor the backup"); await End();

                // ---- the invite's end holds for JOIN LOBBY and REJOIN too
                tab.Dispose(); procs.Last().Kill(); procs.Last().WaitForExit();
                Put(Path.Combine(data, "friends.json"), "{\"Version\":2,\"Tray\":true,\"List\":[{\"Name\":\"Alex\",\"Code\":\"" + alex + "\",\"Room\":\"den\"}],\"LastHost\":false,\"LastCode\":\"" + alex + "\",\"LastRoom\":\"" + Secret('R') + "\",\"LastUntil\":\"" + DateTime.UtcNow.AddSeconds(90).ToString("o") + "\",\"LastAt\":\"" + DateTime.UtcNow.ToString("o") + "\"}");
                Companion(); tab = Tab();
                bool ready = await Until(() => tab.Connected && tab.View.Friends.Count == 1 && tab.View.NetState != FriendsState.Checking, 60);
                bool can = ready && tab.View.CanAgain;
                hold = true; Do("again", note: "rejoin");
                bool askedBeforeEnd = await Until(() => tab.View.Ask != null, 10) && tab.View.CanAgain;
                var question = tab.View.Ask;
                bool expired = await Until(() => !tab.View.CanAgain, 100);   // (the same question stays open across the real end)
                bool dropped = await Until(() => !Saved().Contains("p-"), 5);
                bool held = question != null && tab.View.Ask?.Id == question.Id;
                if (question != null) tab.Send(new FriendsCommand { Op = "answer", Id = question.Id.ToString(), Yes = true });
                bool refused = await Until(() => tab.View.Ask == null && tab.View.Message.Contains("expired"), 10);
                hold = false;
                Check(can && askedBeforeEnd && expired && dropped && held && refused && !GameStart.Running(), "REJOIN: offered until the invite's end, not after it, and the secret leaves the list and its backup: " + tab.View.Message);
                Do("again"); await Task.Delay(500); Check(!GameStart.Running(), "a late press on it starts nothing");
                Do("join", "Alex"); await Until(() => GameStart.Running(), 15); await Until(() => Env("SSBU_NET_ROOM").Length > 0);
                Check(Env("SSBU_NET_ROOM") == "den" && Env("OSF_ROUTE") == "menus", "JOIN LOBBY after it: the friend's own room name, and the player picks the room");
                await Until(() => tab.View.Started > 0); await End();
            }

            if (Part("public"))
            {
                // ---- a public lobby is the launcher's to start: it says which game that is
                Fresh(""); publicStart = n => Named(n, 0); await Meet();
                Do("visibility"); await Until(() => tab.View.Public); Do("host");
                Check(await Until(() => tab.View.Message.Contains("started no public lobby")) && publicAsked == 1 && tab.View.Running == "" && !tab.View.CanAgain, "the launcher's start came to nothing: no public lobby is said to run");
                var hand = ByHand(); await Until(() => tab.View.Playing, 15); await Task.Delay(1500); Do("visibility"); await Until(() => !tab.View.Public); Do("rehost");
                Check(await Until(() => tab.View.Message.Contains("not the lobby started from here")) && !hand.HasExited && tab.View.Running == "", "a game opened by hand right after that is not taken for it, and not closed");
                hand.Kill(); hand.WaitForExit(); await Until(() => !tab.View.Playing); Do("visibility"); await Until(() => tab.View.Public);
                publicStart = n => { }; Do("host"); await Until(() => publicAsked == 2); hand = ByHand(); await Task.Delay(2500);
                Check(tab.View.Running == "", "nor is one that is opened while the launcher has not answered yet");
                tab.Dispose(); await Task.Delay(500); publicStart = n => Named(n, ByHand().Id); tab = Tab(); await Until(() => tab.Connected && tab.View.Friends.Count == 1);
                Check(await Until(() => tab.View.Message.Contains("started no public lobby")) && tab.View.Running == "", "the launcher was closed before it answered: the same");
                hand.Kill(); hand.WaitForExit(); await Until(() => !tab.View.Playing);
                Do("host"); Check(await Until(() => tab.View.Running == "public", 15) && tab.View.CanAgain, "the launcher names its game: that is the public lobby: " + tab.View.Message + " asked " + publicAsked);
                Do("rehost"); Check(await Until(() => tab.View.Message.Contains("public already")) && Games().Length == 1, "with it running, another public one is not hosted in its place"); await End(); publicStart = null;
            }

            if (Part("close"))
            {
                // ---- which game is closed
                Fresh(""); await Meet();
                Process Foreign() { var p = Process.Start(new ProcessStartInfo(Path.Combine(other, "build", "ssbu.exe")) { WorkingDirectory = other, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!; procs.Add(p); return p; }
                Put(P("window"), ""); Put(Path.Combine(other, "window"), "");
                Do("host"); await Until(() => tab.View.Running == "private", 15); await Task.Delay(500);
                int ours = Games()[0].Id; var foreign = Foreign(); await Task.Delay(800);
                Do("rehost"); await Until(() => tab.View.Message.Contains("Nothing was closed"), 20);
                Check(Games().Length == 2 && !foreign.HasExited && tab.View.Running == "private", "CLOSE + REHOST with another OpenSmash's game open, which would keep the next lobby from starting: neither is closed: " + tab.View.Message);
                foreach (var g in Games()) if (g.Id == ours) { g.Kill(); g.WaitForExit(); }
                await Until(() => tab.View.Running == ""); await Task.Delay(2500);
                Do("rehost"); await Task.Delay(1500);
                Check(!foreign.HasExited && tab.View.Message.Contains("not the lobby started from here"), "with only the other one open nothing is closed: " + tab.View.Message);
                foreign.Kill(); foreign.WaitForExit(); await Until(() => !tab.View.Playing, 10);
                Do("host"); await Until(() => tab.View.Running == "private", 15); await Task.Delay(500); ours = Games()[0].Id;
                hold = true; Do("rehost"); await Until(() => tab.View.Ask != null); Put(P("stop"), ""); await Until(() => !GameStart.Running()); File.Delete(P("stop")); foreign = Foreign(); await Task.Delay(500);
                tab.Send(new FriendsCommand { Op = "answer", Id = tab.View.Ask!.Id.ToString(), Yes = true }); hold = false; await Task.Delay(2500);
                Check(!foreign.HasExited && Games().Length == 1, "the lobby closed and another game opened while the question stood: that one is left alone");
                foreign.Kill(); foreign.WaitForExit(); await Until(() => !tab.View.Playing, 10);
                Do("host"); await Until(() => tab.View.Running == "private", 15); await Task.Delay(500); ours = Games()[0].Id; string room = Env("SSBU_NET_ROOM");
                Do("rehost"); await Until(() => Games().Length == 1 && Games()[0].Id != ours && Env("SSBU_NET_ROOM") is { Length: > 0 } r && r != room, 30);
                Check(Games().Length == 1 && Games()[0].Id != ours && await Until(() => tab.View.Running == "private"), "with only this lobby open: it is closed, and a new one with a new secret is hosted");

                // ---- the game starts itself again (its settings menu); another game takes its place
                ours = Games()[0].Id; room = Env("SSBU_NET_ROOM"); Put(P("restart"), "");
                await Until(() => Games().Length == 1 && Games()[0].Id != ours); await Task.Delay(3500);
                Check(tab.View.Running == "private" && Games().Length == 1, "a restart from the game's settings is still this lobby");

                // ---- another game of the same folder, and a companion that is started anew: an address file alone proves nothing
                ours = Games()[0].Id; string hers = Env("SSBU_NET_ROOM"); bool noted = hers.StartsWith("p-") && Saved().Contains(hers) && File.ReadAllText(P("netplay_address.txt")).Contains(hers); tab.Dispose(); procs.Last(p => !p.HasExited && p.ProcessName == "dotnet").Kill(); var twin = ByHand(); await Task.Delay(800);
                File.SetLastWriteTimeUtc(P("netplay_address.txt"), DateTime.UtcNow);
                Companion(); tab = Tab(); await Until(() => tab.Connected && tab.View.Running == "private", 20); Do("rehost"); await Task.Delay(2500);
                Check(Games().Length == 2 && !twin.HasExited && tab.View.Message.Contains("Nothing was closed"), "started anew with a second game of the same folder: neither is closed: " + tab.View.Message);
                foreach (var g in Games()) if (g.Id == ours) { g.Kill(); g.WaitForExit(); }
                await Task.Delay(4000); File.SetLastWriteTimeUtc(P("netplay_address.txt"), DateTime.UtcNow); Do("rehost"); await Task.Delay(2000);
                Check(!twin.HasExited && tab.View.Running == "" && tab.View.Message.Contains("not the lobby started from here"), "the lobby's game is gone, the other one is not taken for it: " + tab.View.Message);
                Check(noted && await Until(() => !Saved().Contains(hers) && !Saved().Contains("busy") && !File.ReadAllText(P("netplay_address.txt")).Contains(hers), 10) && !twin.HasExited, "and its secret does not wait for the other one's end");
                tab.Dispose(); procs.Last(p => !p.HasExited && p.ProcessName == "dotnet").Kill(); await Task.Delay(500); Companion(); tab = Tab(); await Until(() => tab.Connected && tab.View.Playing, 20); await Task.Delay(2500); Do("rehost"); await Task.Delay(2000);
                Check(!twin.HasExited && tab.View.Running == "", "nor by a companion started anew once more");
                twin.Kill(); twin.WaitForExit(); await Until(() => !tab.View.Playing, 10); Do("host"); await Until(() => tab.View.Running == "private", 15); await Task.Delay(500); ours = Games()[0].Id;
                tab.Dispose(); procs.Last(p => !p.HasExited && p.ProcessName == "dotnet").Kill(); await Task.Delay(500); Companion(); tab = Tab(); await Until(() => tab.Connected && tab.View.Running == "private", 20);
                Put(P("restart"), ""); await Until(() => Games().Length == 1 && Games()[0].Id != ours); ours = Games()[0].Id; await Task.Delay(4500); Do("rehost");
                Check(await Until(() => tab.View.Message.Contains("started during this game"), 10) && Games().Length == 1 && Games()[0].Id == ours && tab.View.Running == "private", "the lobby's own game is known again after that, also when it then restarted from its settings; its netplay is checked only after it, so nothing is closed: " + tab.View.Message);
                await End(); Check(await Until(() => tab.View.NetState != FriendsState.Checking, 60), "it is checked then"); Do("host"); await Until(() => tab.View.Running == "private", 15); await Task.Delay(500);

                // ---- nothing is closed when the next lobby cannot be hosted
                await Until(() => tab.View.Running == "private"); ours = Games()[0].Id; string update = P("config", "update-game-build.pending");
                bool Same() => Games().Length == 1 && Games()[0].Id == ours && tab.View.Running == "private";
                Put(update, "x"); hold = true; Do("rehost");
                Check(await Until(() => tab.View.Message.Contains("update is not finished")) && tab.View.Ask == null && Same(), "an update waits: CLOSE + REHOST asks nothing and closes nothing");
                File.Delete(update); Do("rehost"); await Until(() => tab.View.Ask != null); Put(update, "x"); tab.Send(new FriendsCommand { Op = "answer", Id = tab.View.Ask!.Id.ToString(), Yes = true }); await Task.Delay(1500);
                Check(tab.View.Message.Contains("update is not finished") && Same(), "an update begins while the question is open: the lobby stays"); File.Delete(update);
                Do("rehost"); await Until(() => tab.View.Ask != null); int q1 = tab.View.Ask!.Id; Do("visibility"); await Until(() => tab.View.Public); tab.Send(new FriendsCommand { Op = "answer", Id = q1.ToString(), Yes = true }); await Task.Delay(1500);
                Check(tab.View.Message.Contains("changed meanwhile") && Same(), "private was changed to public while the question was open: the lobby stays");
                Do("rehost"); await Task.Delay(1000);
                Check(tab.View.Message.Contains("start from the launcher") && tab.View.Ask == null && Same(), "public, and no launcher that can host it: the lobby stays"); hold = false;

                // ---- with one that can. It is busy for as long as its game runs, and a moment longer
                tab.Dispose(); Process theirs = null;
                publicStart = n => { tab.Send(new FriendsCommand { Op = "busy", Yes = true }); theirs = ByHand(); Named(n, theirs.Id); _ = Task.Run(async () => { await theirs.WaitForExitAsync(); await Task.Delay(1500); tab.Send(new FriendsCommand { Op = "busy", Yes = false }); }); };
                tab = Tab(); await Until(() => tab.Connected && tab.View.Friends.Count == 1); Do("rehost");
                Check(await Until(() => tab.View.Running == "public", 30) && Games().Length == 1 && Games()[0].Id == theirs!.Id && theirs.Id != ours, "from private to public: the one is closed, the other hosted by the launcher: " + tab.View.Message);
                Do("visibility"); await Until(() => !tab.View.Public); Do("rehost");
                Check(await Until(() => tab.View.Running == "private", 30) && theirs.HasExited && Games().Length == 1, "and back again, though the launcher is busy until its game has ended: " + tab.View.Message);
                await End(); File.Delete(P("window")); publicStart = null;
            }

            if (part == "classic")
            {
                string route = Path.Combine(app, "route");
                var list = new StringBuilder("stamp\n");
                foreach (string partName in new[] { GameStart.RouteFile, "menu.lua", "osf_menu.dll", "osf_lobby.dll" })
                {
                    string path = Path.Combine(route, partName);
                    Put(path, "test");
                    list.Append(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) + " route\\" + partName + "\n");
                }
                Put(Path.Combine(app, "built.txt"), list + "whole\n");
                Check(GameStart.SupportsArena(route), "stand-in route can offer both hosting modes");
                Fresh(""); await Meet();
                Do("classic");
                bool hosted = await Until(() => tab.View.Running == "private" && Env("SSBU_NET_HOST") == "1", 15);
                string room = Env("SSBU_NET_ROOM");
                Check(hosted && Friends.IsSecret(room) && !Friends.Arena(room) && Env("OSF_LOBBY") == ""
                    && Env("SSBU_NET_RELAY") == "", "Classic uses the original private host even with the arena add-in present");
                await End();
                Check(await Until(() => tab.View.CanAgain && tab.View.LastClassic), "remember Classic after the game ends");
                Do("again", note: "private", id: tab.View.LastRevision.ToString());
                Check(await Until(() => tab.View.Running == "private" && Env("SSBU_NET_HOST") == "1"
                    && Env("SSBU_NET_ROOM") != room && Friends.IsSecret(Env("SSBU_NET_ROOM")) && !Friends.Arena(Env("SSBU_NET_ROOM")), 15),
                    "Host Again uses a fresh Classic lobby with the arena add-in present");
                await End();
            }

            if (Part("voice"))
            {
                Fresh(""); await Meet();
                Do("host");
                if (!await Until(() => tab.View.VoiceRoom.Length > 0, 15))
                    throw new InvalidOperationException("The stand-in host did not offer voice: " + tab.View.Message);
                string roomId = tab.View.VoiceRoom;
                Do("groupjoin", id: roomId);
                Check(await Until(() => tab.View.GroupOn), "host explicitly joins lobby voice");
                Do("groupmute", id: roomId);
                Check(await Until(() => tab.View.GroupMuted), "lobby microphone muted");
                Do("groupmute", id: roomId);
                // The pipe processes commands in order. A later command gives us an observable barrier.
                Do("call", "Alex");
                bool busy = await Until(() => tab.View.Message.Contains("Leave lobby voice"));
                Check(busy && tab.View.GroupMuted, "a second MUTE from the same view keeps the microphone muted");

                Do("groupunmute", id: roomId);
                Check(await Until(() => !tab.View.GroupMuted), "explicit UNMUTE reopens the microphone");
                Do("groupleave", id: roomId);
                Check(await Until(() => !tab.View.GroupOn), "leaving voice closes the group");
                Do("groupjoin", id: roomId);
                Do("groupmute", id: "expired");
                bool processed = await Until(() => tab.View.Message.Contains("lobby changed"));
                Check(processed && !tab.View.GroupOn, "a queued JOIN from before LEAVE cannot reopen the microphone");
                roomId = tab.View.VoiceRoom;
                Do("groupjoin", id: roomId);
                Check(await Until(() => tab.View.GroupOn), "a fresh JOIN works after LEAVE");
                Do("groupmute", id: roomId);
                Check(await Until(() => tab.View.GroupMuted), "mute before recovery");

                tab.Dispose();
                var companion = procs.Last();
                companion.Kill();
                companion.WaitForExit();
                Companion(); tab = Tab();
                Check(await Until(() => tab.Connected && tab.View.Running == "private"), "Friends recovers its running private host");
                string recovered = tab.View.VoiceRoom;
                Check(recovered.Length > 0 && recovered != roomId && await Until(() => tab.View.GroupOn),
                    "a recovered host has a fresh room, and the voice the player turned on comes back by itself");
                Check(tab.View.GroupMuted, "restored voice stays muted across a companion restart");
                if (recovered.Length > 0)
                {
                    Do("groupleave", id: recovered);
                    Check(await Until(() => !tab.View.GroupOn && tab.View.VoiceRoom != recovered), "leaving closes it");
                    Do("groupjoin", id: roomId);
                    Check(await Until(() => tab.View.Message.Contains("lobby changed")) && !tab.View.GroupOn, "old JOIN cannot reopen voice");
                    Do("groupjoin", id: tab.View.VoiceRoom);
                    Check(await Until(() => tab.View.GroupOn && tab.View.GroupMuted), "new JOIN preserves mute on the recovered host");
                    Do("groupunmute", id: tab.View.VoiceRoom);
                    Check(await Until(() => !tab.View.GroupMuted), "explicit unmute after rejoin");
                }
                await End();
                Check(!tab.View.GroupOn && tab.View.VoiceRoom.Length == 0, "game exit clears lobby voice");
            }

            if (Part("proof"))
            {
                // ---- what proves rollback
                if (Directory.Exists(data)) foreach (var f in Directory.GetFiles(data).Where(f => !Path.GetFileName(f).StartsWith("friends"))) File.Delete(f);
                Fresh(""); await Task.Delay(500);
                Put(P("build", "play.log"), "[rb] online: agreed after 0.4 s (input delay 3)\n");   // (an older match's log)
                Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_SLOW", "1500"); Companion(); Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_SLOW", null);
                tab = Tab(); await Until(() => tab.Connected, 20); await Until(() => tab.View.NetState == FriendsState.Unverified, 60); bool Proven() => File.Exists(Path.Combine(data, "proven.txt"));
                Put(P("quiet"), ""); Do("host"); await Until(() => tab.View.Running == "private", 15); await End(); File.Delete(P("quiet")); await Task.Delay(3000);
                Check(!Proven(), "a match without rollback proves nothing, whatever an older log said");
                Do("host"); await Until(() => tab.View.Running == "private", 15); Put(P("stop"), ""); await Until(() => !GameStart.Running()); File.Delete(P("stop"));
                var late = Process.Start(new ProcessStartInfo("cmd.exe", "/c \"" + GameStart.Command + " > build\\play.log 2>&1\"") { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true }); procs.Add(late!);
                await Task.Delay(4000); await End(); await Task.Delay(3000);
                Check(!Proven(), "nor does the log of a game started by hand right after it");
                Put(P("quiet"), ""); Do("host"); await Until(() => tab.View.Running == "private", 15); Put(P("stop"), ""); await Until(() => !GameStart.Running()); await Task.Delay(250);
                Put(P("build", "play.log"), "[rb] online: agreed after 0.4 s (input delay 3)\n"); File.Delete(P("stop")); File.Delete(P("quiet")); await Until(() => !tab.View.Playing); await Task.Delay(3000);
                Check(!Proven(), "nor that of one that came and went before the end was looked at (which is 1.5 s late here)");
                Do("host"); await Until(() => tab.View.Running == "private", 15); await End();
                Check(await Until(Proven, 20), "a match of this lobby's own game with rollback does");
            }

        }
        finally
        {
            Put(P("stop"), ""); Put(Path.Combine(other, "stop"), "");
            tab?.Dispose();
            foreach (var p in procs) try { if (!p.HasExited) p.Kill(); } catch { }
            for (int i = 0; i < 50 && GameStart.Running(); i++) await Task.Delay(100);
            await Task.Delay(500);
            try { Directory.Delete(box, true); } catch { }
        }
        Console.WriteLine(bad == 0 ? "ALL PASS" : bad + " FAILED");
        return bad == 0 ? 0 : 1;
    }
}
