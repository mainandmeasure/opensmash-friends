// SPDX-License-Identifier: GPL-3.0-or-later
// The modded fighters that come with the official launcher: HewDraw Remix (HDR). Its version is OpenSmash's own
// (tools\hdr_pin.json), so everyone who plays with it has the same files; the game lets nobody in with others.
// A lobby hosted with it says so in its secret ("h-" in place of "p-"): whoever joins gets the same mods by themselves, and
// the next lobby without it puts back what was there before. All of it is done by the launcher's own tool
// (tools\os_mods.py): this only calls it, as the launcher's PLAY HDR does.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public static class Mods
    {
        public const string Name = "HewDraw Remix";
        static string Tool(string root) => Path.Combine(root, "tools", "os_mods.py");

        /// <summary>this OpenSmash can do it (from 0.6.0)</summary>
        public static bool Known(string root)
        {
            try { return File.Exists(Path.Combine(root, "tools", "hdr_pin.json")) && File.Exists(Tool(root)) && File.ReadAllText(Tool(root)).Contains("hdr-only"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }

        static JsonElement? Json(string file)
        {
            try { return File.Exists(file) ? JsonDocument.Parse(File.ReadAllText(file)).RootElement : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
        }

        /// <summary>HDR's folders are here, and nothing was stopped half way</summary>
        public static bool Installed(string root) => File.Exists(Path.Combine(root, "dump", "hdr", "installed.json")) && !File.Exists(Path.Combine(root, "dump", "hdr", "replace.json"))
            && new[] { "hdr", "hdr-assets", "hdr-stages" }.All(m => Directory.Exists(Path.Combine(root, "mods", m)));

        /// <summary>the next game would start with it, or with something it left (as the launcher's HdrLeaveAsync looks). null: the launcher's files do not say</summary>
        public static bool? On(string root)
        {
            string mods = Path.Combine(root, "mods", "mods.json");
            var list = Json(mods);
            if (list is not { ValueKind: JsonValueKind.Object } && File.Exists(mods)) return null;   // (first: whatever else is there, nothing is changed in a list that cannot be read)
            if (File.Exists(Path.Combine(root, "dump", "hdr", "protocol.json")) || File.Exists(Path.Combine(root, "dump", "hdr", "queue.json"))) return true;
            if (list is { } m && (m.TryGetProperty("hdr_only", out var only) && only.ValueKind == JsonValueKind.Object || m.TryGetProperty("hdr_in_play", out var play) && play.ValueKind == JsonValueKind.True)) return true;
            try
            {
                string listed = Path.Combine(root, "dump", "skyline", "mods.txt");
                return Installed(root) && File.Exists(listed) && File.ReadLines(listed).Any(l => l.Trim().Split('/')[0].ToLowerInvariant() is "hdr" or "hdr-assets" or "hdr-stages" or "hdr-motion" or ".hdr-shares");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        /// <summary>the player's own mods that the next game would load: their titles. null: the launcher's files do not say</summary>
        public static List<string>? Loaded(string root)
        {
            string dump = Path.Combine(root, "dump"), listed = Path.Combine(dump, "skyline", "mods.txt"), done = Path.Combine(dump, "mods", "applied.json");
            var names = new List<string>();
            try
            {
                if (File.Exists(listed)) names.AddRange(File.ReadLines(listed).Select(l => l.Trim().Split('/')[0]).Where(l => l.Length > 0 && l[0] != '#' && l[0] != '.'));
                if (Json(done) is { ValueKind: JsonValueKind.Object } a && a.TryGetProperty("mods", out var m) && m.ValueKind == JsonValueKind.Array)
                    names.AddRange(m.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));
                var list = Json(Path.Combine(root, "mods", "mods.json"));
                bool Entry(string folder, out JsonElement e) { e = default; return list is { ValueKind: JsonValueKind.Object } l && l.TryGetProperty("mods", out var all) && all.ValueKind == JsonValueKind.Object && all.TryGetProperty(folder, out e) && e.ValueKind == JsonValueKind.Object; }
                // (switched in the game's own settings menu or by a preset: the game applies them at its next start)
                if (File.Exists(Path.Combine(dump, "mods", "apply_pending")) && list is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty("mods", out var on) && on.ValueKind == JsonValueKind.Object)
                    names.AddRange(on.EnumerateObject().Where(x => x.Value.ValueKind == JsonValueKind.Object && x.Value.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True).Select(x => x.Name));
                return names.Distinct(StringComparer.OrdinalIgnoreCase).Select(n => Entry(n, out var e) && e.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() is { Length: > 0 } title ? title : n)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        /// <summary>what is downloaded, in GB ("" when it does not say)</summary>
        public static string Size(string root)
        {
            try { return Json(Path.Combine(root, "tools", "hdr_pin.json")) is { } p ? (p.GetProperty("package").GetProperty("size").GetInt64() / 1e9).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " GB" : ""; }
            catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException) { return ""; }
        }

        // (as the launcher finds it: ModManagerProcess.FindPython)
        internal static string Python(string root)
        {
            string own = Path.Combine(root, "deps", "venv", "Scripts", "python.exe"), bundled = Path.Combine(root, "deps", "python", "python.exe"), told = Path.Combine(root, "build", "python_path.txt");
            if (File.Exists(own) && File.Exists(Path.Combine(root, "deps", "venv", ".opensmash-ready"))) return own;
            if (File.Exists(bundled)) return bundled;
            if (File.Exists(told) && File.ReadAllText(told).Trim().Trim('"') is var p && File.Exists(p)) return p;
            string venv = Path.Combine(root, ".venv", "Scripts", "python.exe");
            return File.Exists(venv) ? venv : "";
        }

        /// <summary>one command of the launcher's tool; its result. Throws InvalidOperationException with the reason.</summary>
        public static JsonElement Run(string root, Action<int>? percent, params string[] args)
        {
            string python = Python(root);
            if (python.Length == 0) throw new InvalidOperationException("the launcher's Python was not found");
            var psi = new ProcessStartInfo(python)
            {
                WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            psi.ArgumentList.Add(Tool(root));
            foreach (var a in args) psi.ArgumentList.Add(a);
            var last = new Queue<string>();
            string result = "";
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("Python did not start");
            void Take(string? line)
            {
                if (line == null) return;
                lock (last)
                {
                    if (line.StartsWith("RESULT ")) result = line[7..];
                    last.Enqueue(line);
                    if (last.Count > 5) last.Dequeue();
                }
                if (Regex.Match(line, @"^LOG .*?(?:percent (\d{1,3})|(\d{1,3}) ?%)") is { Success: true } m) percent?.Invoke(Math.Min(100, int.Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)));
            }
            p.OutputDataReceived += (_, e) => Take(e.Data);
            p.ErrorDataReceived += (_, e) => Take(e.Data);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            p.WaitForExit();
            lock (last)
            {
                try
                {
                    var r = JsonDocument.Parse(result.Length > 0 ? result : "{}").RootElement;
                    if (p.ExitCode == 0 && r.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True) return r;
                    if (r.TryGetProperty("error", out var why) && why.ValueKind == JsonValueKind.String) throw new InvalidOperationException(why.GetString());
                }
                catch (JsonException) { }
                throw new InvalidOperationException(last.LastOrDefault(l => l.Trim().Length > 0) is { } l ? l.Trim() : "the launcher's tool ended with " + p.ExitCode);
            }
        }
    }

    public sealed partial class Friends
    {
        /// <summary>a private lobby that is played with HewDraw Remix</summary>
        public static bool Modded(string room) => IsSecret(room) && room[0] is 'h' or 'm';
        public static bool Arena(string room) => IsSecret(room) && room[0] is 'a' or 'm';

        /// <summary>"always do that" was ticked where Friends asks before it turns the mods off for a lobby without them</summary>
        public bool ModsOffAlone { get; set; }

        /// <summary>by OpenSmash folder: a start that came to nothing had changed the fighters there, and this is what they were</summary>
        public Dictionary<string, bool> ModsBack { get; set; } = new();
    }

    public sealed partial class Engine
    {
        bool _modsBusy;

        async Task<JsonElement> ModTool(string doing, params string[] args)
        {
            int shown = -1;
            Message = doing + "...";
            Changed();
            return await Task.Run(() => Mods.Run(_root, n => { if (n > shown) { shown = n; _home.Post(_ => { if (!_disposed && _modsBusy) { Message = $"{doing}... {n}%"; Changed(); } }, null); } }, args));
        }

        /// <summary>why the mods cannot be switched now; "" when they can be</summary>
        string NoMods(bool on)
        {
            if (Mods.On(_root) is not { } now) return "The launcher's list of mods (mods\\mods.json) cannot be read, so it is not certain which fighters the game would start with. Open MODS in the launcher once, then try again.";
            if (_modsBusy) return Mods.Name + " is still being prepared: try again when it is done.";   // (also for a game without them: they are being built into the same one)
            if (!on && !now) return "";
            return on && !Mods.Known(_root) ? "This OpenSmash has no " + Mods.Name + " yet: update it in the launcher first." : "";
        }

        /// <summary>beside a lobby that another one is to take the place of: all that touches nothing its game uses. The first download is made here;
        /// a newer version is only asked about (Newer: yes to it), for the files of the one before may be in use. No: why there can be no lobby</summary>
        async Task<(string No, bool Newer)> ReadyMods(bool on, IFriendsFront front)
        {
            if (NoMods(on) is { Length: > 0 } no) return (no, false);
            if (!on) return ("", false);
            _modsBusy = true;
            try
            {
                var (not, wanted) = await AskMods(front);
                if (not.Length > 0 || !wanted || Mods.Installed(_root)) return (not, wanted);
                await ModTool("Downloading " + Mods.Name, "hdr-download");
                return ("", false);
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                return (Mods.Name + " could not be made ready: " + e.Message, false);
            }
            finally { _modsBusy = false; }
        }

        /// <summary>A lobby without mods, and this PC's game would start with some: picking a modded fighter there crashes the game. Their player
        /// presses the button that turns them off, or nothing starts. "" when that is settled, else why not</summary>
        async Task<string> AskModsOff(bool host, IFriendsFront front)
        {
            var own = Mods.Loaded(_root);
            bool hdr = Mods.On(_root) == true;
            if (own == null) return "It is not certain which mods the game would start with. Open MODS in the launcher once, then try again.";
            if (!hdr && own.Count == 0 || Data.ModsOffAlone) return "";
            var names = hdr ? own.Prepend(Mods.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList() : own;
            string which = string.Join(", ", names.Take(3)) + (names.Count > 3 ? $" and {names.Count - 3} more" : "");
            var (yes, always) = await front.Ask(new FriendsAsk
            {
                Text = (host ? "You host without mods" : "This lobby has mods off") + $"\n\nYour mods are on ({which}). Picking a modded fighter here crashes the game, so they have to be off for this lobby. They stay installed: PLAY in OpenSmash turns them on again.",
                Yes = host ? "TURN MODS OFF" : "TURN MODS OFF & JOIN", No = "NOT NOW", CanSilence = true, Silence = "Always do this by itself",
            });
            if (!yes) return host ? "Nothing was started: your mods are still on." : "You did not join: that lobby has mods off, and yours are on.";
            if (always) { Data.ModsOffAlone = true; Save(); }
            return "";
        }

        /// <summary>no mod of the player's own in the next game; the launcher's list of them stays, and its PLAY loads them again. "" when it is so</summary>
        async Task<string> OwnModsOff()
        {
            if (Mods.Loaded(_root) is { Count: 0 }) return "";
            if (_modsBusy) return "The mods are still being prepared: try again when that is done.";
            _modsBusy = true;
            try
            {
                await ModTool("Turning your mods off for this lobby", "vanilla");
                return Mods.Loaded(_root) is { Count: 0 } ? "" : "Your mods could not be turned off, so nothing was started. Turn them off in OpenSmash's MODS page, then try again.";
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                return "Your mods could not be turned off, so nothing was started: " + e.Message;
            }
            finally { _modsBusy = false; }
        }

        /// <summary>HewDraw Remix for the next game, or what was there before it. "" when it is so; else why not.
        /// newer: what ReadyMods found (nothing newer, or a yes to it); null when it was not asked</summary>
        async Task<string> UseMods(bool on, IFriendsFront front, bool? newer = null)
        {
            if (NoMods(on) is { Length: > 0 } not) return not;
            if (!on && Mods.On(_root) == false) return "";
            _modsBusy = true;
            try
            {
                if (!on) { await ModTool("Putting your own mods back", "hdr-only", "off"); return ""; }
                if (newer == null && await GetMods(front) is { Length: > 0 } no) return no;
                if (newer == true) await FetchMods();
                await ModTool("Turning on " + Mods.Name, "hdr-only", "on");
                var ready = await ModTool("Checking " + Mods.Name, "hdr-ready");
                if (ready.TryGetProperty("ready", out var r) && r.ValueKind == JsonValueKind.False) await ModTool("Building " + Mods.Name + " into the game: some minutes", "build");
                return "";
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                return (on ? Mods.Name + " could not be turned on: " : "Your own mods could not be put back: ") + e.Message;
            }
            finally { _modsBusy = false; }
        }

        /// <summary>a start that came to nothing had changed the fighters: what was there before. Written down: Friends can end before it is put right</summary>
        bool? _modsBack
        {
            get => Data.ModsBack != null && Data.ModsBack.TryGetValue(ModsHere, out bool was) ? was : null;
            set
            {
                if (value == _modsBack) return;
                Data.ModsBack ??= new();
                if (value is { } was) Data.ModsBack[ModsHere] = was; else Data.ModsBack.Remove(ModsHere);
                Save();
            }
        }
        string ModsHere => Path.GetFullPath(_root).TrimEnd('\\', '/').ToUpperInvariant();
        DateTime _modsTried;

        /// <summary>puts back what a start that came to nothing had changed; beside a game not before its end</summary>
        async Task PutBackMods()
        {
            if (_modsBack is not { } on || _modsBusy || Playing() || LauncherBusy() || DateTime.UtcNow - _modsTried < TimeSpan.FromMinutes(1)) return;
            if (Mods.On(_root) == on) { _modsBack = null; return; }
            string said = Message;
            _modsBusy = true;
            _modsTried = DateTime.UtcNow;
            try { await ModTool("Putting your fighters back as they were", "hdr-only", on ? "on" : "off"); _modsBack = null; }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                // (it stays noted: tried again every minute while no game runs)
                if (!said.Contains("could not be put back")) said += " Your fighters could not be put back as they were (" + e.Message + "). That is tried again by itself; or start the game once from OpenSmash's PLAY page.";
            }
            finally { _modsBusy = false; }
            Message = said;
            Changed();
        }

        // (asked first: it is a big download, and it is not this add-on's)
        async Task<(string No, bool Wanted)> AskMods(IFriendsFront front)
        {
            bool here = Mods.Installed(_root);
            if (here && !(await ModTool("Checking " + Mods.Name, "hdr-check") is var c && c.TryGetProperty("newer", out var newer) && newer.ValueKind == JsonValueKind.True)) return ("", false);
            var (yes, _) = await front.Ask(new FriendsAsk
            {
                Text = (here ? "OpenSmash has a newer " + Mods.Name + "." : Mods.Name + " is not on this PC yet.") + $"\n\nDownload it now ({Mods.Size(_root)}, about 3 GB on the disk)? The launcher's own tool gets it from its makers' page on GitHub and checks it. It changes every fighter, and runs only in lobbies that are hosted with it.",
                Yes = "Download", No = "Not now",
            });
            return yes ? ("", true) : (Mods.Name + " is needed for this and was not downloaded.", false);
        }

        async Task FetchMods()
        {
            await ModTool("Downloading " + Mods.Name, Mods.Installed(_root) ? "hdr-update" : "hdr-download");
            await ModTool("Building " + Mods.Name + " into the game: some minutes", "build");
        }

        async Task<string> GetMods(IFriendsFront front)
        {
            var (no, wanted) = await AskMods(front);
            if (wanted) await FetchMods();
            return no;
        }

        /// <summary>the switch on the page: the next private lobby hosted here</summary>
        async Task SwitchMods(IFriendsFront front)
        {
            if (_updating == "installing") { Message = "Friends is being updated: try again in a minute."; return; }
            if (_starting || Playing()) { Message = "Close the game first."; return; }
            if (_modsBusy) { Message = Mods.Name + " is still being prepared."; return; }
            if (Data.Mods) { Data.Mods = false; Save(); Message = "The next lobby you host has your usual game."; return; }
            if (LauncherBusy()) { Message = "OpenSmash is busy. Try again in a moment."; return; }
            if (!Mods.Known(_root)) { Message = "This OpenSmash has no " + Mods.Name + " yet: update it in the launcher first."; return; }
            _modsBusy = true;
            try
            {
                if (await GetMods(front) is { Length: > 0 } no) { Message = no; return; }
                Data.Mods = true;
                Save();
                Message = "Private lobbies you host are played with " + Mods.Name + ". Friends who join get the same mods by themselves.";
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { Message = Mods.Name + ": " + e.Message; }
            finally { _modsBusy = false; }
        }

        /// <summary>host-only toggle from inside an arena: switches Mods and auto-restarts straight back into the arena so friends get the same mods</summary>
        async Task HostArenaMods(IFriendsFront front, bool wantMods)
        {
            if (ArenaState is not { Host: true }) { Message = "Only the arena host can switch Mods."; return; }
            if (_updating == "installing") { Message = "Friends is being updated: try again in a minute."; return; }
            if (_starting || _modsBusy) { Message = Mods.Name + " is still being prepared."; return; }
            if (LauncherBusy()) { Message = "OpenSmash is busy. Try again in a moment."; return; }
            bool original = Data.Mods;
            if (original == wantMods) { Message = "Mods state already changed."; return; }
            bool next = wantMods;
            if (next && !Mods.Known(_root)) { Message = "This OpenSmash has no " + Mods.Name + " yet: update it in the launcher first."; return; }
            Data.Mods = next;
            Save();
            Message = next ? "Turning " + Mods.Name + " on and restarting the arena..." : "Turning Mods off and restarting the arena...";
            Changed();
            bool started = false;
            try
            {
                started = await StartRoom(true, "", "", "", front, over: new Replaced(_ours, "") { Whoever = _ours == null });
            }
            finally
            {
                if (!started && Data.Mods == next) { Data.Mods = original; Save(); Changed(); }
            }
        }
    }
}
