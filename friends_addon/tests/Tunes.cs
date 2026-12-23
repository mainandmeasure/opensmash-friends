// The part "tune" of the tests (Program.cs): the BEST SETUP tab. The rules on made-up PCs and files, then a companion of its own on
// a made-up OpenSmash folder, and Restore.cmd's part. Needs no game to be closed: nothing is started.
using System.Diagnostics;
using System.Text;
using OpenSmash.FriendsCore;

static class Tunes
{
    static int bad;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) bad++; }
    static async Task<bool> Until(Func<bool> what, double seconds = 12) { for (int i = 0; i < seconds * 20; i++) { if (what()) return true; await Task.Delay(50); } return what(); }
    const string Fresh = "; a comment: render_scale = 9\r\nwindow = windowed\r\npacing = clock\r\nlatency = 3\r\nlow_latency = 1\r\nvolume = 80\r\nrender_scale = 1\r\ngpu = auto\r\n\r\n[later]\r\nother = 7\r\n";

    public static async Task<int> Run(string app, string addon)
    {
        string box = Path.Combine(Path.GetTempPath(), "friends tune " + Guid.NewGuid().ToString("N")[..6]);
        string root = "", data = ""; int n = 0;
        string P(string file) => Path.Combine(root, "config", file);
        string Text(string file) => File.ReadAllText(P(file), Encoding.Latin1);
        void New() { root = Path.Combine(box, "Open Smash " + ++n); data = Path.Combine(box, "data " + n); Directory.CreateDirectory(Path.Combine(root, "config")); File.WriteAllText(P("version.ini"), "1"); File.WriteAllText(Path.Combine(root, "OpenSmash.exe"), "x"); File.WriteAllText(P("launcher.ini"), "[opensmash]\nupnp_warn = off\n"); File.WriteAllText(P("online_name.txt"), "Marky"); }
        TuneRow Row(string key, PcParts pc = null, double? ms = null) => Tune.Rows(root, pc, ms).FirstOrDefault(r => r.Key == key);
        FriendsClient tab = null; Process one = null;
        void Open(string quiet = "1")
        {
            foreach (var (k, v) in new[] { ("DIR", data), ("PORT", (41000 + Random.Shared.Next(2000)).ToString()), ("QUIET", quiet), ("TICK", "500"), ("STEAM", "off"), ("ROUTER", "off"), ("UPDATE", "off") }) Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_" + k, v);
            var psi = new ProcessStartInfo("dotnet") { UseShellExecute = false };
            foreach (var a in new[] { Path.Combine(app, "OpenSmash.Friends.dll"), "--root", root, "--addon", box }) psi.ArgumentList.Add(a);
            one = Process.Start(psi); string at = root;
            tab = new FriendsClient(() => new FriendsCommand { Op = "hello", Root = at }, () => { });
        }
        async Task Shut() { tab?.Send(new FriendsCommand { Op = "quit" }); if (one != null && !one.WaitForExit(6000)) one.Kill(); tab?.Dispose(); tab = null; one = null; await Task.Delay(200); }
        void Do(string op, string name = "", string note = "") => tab.Send(new FriendsCommand { Op = op, Name = name, Note = note });
        TuneRow Seen(string key) => tab.View.Tune.FirstOrDefault(r => r.Key == key);
        try
        {
            // ---- the rules
            PcParts Pc(string card, double gb, int w = 2560, int h = 1440, int hz = 144, int threads = 16) => new(card, gb, Tune.IsInside(card), w, h, hz, threads);
            Check(new[] { "Intel(R) UHD Graphics 630", "Intel(R) Iris(R) Xe Graphics", "AMD Radeon(TM) Graphics", "AMD Radeon RX Vega 11 Graphics", "AMD Radeon 780M Graphics", "Intel(R) HD Graphics 520", "Intel(R) Arc(TM) Graphics", "Intel(R) Arc(TM) 140V GPU (16GB)" }.All(Tune.IsInside)
                && new[] { "NVIDIA GeForce RTX 5080", "NVIDIA GeForce GTX 1050", "AMD Radeon RX 7900 GRE", "AMD Radeon RX 580", "Intel(R) Arc(TM) A770 Graphics", "Intel(R) Arc(TM) B580 Graphics", "Intel(R) Arc(TM) A370M Graphics", "AMD Radeon RX Vega 56" }.All(c => !Tune.IsInside(c)), "a processor's own graphics are told from a card");
            var none = new Dictionary<string, string>();
            string Scale(PcParts pc, string now = "1", double? ms = null) => Tune.Advice(pc, new() { ["render_scale"] = now }, ms)["render_scale"];
            Check(Scale(Pc("Intel(R) UHD Graphics", 0.1)) == "1" && Scale(Pc("NVIDIA GeForce GTX 1050 Ti", 4)) == "1" && Scale(Pc("NVIDIA GeForce RTX 3060 Ti", 8)) == "auto" && Scale(Pc("NVIDIA GeForce RTX 5080", 16)) == "2" && Scale(Pc("", 0)) == "1", "the sharpness goes by the card; an unknown one is not asked for more");
            Check(Tune.Advice(Pc("Intel(R) UHD Graphics", 0.1), none, null)["latency"] == "3" && Tune.Advice(Pc("NVIDIA GeForce RTX 5080", 16), none, null)["latency"] == "1" && Tune.Advice(Pc("NVIDIA GeForce RTX 5080", 16, threads: 4), none, null)["latency"] == "3", "frames in advance: few on a fast PC, more on a slow card or processor");
            Check(Scale(Pc("NVIDIA GeForce RTX 5080", 16), "2", 27) == "1.5" && Scale(Pc("NVIDIA GeForce RTX 5080", 16), "1.5", 27) == "auto" && Scale(Pc("NVIDIA GeForce RTX 5080", 16), "1", 27) == "1" && Scale(Pc("NVIDIA GeForce RTX 5080", 16), "2", 17) == "2", "a game that was late: a step down from what it had, never up");
            Check(Tune.Advice(Pc("NVIDIA GeForce RTX 5080", 16), new() { ["pacing"] = "vrr", ["window"] = "fullscreen" }, null) is var keep && keep["pacing"] == "vrr" && keep["window"] == "fullscreen", "G-Sync and full screen that are on stay on");
            var real = Tune.Scan(); Check(real.Card.Length > 0 && real.Width >= 640 && real.Hz >= 24 && real.Threads > 0, "this PC's own card and screen are found");

            // ---- the files
            New(); File.WriteAllText(P("display.ini"), Fresh);
            Tune.Write(root, Tune.Display, "latency", "2"); Tune.Write(root, Tune.Display, "low_latency", "0");
            Check(Text("display.ini") == Fresh.Replace("latency = 3", "latency = 2").Replace("low_latency = 1", "low_latency = 0"), "one setting is written; comments, other settings and later sections stay as they are");
            Tune.Write(root, Tune.Display, "brand_new", "x"); Check(Text("display.ini").IndexOf("brand_new = x") is > 0 and var w1 && w1 < Text("display.ini").IndexOf("[later]"), "a setting that was not there goes before the first section");
            File.WriteAllText(P("online_server.txt"), "# K\u00fcche\nlan\n"); byte[] was = File.ReadAllBytes(P("online_server.txt"));
            Tune.Write(root, Tune.Lobby, "", "auto"); Check(File.ReadAllBytes(P("online_server.txt")).SequenceEqual(was.Take(was.Length - 4).Concat("auto\n"u8.ToArray())), "a file of one line keeps its comments, every byte, and its line ends");
            File.Delete(P("online_server.txt")); File.WriteAllText(Path.Combine(root, "online_server.txt"), "lan"); Check(Row("lobby").Now == "lan" && Tune.FileOf(root, Tune.Lobby) == Path.Combine(root, "online_server.txt"), "the lobby file beside config is read like the launcher does");
            foreach (var (own, fine) in new[] { ("friend.example.org:39420", true), ("host", true), ("off", true), ("lan", false) }) { File.WriteAllText(P("online_server.txt"), own); var r = Row("lobby"); Check(r.Fine == fine && (own is "off" or "lan" || r.Next == "" && !r.Shown.Contains("example")), "lobby \"" + own.Split('.')[0] + "\": " + (fine ? "the player's choice" : "nobody is met there")); }

            Check(Scale(Pc("NVIDIA GeForce RTX 3060 Ti", 8, 3840, 2160)) == "1.5" && Scale(Pc("NVIDIA GeForce RTX 5080", 16, 3840, 2160)) == "2", "a 4K screen: a middle card gets 1.5, not 2");
            string odd = "\u00ef\u00bb\u00bf; K\u00c3\u00bcche\n\t latency=3   ; mine\r\n\n\nwindow = windowed"; File.WriteAllText(P("display.ini"), odd, Encoding.Latin1);
            Tune.Write(root, Tune.Display, "latency", "2"); Tune.Write(root, Tune.Display, "new", "1");
            Check(Encoding.Latin1.GetString(File.ReadAllBytes(P("display.ini"))) == odd.Replace("latency=3", "latency=2") + "\nnew = 1\n", "indents, a comment behind a value, mixed line ends, empty lines and the BOM stay");
            bool Refused(string text, Encoding how) { File.WriteAllText(P("display.ini"), text, how); byte[] b = File.ReadAllBytes(P("display.ini")); try { Tune.Write(root, Tune.Display, "latency", "2"); return false; } catch (IOException) { return File.ReadAllBytes(P("display.ini")).SequenceEqual(b) && Directory.GetFiles(Path.Combine(root, "config"), "*.friends").Length == 0; } }
            Check(Refused("latency = 3\r\n", Encoding.Unicode) && Refused("latency = 3\rwindow = windowed\r", Encoding.Latin1) && Refused("latency = 3\n[later]\nlatency = 1\n", Encoding.Latin1) && Refused("latency = 3\r", Encoding.Latin1), "a file the game reads otherwise (UTF-16, old Mac line ends, a setting twice) is not written");

            File.WriteAllText(P("display.ini"), Fresh); bool once = Tune.Whole(Tune.Ini(root)!) && !Tune.Twice(root); File.WriteAllText(P("display.ini"), Fresh.Replace("latency = 3", "latency = 1\r\nlatency = 3")); bool two = Tune.Twice(root) && Tune.Untouched(Tune.Ini(root)!);
            File.WriteAllText(P("display.ini"), Fresh.Replace("render_scale = 1", "render_scale =")); Check(once && two && !Tune.Whole(Tune.Ini(root)!), "a file that is half written, or has a setting twice, does not count as untouched");

            // ---- once after the setup
            New(); File.WriteAllText(P("display.ini"), Fresh); File.WriteAllText(P("online_rollback.txt"), "off\n"); File.WriteAllText(P("online_delay.txt"), "8\n"); File.WriteAllText(P("online_server.txt"), "lan\n"); File.WriteAllText(P("server_region.txt"), "eu\n");
            Open(); Check(await Until(() => tab.View.Message.StartsWith("Set up for you:")), "after the setup it says what it has set: " + tab.View.Message);
            Check(Tune.Line(root, Tune.Rollback) == "on" && Tune.Line(root, Tune.Delay) == "auto" && Tune.Line(root, Tune.Lobby) == "auto" && Tune.Line(root, Tune.Region) == "eu", "rollback on, delay automatic, public lobby; the player's region stays");
            var best = Tune.Advice(real, Tune.Ini(root), null); Check(best.All(k => Tune.Ini(root)[k.Key] == k.Value) && Tune.Ini(root)["volume"] == "80", "graphics nobody had set fit this PC; the sound stays");
            Check(tab.View.Pc.Contains(real.Card) && tab.View.Tune.All(r => r.Now == r.Best || r.Fine), "the page shows the card, and everything as the best");

            // ---- by hand
            Do("tune", "rollback", "on"); Check(await Until(() => Seen("rollback")?.Now == "off") && Tune.Line(root, Tune.Rollback) == "off" && tab.View.RollbackOff, "a press turns rollback off");
            Do("tune", "rollback", "on"); Check(await Until(() => tab.View.Message.Contains("look again")) && Tune.Line(root, Tune.Rollback) == "off", "a press on what is no longer shown changes nothing");
            Do("tune", "delay", "auto"); Check(await Until(() => Tune.Line(root, Tune.Delay) == "2"), "a fixed delay can be chosen");
            string scale = Tune.Ini(root)["render_scale"]; Do("tune", "render_scale", scale); Check(await Until(() => Tune.Ini(root)["render_scale"] != scale), "the sharpness can be chosen");
            await Shut(); Open(); await Until(() => tab.View.Friends != null && tab.View.MyName.Length > 0); await Task.Delay(2500);
            Check(Tune.Line(root, Tune.Rollback) == "off" && Tune.Line(root, Tune.Delay) == "2", "after a restart the player's own choice stays");
            Do("tunebest", "net", "rollback=off>on"); Check(await Until(() => tab.View.Message.Contains("look again")) && Tune.Line(root, Tune.Rollback) == "off", "USE BEST for something else than is set now changes nothing");
            Do("tunebest", "net", Tune.Plan(tab.View.Tune, false)); Check(await Until(() => Tune.Line(root, Tune.Rollback) == "on" && Tune.Line(root, Tune.Delay) == "auto") && Tune.Ini(root)["render_scale"] != scale, "USE BEST for the netcode leaves the graphics alone");
            Do("tunescan"); await Until(() => tab.View.Pc.Length > 0); Do("tunebest", "graphics", Tune.Plan(tab.View.Tune, true)); Check(await Until(() => Tune.Ini(root)["render_scale"] == scale), "USE BEST for the graphics");
            Do("tune", "../x", ""); Do("tune", "render_scale", "9"); await Task.Delay(500); Check(Tune.Ini(root)["render_scale"] == scale, "an unknown setting or value is not written");

            // ---- Restore.cmd's part
            await Shut();
            string script = File.ReadAllText(Path.Combine(addon, "restore.ps1")); int from = script.IndexOf("$before = Join-Path"), to = script.IndexOf("$busy.ReleaseMutex()", from);
            async Task Restore() { string part = Path.Combine(box, "part.ps1"); File.WriteAllText(part, "$root = '" + root + "'; $left = @()\r\n" + script[from..to]); var psi = new ProcessStartInfo("powershell", "-NoProfile -ExecutionPolicy Bypass -File \"" + part + "\"") { UseShellExecute = false }; psi.Environment.Remove("PSModulePath"); await Process.Start(psi).WaitForExitAsync(); }
            Tune.Write(root, Tune.Delay, "", "5");   // (changed by the player elsewhere)
            await Restore();
            Check(Text("online_rollback.txt") == "off\n" && Text("online_server.txt") == "lan\n" && Text("server_region.txt") == "eu\n" && Text("display.ini") == Fresh, "restore puts the settings back exactly as they were");
            Check(Text("online_delay.txt") == "5\n" && !File.Exists(Path.Combine(data, "settings_before.txt")), "what the player changed since stays");

            // ---- what is not touched
            New(); string mine = Fresh.Replace("render_scale = 1", "render_scale = 1.5").Replace("windowed", "fullscreen"); File.WriteAllText(P("display.ini"), mine); File.WriteAllText(P("online_server.txt"), "friend.example.org:39420\n");
            Open(); await Until(() => tab.View.Pc.Length > 0); await Task.Delay(1500);
            Check(Text("display.ini") == mine && Text("online_server.txt") == "friend.example.org:39420\n" && !tab.View.Message.StartsWith("Set up"), "graphics the player has tuned, and their own lobby, are left as they are");
            await Shut();
            New(); File.WriteAllText(P("online_rollback.txt"), "off\n"); Open();
            Check(await Until(() => Tune.Line(root, Tune.Rollback) == "on") && !File.Exists(P("display.ini")), "before the game's first start: the netcode is set, no graphics file is made up");
            File.WriteAllText(P("online_rollback.txt"), "off\n"); File.WriteAllText(P("display.ini"), Fresh);
            Check(await Until(() => best.All(k => Tune.Ini(root)?.GetValueOrDefault(k.Key) == k.Value)) && Tune.Line(root, Tune.Rollback) == "off", "after it: the graphics, and the netcode not a second time" + (Tune.Untouched(Tune.Ini(root)!) ? ": " + tab.View.Message + " | " + File.ReadAllText(Path.Combine(data, "friends.json")).Replace("\n", "") : ""));
            await Shut();

            // ---- what goes wrong, and who else is there
            New(); File.WriteAllText(P("display.ini"), Fresh); File.WriteAllText(P("online_rollback.txt"), "off\n"); File.WriteAllText(P("online_delay.txt"), "8\n"); File.SetAttributes(P("online_delay.txt"), FileAttributes.ReadOnly);
            Open(); Check(await Until(() => tab.View.Message.Contains("Not all:")) && Tune.Line(root, Tune.Rollback) == "on" && Tune.Line(root, Tune.Delay) == "8", "a file that cannot be written: the rest is set, and it says so: " + tab.View.Message);
            Do("tune", "rollback", "on"); await Until(() => Tune.Line(root, Tune.Rollback) == "off"); await Task.Delay(2500);
            Check(Tune.Line(root, Tune.Rollback) == "off" && !File.ReadAllText(Path.Combine(data, "settings_before.txt")).Contains("online_delay"), "it is not tried again over the player's choice, and not recorded as set");
            File.SetAttributes(P("online_delay.txt"), FileAttributes.Normal); await Shut();
            string sameData = data, firstRoot = root; New(); data = sameData; File.WriteAllText(P("display.ini"), Fresh[..Fresh.IndexOf("low_latency")]); File.WriteAllText(P("online_rollback.txt"), "off\n"); File.WriteAllText(P("update-game-build.pending"), "");
            Open(); await Until(() => tab.View.MyName.Length > 0); await Task.Delay(2000); Check(Tune.Line(root, Tune.Rollback) == "off", "nothing is set while an OpenSmash update is not finished");
            File.Delete(P("update-game-build.pending")); Check(await Until(() => Tune.Line(root, Tune.Rollback) == "on") && Text("display.ini") == Fresh[..Fresh.IndexOf("low_latency")], "a second OpenSmash folder gets its own setup; a graphics file that is not whole yet is left alone");
            File.WriteAllText(P("display.ini"), Fresh); Check(await Until(() => Tune.Ini(root)?["window"] == "borderless"), "when it is whole, the graphics are set");
            await Shut();
            Tune.Write(root, Tune.Display, "latency", "1"); File.AppendAllText(P("display.ini"), "latency = 2\r\n"); string twice = Text("display.ini");
            File.Move(P("online_rollback.txt"), P("x.txt")); File.WriteAllText(P("online_rollback.txt"), "off\n# on\non\n");
            await Restore(); Check(Text("online_rollback.txt") == "off\n# on\non\n" && Text("display.ini").Contains("window = windowed") && twice.Split("latency = ").Length == Text("display.ini").Split("latency = ").Length, "restore touches no later line and nothing that stands twice");
            Check(File.ReadAllText(Path.Combine(data, "settings_before.txt")).Contains(firstRoot) && !File.ReadAllText(Path.Combine(data, "settings_before.txt")).Contains(root + "\\"), "the other OpenSmash folder's record stays");
            New(); Open("1"); await Until(() => tab.View.MyName.Length > 0); await Until(() => tab.View.Tune.Count > 0); Do("tune", "delay", "auto"); await Until(() => File.Exists(P("online_delay.txt"))); await Shut();
            await Restore(); Check(!File.Exists(P("online_delay.txt")), "a settings file that Friends made is taken away again");
        }
        finally { await Shut(); try { Directory.Delete(box, true); } catch (IOException) { } }
        Console.WriteLine(bad == 0 ? "ALL PASS" : bad + " FAILED");
        return bad == 0 ? 0 : 1;
    }
}
