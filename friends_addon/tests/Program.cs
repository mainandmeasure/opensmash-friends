// Tests <OpenSmash folder> <built companion folder> <built fake game folder> [clipboard | starts | rest]   (rest: only what it
// costs idle; starts: Starts.cs instead, through apart.py too)
// Run "clipboard" through apart.py: it then has a clipboard of its own.
// The real companion on a made-up OpenSmash folder, with a stand-in game. Nothing opens on the screen; all on 127.0.0.x.
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenSmash.FriendsCore;

Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_STEAM", "off");
if (!args.Contains("ota")) Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_UPDATE", "off");   // (nor is the real Steam list read)
if (args is ["kartapp", _]) return KartTests.App(args[1]);   // (the app's side for the mod's own test: MKWMP_TEST_APP there)
if (args is ["keeper"]) return ArenaKeeperTests.Run();
if (args is ["menuinput"]) return MenuInputTests.Run();
if (args.Contains("tennis")) return await TennisTests.Run();
if (args.Contains("kart")) return await KartTests.Run();
if (args.Contains("cups"))
{
    int failures = 0, count = 0;
    CupTests.Run((ok, label) => { ++count; if (!ok) { ++failures; Console.WriteLine("FAIL " + label); } });
    Console.WriteLine($"Cups: {count} checks, {failures} failed");
    return failures == 0 ? 0 : 1;
}
if (args.Contains("discord"))
{
    int failed = 0, all = 0;
    void Said(bool ok, string what) { all++; if (!ok) failed++; Console.WriteLine((ok ? "PASS " : "FAIL ") + what); }
    DiscordMuteTests.Run(Said); DiscordTests.Words(Said); DiscordTests.Run(Said);
    Console.WriteLine($"Discord: {all} checks, {failed} failed");
    return failed == 0 ? 0 : 1;
}
if (args.Contains("bugs")) { int f = 0, n = 0; void Said(bool ok, string what) { n++; if (!ok) f++; if (!ok || what.StartsWith("bug: ")) Console.WriteLine((ok ? "PASS " : "FAIL ") + what); } BugTests.Run(Said); if (!GameStart.Running()) BugTests.Transfer(Said); else Console.WriteLine("a game is running: the way was not tested"); Console.WriteLine($"Bugs: {n} checks, {f} failed"); return f == 0 ? 0 : 1; }
if (args is ["arena"]) return ArenaTests.Run();
if (args.Contains("group")) return LobbyTests.Run();
if (args.Contains("keep")) return KeepTests.Run();
if (args.Contains("video")) return VideoTests.Run();
if (args.Contains("games")) return GamesTests.Run();
if (args.Contains("news")) { bool plays = !args.Contains("whole") && GameStart.Running(); if (plays && !args.Contains("sound")) Console.WriteLine("a game is running: only the sound and the proofs are tested"); return NewsTests.Run(plays || args.Contains("sound")); }
if (args.Contains("talk")) return await TalkTests.Run();
Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_ROUTER", "off");   // (the real router is not asked for anything)
string real = args[0], app = args[1], fake = args[2];
int bad = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) bad++; }
if (GameStart.Running()) { Console.WriteLine("a game is running: not tested"); return 3; }
if (args[^1] == "compat") { var (no, odd2) = Compat.Read(real); foreach (var w in no) Console.WriteLine("FAIL " + w); foreach (var w in odd2) Console.WriteLine("note: " + w); return no.Count; }
if (args.Contains("ota")) return await Otas.Run(real, app, fake);
if (args.Contains("steam")) return await Steams.Run(app, fake, args.Contains("accounts"));   // ("accounts": without the modded fighters)
if (args.Contains("reports")) return ReportTests.Run();
if (args.Contains("sounds")) return SoundTests.Run(args[0], app);   // (a real OpenSmash folder, the add-on's folder)
if (args.Contains("tune")) return await Tunes.Run(app, args[0]);
if (args[^1] != "close" && !Apart.Ready()) return 4;
if (args.Contains("starts")) return await Starts.Run(app, fake, args[^1] == "starts" ? "" : args[^1]);   // (a part's name after it: only that)
string box = Path.Combine(Path.GetTempPath(), "friends test " + Guid.NewGuid().ToString("N")[..6]), root = Path.Combine(box, "Open Smash"), data = Path.Combine(box, "data");
string P(params string[] parts) => Path.Combine(new[] { root }.Concat(parts).ToArray());
void Put(string file, string text) { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, text); }
int port = 41000 + Random.Shared.Next(2000);
Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_DIR", data);
Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_PORT", port.ToString());
Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_QUIET", "1");
foreach (var (k, v) in new[] { ("SSBU_PRIVATE_PLAY", "host"), ("SSBU_NET_RELAY", "bad.example"), ("SSBU_RB", "0"), ("SSBU_NET_BIND", "1.2.3.4"), ("SSBU_INPUT", "x") }) Environment.SetEnvironmentVariable(k, v);

async Task<bool> Until(Func<bool> what, int seconds = 15) { for (int i = 0; i < seconds * 20; i++) { if (what()) return true; await Task.Delay(50); } return what(); }
Process Companion(params string[] more)
{
    var psi = new ProcessStartInfo("dotnet") { UseShellExecute = false };
    foreach (var a in new[] { Path.Combine(app, "OpenSmash.Friends.dll"), "--root", root, "--addon", box }.Concat(more)) psi.ArgumentList.Add(a);
    return Process.Start(psi)!;
}
var procs = new List<Process>();
// The clipboard, through PowerShell. The text on it before the test is put back after it.
string Clip(string script, string input = "")
{
    var psi = new ProcessStartInfo("powershell") { RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false };
    foreach (var a in new[] { "-NoProfile", "-STA", "-Command", "Add-Type -AssemblyName System.Windows.Forms; function Clip-Set($t) { [Windows.Forms.Clipboard]::SetText($t) }; " + script }) psi.ArgumentList.Add(a);
    psi.StandardOutputEncoding = Encoding.ASCII;
    using var p = Process.Start(psi)!;
    p.StandardInput.Write(input); p.StandardInput.Close();
    string s = p.StandardOutput.ReadToEnd(); p.WaitForExit(); return s.Trim();
}
string saved = "";
if (args.Contains("clipboard"))
{
    string has = Clip("$d = [Windows.Forms.Clipboard]::GetDataObject(); if ($d -and $d.GetFormats().Count) { if ([Windows.Forms.Clipboard]::ContainsText()) { 'T' + [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes([Windows.Forms.Clipboard]::GetText())) } else { 'other' } }");
    if (has == "other") { Console.WriteLine("the clipboard holds something that is not text: clipboard part not tested"); args = args.Where(a => a != "clipboard").ToArray(); }
    else if (has.Length > 1) saved = has[1..];
}
var mine = Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(k => k.StartsWith("SSBU_")).Except(GameStart.Cleared).ToHashSet();   // (this PC's own tuning reaches the game with the .bat files too)
if (args.Contains("rest"))
{
    Put(P("OpenSmash.exe"), "x");
    Put(Path.Combine(data, "friends.json"), "{\"Version\":2,\"List\":[{\"Name\":\"A\",\"Code\":\"" + Friends.RoomCode(IPAddress.Parse("127.0.0.2"), 39420) + "\"}]}");
    var one = Companion();
    await Task.Delay(12000);
    one.Refresh(); var spent = one.TotalProcessorTime; await Task.Delay(40000); one.Refresh();
    Console.WriteLine($"INFO companion at rest, 40 s: {(one.TotalProcessorTime - spent).TotalMilliseconds / 400:0.00}% of one core, {one.WorkingSet64 >> 20} MB working set, {one.PrivateMemorySize64 >> 20} MB private");
    one.Quit(); one.WaitForExit();
    Directory.Delete(box, true);
    return 0;
}
Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_TICK", "2000");
try
{
    // ---- the list
    string friendCode = Friends.RoomCode(IPAddress.Parse("127.0.0.2"), 39420), otherCode = Friends.RoomCode(IPAddress.Parse("127.0.0.3"), 39420);
    string old = P("config", "friends.json");
    Put(old, "{\"List\":[{\"Name\":\"Alex\",\"Code\":\"" + friendCode + "\",\"SteamId\":76561197960265729,\"Note\":\"fox\",\"Room\":\"den\",\"Favorite\":true,\"LastPlayed\":\"2026-12-01T20:00:00Z\",\"Days\":4},{\"Name\":\"Bo\",\"Code\":\"\"}],\"History\":[{\"Name\":\"Cy\",\"Code\":\"\",\"How\":\"matchmaking\",\"Seen\":\"2026-12-02T20:00:00Z\"}],\"Blocked\":[\"Troll\"],\"BlockedCodes\":[\"" + otherCode + "\"],\"SmartInvites\":false,\"SmartInvitesAsked\":true,\"Online\":true,\"Tray\":false,\"Public\":false,\"Room\":\"smash\",\"LastRoom\":\"smash\"}");
    string before = File.ReadAllText(old);
    var f = Friends.Open(Path.Combine(box, "move"), old);
    var alex = f.Find("alex")!;
    Check(f.List.Count == 2 && alex.Code == friendCode && alex.SteamId == 76561197960265729 && alex.Note == "fox" && alex.Room == "den" && alex.Favorite && alex.Days == 4 && alex.LastPlayed != null
        && f.History[0].Name == "Cy" && f.IsBlocked("troll") && f.BlockedCodes[0] == otherCode && !f.Tray && f.SmartInvitesAsked && f.LastRoom == "smash" && f.Version == 2, "the old list moves over whole");
    Check(File.ReadAllText(old) == before && Directory.GetFiles(Path.Combine(box, "move", "backups")).Length == 1, "the old file is untouched and backed up");
    string list = Path.Combine(box, "move", "friends.json");
    f.List.Add(new Friend { Name = "New" }); f.Save(list); f.List.Add(new Friend { Name = "Newer" }); f.Save(list);
    File.WriteAllText(list, "{\"List\":[{\"Na");
    Check(Friends.Open(Path.Combine(box, "move"), old).Find("New") != null && File.Exists(list + ".damaged"), "a half-written list: the save before it is used, the damaged one kept");
    Put(Path.Combine(box, "newer", "friends.json"), "{\"Version\":9,\"Mood\":\"x\",\"List\":[{\"Name\":\"Al\",\"Color\":\"red\"}]}");
    var n = Friends.Open(Path.Combine(box, "newer")); n.Save(Path.Combine(box, "newer", "friends.json"));
    string kept = File.ReadAllText(Path.Combine(box, "newer", "friends.json"));
    Check(kept.Contains("\"Mood\"") && kept.Contains("\"Color\"") && kept.Contains("\"Version\": 9") && Directory.GetFiles(Path.Combine(box, "newer", "backups")).Length == 1, "a newer version's list keeps what this one does not know");
    f = new Friends(); f.Block("A", "AAAAA-AAAAA"); f.Block("B", "BBBBB-BBBBB"); f.Unblock("A");
    Check(f.BlockedCodes.SequenceEqual(new[] { "BBBBB-BBBBB" }) && f.IsBlocked("B"), "unblocking one player leaves the others' addresses blocked");
    f = new Friends(); f.Block("A", otherCode); f.Block("B", otherCode); f.Save(Path.Combine(box, "two.json")); f = Friends.Load(Path.Combine(box, "two.json")); f.Unblock("A");
    bool stays = f.BlockedAddress(otherCode); f.Unblock("b"); Check(stays && !f.BlockedAddress(otherCode) && f.BlockedBy.Count == 0, "two blocked players at one address: it is free only when both are unblocked");
    f = new Friends(); f.Block("A", otherCode); f.Block("B", Friends.RoomCode(IPAddress.Parse("127.0.0.3"), 5000)); f.Unblock("A");
    Check(f.BlockedAddress(otherCode), "nor by the same address with another port");

    string Secret(char c) => "p-" + new string(c, 20);
    f = new Friends { LastCode = otherCode, LastRoom = Secret('A') }; f.List.Add(new Friend { Name = "Al", Code = otherCode });
    f.Block("Al", otherCode);
    Check(f.LastRoom == "" && f.List.Count == 0 && f.BlockedAddress(Friends.RoomCode(IPAddress.Parse("127.0.0.3"), 5000)) && !f.BlockedAddress(friendCode), "blocking drops the lobby kept for REJOIN, and covers the address on every port");
    Put(Path.Combine(box, "old2", "friends.json"), "{\"Version\":2,\"List\":[{\"Name\":\"A\",\"Room\":\"" + Secret('A') + "\"},{\"Name\":\"B\",\"Room\":\"den\"}]}");
    Check(Friends.Open(Path.Combine(box, "old2")) is { } o2 && o2.Find("A")!.Room == "" && o2.Find("B")!.Room == "den", "lobby secrets that older versions kept with a friend are dropped, typed rooms stay");

    // ---- reading invites
    DateTime soon = DateTime.UtcNow.AddMinutes(20);
    string good = Friends.Invite(friendCode, Secret('A'), soon);
    Friends.InviteKind Kind(string t) => Friends.ReadInvite(t).Kind;
    var g = Friends.ReadInvite("hey!\r\n" + good.Replace("\n", "\r\n") + "\r\nsee you");
    Check(g.Kind == Friends.InviteKind.Good && g.Code == friendCode && g.Room == Secret('A') && Math.Abs((g.Expires - soon).TotalMinutes) <= 1, "a whole invite is read, also inside a chat message");
    string until = "Valid until: " + soon.ToString("yyyy-MM-dd HH:mm:ss") + " UTC";
    DateTime end = Friends.NewEnd();
    Check(Friends.ReadInvite(Friends.Invite(friendCode, Secret('A'), end)).Expires == end && DateTimeOffset.FromUnixTimeSeconds(new DateTimeOffset(end).ToUnixTimeSeconds()).UtcDateTime == end, "a lobby's end is the same second in a copied and in a direct invite");
    Check(Kind(good.Replace(until, "Valid until: " + soon.ToString("yyyy-MM-dd HH:mm") + " UTC")) == Friends.InviteKind.Good, "an end without its seconds (add-on before this one) is still read");
    var spoilt = new Dictionary<string, string>
    {
        ["no end"] = good.Replace(until, ""), ["an end that is no date"] = good.Replace(until, "Valid until: 2026-13-40 99:99 UTC"), ["an end in words"] = good.Replace(until, "Valid until: tomorrow"),
        ["two ends"] = good + "\n" + until, ["an end years away"] = Friends.Invite(friendCode, Secret('A'), DateTime.UtcNow.AddYears(5)), ["an end 40 minutes away"] = Friends.Invite(friendCode, Secret('A'), DateTime.UtcNow.AddMinutes(40)),
        ["a short room"] = good.Replace(Secret('A'), "p-AAAA"), ["two rooms"] = good + "\n" + Secret('B'), ["a bad room code"] = good.Replace(friendCode, "UUUUU-UUUUU"),
        ["a command line alone"] = "set \"SSBU_NET_ROOM=" + Secret('A') + "\"& build\\ssbu.exe", ["the first line alone"] = good.Split('\n')[0], ["the secret alone"] = Secret('A'), ["two invites"] = good + "\n" + good, ["2001 letters"] = good + new string(' ', 2001),
    };
    var passed = spoilt.Where(x => Kind(x.Value) != Friends.InviteKind.Damaged).Select(x => x.Key).ToList();
    Check(passed.Count == 0, spoilt.Count + " kinds of damaged invites are refused " + string.Join(", ", passed));
    Check(spoilt.Values.All(x => Friends.OnlyCode(x) == ""), "none of them is taken as a bare address either");
    Check(Kind(Friends.Invite(friendCode, Secret('A'), DateTime.UtcNow.AddMinutes(-2))) == Friends.InviteKind.Expired, "an expired invite is known as expired");
    Check(Kind("127.0.0.2") == Friends.InviteKind.None && Friends.OnlyCode(" 127.0.0.2 ") == friendCode && Friends.OnlyCode(friendCode) == friendCode && Friends.OnlyCode("call 127.0.0.2 now") == "", "a bare IP address or room code still works by hand");
    Check(good.Length < 330 && good.Split('\n').Length == 3 && !good.Contains("SSBU_NET_"), "the invite is three short lines, with no command in it");
    string line2 = "\nWithout it: paste this line:\nset \"SSBU_NET_RELAY=" + friendCode + "\"& set \"SSBU_NET_ROOM=" + Secret('A') + "\"& build\\ssbu.exe dump\\modules --status 30";
    Check(Kind(good + line2) == Friends.InviteKind.Good, "an invite of the version before, with its command line, is still read");

    // ---- a list another program is reading
    string shared = Path.Combine(box, "shared.json"); var held = new Friends(); held.Save(shared); held.Save(shared);
    var reader = new FileStream(shared, FileMode.Open, FileAccess.Read, FileShare.Read); _ = Task.Delay(90).ContinueWith(_ => reader.Dispose());
    held.List.Add(new Friend { Name = "Late" }); held.Save(shared);
    Check(File.ReadAllText(shared).Contains("Late"), "a list that another program has open for a moment is saved all the same");

    // ---- the way into the room
    string way = Path.Combine(box, "way"); Put(Path.Combine(way, GameStart.RouteFile), "x");
    Put(Path.Combine(box, "built.txt"), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("x"u8)) + " way\\" + GameStart.RouteFile + "\n");
    Environment.SetEnvironmentVariable("OSF_ROUTE", "left over");
    string[] Start(bool host, string folder) => GameStart.Prepare(root, host, friendCode, "den", folder, host ? GameStart.HostRoute : GameStart.JoinRoute).Environment.Select(e => e.Key + "=" + e.Value).ToArray();
    string[] More(bool host) => Start(host, way).Except(Start(host, "")).Order().ToArray();
    Check(More(true).SequenceEqual(new[] { "OSF_ROUTE=" + GameStart.HostRoute, "SSBU_MODS=" + way }) && More(false).SequenceEqual(new[] { "OSF_ROUTE=" + GameStart.JoinRoute, "SSBU_MODS=" + way })
        && GameStart.Prepare(root, true, "", "den", way).Arguments == GameStart.Prepare(root, true, "", "den").Arguments, "the add-in that walks the menus: two variables more, the same command");
    Check(Start(true, "").Concat(Start(false, Path.Combine(box, "none"))).All(e => !e.StartsWith("OSF_") && !e.StartsWith("SSBU_MODS=")), "without it: neither, nor one left over on this PC");
    Environment.SetEnvironmentVariable("SSBU_MODS", "mine");
    Check(More(false).Length == 0 && Start(false, way).Contains("SSBU_MODS=mine"), "a player's own native mods folder is left alone");
    Environment.SetEnvironmentVariable("SSBU_MODS", null); Environment.SetEnvironmentVariable("OSF_ROUTE", null);

    var rooms = new Friends();
    string regular = rooms.LobbyKey(false), arenaRoom = rooms.LobbyKey(false, arena: true);
    string withMods = rooms.LobbyKey(false, mods: true, arena: true);
    Check(!Friends.Arena(regular) && Friends.Arena(arenaRoom) && !Friends.Modded(arenaRoom)
        && Friends.Arena(withMods) && Friends.Modded(withMods) && !Friends.Blank(withMods).Contains(withMods)
        && Friends.ReadInvite(Friends.Invite(friendCode, arenaRoom, soon)).Room == arenaRoom,
        "arena and classic invites are distinct, private and carry the fighter choice");
    Check(!GameStart.SupportsArena(way), "the classic route alone cannot start an arena");
    foreach (string component in new[] { "menu.lua", "osf_menu.dll", "osf_lobby.dll" })
    {
        Put(Path.Combine(way, component), "x");
        File.AppendAllText(Path.Combine(box, "built.txt"), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("x"u8)) + " way\\" + component + "\n");
    }
    var ah = GameStart.Prepare(root, true, "", arenaRoom, way);
    var aj = GameStart.Prepare(root, false, friendCode, arenaRoom, way);
    Check(ah.Environment["OSF_LOBBY"] == "host" && !ah.Environment.ContainsKey("SSBU_NET_HOST")
        && ah.Environment["SSBU_NET_RELAY"] == IPAddress.Loopback + ":" + PrivatePlay.Port
        && aj.Environment["OSF_LOBBY"] == "join" && aj.Environment["OSF_ROUTE"] == "near"
        && PrivatePlay.ReadRoomCode(friendCode, out var relayAddress, out var relayPort)
        && aj.Environment["SSBU_NET_RELAY"] == relayAddress + ":" + relayPort
        && ah.Arguments == aj.Arguments && ah.Arguments == GameStart.Prepare(root, true, "", regular, way).Arguments,
        "arena relay endpoints and roles leave the game start command intact");
    Put(Path.Combine(way, "osf_lobby.dll"), "changed");
    bool refusedArena = false;
    try { GameStart.Prepare(root, false, friendCode, arenaRoom, way); } catch (InvalidOperationException) { refusedArena = true; }
    Check(refusedArena && !GameStart.SupportsArena(way) && Start(true, way).Contains("SSBU_NET_HOST=1"),
        "a changed lobby DLL cannot receive an arena invite, classic hosting remains available");

    // ---- the router is only looked at
    var maps = new FakeMaps();
    Check(PrivatePlay.LookAt(maps, "192.168.1.5") == PrivatePlay.Router.Ready, "a router with no opening for the port: said as ready, not as a failure");
    maps.Map = new FakeMap("192.168.1.5", "8.8.8.8"); bool open = PrivatePlay.LookAt(maps, "192.168.1.5") == PrivatePlay.Router.Open;
    maps.Map = new FakeMap("192.168.1.9", "8.8.8.8"); bool others = PrivatePlay.LookAt(maps, "192.168.1.5") == PrivatePlay.Router.Ready;
    Check(open && others && PrivatePlay.LookAt(null!, "") == PrivatePlay.Router.None && maps.Changes == 0, "the router check adds and removes nothing");

    // ---- the network check
    foreach (var file in new[] { "launchers/Host SSBU Netplay.bat", "launchers/Join SSBU Netplay.bat", "runtime/net.h", "runtime/net_relay.c", "runtime/room_code.h", "runtime/hle_rb_core.c" }) Put(P(file), File.ReadAllText(Path.Combine(real, file)));
    Put(P("OpenSmash.exe"), "x");
    var (broken, doubts) = Compat.Read(root);
    Check(broken.Count == 0 && doubts.Count == 0, "0.6.3's netplay is recognised " + string.Join("; ", broken.Concat(doubts)));
    string c1 = Path.Combine(box, "c1"), exe = P("build", "ssbu.exe");
    Directory.CreateDirectory(c1);
    Check(Compat.Run(root, c1, box).Result == "unverified", "known sources without a built game are only 'unverified'");
    string known = Path.Combine(AppContext.BaseDirectory, "fixtures", "opensmash-0.6.3");
    foreach (var file in new[] { "launchers/Host SSBU Netplay.bat", "launchers/Join SSBU Netplay.bat", "runtime/net.h", "runtime/net_relay.c", "runtime/room_code.h", "runtime/hle_rb_core.c" }) Put(P(file), File.ReadAllText(Path.Combine(known, file.EndsWith(".bat") ? file + ".txt" : file)));   // (.bat is not allowed in a release)
    Put(exe, "x SSBU-BUILD-COMMIT:8bf99afdf689aabbf8f2edef0643b0676fd99ae7 y");
    Check(Compat.Run(root, c1, box).Result == "ok", "known sources with the game built from them: compatible");
    Put(exe, "x SSBU-BUILD-COMMIT:" + new string('a', 40) + " y");
    var odd = Compat.Run(root, c1, box);
    Check(odd.Result == "unverified" && odd.Why.Contains("has not played"), "known sources with another game program: " + odd.Result + ", " + odd.Why);
    Compat.Prove(c1, odd);
    Check(Compat.Run(root, c1, box).Result == "ok", "after a private match with rollback that very pair counts");
    Put(exe, "x SSBU-BUILD-COMMIT:" + new string('b', 40) + " y");
    Check(Compat.Run(root, c1, box).Result == "unverified", "the next game program has to prove itself again");
    File.Delete(exe);
    void Change(string file, string from, string to) { string t = File.ReadAllText(Path.Combine(real, file)); if (!t.Contains(from)) throw new Exception("test text missing in " + file); Put(P(file), t.Replace(from, to)); }
    void Reset(string file) => Put(P(file), File.ReadAllText(Path.Combine(real, file)));
    Change("runtime/net_relay.c", "netplay_address.txt", "netplay_address.txt /**/");
    var c = Compat.Run(root, Path.Combine(box, "c2"), box);
    Check(c.Result == "unverified" && c.Why.Length > 0, "changed netplay code that cannot be tried is only 'unverified'");
    Reset("runtime/net_relay.c");
    Change("runtime/net.h", "NET_DEFAULT_PORT 39420", "NET_DEFAULT_PORT 40000"); Check(Compat.Run(root, Path.Combine(box, "c2"), box).Result == "incompatible", "another port is incompatible"); Reset("runtime/net.h");
    Change("launchers/Join SSBU Netplay.bat", "--status 30", "--status 31"); Check(Compat.Run(root, Path.Combine(box, "c2"), box).Result == "incompatible", "another start command is incompatible"); Reset("launchers/Join SSBU Netplay.bat");

    // ---- the companion
    foreach (var file in Directory.GetFiles(fake)) { Directory.CreateDirectory(P("build")); File.Copy(file, P("build", Path.GetFileName(file)), true); }
    Put(P("config", "version.ini"), "1"); Put(P("config", "launcher.ini"), "[opensmash]\nupnp_warn = off\n"); Put(P("config", "online_name.txt"), "Marky");
    var first = Companion(); procs.Add(first);
    FriendsClient? tab = null;
    bool hold = false;   // (a question is left open)
    tab = new FriendsClient(() => new FriendsCommand { Op = "hello", Root = root.ToUpperInvariant() + "\\" }, () => { if (!hold && tab!.View.Ask is { } a) tab.Send(new FriendsCommand { Op = "answer", Id = a.Id.ToString(), Yes = true }); });
    void Do(string op, string name = "", string id = "", bool yes = false, string code = "") => tab.Send(new FriendsCommand { Op = op, Name = name, Id = id, Yes = yes, Code = code });
    Check(await Until(() => tab.Connected && tab.View.Friends.Count == 2), "the launcher's tab connects and shows the moved list");
    Check(tab.View.Friends[0].Name == "Alex" && tab.View.Friends[0].Favorite && tab.View.Blocked[0].Name == "Troll", "favorites first, blocked shown");
    Check(tab.View.State == FriendsState.Tab && await Until(() => tab.View.NetState == FriendsState.Unverified, 90) && tab.View.State == FriendsState.Tab, "tab and netplay are told apart: " + tab.View.State + " / " + tab.View.NetState + ", " + tab.View.NetWhy);

    // ---- the pipe
    var silent = new System.IO.Pipes.NamedPipeClientStream(".", FriendsPlace.Name, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
    await silent.ConnectAsync(5000); var silentSince = Stopwatch.StartNew(); var silentEnd = silent.ReadAsync(new byte[1]).AsTask().ContinueWith(_ => silentSince.Elapsed.TotalSeconds);
    async Task<bool> Dropped(byte[] what)
    {
        using var pipe = new System.IO.Pipes.NamedPipeClientStream(".", FriendsPlace.Name, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000);
        try { await pipe.WriteAsync(what); var read = pipe.ReadAsync(new byte[1]).AsTask(); return await Task.WhenAny(read, Task.Delay(5000)) == read && (read.IsFaulted || read.Result == 0); }
        catch (IOException) { return true; }
    }
    Check(await Dropped(Encoding.ASCII.GetBytes(new string('x', 30000))), "the pipe: a line without end is cut off at 20000 bytes");
    Check(await Dropped(Encoding.ASCII.GetBytes("{\"Op\":\"host\"\n")) && await Dropped(Encoding.ASCII.GetBytes("{\"Op\":\"host\",\"Name\":null}\n")) && await Dropped(Encoding.ASCII.GetBytes("{\"Op\":\"" + new string('h', 500) + "\"}\n")), "the pipe: malformed commands end the connection");
    FriendsClient? wrong = null;
    string rootB = Path.Combine(box, "Another OpenSmash"); Directory.CreateDirectory(rootB); File.WriteAllText(Path.Combine(rootB, "OpenSmash.exe"), "x");
    wrong = new FriendsClient(() => new FriendsCommand { Op = "hello", Root = rootB }, () => { });
    Check(await Until(() => wrong.Connected && wrong.View.Message.Contains("another OpenSmash folder")) && wrong.View.Friends.Count == 0, "another install's launcher gets a reason and no list");
    wrong.Send(new FriendsCommand { Op = "host" }); wrong.Send(new FriendsCommand { Op = "remove", Name = "Alex" }); await Task.Delay(700);
    Check(!GameStart.Running() && tab.View.Friends.Count == 2, "and controls nothing");
    wrong.Dispose();
    var psiB = new ProcessStartInfo("dotnet") { UseShellExecute = false }; foreach (var a in new[] { Path.Combine(app, "OpenSmash.Friends.dll"), "--root", rootB, "--addon", box }) psiB.ArgumentList.Add(a);
    var otherOne = Process.Start(psiB)!; procs.Add(otherOne);
    Check(await Until(() => otherOne.HasExited, 25) && otherOne.ExitCode == 3 && !first.HasExited, "another install's companion does not take over one in use");
    var second = Companion(); Check(await Until(() => second.HasExited, 12) && second.ExitCode == 0 && !first.HasExited, "a second companion hands over and ends");
    string pipes = string.Join(' ', Directory.GetFiles(@"\\.\pipe\").Where(x => x.Contains("OpenSmashFriends")).Select(x => new FileInfo(x).Name));
    Check(System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().All(x => x.Port != port), "the companion opens no TCP port");

    // a friend's launcher, at 127.0.0.2
    using var peer = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"), port));
    using var stranger = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.4"), port));
    var me = new IPEndPoint(IPAddress.Loopback, port);
    var heard = new List<string>(); string ack = "now"; int strangerHeard = 0, tries = 0;   // ack: now, late, wrong, none
    _ = Task.Run(async () => { while (true) try { var r = await peer.ReceiveAsync(); string t = Encoding.UTF8.GetString(r.Buffer); lock (heard) heard.Add(t); if (t.StartsWith("OSF3 pic ")) Say(peer, "got " + t.Split(' ')[2] + (Plain(t).StartsWith('#') ? " want" : " ok"), 3); if (t.StartsWith("OSF3 bit ")) Say(peer, "got " + t.Split(' ')[2] + " ok", 3); if (t.StartsWith("OSF3 key ")) Say(peer, "got " + t.Split(' ')[2] + " ok", 3); if (t.StartsWith("OSF2 invite"))
        {
            tries++; string id = t.Split(' ')[2];
            if (ack == "wrong") { Say(peer, "ack 0123456789ABCDEF shown", 2); Say(stranger, "ack " + id + " shown", 2); peer.Send(Encoding.UTF8.GetBytes("OSF1 ack"), me); }
            if (ack == "now" || ack == "late" && tries == 3) Say(peer, "ack " + id + " shown", 2);
        } } catch (ObjectDisposedException) { return; } catch (SocketException) { } });
    _ = Task.Run(async () => { while (true) try { await stranger.ReceiveAsync(); strangerHeard++; } catch (ObjectDisposedException) { return; } catch (SocketException) { } });
    void Say(UdpClient from, string text, int format = 1) => from.Send(Encoding.UTF8.GetBytes("OSF" + format + " " + text), me);
    long At(double minutes) => new DateTimeOffset(DateTime.UtcNow.AddMinutes(minutes)).ToUnixTimeSeconds();
    int ids = 0;
    string Bring(UdpClient from, string room, long until, string? id = null) { id ??= (++ids).ToString("X16"); Say(from, "invite " + id + " " + room + " " + until, 2); return id; }
    string[] Answers(string id) { lock (heard) return heard.Where(h => h.StartsWith("OSF2 ack " + id)).Select(h => h.Split(' ')[3]).ToArray(); }
    async Task<bool> Answered(string id, string what) => await Until(() => Answers(id).Length > 0, 4) && Answers(id)[0] == what;
    Say(peer, "ping idle");
    Do("online"); await Task.Delay(300); Do("online"); await Task.Delay(300); Say(peer, "ping idle"); await Task.Delay(200); Do("forget", "nobody");
    Check(await Until(() => tab.View.Friends[0].State == "ONLINE" && tab.View.Friends[0].Up), "a friend's launcher shows as ONLINE with the green dot");
    string room1 = Secret('A'), room2 = Secret('B');
    Say(stranger, "ping idle"); Bring(stranger, room1, At(20)); await Task.Delay(500);
    Check(strangerHeard == 0 && tab.View.InviteId == "", "someone who is not a friend gets no answer and no notification");

    // ---- addresses without typing: who asks, who moved
    string Plain(string t) => Encoding.UTF8.GetString(Convert.FromBase64String(t.Split(' ')[3])); int words3 = 0; string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)); string Word(UdpClient from, string kind, string text) { string id = (0xF000 + ++words3).ToString("X16"); Say(from, kind + " " + id + " " + B64(text), 3); return id; }
    bool Got(string id) { lock (heard) return heard.Any(h => h.StartsWith("OSF3 got " + id)); }
    string CodeAt(int last) => Friends.RoomCode(IPAddress.Parse("127.0.0." + last), 39420);
    FriendRow? Row(string name) => tab.View.Friends.FirstOrDefault(x => x.Name == name);
    // (who adds this player is on the list by itself, ten of them in half a day; after that each one is asked about)
    int friends0 = tab.View.Friends.Count;
    var crowd = new List<UdpClient>();
    for (int i = 20; i < 30; i++) { var one = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0." + i), port)); crowd.Add(one); for (int t = 0; t < 5 && Row("Came" + i) == null; t++) { Word(one, "add", "Came" + i); await Until(() => Row("Came" + i) != null, 3); } }
    Check(tab.View.Friends.Count == friends0 + 10 && Row("Came24")!.Code == CodeAt(24), "who adds this player is on the list by itself, with their address");
    for (int i = 20; i < 30; i++) { Do("remove", "Came" + i); await Until(() => Row("Came" + i) == null, 4); }
    foreach (var one in crowd) one.Dispose();
    Word(stranger, "add", "Zed\u202e"); 
    Check(await Until(() => tab.View.Recent.Any(x => x.Name == "Zed" && x.Code == CodeAt(4) && x.Detail.StartsWith("wants to be your friend"))) && Row("Zed") == null, "more than ten in half a day: asked about, with their address, and not added by themselves");
    Word(stranger, "add", "Zed2"); Word(stranger, "msg", "hi"); Word(stranger, "key", new string('A', 32)); Word(stranger, "in", room1 + "|Zed"); await Task.Delay(400);
    Check(await Until(() => tab.View.Recent.Where(x => x.Code == CodeAt(4) && x.Ask.Length > 0).ToList() is [{ Name: "Zed2" }]) && !tab.View.Recent.Any(x => x.Name == "Zed") && tab.View.Friends.All(x => x.Unread == 0) && strangerHeard == 0, "another name from there: one question, in the place of the first; and nothing else of a stranger is taken or answered");
    Word(stranger, "add", "Zed"); await Until(() => tab.View.Recent.Any(x => x.Name == "Zed" && x.Ask.Length > 0));
    Do("befriend", "Zed", id: tab.View.Recent.First(x => x.Code == CodeAt(4)).Ask, code: CodeAt(4)); Check(await Until(() => Row("Zed")?.Code == CodeAt(4)) && await Until(() => strangerHeard > 0), "ADD: they are a friend with their address, and hear from me");
    Check(Row("Zed")!.Detail.Contains("waits for their ACCEPT"), "until their PC answers it is a request that waits");
    Say(stranger, "ping idle"); Check(await Until(() => !Row("Zed")!.Detail.Contains("waits for") && tab.View.Message.Contains("each other's friends list")), "their PC answers only friends of its own: now both have each other");
    Do("remove", "Zed"); await Until(() => Row("Zed") == null);
    using (var other = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.5"), port)))
    {
        Word(other, "add", "Troll"); Word(other, "add", "Bo"); Check(await Until(() => tab.View.Message.StartsWith("Bo added you")) && Row("Bo")!.Code == "", "a blocked name is not asked about; a friend's name from elsewhere is, and nothing is filled in by a name alone");
        Do("refuse", "Bo", id: tab.View.Recent.First(x => x.Code == CodeAt(5)).Ask, code: CodeAt(5)); await Until(() => !tab.View.Recent.Any(x => x.Code == CodeAt(5))); Word(other, "add", "Eve"); await Task.Delay(300); Check(!tab.View.Recent.Any(x => x.Code == CodeAt(5)), "told NO: that address does not ask again");
    }
    {   // pictures: theirs and mine, a fighter and one of one's own
        var pixels = new byte[Pictures.Bytes]; new Random(5).NextBytes(pixels); string own = Pictures.NameOf(pixels), pic = Word(peer, "pic", "mario");
        Check(await Until(() => Got(pic)) && await Until(() => Row("Alex")!.Picture == "mario"), "a friend's picture: the fighter they play most");
        string Bit(int i, string name) => name[1..] + "." + i + "." + Convert.ToBase64String(pixels, i * Pictures.Part, Math.Min(Pictures.Part, pixels.Length - i * Pictures.Part));
        string early = Word(peer, "bit", Bit(0, own)), badPic = Word(peer, "pic", "..\\..\\x"), badPic2 = Word(peer, "pic", "#" + own[1..] + "\n"); await Task.Delay(400);
        Check(!Got(early) && !Got(badPic) && !Got(badPic2) && Row("Alex")!.Picture == "mario", "pixels nobody asked for and names that are none are ignored");
        string ask = Word(peer, "pic", own); await Until(() => { lock (heard) return heard.Any(h => h == "OSF3 got " + ask + " want"); });
        for (int i = Pictures.Parts - 1; i >= 0; i--) { string b = Word(peer, "bit", Bit(i, own)); await Until(() => Got(b)); }
        Check(await Until(() => Row("Alex")!.Picture == own) && Pictures.Read(data, own)!.SequenceEqual(pixels), "a picture of their own comes over whole, in any order, " + Pictures.Parts + " parts");
        string false1 = "#" + new string('A', 32), no = Word(peer, "pic", false1); await Task.Delay(300); string end1 = "";
        for (int i = 0; i < Pictures.Parts; i++) { end1 = Word(peer, "bit", Bit(i, false1)); await Task.Delay(30); }
        await Until(() => { lock (heard) return heard.Any(h => h == "OSF3 got " + end1 + " no"); });
        Check(Row("Alex")!.Picture == own && Pictures.Read(data, false1) == null && Directory.GetFiles(Pictures.Folder(data)).Length == 1, "pixels that are not what was announced are dropped");
        string back = Word(peer, "pic", "link"); await Until(() => Got(back));
        Check(await Until(() => Row("Alex")!.Picture == "link") && await Until(() => Directory.GetFiles(Pictures.Folder(data)).Length == 0), "back to a fighter: the old picture's file is gone");
        lock (heard) heard.RemoveAll(h => !h.StartsWith("OSF3 key "));
        Array.Reverse(pixels); own = Pictures.NameOf(pixels);
        tab.Send(new FriendsCommand { Op = "picture", Pixels = Convert.ToBase64String(pixels) });
        string[] Bits() { lock (heard) return heard.Where(h => h.StartsWith("OSF3 bit ")).Select(Plain).Distinct().ToArray(); }
        Check(await Until(() => tab.View.MyPicture == own) && await Until(() => Bits().Length == Pictures.Parts, 30), "my own picture goes to the friend who is there: " + Bits().Length + " parts");
        Check(Bits().OrderBy(b => int.Parse(b.Split('.')[1])).SelectMany(b => Convert.FromBase64String(b.Split('.')[2])).SequenceEqual(pixels), "and it is the same picture");
        tab.Send(new FriendsCommand { Op = "picture" });
        Check(await Until(() => tab.View.MyPicture != own) && await Until(() => { lock (heard) return heard.Any(h => h.StartsWith("OSF3 pic ") && !Plain(h).StartsWith('#')); }), "and the fighter again: they are told");
        const string log1 = "[rb] handshake: this game's player 2 (panel 2): ui_chara c100010edaf3c863, colour 0 (stage entry 0: 6900241599b04ed0, hazards 0)", log2 = "[rb] handshake: player 1's choice came: ui_chara c100010edaf3c863, colour 1, and the stage";
        string temp = Path.Combine(data, "count.log"), copy = Path.Combine(data, "count.prev.log"); File.WriteAllLines(temp, new[] { log1, log2, log1 }); File.Copy(temp, copy, true);
        var counts = new Friends(); counts.CountFighters(temp); counts.CountFighters(copy); counts.CountFighters(temp);
        Check(counts.Fighter() == "mario" && counts.Fighters["mario"] == 2 && counts.Fighters.Count == 1, "the fighter played most, from the game's log: only my own choices, each log once");
        File.SetLastWriteTimeUtc(temp, DateTime.UtcNow.AddHours(1)); counts.Fighters["link"] = 3; Check(counts.Fighter() == "link", "it is another one when another is played more"); counts.CountFighters(temp); Check(counts.Fighter() == "mario", "and changes back by itself");
        File.Delete(temp); File.Delete(copy);
    }
    string? mineKey = null; await Until(() => { lock (heard) mineKey = heard.FirstOrDefault(h => h.StartsWith("OSF3 key ")); return mineKey != null; });
    Check(mineKey != null && heard.Count(h => h.StartsWith("OSF3 key ")) == 1 && Encoding.UTF8.GetString(Convert.FromBase64String(mineKey.Split(' ')[3])).Length == 32, "a friend who is online is given a key, and not a second time once they have it (" + heard.Count(h => h.StartsWith("OSF3 key ")) + ")");
    string theirs = "00112233445566778899AABBCCDDEEFF", kid = Word(peer, "key", theirs); Check(await Until(() => Got(kid)), "and theirs is kept");
    string Move(string key, long number, string codeNow, string proofFor) => number + "." + codeNow + "." + Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(Encoding.ASCII.GetBytes(key), Encoding.ASCII.GetBytes("OpenSmash move|" + number + "|" + proofFor)));
    using (var moved = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.6"), port)))
    {
        int movedHeard = 0; _ = Task.Run(async () => { while (true) try { await moved.ReceiveAsync(); movedHeard++; } catch (ObjectDisposedException) { return; } catch (SocketException) { } });
        long now = At(0);
        Word(moved, "move", Move("FF" + theirs[2..], now, CodeAt(6), CodeAt(6))); Word(moved, "move", Move(theirs, now, CodeAt(7), CodeAt(7))); Word(moved, "move", Move(theirs, now, CodeAt(6), CodeAt(7))); await Task.Delay(400);
        Check(Row("Alex")!.Code == friendCode && movedHeard == 0, "a new address with a wrong key, from elsewhere, or with a changed proof is ignored");
        Word(moved, "move", Move(theirs, now, CodeAt(6), CodeAt(6))); Check(await Until(() => Row("Alex")!.Code == CodeAt(6)) && await Until(() => movedHeard > 0), "a friend's new address, proven with the key, is taken over by itself");
        Word(peer, "move", Move(theirs, now, friendCode, friendCode)); await Task.Delay(300); Check(Row("Alex")!.Code == CodeAt(6), "an older or repeated one is not");
        Word(peer, "move", Move(theirs, now + 1, friendCode, friendCode)); Check(await Until(() => Row("Alex")!.Code == friendCode), "and back again");
    }
    Say(peer, "ping idle"); await Until(() => Row("Alex")!.Up);
    string late1 = Bring(peer, room1, At(-1)), far = Bring(peer, room1, At(60 * 24 * 365));
    Check(await Answered(late1, "expired") && await Answered(far, "expired") && tab.View.InviteId == "", "direct invites that ended, or end in a year, are answered 'expired' and not shown");
    Say(peer, "invite " + room1); Say(peer, "invite XYZ " + room1 + " " + At(20), 2); Say(peer, "invite 0000000000000099 p-SHORT " + At(20), 2); Say(peer, "invite 0000000000000098 " + room1 + " soon", 2); await Task.Delay(500);
    Check(tab.View.InviteId == "" && Answers("0000000000000099").Length + Answers("0000000000000098").Length + Answers("XYZ").Length == 0, "malformed ones, and the old form without an end, are neither shown nor confirmed");
    string i1 = Bring(peer, room1, At(20));
    Check(await Until(() => tab.View.InviteFrom == "Alex") && await Answered(i1, "shown"), "a friend's invite arrives and is confirmed by its id");
    string id1 = tab.View.InviteId;
    Bring(peer, room1, At(20), i1); await Until(() => Answers(i1).Length == 2);
    Check(tab.View.InviteId == id1 && Answers(i1).SequenceEqual(new[] { "shown", "shown" }), "a repeated packet gets the same answer and shows nothing new");
    string i2 = Bring(peer, room1, At(25));
    Check(await Answered(i2, "again") && tab.View.InviteId == id1, "the same lobby sent again is one invite");
    string i3 = Bring(peer, room2, At(20));
    Check(await Answered(i3, "limited") && tab.View.InviteId == id1, "another lobby within 30 s is held back, and the sender is told");
    string Saved() { try { return File.ReadAllText(Path.Combine(data, "friends.json")) + File.ReadAllText(Path.Combine(data, "friends.json.bak")); } catch (IOException) { return "busy p-"; } }
    Do("save", "Alex", code: friendCode); await Task.Delay(300);
    tab.Send(new FriendsCommand { Op = "save", Name = "Alex", Old = "Alex", Code = friendCode, Room = "den", Note = "fox" }); await Task.Delay(500);
    Check(!Saved().Contains(room1) && !Saved().Contains(room2) && Saved().Contains("\"den\""), "an invite that was not accepted is not saved, and the friend's own room stays");

    // the invite ends, or its sender is blocked, while a question is open
    hold = true;
    await Task.Delay(30500); string shortRoom = Secret('F'); Bring(peer, shortRoom, new DateTimeOffset(DateTime.UtcNow.AddSeconds(7)).ToUnixTimeSeconds());
    Check(await Until(() => tab.View.InviteId.Length > 0 && tab.View.InviteId != id1), "(an invite that ends in 7 seconds)");
    Do("accept", id: tab.View.InviteId);
    Check(await Until(() => tab.View.Ask != null, 10), "(its question is open)");
    await Task.Delay(7500); Do("answer", id: tab.View.Ask!.Id.ToString(), yes: true);
    Check(await Until(() => tab.View.Message.Contains("expired"), 5) && !GameStart.Running(), "an invite that ends during the question starts nothing");
    async Task<bool> Asked() => await Until(() => tab.View.Ask != null, 10);
    await Task.Delay(26000); string blockRoom = Secret('G'); string i4 = Bring(peer, blockRoom, At(20));
    Check(await Answered(i4, "shown"), "(another invite)");
    string pendingId = tab.View.InviteId;
    Do("accept", id: pendingId); await Asked();
    Do("block", "Alex"); await Task.Delay(500);
    Check(tab.View.InviteId == "" && tab.View.Friends.All(x => x.Name != "Alex"), "blocking takes the pending invite away");
    Do("answer", id: tab.View.Ask?.Id.ToString() ?? "", yes: true); await Until(() => tab.View.Message.Contains("blocked"), 5);
    Check(!GameStart.Running() && tab.View.Message.Contains("blocked"), "blocked during the question: nothing starts");
    Do("accept", id: pendingId); await Task.Delay(500);
    string i5 = Bring(peer, Secret('H'), At(20)); await Task.Delay(700);
    Check(!GameStart.Running() && tab.View.InviteId == "" && Answers(i5).Length == 0 && !Saved().Contains("p-"), "a blocked friend's old notification joins nothing, new invites get no answer, no secret is left");
    Do("unblock", "Alex"); await Task.Delay(200);
    tab.Send(new FriendsCommand { Op = "save", Name = "Alex", Code = friendCode, Room = "den", Note = "fox" }); await Until(() => tab.View.Friends.Any(x => x.Name == "Alex"));
    tab.Send(new FriendsCommand { Op = "favorite", Name = "Alex" });
    Do("join", "Alex"); await Asked();
    var gone = tab; hold = false;
    // (the tab goes away while its question is open)
    tab.Dispose(); await Task.Delay(1500);
    Check(!GameStart.Running() && !first.HasExited, "the launcher closed while a question is open: it counts as no");
    tab = null; tab = new FriendsClient(() => new FriendsCommand { Op = "hello", Root = root }, () => { if (!hold && tab?.View.Ask is { } a) tab.Send(new FriendsCommand { Op = "answer", Id = a.Id.ToString(), Yes = true }); });
    await Until(() => tab.Connected);
    await Task.Delay(1000); i1 = Bring(peer, room1 = Secret('J'), At(20));
    if (!await Until(() => tab.View.InviteId.Length > 0, 3)) { await Task.Delay(30000); i1 = Bring(peer, room1, At(20)); }
    Check(await Until(() => tab.View.InviteId.Length > 0), "(a fresh invite to join)"); id1 = tab.View.InviteId;

    // joining it
    Do("accept", id: "not-an-invite"); await Task.Delay(500);
    Check(!GameStart.Running() && tab.View.Message.Contains("expired"), "a notification whose invite is gone joins nothing");
    int startedAt = tab.View.Started;
    Do("accept", id: id1); Do("accept", id: id1); Do("host");
    Check(await Until(() => GameStart.Running(), 20), "accepting starts the game");
    await Task.Delay(1500);
    Check(Process.GetProcessesByName("ssbu").Length == 1 && tab.View.Started == startedAt + 1, "pressed three times: one game");
    string Log() { using var s = new StreamReader(new FileStream(P("build", "play.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite)); return s.ReadToEnd().Replace("\r", ""); }
    string[] Env(string log) => log.Split('\n').Where(l => l.StartsWith("ENV ")).Select(l => l[4..]).Where(l => !mine.Contains(l.Split('=')[0])).ToArray();
    string log = Log(), batLog = "";
    var joined = Env(log);
    Check(log.Contains("ARGS dump\\modules --status 30\n") && log.Contains("CWD " + root + "\n") && log.Contains("PRIORITY Normal"), "same command, folder and priority as Join SSBU Netplay.bat");
    Check(Env(log).SequenceEqual(new[] { "SSBU_DISCORD=0", "SSBU_NET_NAME=Marky", "SSBU_NET_RELAY=" + friendCode, "SSBU_NET_ROOM=" + room1 }), "joining: only the wanted variables reach the game (" + string.Join(" ", Env(log).Select(e => e.Split('=')[0])) + ")");
    hold = true; tab.Send(new FriendsCommand { Op = "host" });
    Check(await Until(() => tab.View.Ask != null, 10) && Process.GetProcessesByName("ssbu").Length == 1, "HOST during a game asks first: " + tab.View.Message);
    Do("answer", id: tab.View.Ask?.Id.ToString() ?? "", yes: false); await Task.Delay(1500); hold = false;
    Check(Process.GetProcessesByName("ssbu").Length == 1 && tab.View.Ask == null, "NO: the game goes on, and no second one starts");
    lock (heard) heard.Clear();

    string duringGame = Bring(peer, Secret('K'), At(20));
    Check(await Until(() => Answers(duringGame).Length > 0, 4) && Answers(duringGame)[0] is "waiting" or "limited", "an invite during a match waits: " + string.Join(",", Answers(duringGame)));

    // the companion ends in a match: the match goes on
    var game = Process.GetProcessesByName("ssbu")[0];
    first.Quit(); first.WaitForExit(); await Task.Delay(1000);
    Check(!game.HasExited, "the companion killed during a match: the game goes on");
    procs.Add(Companion());
    Check(await Until(() => tab.Connected && tab.View.Friends.Count == 2, 20), "the tab connects again to a new companion");
    Check(tab.View.NetState == FriendsState.Checking && tab.View.State != FriendsState.Integrated, "started during a match, it says 'checking', never 'compatible'");
    Put(P("stop"), "");
    Check(await Until(() => !GameStart.Running()), "(the stand-in game ends)");
    Check(await Until(() => tab.View.Recent.Any(r => r.Name == "Zed") && tab.View.LastMatch.Contains("rollback active"), 25), "after the match: the player is in recent players, rollback shown");
    Check(!File.ReadAllText(P("build", "play.log")).Contains(room1), "the secret is blanked in the log");
    File.Delete(P("stop"));
    Check(await Until(() => tab.View.NetState == FriendsState.Unverified, 90), "the check is made after the match");
    Do("discord"); Check(await Until(() => tab.View.Message.Contains("No private lobby is running")), "no lobby: no invite");

    // hosting. An address file of an earlier lobby is lying there
    Put(P("netplay_address.txt"), "room code: 0FW00-28KKW\nRoom: " + Secret('Z') + "\n");
    Do("visibility"); await Until(() => tab.View.Public); Do("host");
    Check(await Until(() => tab.View.Message.Contains("start from the launcher")) && !GameStart.Running(), "public without the launcher's own start: refused, nothing is started");
    Do("visibility"); await Until(() => !tab.View.Public); Do("host");
    Check(await Until(() => GameStart.Running() && tab.View.Running == "private"), "hosting starts a private lobby");
    await Until(() => Log().Contains("[rb]"));
    var env = Env(Log());
    string key = env.FirstOrDefault(e => e.StartsWith("SSBU_NET_ROOM="))?[14..] ?? "";
    Check(env.Length == 7 && env.Contains("SSBU_DISCORD=0") && env.Contains("SSBU_NET_HOST=1") && env.Contains("SSBU_NET_PORT=39420") && env.Contains("SSBU_NET_LAN=0") && System.Text.RegularExpressions.Regex.IsMatch(key, "^p-[0-9A-HJKMNP-TV-Z]{20}$"), "hosting: port 39420, a random 100-bit room, no LAN announcement");
    Check(Log().Contains("ARGS dump\\modules --status 30\n"), "hosting: the .bat's command, no online server");
    using (var guest = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.8"), port)))
    {   // (Bo has no address yet)
        string host = ""; _ = Task.Run(async () => { while (true) try { string t = Encoding.UTF8.GetString((await guest.ReceiveAsync()).Buffer); if (t.StartsWith("OSF3 got ")) host = Encoding.UTF8.GetString(Convert.FromBase64String(t.Split(' ')[3])); } catch (ObjectDisposedException) { return; } catch (SocketException) { } });
        Word(guest, "in", room1 + "|Bo"); Word(guest, "in", "Bo"); await Task.Delay(400); Check(host == "" && Row("Bo")!.Code == "", "a guest who does not know this lobby's secret is not believed");
        Word(guest, "in", key + "|Bo"); Check(await Until(() => tab.View.Recent.Any(x => x.Name == "Bo" && x.Code == CodeAt(8))) && await Until(() => host == "Marky") && Row("Bo")!.Code == "", "someone with a friend's name joins my private lobby: they learn my name, and I am asked whether it is them");
        Do("befriend", "Bo", id: tab.View.Recent.First(x => x.Code == CodeAt(8)).Ask, code: CodeAt(8)); Check(await Until(() => Row("Bo")!.Code == CodeAt(8)), "yes: their address is filled in");
        Do("save", "Bo"); tab.Send(new FriendsCommand { Op = "save", Name = "Bo", Old = "Bo" }); await Until(() => Row("Bo")!.Code == "");
    }
    Put(P("stop"), ""); await Until(() => !GameStart.Running()); File.Delete(P("stop"));
    Check(await Until(() => { try { return !File.ReadAllText(Path.Combine(data, "friends.json")).Contains(key); } catch (IOException) { return false; } }, 45), "a closed lobby's secret is dropped");
    string address = File.ReadAllText(P("netplay_address.txt"));
    Check(!address.Contains(key) && address.Contains("room code: 0FW00-28KKW") && await Until(() => Saved() is var now && !now.StartsWith("busy") && !now.Contains(key), 2), "and it leaves the game's address file and the list's backup; the rest of the file stays");
    Check(await Until(() => tab.View.NetState == FriendsState.NetOk && tab.View.State == FriendsState.Integrated, 90), "a private match with rollback agreed proves this game: " + tab.View.State + " / " + tab.View.NetState);
    Do("host"); await Until(() => GameStart.Running()); await Until(() => Log().Contains("[rb]"));
    string key2 = Env(Log()).First(e => e.StartsWith("SSBU_NET_ROOM="))[14..];
    Check(key2 != key, "the next lobby has a new secret, so old invites do not reach it");

    if (args.Contains("clipboard"))
    {   // INVITE while hosting: copied and delivered
        string Until2() => System.Text.RegularExpressions.Regex.Match(Clip("[Windows.Forms.Clipboard]::GetText()"), "Valid until: [^\r\n]+").Value;
        string[] Sent() { lock (heard) return heard.Where(h => h.StartsWith("OSF2 invite")).ToArray(); }
        await Until(() => tab.View.Friends.Any(x => x.Name == "Alex"));
        lock (heard) heard.Clear();
        ack = "late"; tries = 0; Do("visibility"); await Until(() => tab.View.Public);
        Do("invite", "Alex");
        Check(await Until(() => tab.View.Message.Contains("received it"), 25) && tries == 3, "INVITE is copied and confirmed, also when the answer is late: " + tab.View.Message);
        Check(tab.View.Running == "private" && Sent().All(x => x.Split(' ')[3] == key2), "the next lobby was set to PUBLIC: the running private one is still what is sent");
        Do("visibility"); await Until(() => !tab.View.Public);
        string end1 = Until2(), ends1 = Sent()[0].Split(' ')[4];
        await Task.Delay(61000);   // (the clock moves on a minute)
        ack = "wrong"; Do("invite", "Alex");
        Check(await Until(() => tab.View.Message.Contains("not confirmed"), 25), "answers to another invite, from another PC or in the old form do not count: not confirmed");
        Check(end1.Length > 20 && Until2() == end1 && Sent().All(x => x.Split(' ')[4] == ends1), "sent again a minute later, copied and direct: the same end");
        ack = "none"; Do("invite", "Alex");
        Check(await Until(() => tab.View.Message.Contains("Notifying"), 5) && await Until(() => tab.View.Message.Contains("not confirmed"), 25), "no answer: said as not confirmed, the copy stays");
        string formats = Clip("[Windows.Forms.Clipboard]::GetDataObject().GetFormats() -join ' '");
        Check(formats.Contains("ExcludeClipboardContentFromMonitorProcessing") && formats.Contains("CanIncludeInClipboardHistory") && formats.Contains("CanUploadToCloudClipboard"), "the copied invite is kept out of clipboard history and cloud sync");
        string[] hosted = Env(Log());
        Put(P("stop"), ""); await Until(() => !GameStart.Running()); File.Delete(P("stop"));
        string Copied(string room) => "Clip-Set '" + Friends.Invite(friendCode, room, DateTime.UtcNow.AddMinutes(20)).Replace("'", "''") + "'";
        string roomC = "p-" + new string('C', 20), roomD = "p-" + new string('D', 20);
        // the real Host and Join SSBU Netplay.bat, on a clean environment, against what Friends started
        async Task<string[]> Bat(string file, params string[] answers)
        {
            File.Delete(P("build", "play.log"));
            var psi = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, Arguments = "/d /c \"\"" + P("launchers", file) + "\"\"" };
            foreach (var k in GameStart.Cleared.Concat(psi.Environment.Keys.Where(k => k.StartsWith("OPENSMASH_FRIENDS_")).ToList())) psi.Environment.Remove(k);
            psi.Environment["PATH"] = Environment.SystemDirectory + ";" + Environment.GetEnvironmentVariable("PATH");   // (Windows' own timeout, not another one)
            using var bat = Process.Start(psi)!;
            var said = new StringBuilder(); var one = new char[1];
            _ = Task.Run(async () => { while (await bat.StandardOutput.ReadAsync(one, 0, 1) == 1) lock (said) said.Append(one[0]); });
            foreach (var answer in answers)
            {   // (each prompt takes all that is waiting: one answer at a time)
                await Until(() => { lock (said) return said.ToString().EndsWith(": "); });
                lock (said) said.Append('|');
                bat.StandardInput.Write(answer + "\r\n"); bat.StandardInput.Flush();
            }
            await Until(() => GameStart.Running()); await Until(() => File.Exists(P("build", "play.log")) && Log().Contains("[rb]"));
            if (!File.Exists(P("build", "play.log"))) { bat.Kill(true); return new[] { file + " did not start the game: " + said }; }
            var got = Env(Log()); batLog = Log();
            Put(P("stop"), ""); await Until(() => !GameStart.Running()); File.Delete(P("stop")); bat.Kill(true);
            return got;
        }
        var byHost = await Bat("Host SSBU Netplay.bat", "Marky", key2, ""); string hostLog = batLog;
        var byJoin = await Bat("Join SSBU Netplay.bat", friendCode, "Marky", room1);
        Check(hosted.Except(byHost).SequenceEqual(new[] { "SSBU_DISCORD=0", "SSBU_NET_LAN=0", "SSBU_NET_LOG=1" }) && !byHost.Except(hosted).Any(), "Host .bat and Friends: the same but SSBU_DISCORD=0, SSBU_NET_LAN=0 and SSBU_NET_LOG=1 (" + string.Join(" ", hosted.Except(byHost).Concat(byHost.Except(hosted))) + ")");
        Check(joined.Except(byJoin).SequenceEqual(new[] { "SSBU_DISCORD=0" }) && !byJoin.Except(joined).Any(), "Join .bat and Friends: the same but SSBU_DISCORD=0 (" + string.Join(" ", joined.Except(byJoin).Concat(byJoin.Except(joined))) + ")");
        string Head(string l) => string.Join('\n', l.Split('\n').Take(3));
        Check(Head(hostLog) == Head(batLog) && Head(batLog) == Head(log), "both .bat files and Friends: the same command, folder and priority");
        await Task.Delay(3000);
        string shown = tab.View.InviteId;
        Clip(Copied(roomC)); await Task.Delay(1500);
        Check(tab.View.InviteId == shown && !tab.View.Clip, "CLIP off: a copied invite is not looked at");
        Do("clip"); await Until(() => tab.View.Clip);
        Clip("Clip-Set 'shopping list'"); await Task.Delay(800);
        Check(tab.View.InviteId == shown, "CLIP on: other text does nothing");
        Clip(Copied(roomD));
        Check(await Until(() => tab.View.InviteId != shown && tab.View.InviteFrom == "Alex"), "CLIP on: a copied invite is offered");
        shown = tab.View.InviteId;
        Do("clip"); await Until(() => !tab.View.Clip);
        Clip(Copied("p-" + new string('E', 20))); await Task.Delay(1500);
        Check(tab.View.InviteId == shown, "CLIP off again: listening stops");
        Clip("Clip-Set '" + Friends.Invite(friendCode, roomC, DateTime.UtcNow.AddMinutes(20)).Replace("Valid until", "Valid").Replace("'", "''") + "'"); Do("paste");
        Check(await Until(() => tab.View.Message.Contains("incomplete")) && !GameStart.Running(), "JOIN COPIED INVITE with a damaged one: " + tab.View.Message);
        Clip("Clip-Set '" + Friends.Invite(friendCode, roomC, DateTime.UtcNow.AddMinutes(-3)).Replace("'", "''") + "'"); Do("paste");
        Check(await Until(() => tab.View.Message.Contains("expired")) && !GameStart.Running(), "JOIN COPIED INVITE with an expired one: " + tab.View.Message);
        Clip("Clip-Set 'nothing'"); Do("paste");
        Check(await Until(() => tab.View.Message.Length > 0 && !tab.View.Message.Contains("expired")) && !GameStart.Running(), "JOIN COPIED INVITE without one: " + tab.View.Message);
    }
    Check(await silentEnd is > 8 and < 14, "the pipe: who connects and says nothing is dropped after 10 s");
    Do("tray"); await Task.Delay(200); Do("tray"); Put(P("stop"), ""); await Until(() => !GameStart.Running());
    var live = procs.Last(); live.Refresh();
    // TRAY off: it closes with the launcher
    tab.Dispose();
    if (Process.GetProcessesByName("OpenSmash").Length > 0) Console.WriteLine("INFO the real launcher is open: 'TRAY off closes the companion' not tested");
    else Check(await Until(() => live.HasExited, 45), "TRAY off: the companion closes after the launcher");
}
finally
{
    if (args.Contains("clipboard")) Clip(saved.Length > 0 ? "Clip-Set ([Text.Encoding]::Unicode.GetString([Convert]::FromBase64String([Console]::In.ReadToEnd())))" : "[Windows.Forms.Clipboard]::Clear()", saved);
    if (Directory.Exists(root)) File.WriteAllText(P("stop"), "");
    foreach (var p in procs) try { if (!p.HasExited) p.Quit(); } catch { }
    for (int i = 0; i < 50 && GameStart.Running(); i++) await Task.Delay(100);
    await Task.Delay(500);
    try { Directory.Delete(box, true); } catch { }
}
Console.WriteLine(bad == 0 ? "ALL PASS" : bad + " FAILED");
return bad == 0 ? 0 : 1;

// A router's port list, as Windows' UPnP object gives it. It counts what would change it.
public sealed class FakeMap { public FakeMap(string client, string outside) { InternalClient = client; ExternalIPAddress = outside; } public string InternalClient { get; } public string ExternalIPAddress { get; } }
public sealed class FakeMaps
{
    public FakeMap? Map; public int Changes;
    public object this[int port, string protocol] => port == 39420 && protocol == "UDP" && Map != null ? Map : throw new FileNotFoundException();
    public object? Add(int a, string b, int c, string d, bool e, string f) { Changes++; return null; }
    public void Remove(int a, string b) => Changes++;
}
