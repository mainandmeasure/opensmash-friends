// The part "steam" of the tests (Program.cs): Steam's names, who is added by themselves, keys, who tells a host, and the modded
// fighters. A companion of its own on a made-up OpenSmash folder with the stand-in game, a made-up Steam folder and a stand-in
// for the launcher's tools\os_mods.py. Run it through apart.py. Nothing of the real Steam is read or opened.
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenSmash.FriendsCore;

static class Steams
{
    static int bad;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) bad++; }
    static async Task<bool> Until(Func<bool> what, double seconds = 12) { for (int i = 0; i < seconds * 20; i++) { if (what()) return true; await Task.Delay(50); } return what(); }
    const ulong Base = 76561197960265728UL;
    const string Tool = """
        import json, os, sys
        root = os.path.dirname(os.path.dirname(os.path.abspath(__file__))); op = " ".join(sys.argv[1:])   # stands in for: hdr-only
        open(os.path.join(root, "calls.txt"), "a").write(op + "\n")
        hdr, mods = os.path.join(root, "dump", "hdr"), os.path.join(root, "mods")
        def say(**r): print("RESULT " + json.dumps(r)); sys.exit(0 if r["ok"] else 1)
        if os.path.exists(os.path.join(root, "failmods")) and op != "hdr-check": say(ok=False, error="the disk is full")
        if op == "hdr-only off" and os.path.exists(os.path.join(root, "failoff")): say(ok=False, error="the disk is full")
        if op == "hdr-check": say(ok=True, newer=os.path.exists(os.path.join(root, "newer")))
        if op == "hdr-update": os.remove(os.path.join(root, "newer"))
        if op == "hdr-download":
            print("LOG downloading 40%")
            for d in (hdr, *[os.path.join(mods, m) for m in ("hdr", "hdr-assets", "hdr-stages")]): os.makedirs(d, exist_ok=True)
            open(os.path.join(hdr, "installed.json"), "w").write("{}")
        if op.startswith("hdr-only"): open(os.path.join(mods, "mods.json"), "w").write(json.dumps({"hdr_only": {}} if op.endswith("on") else {"hdr_only": None}))
        if op == "hdr-ready": say(ok=True, ready=os.path.exists(os.path.join(root, "made.txt")))
        if op == "build": open(os.path.join(root, "made.txt"), "w").write("x")
        say(ok=True, newer=False)
        """;

    public static async Task<int> Run(string app, string fake, bool accounts = false)
    {
        string box = Path.Combine(Path.GetTempPath(), "friends steam " + Guid.NewGuid().ToString("N")[..6]), root = Path.Combine(box, "Open Smash"), data = Path.Combine(box, "data"), steam = Path.Combine(box, "Steam");
        string P(params string[] parts) => Path.Combine(new[] { root }.Concat(parts).ToArray());
        void Put(string file, string text) { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, text); }
        int port = 41000 + Random.Shared.Next(2000);
        foreach (var (k, v) in new[] { ("DIR", data), ("PORT", port.ToString()), ("QUIET", "1"), ("TICK", "1000"), ("STEAM", steam + "|1000") }) Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_" + k, v);
        string python = Environment.GetEnvironmentVariable("PATH")!.Split(';').Select(d => Path.Combine(d.Trim('"', ' '), "python.exe")).First(f => !f.Contains("WindowsApps") && File.Exists(f));
        string Vdf(params (uint Id, string Name)[] all) => "\"UserLocalConfigStore\"\n{\n\t\"friends\"\n\t{\n\t\t\"PersonaName\"\t\t\"Marky Steam\"\n" + string.Concat(all.Select(a => $"\t\t\"{a.Id}\"\n\t\t{{\n\t\t\t\"name\"\t\t\"{a.Name}\"\n\t\t}}\n")) + "\t}\n}\n";
        string Code(int last) => Friends.RoomCode(IPAddress.Parse("127.0.0." + last), 39420);
        string Is(uint id) => (Base + id).ToString();

        var card = Friends.ReadCard(Friends.Card("Marky Steam", Code(9), Base + 1000)); var plain = Friends.ReadCard(Friends.Card("Marky", Code(9), 0));
        Check(card == ("Marky Steam", Code(9), Base + 1000) && plain == ("Marky", Code(9), 0UL), "a friend code carries the Steam account, or none");
        Check(Friends.SteamSelf(Vdf((5, "PersonaName"))) == "Marky Steam" && Friends.SteamFriends(Vdf((5, "A \\\"b\\\""), (1000, "me")), 1000) is [("A \"b\"", Base + 5)], "Steam's own file: the player's name and list");

        Put(Path.Combine(steam, "userdata", "1000", "config", "localconfig.vdf"), Vdf((2001, "Alex S"), (2003, "Cy"), (2004, "Dan"), (2005, "Eve"), (2006, "Flo"), (2007, "Gil")));
        foreach (var f in Directory.GetFiles(fake)) { Directory.CreateDirectory(P("build")); File.Copy(f, P("build", Path.GetFileName(f)), true); }
        Put(P("OpenSmash.exe"), "x"); Put(P("config", "version.ini"), "1"); Put(P("config", "launcher.ini"), "[opensmash]\nupnp_warn = off\n"); Put(P("config", "online_name.txt"), "Marky");
        Put(P("build", "python_path.txt"), python);
        Put(Path.Combine(data, "friends.json"), "{\"Version\":2,\"Tray\":true,\"List\":[{\"Name\":\"Alex\",\"Code\":\"" + Code(2) + "\"},{\"Name\":\"Zoe\",\"Code\":\"" + Code(3) + "\"}],\"Blocked\":[\"Gil\"]}");

        var lists = new Friends(); lists.List.Add(new Friend { Name = "Sure", Code = Code(7) }); lists.List.Add(new Friend { Name = "Unsure", Code = Code(8), By = "Sure", Note = "n" });
        Check(lists.Export(true) is var copied && copied.Contains(Code(7)) && copied.Contains("Unsure") && !copied.Contains(Code(8)), "a copied list leaves out the addresses that nobody has confirmed");
        Put(Path.Combine(box, "old.json"), "{\"Version\":2,\"List\":[{\"Name\":\"Old\",\"NotSteam\":" + Is(5) + "}]}"); Check(Friends.Load(Path.Combine(box, "old.json")).List is [{ NotTheirs: [Base + 5] }], "a list with one refused account, as it was kept before, is read");
        Friend Saved(string name) { try { return Friends.Load(Path.Combine(data, "friends.json")).List.FirstOrDefault(f => f.Name == name); } catch (IOException) { return null; } }

        var me = new IPEndPoint(IPAddress.Loopback, port);
        var heard = new List<(int From, string Kind, string Text)>();
        var peers = new[] { 2, 3, 4, 5, 6 }.ToDictionary(n => n, n => new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0." + n), port)));
        var got = new HashSet<string>(); bool over = false; var here = new HashSet<int> { 2, 3 }; int ids = 0;
        string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
        foreach (var (n, u) in peers)
            _ = Task.Run(async () => { while (!over) try {
                var r = await u.ReceiveAsync(); var t = Encoding.UTF8.GetString(r.Buffer).Split(' ');
                if (t[0] == "OSF2" && t[1] == "ack") lock (heard) heard.Add((n, "ack", t[3]));
                if (t[0] == "OSF3" && t[1] is "here" or "away" or "plays") lock (heard) heard.Add((n, t[1], ""));
                if (t[0] != "OSF3" || t.Length < 4 && t[1] != "got") continue;
                if (t[1] == "got") { lock (heard) got.Add(t[2]); continue; }
                lock (heard) heard.Add((n, t[1], Encoding.UTF8.GetString(Convert.FromBase64String(t[3]))));
                u.Send(Encoding.UTF8.GetBytes("OSF3 got " + t[2] + " " + (t[1] == "in" ? B64("Alex At Game") : "ok")), me);
            } catch (ObjectDisposedException) { return; } catch (SocketException) { } });
        _ = Task.Run(async () => { while (!over) { lock (here) foreach (int n in here) try { peers[n].Send(Encoding.UTF8.GetBytes("OSF1 ping idle"), me); } catch (Exception) { } await Task.Delay(1000); } });
        string Word(int from, string kind, string text) { string id = (0xA000 + ++ids).ToString("X16"); peers[from].Send(Encoding.UTF8.GetBytes("OSF3 " + kind + " " + id + " " + B64(text)), me); return id; }
        bool Got(string id) { lock (heard) return got.Contains(id); }
        string[] Lines() { lock (heard) return heard.Where(h => h.From == 2 && (h.Kind is "who" or "know")).Select(h => h.Kind + " " + h.Text.Replace("\n", "|")).ToArray(); }
        string[] Heard(int from, string kind) { lock (heard) return heard.Where(h => h.From == from && h.Kind == kind).Select(h => h.Text).ToArray(); }

        FriendsClient tab = null; bool download = false, them = false; int asked = 0, seenAsk = 0; Process one = null;
        FriendRow Row(string name) => tab.View.Friends.FirstOrDefault(f => f.Name == name);
        void Do(string op, string name = "", string id = "", string code = "") => tab.Send(new FriendsCommand { Op = op, Name = name, Id = id, Code = code });
        string Shared(string file) { using var r = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); return r.ReadToEnd(); }   // (looked at while the stand-in tool writes: it must not be shut out)
        string[] Calls() { try { return Shared(P("calls.txt")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); } catch (IOException) { return Array.Empty<string>(); } }
        void NoCalls() => File.Delete(P("calls.txt"));
        bool Restored()
        {
            try { return Shared(P("mods", "mods.json")).Trim() == "{\"hdr_only\": null}"; }
            catch (IOException) { return false; } // the stand-in tool may still be writing
        }
        string Room() { try { using var s = new StreamReader(new FileStream(P("build", "play.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite)); return s.ReadToEnd().Split('\n').FirstOrDefault(l => l.StartsWith("ENV SSBU_NET_ROOM="))?[18..].Trim() ?? ""; } catch (IOException) { return ""; } }
        async Task End() { Put(P("stop"), ""); await Until(() => !GameStart.Running()); await Task.Delay(300); File.Delete(P("stop")); await Until(() => !tab.View.Playing); }
        async Task<bool> Starts() => await Until(() => GameStart.Running() && tab.View.Playing && Room().Length > 0, 20);
        async Task<string> Bring(string room)
        {
            // A failed join leaves its invite available for retry. Only accept the next room's new ID.
            string previous = tab.View.InviteId;
            for (int i = 0; i < 40; i++)
            {   // (another lobby within 30 s of the last is held back)
                peers[2].Send(Encoding.UTF8.GetBytes("OSF2 invite " + (0xB000 + ++ids).ToString("X16") + " " + room + " " + DateTimeOffset.UtcNow.AddMinutes(20).ToUnixTimeSeconds()), me);
                string arrived = "";
                if (await Until(() => (arrived = tab.View.InviteId).Length > 0 && arrived != previous, 1)) return arrived;
            }
            throw new TimeoutException("The next distinct Steam test invite did not arrive.");
        }
        try
        {
            var psi = new ProcessStartInfo("dotnet") { UseShellExecute = false };
            foreach (var a in new[] { Path.Combine(app, "OpenSmash.Friends.dll"), "--root", root, "--addon", box }) psi.ArgumentList.Add(a);
            one = Process.Start(psi);
            tab = new FriendsClient(() => new FriendsCommand { Op = "hello", Root = root }, () =>
            {
                if (tab?.View.Ask is not { } a || a.Id == seenAsk) return;
                seenAsk = a.Id; if (a.Yes == "Download") asked++;
                tab.Send(new FriendsCommand { Op = "answer", Id = a.Id.ToString(), Yes = a.Yes == "It is them" ? them : a.Yes != "Download" || download });
            });
            await Until(() => tab.Connected && tab.View.Friends.Count == 2, 20);

            // ---- names
            Check(await Until(() => tab.View.MyName == "Marky Steam"), "this player is called what Steam calls them");
            Check(await Until(() => Heard(2, "who").Length > 0) && Heard(2, "who")[0] == Is(1000) + "\nMarky Steam\nMarky", "a friend who is there is told the account, its name and the game's");
            string w = Word(2, "who", Is(2001) + "\nWhatever\nAlex At Game");
            FriendRow Asks(string code, string what) => tab.View.Recent.FirstOrDefault(r => r.Code == code && r.Detail.StartsWith(what));
            Check(await Until(() => Got(w)) && await Until(() => Asks(Code(2), "their Steam account?") is { Ask.Length: > 0 }) && Row("Alex") is { SteamId: Base + 2001, AddSteam: false }, "a friend's PC names an account of this player's Steam list: that is its word, so it is asked about and nothing else changes");
            Do("steamfind"); await Until(() => tab.View.SteamAsked && tab.View.SteamFind); await Task.Delay(2500); Word(2, "meet", Is(2003) + "\n" + Code(5)); await Task.Delay(500);
            Check(Heard(2, "know").Length == 0 && Row("Cy") == null, "until the yes: this player's Steam list is not told, and they introduce nobody");
            Check(Row("Alex") is { SteamName: "Alex S" } questioned && questioned.SteamAsk == Asks(Code(2), "their Steam account?")!.Ask && tab.View.SteamHow.Contains("confirm which Steam account is Alex's"), "the same question is on the friend's own row, and the Steam page says that finding friends waits for it");
            Do("befriend", "Alex", Guid.NewGuid().ToString("N"), Code(2)); await Until(() => tab.View.Message.Contains("changed just now")); Check(Row("Alex S") == null && Asks(Code(2), "their Steam account?") != null, "a yes to a question that is not open any more does nothing");
            Do("steamfind"); await Until(() => !tab.View.SteamFind); Do("befriend", "Alex", Asks(Code(2), "their Steam account?")!.Ask, Code(2));
            Check(await Until(() => Row("Alex S") is { SteamId: Base + 2001, AddSteam: false }), "yes: they are called what Steam calls them here");
            Check(Row("Alex S")!.SteamAsk == "" && tab.View.SteamHow.Contains("is off") && tab.View.Steam.First(f => f.SteamId == Base + 2001) is { State: "FRIEND", Up: true } && tab.View.Steam.Any(f => f.State == ""), "after the yes nothing is asked any more, and the Steam list shows who is a friend already");
            await Task.Delay(2500); Check(Heard(2, "know").Length == 0, "and with finding Steam friends off the list still goes nowhere"); Do("steamfind"); await Until(() => tab.View.SteamFind);
            // (an account that a friend's PC names stays a claim: editing something else does not confirm it, and each no counts)
            Word(3, "who", Is(2004) + "\nDan\nx"); await Until(() => Asks(Code(3), "their Steam account?") is { Ask.Length: > 0 });
            tab.Send(new FriendsCommand { Op = "save", Name = "Zoe", Old = "Zoe", Code = Code(3), Note = "plays Link", SteamId = Base + 2004 }); Check(await Until(() => Saved("Zoe") is { Note: "plays Link" }) && Saved("Zoe") is { Claimed: true, SteamId: Base + 2004 }, "a note written for a friend does not confirm the account their PC named");
            Do("refuse", "Zoe", Asks(Code(3), "their Steam account?")!.Ask, Code(3)); await Until(() => Row("Zoe") is { SteamId: 0 }); Word(3, "who", Is(2005) + "\nEve\nx"); await Until(() => Asks(Code(3), "their Steam account?") is { Ask.Length: > 0 });
            Do("refuse", "Zoe", Asks(Code(3), "their Steam account?")!.Ask, Code(3)); await Until(() => Row("Zoe") is { SteamId: 0 }); Word(3, "who", Is(2004) + "\nDan\nx"); Word(3, "who", Is(2005) + "\nEve\nx"); await Task.Delay(600);
            Check(Asks(Code(3), "their Steam account?") == null && Row("Zoe") is { SteamId: 0 }, "two accounts that were said not to be theirs: neither is asked about again");
            tab.Send(new FriendsCommand { Op = "save", Name = "Card Pal", Code = Code(7), SteamId = Base + 3500, Claim = true }); Check(await Until(() => Saved("Card Pal") is { SteamId: Base + 3500, Claimed: true }), "the account in a copied friend code is a claim, not a fact"); Do("remove", "Card Pal"); await Until(() => Row("Card Pal") == null);
            Word(3, "who", Is(2001) + "\nAlex S\nx"); Word(3, "who", Is(1000) + "\nMe\nx"); Word(3, "who", "12\nMe\nx"); string stranger = Word(4, "who", Is(2004) + "\nDan\nx"); await Task.Delay(600);
            Check(Row("Zoe") is { SteamId: 0 } && !Got(stranger), "somebody else's account, mine, or none at all is not taken, and a stranger is not heard");
            Word(3, "who", Is(3001) + "\nZoe Two\nzoeplays"); Check(await Until(() => Row("Zoe Two") is { SteamId: Base + 3001, AddSteam: true }), "one that is not on this player's Steam list: their name for it, and ADD ON STEAM");
            tab.Send(new FriendsCommand { Op = "save", Name = "Zed", Old = "Zoe Two", Code = Code(3) }); await Until(() => Row("Zed") != null); Word(3, "who", Is(3001) + "\nZoe Three\nzoeplays"); await Task.Delay(500);
            Check(Row("Zed") != null && Row("Zoe Three") == null, "a name that this player chose stays");

            // ---- who is added by themselves
            Check(await Until(() => Heard(2, "know").Length > 0) && Heard(2, "know")[0].Split('.') is [_, "0", "1", var list] && list.Length == 48 && list.Contains(2003.ToString("X8")), "a friend who is on the Steam list too is told whose accounts are on it");
            Check(Heard(3, "know").Length == 0 && Heard(4, "who").Length == 0, "nobody else is");
            Word(3, "meet", Is(2003) + "\n" + Code(5)); string m4 = Word(4, "meet", Is(2003) + "\n" + Code(5)); Word(2, "meet", Is(9999) + "\n" + Code(5)); Word(2, "meet", Is(2007) + "\n" + Code(5)); Word(2, "meet", Is(2003) + "\nnonsense"); await Task.Delay(800);
            Check(tab.View.Friends.Count == 2 && !Got(m4), "introduced by one who is not on the Steam list, by a stranger, an account that is not on it, a blocked name, a broken address: nobody is added");
            Word(2, "meet", Is(2003) + "\n" + Code(5)); Check(await Until(() => Row("Cy") is { SteamId: Base + 2003 } c && c.Code == Code(5)), "a Steam friend introduced by a friend of both is added by themselves");
            Word(2, "meet", Is(2003) + "\n" + Code(6)); await Task.Delay(400); Check(Row("Cy")!.Code == Code(5), "an address that is known is not changed by that");
            lock (here) here.Add(5); await Until(() => Row("Cy")!.Up); await Task.Delay(1500); int Personal() => new[] { "who", "key", "know", "pic", "msg", "call", "here", "away", "plays" }.Sum(k => Heard(5, k).Length);
            Check(Row("Cy")!.Detail.Contains("address from Alex S's PC") && Personal() == 0, "the entry says whose PC gave the address, and only the online status goes there: " + string.Join(", ", new[] { "who", "key", "know", "pic", "msg", "call", "here", "away", "plays" }.Where(k => Heard(5, k).Length > 0)));
            // (what comes from there is not shown as theirs)
            using (UdpClient lobby2 = new(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 39420)), lobby5 = new(new IPEndPoint(IPAddress.Parse("127.0.0.5"), 39420)))
            {
                Do("enter"); bool sure = await Until(() => lobby2.Available > 0); await Task.Delay(1000); Check(sure && lobby5.Available == 0, "a friend's address is asked for a lobby, one that nobody has confirmed is not");
            }
            string say = Word(5, "msg", "psst"), ring = Word(5, "call", "00000000000000C5"); peers[5].Send(Encoding.UTF8.GetBytes("OSF2 invite 000000000000B501 p-" + new string('Q', 20) + " " + DateTimeOffset.UtcNow.AddMinutes(20).ToUnixTimeSeconds()), me);
            Check(await Until(() => Asks(Code(5), "is it really them?") is { Ask.Length: > 0 }) && !Got(say) && !Got(ring) && tab.View.InviteId == "" && tab.View.CallId == "" && Row("Cy") is { Unread: 0 } && Heard(5, "ack").Length == 0, "a message, a call and an invite from there: not shown, not answered; whether it is them is asked");
            Do("refuse", "Cy", Asks(Code(5), "is it really them?")!.Ask, Code(5)); await Until(() => Asks(Code(5), "is it really them?") == null); Word(5, "msg", "psst"); await Task.Delay(600); Check(Asks(Code(5), "is it really them?") == null && Row("Cy")!.Detail.Contains("PC"), "no: it is not asked again, and the address stays unconfirmed");
            void Hello(string to) => tab.Send(new FriendsCommand { Op = "say", Name = to, Note = "hello" });
            int before = seenAsk; Hello("Cy"); Check(await Until(() => seenAsk != before) && !await Until(() => Personal() > 0, 2) && Row("Cy")!.Detail.Contains("PC"), "the first message asks whether it is them: no, and nothing is sent");
            them = true; Hello("Cy"); Check(await Until(() => Heard(5, "msg").Length > 0 && Heard(5, "who").Length > 0 && Heard(5, "here").Length > 0) && !Row("Cy")!.Detail.Contains("PC"), "yes: it is sent, and they are a friend like any other");
            Do("remove", "Cy"); await Until(() => Row("Cy") == null); Word(2, "meet", Is(2003) + "\n" + Code(5)); await Task.Delay(500); Check(Row("Cy") == null, "who was removed does not come back by themselves");
            Do("steamfind"); await Until(() => !tab.View.SteamFind); Word(2, "meet", Is(2006) + "\n" + Code(5)); await Task.Delay(500); Check(Row("Flo") == null, "switched off: nobody is added"); Do("steamfind"); await Until(() => tab.View.SteamFind);
            Word(2, "meet", Is(2005) + "\n" + Code(6)); await Until(() => Row("Eve") != null); lock (here) here.Add(6); Word(6, "msg", "hi"); await Until(() => Asks(Code(6), "is it really them?") is { Ask.Length: > 0 });
            Do("befriend", "Eve", Asks(Code(6), "is it really them?")!.Ask, Code(6)); await Until(() => Row("Eve")!.Up && Heard(6, "who").Length > 0); say = Word(6, "msg", "hi again"); Check(await Until(() => Got(say) && Row("Eve") is { Unread: 1 }) && !Row("Eve")!.Detail.Contains("PC"), "yes to that question: their messages arrive");
            Word(2, "who", Is(2001) + "\nAlex S\nx"); Word(6, "who", Is(2005) + "\nEve\nx"); await Task.Delay(400);
            Word(2, "know", "00AA.0.1." + 2005.ToString("X8")); await Task.Delay(1200); int early = Heard(2, "meet").Length + Heard(6, "meet").Length;
            Word(6, "know", "00AB.0.1." + 2001.ToString("X8"));
            Check(await Until(() => Heard(2, "meet").Contains(Is(2005) + "\n" + Code(6)) && Heard(6, "meet").Contains(Is(2001) + "\n" + Code(2))) && early == 0, "two friends are given each other's address only when each is on the other's Steam list");
            Word(6, "who", Is(2005) + "\nEve\nx"); Word(3, "who", Is(2006) + "\nFlo\nx"); await Task.Delay(500); Check(Asks(Code(3), "their Steam account?") == null, "a friend with an account that is known names another: not taken, not asked");
            Word(4, "add", "Somebody\n" + Is(2004)); Check(await Until(() => Row("Dan")?.Code == Code(4)) && Saved("Dan") is { SteamId: Base + 2004, Claimed: true }, "who adds this player and names an account of their Steam list is on the list under that name; the account stays their word");
            await Task.Delay(2500); Check(Heard(4, "know").Length == 0, "and until that is confirmed this player's Steam list is not told there");

            // ---- keys
            string k1 = new string('A', 32), k2 = new string('B', 32), first = Word(3, "key", k1); await Until(() => Got(first)); string second = Word(3, "key", k2);
            Check(await Until(() => tab.View.Recent.Any(r => r.Name == "Zed" && r.Detail.StartsWith("set up anew?"))) && !Got(second), "another key than before is not taken by itself: the player is asked");
            string k3 = new string('C', 32), third = Word(3, "key", k3); await Task.Delay(400); Do("befriend", "Zed", Asks(Code(3), "set up anew?")!.Ask, Code(3)); await Task.Delay(500);
            second = Word(3, "key", k2); await Task.Delay(500); bool other = Got(second); third = Word(3, "key", k3); Check(await Until(() => Got(third)) && !other, "after a yes the key that was asked about is taken, and no other");

            // ---- ONLINE off
            Do("online"); await Until(() => !tab.View.Online);
            using (UdpClient lobby = new(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 39420))) { Do("enter"); await Task.Delay(1500); Check(lobby.Available == 0, "with ONLINE off nobody is asked for a lobby"); }
            Do("online"); await Until(() => tab.View.Online && Row("Alex S")!.Up);

            // ---- the modded fighters
            if (!accounts)
            {
            Put(P("quiet"), ""); Do("host"); bool ran = await Starts(); string room = Room(); await End();
            Check(ran && room.StartsWith("p-") && Calls().Length == 0, "without them, nothing of the player's mods is touched");
            Do("mods"); Check(await Until(() => tab.View.Message.Contains("no HewDraw Remix")) && !tab.View.Mods, "an OpenSmash that does not have them says so");
            Put(P("tools", "os_mods.py"), Tool); Put(P("tools", "hdr_pin.json"), "{\"package\":{\"size\":1400000000}}");
            Do("mods"); await Until(() => tab.View.Message.Contains("not downloaded")); Check(asked == 1 && !tab.View.Mods && Calls().Length == 0, "the download is asked about first; no: nothing happens");
            download = true; Do("mods"); Check(await Until(() => tab.View.Mods) && Calls().SequenceEqual(new[] { "hdr-download", "build" }), "yes: downloaded and built by the launcher's own tool, and the switch is on");
            NoCalls(); File.Delete(P("made.txt")); Do("host"); ran = await Starts(); room = Room(); await End();
            Check(ran && Friends.Modded(room) && Friends.IsSecret(room) && Calls().SequenceEqual(new[] { "hdr-check", "hdr-only on", "hdr-ready", "build" }), "a lobby hosted with it: turned on, built, and its secret says so");
            // (a lobby hosted in the place of the open one: what can fail comes before that one is closed)
            Do("host"); await Starts(); room = Room(); string was = File.ReadAllText(P("mods", "mods.json")); Put(P("mods", "mods.json"), "{ half"); Put(P("dump", "hdr", "protocol.json"), "{}"); NoCalls(); Do("rehost");
            Check(await Until(() => tab.View.Message.Contains("mods.json) cannot be read")) && GameStart.Running() && Room() == room && Calls().Length == 0, "the list of mods cannot be read, also with HDR's own files there: the open lobby stays open"); File.Delete(P("dump", "hdr", "protocol.json")); Put(P("mods", "mods.json"), was);
            Put(P("newer"), ""); download = false; NoCalls(); Do("rehost"); Check(await Until(() => tab.View.Message.Contains("was not downloaded")) && GameStart.Running() && Room() == room && Calls().SequenceEqual(new[] { "hdr-check" }), "no to its newer version: the open lobby stays open");
            download = true; NoCalls(); Do("rehost"); bool beside = await Until(() => tab.View.Message.Contains("Closing the lobby"), 20) && Calls().SequenceEqual(new[] { "hdr-check" });
            Put(P("stop"), ""); await Until(() => !GameStart.Running()); File.Delete(P("stop"));   // (the made-up game has no window on this desktop that could be asked to close)
            Check(beside && await Until(() => Room() is { Length: > 0 } r && r != room && tab.View.Playing, 30) && Calls().SequenceEqual(new[] { "hdr-check", "hdr-update", "build", "hdr-only on", "hdr-ready" }), "yes: that lobby is closed, then the new one starts with it"); await End();
            Do("mods"); await Until(() => !tab.View.Mods); NoCalls(); Do("host"); ran = await Starts(); room = Room(); await End();
            Check(ran && room.StartsWith("p-") && Calls().SequenceEqual(new[] { "hdr-only off" }), "switched off: the next lobby has the player's own mods back" + $" [ran {ran}, playing {tab.View.Playing}, asked: {string.Join(", ", Calls())}, says: {tab.View.Message}]");
            NoCalls(); string h = "h-" + new string('A', 20); Do("accept", id: await Bring(h)); ran = await Starts(); room = Room(); await End();
            Check(ran && room == h && Calls().Contains("hdr-only on") && !tab.View.Mods && Heard(2, "in").Length == 0, "a friend's modded lobby: the same mods come on by themselves; the host is not told before the players met");
            File.Delete(P("quiet")); NoCalls(); string p = "p-" + new string('C', 20); Do("accept", id: await Bring(p)); ran = await Starts();
            Check(ran && Calls().SequenceEqual(new[] { "hdr-only off" }) && await Until(() => Heard(2, "in").Contains(p + "|Marky Steam")), "their next one without: off again, and once the players met the host is told who came" + $" [ran {ran}, playing {tab.View.Playing}, asked: {string.Join(", ", Calls())}, says: {tab.View.Message}]"); await End();
            Put(P("mods", "mods.json"), "{ half"); NoCalls(); Do("host"); Check(await Until(() => tab.View.Message.Contains("mods.json) cannot be read")) && !GameStart.Running() && Calls().Length == 0, "a list of mods that cannot be read: no lobby starts with fighters that nobody knows");
            Put(P("mods", "mods.json"), "{\"hdr_only\": null}"); Put(P("dump", "hdr", "installed.json"), "{}"); Put(P("fail"), ""); NoCalls(); Do("accept", id: await Bring("h-" + new string('E', 20)));
            Check(await Until(() => Calls().LastOrDefault() == "hdr-only off" && Restored(), 40) && Calls().Contains("hdr-only on") && !GameStart.Running(), "a start that comes to nothing: the player's own fighters are back" + $" [ran {ran}, playing {tab.View.Playing}, asked: {string.Join(", ", Calls())}, says: {tab.View.Message}]");
            Put(P("failoff"), ""); NoCalls(); Do("accept", id: await Bring("h-" + new string('F', 20))); Check(await Until(() => tab.View.Message.Contains("could not be put back"), 40), "they cannot be put back: that is said");
            File.Delete(P("failoff")); Check(await Until(() => Calls().Count(c => c == "hdr-only off") > 1 && Restored(), 80), "and it is tried again by itself until they are"); File.Delete(P("fail"));
            Put(P("failmods"), ""); Do("accept", id: await Bring("h-" + new string('D', 20))); Check(await Until(() => tab.View.Message.Contains("the disk is full")) && !GameStart.Running(), "the tool fails: no game starts, and the reason is shown");
            }

        // ---- somebody else's Steam account on this PC
        try
        {
            bool found = tab.View.SteamFind; tab.Send(new FriendsCommand { Op = "quit" }); if (!one.WaitForExit(6000)) one.Quit(); tab.Dispose();
            Put(Path.Combine(steam, "userdata", "1001", "config", "localconfig.vdf"), Vdf((2001, "Alex S"))); Put(Path.Combine(steam, "me.txt"), "1001"); Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_STEAM", steam + "|@" + Path.Combine(steam, "me.txt"));
            var next = new ProcessStartInfo("dotnet") { UseShellExecute = false }; foreach (var a in new[] { Path.Combine(app, "OpenSmash.Friends.dll"), "--root", root, "--addon", box }) next.ArgumentList.Add(a);
            one = Process.Start(next); tab = new FriendsClient(() => new FriendsCommand { Op = "hello", Root = root }, () => { });
            Check(await Until(() => tab.Connected && tab.View.Steam.Count == 1, 20) && found && !tab.View.SteamFind && !tab.View.SteamAsked, "another Steam account: the yes of the one before does not count for its list");
            lock (heard) heard.Clear(); await Task.Delay(3000); Word(2, "who", Is(2001) + "\nAlex S\nx"); await Task.Delay(1500); bool told = Heard(2, "know").Length > 0; tab.Send(new FriendsCommand { Op = "steamasked", Yes = true, SteamId = Base + 1000 }); await Task.Delay(1200); Check(!tab.View.SteamAsked && !tab.View.SteamFind, "a yes to the question about the account before does not count for this one");
            tab.Send(new FriendsCommand { Op = "steamasked", Yes = true, SteamId = tab.View.SteamMe }); Check(!told && await Until(() => tab.View.SteamFind && tab.View.SteamAsked && Heard(2, "know").Length > 0), "nothing of it is told until a yes of its own");
            Put(Path.Combine(steam, "userdata", "1002", "config", "localconfig.vdf"), Vdf((2001, "Alex S"))); lock (heard) heard.Clear(); Put(Path.Combine(steam, "me.txt"), "1002");
            bool heardNew = await Until(() => Heard(2, "who").Length > 0, 15), askedAnew = await Until(() => !tab.View.SteamAsked, 5); await Task.Delay(1500);   // (the window is told a moment after the friends)
            Check(heardNew && askedAnew && Heard(2, "who").All(w => w.StartsWith(Base + 1002 + "\n")) && Heard(2, "know").Length == 0, "another account signs in while Friends runs: friends hear the new one at once, never the one before, and no list" + " [" + string.Join("; ", Lines()) + "; asked " + tab.View.SteamAsked + "]");
        }
        catch (Exception e) { Check(false, "stopped: " + e); }
        }
        catch (Exception e) { Check(false, "stopped: " + e); }
        finally
        {
            Put(P("stop"), ""); over = true; tab?.Dispose(); if (one is { HasExited: false }) one.Quit();
            foreach (var u in peers.Values) u.Dispose();
            for (int i = 0; i < 50 && GameStart.Running(); i++) await Task.Delay(100);
            await Task.Delay(500); try { Directory.Delete(box, true); } catch { }
        }
        Console.WriteLine(bad == 0 ? "ALL PASS" : bad + " FAILED");
        return bad == 0 ? 0 : 1;
    }
}
