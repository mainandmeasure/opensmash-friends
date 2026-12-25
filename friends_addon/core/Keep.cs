// SPDX-License-Identifier: GPL-3.0-or-later
// A game's maker brings out a new version: it goes in only when it stands on the signed list of versions that were tried with Friends,
// and only while the version that works is kept here, whole. What does not work after that is taken back. The player's own things
// (saves, settings, mods) are never taken back, and what says who the player is online is not even read.
// One of these for every game (KeepRules says what is what in its folder); nothing in here knows OpenSmash but Keeps.Smash.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    /// <summary>one version of a game that was tried. Commit: what it was built from ("" when its maker does not say). Friends: the oldest Friends it works with</summary>
    public sealed record TriedVersion(string Version, string Commit, bool Ok, string Friends);

    /// <summary>the signed list. A list with a lower number than the one that is here is not taken</summary>
    public sealed class TriedList
    {
        public const string App = "OpenSmash Friends versions", File = "versions.json", Sig = "versions.sig", Tag = "versions";
        public int Number { get; private init; }
        readonly Dictionary<string, List<TriedVersion>> _games = new();

        public TriedVersion? Of(string game, string version) => _games.GetValueOrDefault(game)?.FirstOrDefault(v => v.Version == Keeps.Plain(version));

        public static TriedList? Read(byte[] data, string signature, IEnumerable<string> keys)
        {
            byte[] sig;
            try { sig = Convert.FromBase64String(signature.Trim()); } catch (FormatException) { return null; }
            return keys.Any(k => Ota.Signed(data, sig, k)) ? Parse(data) : null;
        }

        /// <summary>without a look at who wrote it: for the one that lies in the add-on's own (signed) package</summary>
        public static TriedList? Parse(byte[] data)
        {
            try
            {
                using var j = JsonDocument.Parse(data);
                var r = j.RootElement;
                if (r.GetProperty("name").GetString() != App) return null;
                var list = new TriedList { Number = r.GetProperty("number").GetInt32() };
                foreach (var g in r.GetProperty("games").EnumerateObject())
                    list._games[g.Name] = g.Value.EnumerateArray().Select(v => new TriedVersion(Keeps.Plain(v.GetProperty("version").GetString() ?? ""), v.GetProperty("commit").GetString() ?? "",
                        v.GetProperty("ok").GetBoolean(), v.GetProperty("friends").GetString() ?? "")).ToList();
                return list;
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
        }

        /// <summary>the newest of the package's own and the one that was loaded</summary>
        public static TriedList? Here(string addon, string dir)
        {
            TriedList? own = null, got = null;
            try { own = Parse(System.IO.File.ReadAllBytes(Path.Combine(addon, File))); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            try { got = Read(System.IO.File.ReadAllBytes(Path.Combine(dir, File)), System.IO.File.ReadAllText(Path.Combine(dir, Sig)), Ota.Source(addon).Keys); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return got == null || own != null && own.Number >= got.Number ? own : got;
        }

        /// <summary>asks for a newer one. Without an answer, or with one that is not signed or older, all stays as it is</summary>
        public static async Task Load(string addon, string dir, CancellationToken stop)
        {
            var (from, keys) = Ota.Source(addon);
            if (from.Length == 0) return;
            try
            {
                using var http = Ota.Http();
                using MemoryStream data = new(), sig = new();
                await Ota.Get(http, from + "releases/download/" + Tag + "/" + File, 262144, data, null, stop).ConfigureAwait(false);
                await Ota.Get(http, from + "releases/download/" + Tag + "/" + Sig, 1024, sig, null, stop).ConfigureAwait(false);
                string signature = Encoding.ASCII.GetString(sig.ToArray());
                if (Read(data.ToArray(), signature, keys) is not { } list || Here(addon, dir) is { } had && list.Number <= had.Number) return;
                Directory.CreateDirectory(dir);
                System.IO.File.Delete(Path.Combine(dir, Sig));   // (stopped between the two: no list, never a wrong pair)
                System.IO.File.WriteAllBytes(Path.Combine(dir, File), data.ToArray());
                System.IO.File.WriteAllText(Path.Combine(dir, Sig), signature);
            }
            catch (Exception e) when (e is System.Net.Http.HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>what is what in a game's folder. Paths are relative, with /</summary>
    public sealed class KeepRules
    {
        public string Id = "", Folder = "";
        public Func<string, bool> Never = _ => false;    // left alone altogether: not copied, not put back, not moved
        public Func<string, bool> Player = _ => false;   // the player's own: copied, and put back only where it is missing
        public string[] Whole = Array.Empty<string>();   // folders that are the program's alone: a file that came in later goes out of the way
        public Func<(string Version, string Commit)> Is = () => ("", "");
        public Func<bool> Unfinished = () => false;      // an update that stopped half way
        public Func<string> Check = () => "";            // "" when it works, else why not
        public Func<string> Try = () => "";              // the same, by starting it: only once, after an update
        public Func<bool> Runs = () => false;
        public Action Drop = () => { };                  // the version before is back: the update that stopped half way is over
    }

    public sealed class Keeper
    {
        public sealed class Item { public string Path { get; set; } = ""; public long Size { get; set; } public DateTime Time { get; set; } public string Sha { get; set; } = ""; public bool Player { get; set; } }
        public sealed class Copy { public string Version { get; set; } = ""; public string Commit { get; set; } = ""; public DateTime When { get; set; } public List<Item> Files { get; set; } = new(); }
        public sealed class Memory
        {
            public Copy? Good { get; set; }        // the version that works, kept from right before an update until a week after it: no second game stays on the PC
            public DateTime? Worked { get; set; }  // since when the version after it works
            public string To { get; set; } = "";   // the version that is going in
            public int Starts { get; set; }        // how often it was begun
            public List<string> Bad { get; set; } = new();   // did not work here, or the player went back from it
            public string Back { get; set; } = ""; // a way back that is to be done, or was stopped: the version it leads to
            public string Said { get; set; } = ""; // what happened last, for the player
            public string Latest { get; set; } = "";   // the newest version its maker has
            public string Told { get; set; } = ""; // what the player was told of the newest version
            public string Room { get; set; } = ""; // why no copy could be made
        }

        public const string Folder = "friends_good";
        const long Spare = 2L << 30;
        readonly KeepRules _g;
        readonly string _store, _file;
        public Memory M { get; private set; } = new();

        public Keeper(KeepRules game)
        {
            _g = game; _store = System.IO.Path.Combine(game.Folder, Folder); _file = System.IO.Path.Combine(_store, "state.json");
            foreach (string f in new[] { _file, _file + ".new" })
                try { if (File.Exists(f)) { M = JsonSerializer.Deserialize<Memory>(File.ReadAllText(f)) ?? new(); break; } }
                catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        }

        public void Write()
        {
            Directory.CreateDirectory(_store);
            using (var f = new FileStream(_file + ".new", FileMode.Create)) { JsonSerializer.Serialize(f, M); f.Flush(true); }
            File.Move(_file + ".new", _file, true);
        }

        string Full(string path) => System.IO.Path.Combine(_g.Folder, path.Replace('/', '\\'));
        string Kept(string sha) => System.IO.Path.Combine(_store, "files", sha);

        IEnumerable<FileInfo> Walk(DirectoryInfo at, string path = "")
        {
            foreach (var x in at.EnumerateFileSystemInfos())
            {
                string p = path + x.Name;
                if (x.Attributes.HasFlag(FileAttributes.ReparsePoint) || path.Length == 0 && x.Name == Folder || _g.Never(p)) continue;
                if (x is DirectoryInfo d) { foreach (var f in Walk(d, p + "/")) yield return f; }
                else yield return (FileInfo)x;
            }
        }
        string Name(FileInfo f) => System.IO.Path.GetRelativePath(_g.Folder, f.FullName).Replace('\\', '/');

        static string Sha(string file) { using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20); return Convert.ToHexString(SHA256.HashData(s)); }

        /// <summary>the version that is here is the one that is kept, file for file as far as their sizes and times tell</summary>
        public bool Safe()
        {
            var (version, commit) = _g.Is();
            if (M.Good is not { } g || version.Length == 0 || g.Version != version || g.Commit != commit) return false;
            return g.Files.Where(f => !f.Player).All(f => new FileInfo(Full(f.Path)) is { Exists: true } i && i.Length == f.Size && i.LastWriteTimeUtc == f.Time);
        }

        /// <summary>keeps the version that is here. "" when it is kept, else why not. Only files that changed since are copied</summary>
        public string Save()
        {
            if (_g.Runs()) return "the game is open";
            if (M.To.Length > 0 || M.Back.Length > 0 || _g.Unfinished()) return "an update is not finished";
            var (version, commit) = _g.Is();
            if (version.Length == 0) return "it does not say its version";
            if (_g.Check() is { Length: > 0 } no) return no;
            try
            {
                var had = new Dictionary<string, Item>();
                foreach (var f in M.Good?.Files ?? new()) had[f.Path] = f;
                var files = new List<Item>();
                var copy = new List<FileInfo>();
                foreach (var f in Walk(new DirectoryInfo(_g.Folder)))
                {
                    string name = Name(f);
                    if (had.GetValueOrDefault(name) is { } h && h.Size == f.Length && h.Time == f.LastWriteTimeUtc && File.Exists(Kept(h.Sha))) files.Add(new() { Path = name, Size = h.Size, Time = h.Time, Sha = h.Sha, Player = _g.Player(name) });
                    else copy.Add(f);
                }
                long need = copy.Sum(f => f.Length);
                if (new DriveInfo(System.IO.Path.GetPathRoot(_g.Folder)!).AvailableFreeSpace < need + Spare)
                {
                    string room = "It needs " + Math.Ceiling((need + Spare) / 1073741824.0) + " GB of free space";
                    if (M.Room != room) { M.Room = room; Write(); }
                    return room;
                }
                Directory.CreateDirectory(System.IO.Path.Combine(_store, "files"));
                new DirectoryInfo(_store).Attributes |= FileAttributes.Hidden;
                foreach (var f in copy)
                {
                    if (_g.Runs()) return "the game is open";
                    string name = Name(f), sha = Sha(f.FullName), to = Kept(sha);
                    if (!File.Exists(to))
                    {
                        File.Copy(f.FullName, to + ".new", true);
                        if (Sha(to + ".new") != sha) return "a file changed meanwhile";
                        File.Move(to + ".new", to, true);
                    }
                    files.Add(new() { Path = name, Size = f.Length, Time = f.LastWriteTimeUtc, Sha = sha, Player = _g.Player(name) });
                }
                if (_g.Is() != (version, commit) || _g.Unfinished()) return "it changed meanwhile";
                M.Good = new() { Version = version, Commit = commit, When = DateTime.UtcNow, Files = files };
                M.Room = ""; M.Worked = null;
                Write();
                var used = M.Good.Files.Select(f => f.Sha).ToHashSet();
                foreach (string f in Directory.GetFiles(System.IO.Path.Combine(_store, "files"))) if (!used.Contains(System.IO.Path.GetFileName(f))) File.Delete(f);
                return "";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "a file could not be copied: " + e.Message; }
        }

        /// <summary>may its maker's newest version go in? "": there is none. go; hold: not on the list yet; no: on the list as one that does not work, or it did not work here; wait: this one is not kept yet</summary>
        public string Ask(TriedList? list, string friends)
        {
            var (version, _) = _g.Is();
            string to = Keeps.Plain(M.Latest);
            if (to.Length == 0 || version.Length == 0 || !Keeps.Newer(to, version)) return "";
            if (M.Bad.Contains(to)) return "no";
            if (list?.Of(_g.Id, to) is not { } v) return "hold";
            if (!v.Ok) return "no";
            if (System.Version.TryParse(v.Friends, out var least) && (!System.Version.TryParse(friends, out var mine) || mine < least)) return "hold";
            return Safe() ? "go" : "wait";
        }

        public void Begin(string to) { M.To = Keeps.Plain(to); M.Starts++; M.Said = ""; Write(); }

        /// <summary>at a start, with the game and its launcher closed: finishes what the last time left. "", "good", "back", "again" (its maker's updater may go on) or "stuck why"</summary>
        public string Settle(TriedList? list)
        {
            if (M.Back.Length > 0) return Restore() is { Length: > 0 } no ? "stuck " + no : "back";
            if (M.To.Length == 0) return "";
            var (version, commit) = _g.Is();
            string to = M.To;
            bool there = version == to && !_g.Unfinished(), before = M.Good != null && version == M.Good.Version && commit == M.Good.Commit && !_g.Unfinished();
            if (before && Safe())
            {   // (nothing went in: no internet, or the player closed it)
                if (M.Starts < 3) return "again";
                M.Bad.Add(to); M.To = ""; M.Starts = 0; M.Said = to + " could not be installed. You still have " + version; Write();
                return "good";
            }
            if (!there && M.Starts < 3 && (version == to || before)) return "again";
            string why = !there ? "it did not finish" : list?.Of(_g.Id, version) is { Ok: true } v ? v.Commit.Length > 0 && v.Commit != commit ? "it is not the version that was tried" : _g.Check() is { Length: > 0 } wrong ? wrong : _g.Try() : "it was not tried";
            if (why.Length == 0) { M.Worked = DateTime.UtcNow; M.To = ""; M.Starts = 0; M.Said = "Updated to " + version; Write(); return "good"; }
            return Fail(why);
        }

        /// <summary>the version that is here does not work: it is not taken again, and the one that is kept comes back</summary>
        public string Fail(string why)
        {
            if (M.Good == null) return "stuck there is no version to go back to";
            string bad = M.To.Length > 0 ? M.To : _g.Is().Version;
            if (bad == M.Good.Version) return "stuck " + why;
            if (!M.Bad.Contains(bad)) M.Bad.Add(bad);
            M.Back = M.Good.Version; M.Said = bad + " did not work here. You are back on " + M.Good.Version;
            Write();
            return Restore() is { Length: > 0 } no ? "stuck " + no : "back";
        }

        /// <summary>the player's own wish: at the next start the version before comes back, and this one is not taken again. false: there is none</summary>
        public bool GoBack()
        {
            string version = _g.Is().Version;
            if (To(version) is not { } to) return false;
            if (!M.Bad.Contains(version)) M.Bad.Add(version);
            M.Back = to.Version; M.Said = "You are back on " + to.Version;
            Write();
            return true;
        }
        /// <summary>where GO BACK leads from this version; null: nowhere</summary>
        public Copy? To(string version) => version.Length > 0 && M.Good is { } g && g.Version != version ? g : null;

        /// <summary>puts the version of M.Back in place. Stopped half way (a file in use, a power cut), the next start goes on with it. "" when it is done</summary>
        public string Restore()
        {
            var copy = M.Good?.Version == M.Back ? M.Good : null;
            if (copy == null) { M.Back = ""; Write(); return "that version is not kept any more"; }
            if (_g.Runs()) return "the game is open";
            try
            {   // (first of all: is the copy itself whole? Nothing is touched otherwise)
                foreach (var f in copy.Files.Where(f => !f.Player).DistinctBy(f => f.Sha))
                    if (!File.Exists(Kept(f.Sha)) || Sha(Kept(f.Sha)) != f.Sha) { M.Back = ""; Write(); return "the copy of that version is damaged"; }
                foreach (var f in copy.Files)
                {
                    string to = Full(f.Path);
                    if (f.Player && (File.Exists(to) || !File.Exists(Kept(f.Sha)))) continue;
                    if (File.Exists(to) && new FileInfo(to).Length == f.Size && Sha(to) == f.Sha) { if (File.GetLastWriteTimeUtc(to) != f.Time) File.SetLastWriteTimeUtc(to, f.Time); continue; }
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(to)!);
                    File.Copy(Kept(f.Sha), to + ".osfnew", true);
                    File.SetAttributes(to + ".osfnew", FileAttributes.Normal);
                    File.SetLastWriteTimeUtc(to + ".osfnew", f.Time);
                    if (File.Exists(to)) File.SetAttributes(to, FileAttributes.Normal);
                    File.Move(to + ".osfnew", to, true);
                }
                var names = copy.Files.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var f in Walk(new DirectoryInfo(_g.Folder)).ToList())
                {   // (what the other version brought along lies beside, and is not lost)
                    string name = Name(f);
                    if (names.Contains(name) || _g.Player(name) || !_g.Whole.Any(w => name.StartsWith(w + "/", StringComparison.OrdinalIgnoreCase))) continue;
                    string aside = System.IO.Path.Combine(_store, "aside", name.Replace('/', '\\'));
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(aside)!);
                    File.Move(f.FullName, aside, true);
                }
                _g.Drop();
                (M.Back, M.To, M.Starts) = ("", "", 0);
                Write();
                return "";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "a file is in use: " + e.Message; }
        }

        /// <summary>the copy goes when nothing needs it: no update waits for it, and the one after it has worked for a week (or it is the version that is here). true: it went</summary>
        public bool Tidy(TriedList? list, string friends, DateTime now)
        {
            if (M.Good == null || M.To.Length > 0 || M.Back.Length > 0 || Ask(list, friends) is "go" or "wait") return false;
            if (_g.Is().Version != M.Good.Version && !(M.Worked < now.AddDays(-7))) return false;
            try
            {
                M.Good = null; M.Worked = null; Write();
                foreach (string d in new[] { "files", "aside" }) if (Directory.Exists(System.IO.Path.Combine(_store, d))) Directory.Delete(System.IO.Path.Combine(_store, d), true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }

        /// <summary>how it stands, for the Updates screen: under its name, and at the end of the line. "": nothing to say</summary>
        public (string Why, string Says) Words(TriedList? list, string friends)
        {
            string to = Keeps.Plain(M.Latest), version = _g.Is().Version;
            return Ask(list, friends) switch
            {
                "go" => (to + " goes in when you open the launcher again", "Ready"),
                "wait" => M.Room.Length > 0 ? (to + " waits. " + M.Room, "Waiting") : ("Keeping a copy of " + version + " first, then " + to + " goes in", "Waiting"),
                "hold" => (to + " is out. It goes in once it is checked with Friends", "On Hold"),
                "no" => M.Bad.Contains(to) && M.Said.Length > 0 ? (M.Said, "On Hold") : (to + " does not work with Friends yet. You stay on " + version, "On Hold"),
                _ => ("", ""),
            };
        }
    }

    public static class Keeps
    {
        /// <summary>v0.6.4 and 0.6.4+abc are 0.6.4; 0.6.4-rc.4 stays what it is</summary>
        public static string Plain(string version) => version.Trim().TrimStart('v', 'V').Split('+')[0];

        /// <summary>is a newer than b? 0.6.4 is newer than 0.6.4-rc.4, and that than 0.6.4-rc.3. Something that is no version is never newer</summary>
        public static bool Newer(string a, string b)
        {
            static (Version, int)? Of(string x) => Regex.Match(Plain(x), @"\A(\d{1,6}(?:\.\d{1,6}){1,3})(?:-[a-z]+\.?(\d{1,6}))?\z") is { Success: true } m && Version.TryParse(m.Groups[1].Value, out var v) ? (v, m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : int.MaxValue) : null;
            return Of(a) is { } n && Of(b) is { } o && n.CompareTo(o) > 0;
        }

        static readonly string[] Alone = { "dump", "cache", "deps", "logs", "reports", "friends_addon", ".git", ".github", "docs", "tests", "downloads" };
        static readonly string[] Built = { ".c", ".obj", ".map", ".rgba", ".log", ".log1", ".old", ".pdb" };
        /// <summary>what the compiler works on, below build: lists, sources and objects that only fit each other. Half of one version and half of another and nothing builds any more</summary>
        static readonly string[] Working = { "main", "sdk", "subsdk0", "nro", "occ", "work" };
        /// <summary>who the player is online: never copied</summary>
        static readonly string[] Secret = { "session.dat", "netplay_id.txt" };

        static string Text(string file) { try { return File.Exists(file) ? File.ReadAllText(file) : ""; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; } }

        public static KeepRules Smash(string root)
        {
            string pending = Path.Combine(root, "config", "update-game-build.pending");
            return new()
            {
                Id = "smash", Folder = root,
                Whole = new[] { "OpenSmash.Launcher", "OpenSmash.Core", "OpenSmash.Avalonia", "runtime", "tools", "launchers", "locales" },
                Never = p => Alone.Contains(p.Split('/')[0], StringComparer.OrdinalIgnoreCase) || Secret.Contains(Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                    || Regex.IsMatch(p, @"(\A|/)(bin|obj|__pycache__)(/|\z)", RegexOptions.IgnoreCase) || p.Equals("config/update-game-build.pending", StringComparison.OrdinalIgnoreCase)
                    || p.StartsWith("build/", StringComparison.OrdinalIgnoreCase) && (Working.Contains(p.Split('/') is [_, var d, _, ..] ? d : "", StringComparer.OrdinalIgnoreCase) || Built.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase) || p.EndsWith("/objcache.json") || Regex.IsMatch(p, @"\Abuild/((cache|logs|checks|glslang_obj)(/|\z)|(rb_|rollback_|play\.|osf_)[^/]*\z)")),
                Player = p => Regex.IsMatch(p, @"\A(save|config|mods|media/user)(/|\z)|\A[^/]+\.(txt|ini|bak)\z|\Abuild/(config/|[^/]+\.(txt|ini|cfg|bak)\z)", RegexOptions.IgnoreCase) && !Regex.IsMatch(p, @"\Abuild/(build_commit|commit|isa|online_files|imports\.unresolved)\.txt\z"),
                Is = () =>
                {
                    string exe = Path.Combine(root, "OpenSmash.exe");
                    try { return (Plain(File.Exists(exe) ? FileVersionInfo.GetVersionInfo(exe).ProductVersion ?? "" : ""), Text(Path.Combine(root, "tools", "source_version.txt")).Trim().Split(' ')[0]); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ("", ""); }
                },
                Unfinished = () => File.Exists(pending),
                Drop = () => File.Delete(pending),
                Check = () =>
                {
                    foreach (string f in new[] { "ssbu.exe", "ssbu_game.dll" }) if (new FileInfo(Path.Combine(root, "build", f)) is not { Exists: true, Length: > 0 }) return "the game is not built";
                    return Compat.Read(root).Broken is [var no, ..] ? no : "";
                },
                Runs = () => { var all = Process.GetProcessesByName("ssbu"); foreach (var p in all) p.Dispose(); return all.Length > 0; },
            };
        }

        /// <summary>the game itself, off the screen, without sound and with saves of its own that are thrown away: it has to stay up for a while. "" when it does</summary>
        public static string TryStart(string root, int seconds = 20)
        {
            string exe = Path.Combine(root, "build", "osf_try.exe"), box = Path.Combine(Path.GetTempPath(), "friends try " + Environment.ProcessId);
            try
            {
                Directory.CreateDirectory(box);
                File.Copy(Path.Combine(root, "build", "ssbu.exe"), exe, true);
                var psi = new ProcessStartInfo(exe) { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true };
                foreach (string a in new[] { "dump/modules", "--status", "30" }) psi.ArgumentList.Add(a);
                foreach (var (k, v) in new[] { ("SSBU_HEADLESS", "1"), ("SSBU_VOLUME", "0"), ("SSBU_DISCORD", "0"), ("SSBU_NET_UPNP", "0"), ("SSBU_DATA_ROOT", box) }) psi.Environment[k] = v;
                foreach (string k in new[] { "SSBU_MODS", "OSF_ROUTE" }) psi.Environment.Remove(k);
                using var p = Process.Start(psi);
                if (p == null) return "the game does not start";
                if (p.WaitForExit(seconds * 1000)) return "the game closed again at once";
                p.Kill(true); p.WaitForExit(10000);
                return "";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) { return "the game does not start: " + e.Message; }
            finally
            {
                for (int i = 0; i < 10; i++) try { File.Delete(exe); if (Directory.Exists(box)) Directory.Delete(box, true); break; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(200); }
            }
        }
    }
}
