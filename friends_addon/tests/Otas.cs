// The part "ota" of the tests (Program.cs): new versions of Friends over the network. A web server on this PC stands in for
// GitHub, with keys made here; the setup in its packages is a stand-in too (test_ota.ps1 has the real one). First argument: the
// folder of the add-on whose own files must all be allowed in a package.
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenSmash.FriendsCore;

static class Otas
{
    static int bad;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) bad++; }
    static async Task<bool> Until(Func<bool> what, double seconds = 12) { for (int i = 0; i < seconds * 20; i++) { if (what()) return true; await Task.Delay(50); } return what(); }
    static string Hash(byte[] b) => Convert.ToHexString(SHA256.HashData(b));
    static byte[] Text(string s) => Encoding.UTF8.GetBytes(s);

    static byte[] Zip(IEnumerable<(string Name, byte[] Data)> files)
    {
        var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, true)) foreach (var (n, d) in files) { using var s = z.CreateEntry(n).Open(); s.Write(d); }
        return m.ToArray();
    }
    // a package as Sign makes it; more: files on top of it that its list does not name
    static byte[] Package(string version, Action<Dictionary<string, byte[]>> change = null, (string, byte[])[] more = null, Func<string, string> list = null)
    {
        var f = new Dictionary<string, byte[]>
        {
            ["version.txt"] = Text(version + "\r\n"), ["friends.ps1"] = Text("# x"), ["core/A.cs"] = Text("// a"),
            // (the stand-in setup: notes how it was called, and leaves the answer that the test asks for)
            ["update.ps1"] = Text("$d = $env:OPENSMASH_FRIENDS_DIR; Add-Content \"$d\\ran.txt\" \"$args\"; Start-Sleep 1; [IO.File]::WriteAllText(\"$d\\update\\result.txt\", [IO.File]::ReadAllText(\"$d\\answer.txt\") + \"`r`n\" + $args[2] + \"`r`n\")"),
        };
        string all = string.Join("\n", f.Select(x => Hash(x.Value) + "  " + x.Key.Replace('/', '\\'))) + "\n";
        change?.Invoke(f);
        return Zip(f.Append(new("files.txt", Text(list?.Invoke(all) ?? all))).Select(x => ("friends_addon/" + x.Key, x.Value)).Concat(more ?? Array.Empty<(string, byte[])>()));
    }

    sealed class Web : IDisposable
    {
        readonly TcpListener _l = new(IPAddress.Loopback, 0);
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> Files = new();
        public int Asked, Cut, Slow, Hold; public string Elsewhere = ""; public string Heads = "";
        public string At { get; private set; }
        public Web() { _l.Start(); At = "http://127.0.0.1:" + ((IPEndPoint)_l.LocalEndpoint).Port + "/"; _ = Task.Run(async () => { while (true) { TcpClient c; try { c = await _l.AcceptTcpClientAsync(); } catch (Exception) { return; } _ = Task.Run(() => Serve(c)); } }); }
        void Serve(TcpClient c)
        {
            using (c) try
            {
                var s = c.GetStream(); var all = new StringBuilder(); var b = new byte[4096];
                while (!all.ToString().Contains("\r\n\r\n")) { int n = s.Read(b); if (n == 0) return; all.Append(Encoding.ASCII.GetString(b, 0, n)); }
                Interlocked.Increment(ref Asked); Heads = all.ToString();
                string path = Heads.Split(' ')[1].TrimStart('/');
                void Head(string x) => s.Write(Encoding.ASCII.GetBytes("HTTP/1.1 " + x + "\r\nConnection: close\r\n\r\n"));
                if (Hold > 0 && path.EndsWith("update.json")) Thread.Sleep(Hold);
                if (Elsewhere.Length > 0) { Head("302 Found\r\nLocation: " + Elsewhere + "\r\nContent-Length: 0"); return; }
                if (path.StartsWith("releases/latest/")) { Head("302 Found\r\nLocation: /assets/" + path[path.LastIndexOf('/')..].Trim('/') + "\r\nContent-Length: 0"); return; }   // (as GitHub does)
                if (path.StartsWith("releases/download/")) path = "assets/" + path["releases/download/".Length..];
                if (!Files.TryGetValue(path, out var d)) { Head("404 Not Found\r\nContent-Length: 0"); return; }
                Head("200 OK\r\nContent-Length: " + d.Length);
                int end = path.EndsWith(".zip") && Cut-- > 0 ? d.Length / 2 : d.Length;
                for (int i = 0; i < end; i += 4096) { s.Write(d, i, Math.Min(4096, end - i)); if (Slow > 0 && path.EndsWith(".zip")) Thread.Sleep(Slow); }
            }
            catch (IOException) { }
        }
        public void Dispose() => _l.Stop();
    }

    public static async Task<int> Run(string addon, string app, string fake)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256); using var big = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        string Pub(ECDsa k) => Convert.ToBase64String(k.ExportSubjectPublicKeyInfo());
        byte[] Say(string version, byte[] zip, string notes = "New: things.\nMore.", string name = Ota.App) => JsonSerializer.SerializeToUtf8Bytes(new { name, version, size = zip.Length, sha256 = Hash(zip), notes });
        string Sig(byte[] m, ECDsa k) => Convert.ToBase64String(k.SignData(m, HashAlgorithmName.SHA256));
        string box = Path.Combine(Path.GetTempPath(), "friends ota " + Guid.NewGuid().ToString("N")[..6]), root = Path.Combine(box, "Open Smash"), mine = Path.Combine(root, "friends_addon"), data = Path.Combine(box, "data");
        void Put(string file, string text) { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, text); }
        Directory.CreateDirectory(box);

        // ---- the signature
        var zip = Package("3.1.0"); var m = Say("3.1.0", zip); var keys = new[] { Pub(key) };
        Check(Ota.Read(m, Sig(m, key), keys) is { } r1 && r1.Version == new Version(3, 1, 0) && r1.Notes.StartsWith("New"), "a release signed with the owner's key is read");
        var turned = (byte[])m.Clone(); turned[Array.IndexOf(turned, (byte)'1')]++;
        Check(Ota.Read(turned, Sig(m, key), keys) == null && Ota.Read(m, Sig(m, other), keys) == null && Ota.Read(m, "", keys) == null && Ota.Read(m, "????", keys) == null && Ota.Read(m, Sig(m, key), Array.Empty<string>()) == null && Ota.Read(m, Sig(m, big), new[] { Pub(big) }) == null,
            "changed after signing, signed by somebody else, not signed, no key here, another kind of key: refused");
        var foreign = Say("3.1.0", zip, name: "Something else"); var odd = Say("3.1.0-beta", zip);
        Check(Ota.Read(foreign, Sig(foreign, key), keys) == null && Ota.Read(odd, Sig(odd, key), keys) == null, "a good signature under something that is no release of Friends: refused");
        Check(Ota.Read(m, Sig(m, key), new[] { Pub(other), Pub(key) }) != null, "two keys, while the owner changes them");

        // ---- the package
        string at = Path.Combine(box, "p.zip"), to = Path.Combine(box, "stage");
        string Try(byte[] z, string version = "3.1.0", string hash = null) { File.WriteAllBytes(at, z); return Ota.Unpack(at, new Release(Version.Parse(version), z.Length, hash ?? Hash(z), ""), to); }
        Check(Try(zip) == "" && File.ReadAllText(Path.Combine(to, "friends_addon", "core", "A.cs")) == "// a", "a whole package is unpacked");
        Check(Try(zip, hash: new string('0', 64)).Contains("not the signed one") && Try(zip, "3.2.0").Contains("version"), "another file than the signed one, or another version inside: refused");
        var evil = new[] { "friends_addon/../../evil.txt", "../evil.txt", "/evil.txt", "C:/evil.txt", "friends_addon\\..\\evil.txt", "friends_addon/core/../../../evil.txt", "friends_addon/core/a:b.cs", "friends_addon/nul.txt", "friends_addon/core/x.cs.", "evil.txt",
            "friends_addon/app/x.cs", "friends_addon/state.json", "friends_addon/kept/x.cs", "friends_addon/steam/OpenSmash-Steam.exe", "friends_addon/core/x.dll", "friends_addon/previous-00000000/undo.txt", "friends_addon/yours/x.cs", "friends_addon/CORE/a.CS" };
        var through = evil.Where(e => Try(Package("3.1.0", more: new[] { (e, Text("x")) })) == "").ToList();
        Check(through.Count == 0 && !Directory.EnumerateFiles(box, "evil*", SearchOption.AllDirectories).Any(), evil.Length + " names that lead out of the folder, or to what is the player's or the setup's: refused " + string.Join(" ", through));
        Check(Try(Package("3.1.0", more: new[] { ("friends_addon/core/B.cs", Text("x")) })).Contains("not in its list") && Try(Package("3.1.0", f => f["core/A.cs"] = Text("// b"))).Contains("not as its list") && Try(Package("3.1.0", f => f.Remove("core/A.cs"))).Contains("not as its list") && Try(Package("3.1.0", list: _ => "nonsense")).Contains("not as its list"),
            "a file too many, changed or missing, a damaged list: refused");
        var own = File.ReadAllLines(Path.Combine(addon, "files.txt")).Where(l => l.Length > 66).Select(l => l[66..].Replace('\\', '/')).ToList();
        Check(own.Count > 60 && own.All(Ota.Allowed), "all " + own.Count + " files of Friends itself are allowed ones " + string.Join(" ", own.Where(o => !Ota.Allowed(o))));
        Check(Ota.Source(mine) == ("", Array.Empty<string>()) || Ota.Source(mine).Base == "", "no owner's place set up: nothing is asked");

        // ---- the companion
        using var web = new Web();
        void Publish(string version, byte[] z, ECDsa by = null, string notes = "New: things.\nMore.") { var x = Say(version, z, notes); web.Files["assets/update.json"] = x; web.Files["assets/update.sig"] = Text(Sig(x, by ?? key)); web.Files["assets/v" + version + "/" + Ota.Package] = z; }
        int port = 41000 + Random.Shared.Next(2000);
        foreach (var (k, v) in new[] { ("DIR", data), ("PORT", port.ToString()), ("QUIET", "1"), ("TICK", "1000"), ("UPDATE", web.At) }) Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_" + k, v);
        foreach (var f in Directory.GetFiles(fake)) { Directory.CreateDirectory(Path.Combine(root, "build")); File.Copy(f, Path.Combine(root, "build", Path.GetFileName(f)), true); }
        Put(Path.Combine(root, "OpenSmash.exe"), "x"); Put(Path.Combine(root, "config", "version.ini"), "1"); Put(Path.Combine(root, "config", "launcher.ini"), "[opensmash]\nupnp_warn = off\n");
        Put(Path.Combine(mine, "version.txt"), "3.0.0\r\n"); Put(Path.Combine(mine, "update_source.json"), JsonSerializer.Serialize(new { repo = "someone/something", keys }));
        string code = Friends.RoomCode(IPAddress.Parse("127.0.0.2"), 39420), list = "{\"Version\":2,\"Tray\":true,\"AutoUpdate\":AUTO,\"List\":[{\"Name\":\"Alex\",\"Code\":\"" + code + "\",\"Note\":\"fox\"}]}";
        string answer = Path.Combine(data, "answer.txt"), ran = Path.Combine(data, "ran.txt"), stop = Path.Combine(root, "stop");
        int Ran() { try { return File.ReadAllLines(ran).Length; } catch (IOException) { return 0; } }
        Process one = null; FriendsClient tab = null; bool yes = true; string asked = "";
        void Open() => tab = new FriendsClient(() => new FriendsCommand { Op = "hello", Root = root }, () => { if (tab?.View.Ask is { } a) { asked = a.Text; tab.Send(new FriendsCommand { Op = "answer", Id = a.Id.ToString(), Yes = yes }); } });
        async Task Begin(bool auto, string disk = null, bool open = true)
        {
            tab?.Dispose(); tab = null; if (one is { HasExited: false }) { one.Quit(); one.WaitForExit(); }
            if (Directory.Exists(data)) Directory.Delete(data, true);
            Put(Path.Combine(data, "friends.json"), list.Replace("AUTO", auto ? "true" : "false"));
            Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_DISK", disk);
            var psi = new ProcessStartInfo("dotnet") { UseShellExecute = false };
            foreach (var a in new[] { Path.Combine(app, "OpenSmash.Friends.dll"), "--root", root, "--addon", mine }) psi.ArgumentList.Add(a);
            one = Process.Start(psi);
            if (open) { Open(); await Until(() => tab.Connected && tab.View.Friends.Count == 1, 20); }
        }
        async Task<string> Press(string op = "update") { string was = tab.View.Message; tab.Send(new FriendsCommand { Op = op }); await Until(() => tab.View.Update == "" && tab.View.Message.Length > 0 && tab.View.Message != was, 15); return tab.View.Message; }
        try
        {
            // no network, nothing published, a bad signature, an older version
            Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_UPDATE", "http://127.0.0.1:9/"); await Begin(true); string said = await Press();
            Check(said.Contains("works as before") && tab.View.Friends[0].Detail.Contains("fox") && tab.View.Version == "3.0.0" && tab.View.AutoUpdate, "no network: it is said when asked, and all else goes on: " + said);
            Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_UPDATE", web.At); await Begin(true); Check((await Press()).Contains("404") && tab.View.UpdateTo == "", "nothing published yet: the same");
            Publish("3.1.0", zip, other); Check((await Press()).Contains("not signed") && tab.View.UpdateTo == "", "a release signed by somebody else is refused");
            Publish("2.9.0", Package("2.9.0")); Check((await Press()).Contains("newest") && tab.View.UpdateTo == "", "an older release is never offered");
            Publish("3.0.0", Package("3.0.0")); Check((await Press()).Contains("newest"), "nor the same one");
            web.Elsewhere = "http://127.0.0.2:" + port + "/x"; Check((await Press()).Contains("another place"), "a release that points to another place is not followed"); web.Elsewhere = "";

            // found when Friends starts; not loaded without being asked when AUTO UPDATE is off
            Publish("3.1.0", zip); await Begin(false);
            Check(await Until(() => tab.View.UpdateTo == "3.1.0") && tab.View.UpdateNotes.StartsWith("New: things.") && web.Heads.Contains("GET ") && !web.Heads.Contains("Cookie") && !web.Heads.Contains("User-Agent"), "found by itself at the start, with its notes; the question to GitHub names nobody");
            await Task.Delay(2500); Check(!File.Exists(Path.Combine(data, "update", "3.1.0.zip")) && Ran() == 0, "AUTO UPDATE off: it is only shown");
            yes = false; tab.Send(new FriendsCommand { Op = "update" }); Check(await Until(() => tab.View.Message.Contains("until tomorrow")) && asked.Contains("Friends 3.1.0 (you have 3.0.0)") && asked.Contains("New: things.") && Ran() == 0, "the question has both versions and the notes; LATER: nothing is done"); yes = true;

            // a notification is for one package
            tab.Send(new FriendsCommand { Op = "updatenow", Id = new string('0', 64) }); Check(await Until(() => tab.View.Message.Contains("not the newest any more")) && !File.Exists(Path.Combine(data, "update", "3.1.0.zip")) && Ran() == 0, "UPDATE NOW on a notification of another package: nothing is loaded");
            // damaged and cut off
            var broken = (byte[])zip.Clone(); broken[broken.Length / 2] ^= 1; web.Files["assets/v3.1.0/" + Ota.Package] = broken; tab.Send(new FriendsCommand { Op = "updatenow" });
            Check(await Until(() => tab.View.Message.Contains("not the signed package")) && !Directory.Exists(Path.Combine(data, "update", "3.1.0")) && Ran() == 0, "a damaged package is thrown away");
            web.Files["assets/v3.1.0/" + Ota.Package] = zip; web.Cut = 1; await Press(); tab.Send(new FriendsCommand { Op = "updatenow" }); Check(await Until(() => tab.View.Message.Contains("was not loaded")) && Ran() == 0, "a download that is cut off: nothing is changed: " + tab.View.Message);
            await Press(); Put(answer, "failed|3.1.0|it did not build here"); tab.Send(new FriendsCommand { Op = "updatenow" });
            Check(await Until(() => Ran() == 1) && File.ReadAllText(ran).Contains("-Auto -To " + mine) && File.ReadAllText(ran).Contains("-Reopen"), "tried again it is loaded, and its setup is started for this folder");
            Check(await Until(() => tab.View.Message.Contains("is back as it was: it did not build here")), "a setup that failed: the reason is shown");

            // taken back, or made again, after it was loaded
            web.Files.TryRemove("assets/update.json", out var there); int before = web.Asked; tab.Send(new FriendsCommand { Op = "updatenow" }); Check(await Until(() => web.Asked > before) && await Until(() => tab.View.Update == "") && !await Until(() => Ran() > 1, 2), "a release that was taken back after it was loaded is not installed: " + tab.View.Message);
            web.Files["assets/update.json"] = there;

            // LATER while the install waits for GitHub's answer; and a result that is another folder's
            await Begin(false); await Until(() => tab.View.UpdateTo == "3.1.0"); web.Hold = 1500; tab.Send(new FriendsCommand { Op = "updatenow" });
            await Until(() => File.Exists(Path.Combine(data, "update", "3.1.0.zip")) && tab.View.Update == "checking"); tab.Send(new FriendsCommand { Op = "updatelater" });
            Check(await Until(() => tab.View.Message.Contains("until tomorrow")) && !await Until(() => Ran() > 0, 4), "LATER while it looks once more whether it is the newest: nothing is installed"); web.Hold = 0;
            string left = Path.Combine(data, "update", "result.txt"); Put(left, "failed|3.1.0|no\r\n" + Path.Combine(box, "another", "friends_addon") + "\r\n"); await Task.Delay(2500);
            Check(File.Exists(left) && !tab.View.Message.Contains("could not be installed"), "what the setup of another OpenSmash folder left is not taken for this one's");
            Put(left, "failed|3.1.0|no\r\n" + mine + "\\\r\n"); Check(await Until(() => tab.View.Message.Contains("could not be installed")) && !File.Exists(left), "its own is");
            await Begin(true); await Until(() => tab.View.UpdateTo == "3.1.0");

            // a call, a lobby
            using (var peer = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"), port)))
            {
                var me = new IPEndPoint(IPAddress.Loopback, port); peer.Send(Text("OSF3 call 00000000000000C1 " + Convert.ToBase64String(Text("00000000000000AB"))), me);
                await Until(() => tab.View.Call == "Ringing"); tab.Send(new FriendsCommand { Op = "updatenow" }); Check(await Until(() => tab.View.Message.Contains("after the call")) && Ran() == 0, "never during a call");
                tab.Send(new FriendsCommand { Op = "hang", Name = "Alex", Id = "00000000000000AB" }); await Until(() => tab.View.Call == "");
                Put(answer, "later|3.1.0|a test"); tab.Send(new FriendsCommand { Op = "updatenow" }); await Until(() => tab.View.Update == "installing");
                peer.Send(Text("OSF3 call 00000000000000C2 " + Convert.ToBase64String(Text("00000000000000AC"))), me); await Task.Delay(500); tab.Send(new FriendsCommand { Op = "host" });
                Check(await Until(() => tab.View.Message.Contains("being updated"), 3) && tab.View.Call == "" && !GameStart.Running(), "while it is installed no call and no game begins"); await Until(() => tab.View.Update == "" && tab.View.Message.Contains("waits"));
            }
            web.Hold = 1500; await Begin(true); Put(answer, "done|3.1.0|"); web.Hold = 0; Check(await Until(() => Ran() == 1, 60), "AUTO UPDATE on, OpenSmash was opened just now: it goes in by itself"); await Task.Delay(2500);
            // (from here on: OpenSmash is open for longer, and the player is at the PC)
            Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_JUSTOPENED", "0"); Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_AWAY", Path.Combine(box, "away"));
            await Begin(true); await Until(() => tab.View.UpdateTo == "3.1.0" && File.Exists(Path.Combine(data, "update", "3.1.0.zip")) && tab.View.Update == "");
            await Task.Delay(4000); Check(Ran() == 0, "AUTO UPDATE on: it is loaded by itself, and waits while OpenSmash is open");
            Put(answer, "done|3.1.0|"); await Until(() => tab.View.NetState != FriendsState.Checking, 60); tab.Send(new FriendsCommand { Op = "host" }); await Until(() => GameStart.Running() && tab.View.Playing, 25); tab.Send(new FriendsCommand { Op = "updatenow" });
            bool held = await Until(() => tab.View.Message.Contains("after the game")); tab.Dispose(); tab = null; await Task.Delay(5000);
            Check(held && Ran() == 0 && GameStart.Running(), "never during a lobby or a game, asked for or by itself");
            Put(stop, ""); await Until(() => !GameStart.Running()); File.Delete(stop);
            Check(await Until(() => Ran() == 1, 60) && !File.ReadAllText(ran).Contains("-Reopen"), "the game ended and OpenSmash is closed: it goes in by itself");
            Open(); await Until(() => tab.Connected && tab.View.Friends.Count == 1); Check(await Until(() => tab.View.Message.Contains("is installed")) && tab.View.Friends[0].Detail.Contains("fox"), "and says so; the friends are as before");

            // a game that starts during the download
            var noise = RandomNumberGenerator.GetBytes(600000); var files = new Dictionary<string, byte[]> { ["version.txt"] = Text("3.2.0\r\n"), ["friends.ps1"] = Text("#"), ["update.ps1"] = Text("#"), ["core/Fat.cs"] = noise };
            var fat = Zip(files.Append(new("files.txt", Text(string.Join("\n", files.Select(x => Hash(x.Value) + "  " + x.Key.Replace('/', '\\')))))).Select(x => ("friends_addon/" + x.Key, x.Value)));
            Publish("3.2.0", fat); web.Slow = 60; await Begin(true); await Until(() => tab.View.Update == "loading"); var game = Process.Start(new ProcessStartInfo(Path.Combine(root, "build", "ssbu.exe")) { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            Check(await Until(() => tab.View.Playing && tab.View.Update == "", 6) && !File.Exists(Path.Combine(data, "update", "3.2.0.zip")), "a game starts: the download stops"); web.Slow = 0;
            Put(stop, ""); await Until(() => !GameStart.Running()); File.Delete(stop); Check(await Until(() => File.Exists(Path.Combine(data, "update", "3.2.0.zip")), 40), "and goes on after it");

            // a full disk
            await Begin(false, "1000000"); await Until(() => tab.View.UpdateTo == "3.2.0"); tab.Send(new FriendsCommand { Op = "updatenow" }); Check(await Until(() => tab.View.Message.Contains("free disk space")) && !File.Exists(Path.Combine(data, "update", "3.2.0.zip")), "no disk space: it is said, and nothing is loaded");
        }
        catch (Exception e) { Check(false, "stopped: " + e); }
        finally
        {
            Put(stop, ""); tab?.Dispose(); if (one is { HasExited: false }) one.Quit();
            for (int i = 0; i < 50 && GameStart.Running(); i++) await Task.Delay(100);
            await Task.Delay(500); try { Directory.Delete(box, true); } catch { }
        }
        Console.WriteLine(bad == 0 ? "ALL PASS" : bad + " FAILED");
        return bad == 0 ? 0 : 1;
    }
}
