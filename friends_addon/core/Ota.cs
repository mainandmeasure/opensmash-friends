// SPDX-License-Identifier: GPL-3.0-or-later
// New versions of Friends, from the owner's published GitHub releases (update_source.json names the place and the public keys).
//   update.json   version, size and SHA-256 of the package, what is new
//   update.sig    its signature (ECDSA P-256 with SHA-256). Without a good one from a key in update_source.json nothing is taken
//   OpenSmash_FriendsAddon.zip   the package, of that release and no other
// Looked at when Friends starts and every hour, by plain downloads: nothing about this player or PC is sent. Only a higher
// version counts. A package is unpacked beside the list, checked file by file, and put in place by its own update.ps1, which
// keeps the version before and goes back to it when anything fails. Never during a game, a lobby or a call.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public sealed record Release(Version Version, long Size, string Sha256, string Notes);

    public static class Ota
    {
        public const string App = "OpenSmash Friends", Manifest = "update.json", Signature = "update.sig", Package = "OpenSmash_FriendsAddon.zip", Top = "friends_addon/";
        public const long PackageMax = 64L << 20, UnpackedMax = 256L << 20;
        const int FilesMax = 3000;
        public const long Room = 1L << 30;   // free disk space for the build, beside the version before

        /// <summary>tests: "off", or an http address on this PC in place of GitHub. Signatures are asked for all the same.</summary>
        static readonly string Test = Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_UPDATE") ?? "";

        /// <summary>where releases come from and who signs them; ("", none) when no owner has set it up</summary>
        public static (string Base, string[] Keys) Source(string addon)
        {
            try
            {
                using var j = JsonDocument.Parse(File.ReadAllText(Path.Combine(addon, "update_source.json")));
                string repo = j.RootElement.GetProperty("repo").GetString() ?? "";
                var keys = j.RootElement.GetProperty("keys").EnumerateArray().Select(k => k.GetString() ?? "").Where(k => k.Length > 0).ToArray();
                if (Test == "off" || keys.Length == 0) return ("", keys);
                if (Uri.TryCreate(Test, UriKind.Absolute, out var t) && t.IsLoopback) return (Test, keys);
                return Regex.IsMatch(repo, @"^[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}\z") ? ("https://github.com/" + repo + "/", keys) : ("", keys);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { return ("", Array.Empty<string>()); }
        }

        public static Version Installed(string addon)
        {
            try { return Version.TryParse(File.ReadLines(Path.Combine(addon, "version.txt")).First().Trim(), out var v) ? v : new Version(0, 0); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return new Version(0, 0); }
        }

        /// <summary>what a release says of itself; null when it is not signed by one of the keys, or is not a release of Friends</summary>
        public static Release? Read(byte[] manifest, string signature, IEnumerable<string> keys)
        {
            byte[] sig;
            try { sig = Convert.FromBase64String(signature.Trim()); } catch (FormatException) { return null; }
            if (!keys.Any(k => Signed(manifest, sig, k))) return null;
            try
            {
                using var j = JsonDocument.Parse(manifest);
                var r = j.RootElement;
                string version = r.GetProperty("version").GetString() ?? "", hash = r.GetProperty("sha256").GetString() ?? "";
                long size = r.GetProperty("size").GetInt64();
                if (r.GetProperty("name").GetString() != App || !Regex.IsMatch(version, @"^\d{1,4}\.\d{1,4}\.\d{1,4}\z") || !Regex.IsMatch(hash, @"^[0-9A-F]{64}\z") || size is <= 0 or > PackageMax) return null;
                string notes = r.GetProperty("notes").GetString() ?? "";
                notes = new string(notes.Replace("\r", "").Where(c => c == '\n' || !char.IsControl(c)).ToArray()).Trim();
                return new Release(Version.Parse(version), size, hash, notes.Length > 3000 ? notes[..3000] + "..." : notes);
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
        }

        internal static bool Signed(byte[] data, byte[] signature, string key)
        {
            try
            {
                using var k = ECDsa.Create();
                k.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
                return k.KeySize == 256 && k.VerifyData(data, signature, HashAlgorithmName.SHA256);
            }
            catch (Exception e) when (e is CryptographicException or FormatException) { return false; }
        }

        // ---- the network

        static bool Allowed(Uri u, Uri start) => start.Scheme == "http" ? u.Authority == start.Authority && u.Scheme == "http"
            : u.Scheme == "https" && u.IsDefaultPort && (u.Host == "github.com" || u.Host.EndsWith(".githubusercontent.com", StringComparison.Ordinal));

        internal static async Task Get(HttpClient http, string url, long max, Stream to, Action<long>? done, CancellationToken stop)
        {
            Uri start = new(url), at = start;
            for (int hop = 0; hop < 6; hop++)
            {
                if (!Allowed(at, start)) throw new HttpRequestException("the release points to another place");
                using var quiet = CancellationTokenSource.CreateLinkedTokenSource(stop);   // (a server that says nothing for 30 s)
                quiet.CancelAfter(30000);
                using var r = await http.GetAsync(at, HttpCompletionOption.ResponseHeadersRead, quiet.Token);
                if ((int)r.StatusCode is >= 301 and <= 308 && r.Headers.Location is { } next) { at = new Uri(at, next); continue; }
                r.EnsureSuccessStatusCode();
                if (r.Content.Headers.ContentLength > max) throw new HttpRequestException("the file is bigger than it should be");
                using var from = await r.Content.ReadAsStreamAsync(quiet.Token);
                var buffer = new byte[65536];
                long all = 0;
                while (true)
                {
                    quiet.CancelAfter(30000);
                    int n = await from.ReadAsync(buffer, quiet.Token);
                    if (n == 0) return;
                    if ((all += n) > max) throw new HttpRequestException("the file is bigger than it should be");
                    await to.WriteAsync(buffer.AsMemory(0, n), stop);
                    done?.Invoke(all);
                }
            }
            throw new HttpRequestException("too many detours");
        }

        internal static HttpClient Http() => new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };

        /// <summary>tiny zero-body HEAD probe on GitHub releases/latest redirect for near-instant push detection without REST API rate limits.</summary>
        public static async Task<Version?> PeekLatestTag(string from, CancellationToken stop)
        {
            if (string.IsNullOrEmpty(from) || from.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return null;
            using var http = Http();
            using var req = new HttpRequestMessage(HttpMethod.Head, from + "releases/latest");
            using var quiet = CancellationTokenSource.CreateLinkedTokenSource(stop);
            quiet.CancelAfter(10000);
            using var r = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, quiet.Token);
            if ((int)r.StatusCode is >= 301 and <= 308 && r.Headers.Location is { } loc)
            {
                string path = loc.IsAbsoluteUri ? loc.AbsolutePath : loc.ToString();
                int idx = path.LastIndexOf("/tag/v", StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    string raw = path[(idx + 6)..].TrimEnd('/');
                    if (Regex.IsMatch(raw, @"^\d{1,4}\.\d{1,4}\.\d{1,4}\z") && Version.TryParse(raw, out var v))
                        return v;
                }
            }
            return null;
        }

        /// <summary>the newest published release; null when it has no good signature. Throws HttpRequestException or OperationCanceledException without a network.</summary>
        public static async Task<Release?> Look(string from, string[] keys, CancellationToken stop)
        {
            using var http = Http();
            using MemoryStream manifest = new(), signature = new();
            await Get(http, from + "releases/latest/download/" + Manifest, 65536, manifest, null, stop);
            await Get(http, from + "releases/latest/download/" + Signature, 1024, signature, null, stop);
            return Read(manifest.ToArray(), Encoding.ASCII.GetString(signature.ToArray()), keys);
        }

        /// <summary>the package of that release, whole, or nothing: a download that was cut off starts again</summary>
        public static async Task Load(string from, Release r, string file, Action<int> percent, CancellationToken stop)
        {
            if (Whole(file, r)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string part = file + ".part";
            using (var http = Http())
            using (var to = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                await Get(http, from + "releases/download/v" + r.Version + "/" + Package, r.Size, to, n => percent((int)(n * 100 / r.Size)), stop);
            if (!Whole(part, r)) { File.Delete(part); throw new InvalidDataException("the download is not the signed package"); }
            File.Move(part, file, true);
        }

        static bool Whole(string file, Release r)
        {
            if (!File.Exists(file) || new FileInfo(file).Length != r.Size) return false;
            using var s = File.OpenRead(file);
            return Convert.ToHexString(SHA256.HashData(s)) == r.Sha256;
        }

        // ---- the package

        /// <summary>a file that a package may bring: inside its folder, with a plain name, and none that the setup, the player or a build made</summary>
        public static bool Allowed(string name)
        {
            if (name.Length is 0 or > 200) return false;
            var parts = name.Split('/');
            if (parts.Any(p => !Regex.IsMatch(p, @"^[A-Za-z0-9_][A-Za-z0-9_. ()+-]*\z") || p[^1] is '.' or ' ' || Regex.IsMatch(p, @"^(con|prn|aux|nul|com\d|lpt\d)(\.|\z)", RegexOptions.IgnoreCase))) return false;
            string top = parts[0].ToLowerInvariant(), last = parts[^1].ToLowerInvariant();
            return !(top is "app" or "app.old" or "app.back" or "kept" or "work" or "yours" || top.StartsWith("previous-") || top.StartsWith("before-") || parts.Any(p => p.ToLowerInvariant() is "bin" or "obj")
                || Path.GetExtension(last) is ".exe" or ".dll" or ".lnk" or ".log" or ".bat" or ".vbs" or ".scr" or ".msi" || last is "state.json" or "built.txt" or "told.txt" or "restored.txt" or "route.failed");
        }

        /// <summary>unpacks a package into a new folder and compares every file with its list. "" when all of it is right</summary>
        public static string Unpack(string file, Release r, string folder)
        {
            using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (s.Length != r.Size || Convert.ToHexString(SHA256.HashData(s)) != r.Sha256) return "the package is not the signed one";
            s.Position = 0;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            using var zip = new ZipArchive(s, ZipArchiveMode.Read);
            if (zip.Entries.Count > FilesMax) return "too many files";
            string root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
            var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            long all = 0;
            var buffer = new byte[65536];
            foreach (var e in zip.Entries)
            {
                string name = e.FullName.StartsWith(Top, StringComparison.Ordinal) ? e.FullName[Top.Length..] : "";
                string to = Path.GetFullPath(Path.Combine(root, "friends_addon", name.Replace('/', Path.DirectorySeparatorChar)));
                if (!Allowed(name) || !to.StartsWith(root, StringComparison.OrdinalIgnoreCase) || (e.ExternalAttributes >> 16 & 0xF000) == 0xA000) return "a file that does not belong in it: " + Short(e.FullName);
                if (found.ContainsKey(name)) return "a file twice: " + name;
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                using var from = e.Open();
                using var into = new FileStream(to, FileMode.CreateNew);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                for (int n; (n = from.Read(buffer)) > 0;)
                {
                    if ((all += n) > UnpackedMax) return "it is too big when unpacked";
                    into.Write(buffer, 0, n);
                    hash.AppendData(buffer, 0, n);
                }
                found[name] = Convert.ToHexString(hash.GetHashAndReset());
            }
            string list = Path.Combine(root, "friends_addon", "files.txt");
            if (!found.Remove("files.txt")) return "its list of files is missing";
            foreach (string line in File.ReadAllLines(list))
            {
                if (line.Length == 0) continue;
                if (line.Length < 67 || line[64..66] != "  " || !found.Remove(line[66..].Replace('\\', '/'), out var hash) || hash != line[..64]) return "a file is not as its list says: " + Short(line.Length > 66 ? line[66..] : line);
            }
            if (found.Count > 0) return "a file that is not in its list: " + found.Keys.First();
            string its = Path.Combine(root, "friends_addon");
            return !File.Exists(Path.Combine(its, "update.ps1")) || !File.Exists(Path.Combine(its, "friends.ps1")) ? "it has no setup" : Installed(its) != r.Version ? "its version is another than the release's" : "";
        }

        static string Short(string t) => new string(t.Where(c => !char.IsControl(c)).Take(80).ToArray());

        public static bool HasRoom(string folder)
        {
            if (long.TryParse(Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_DISK"), out long told)) return told >= Room;   // (tests)
            try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace >= Room; }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return true; }   // (a network folder: the setup finds out, and goes back)
        }
    }

    public sealed partial class Friends
    {
        public bool AutoUpdate { get; set; } = true;   // a new version is loaded and installed by itself, when nothing is in the way
        public string UpdateLater { get; set; } = "";  // LATER was pressed for this version ...
        public DateTime? UpdateLaterUntil { get; set; }
        public string UpdateFailed { get; set; } = ""; // this version did not work here: not by itself again
        public int UpdateTries { get; set; }
        public string UpdateFor { get; set; } = "";    // the add-on's folder that these are about: another OpenSmash folder shares this list
        public sealed class UpdateMind { public string Later { get; set; } = ""; public DateTime? Until { get; set; } public string Failed { get; set; } = ""; public int Tries { get; set; } }
        public Dictionary<string, UpdateMind> UpdateOthers { get; set; } = new();   // the same for the other folders, until one of them is open again

        /// <summary>what was decided and what failed counts for one add-on folder: the one before keeps its own, this one gets its own back</summary>
        public void UpdatesOf(string folder)
        {
            static string Key(string x) => x.TrimEnd('\\', '/').ToUpperInvariant();
            UpdateOthers ??= new();
            if (UpdateFor.Length > 0)
            {
                UpdateOthers[Key(UpdateFor)] = new() { Later = UpdateLater, Until = UpdateLaterUntil, Failed = UpdateFailed, Tries = UpdateTries };
                var mine = UpdateOthers.GetValueOrDefault(Key(folder)) ?? new();
                (UpdateLater, UpdateLaterUntil, UpdateFailed, UpdateTries) = (mine.Later ?? "", mine.Until, mine.Failed ?? "", mine.Tries);
            }
            UpdateOthers.Remove(Key(folder));
            UpdateFor = folder;
        }
    }

    public sealed partial class Engine
    {
        static readonly TimeSpan UpdateEvery = TimeSpan.FromMinutes(10), PushEvery = TimeSpan.FromSeconds(45), UpdateAgain = TimeSpan.FromHours(1);
        /// <summary>the add-on's folder; "": no updates (tests)</summary>
        public string Addon { get; set; } = "";
        Release? _release;
        string _updating = "";   // "", "checking", "loading", "installing"
        int _loaded;
        bool _ready;   // its package is here and checked
        string _news = "";   // the package that the player was told of
        readonly DateTime _began = DateTime.UtcNow;
        DateTime _updateAt = DateTime.UtcNow + (Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_TICK") is null ? TimeSpan.FromSeconds(1) : TimeSpan.Zero);
        DateTime _pushAt = DateTime.UtcNow + TimeSpan.FromSeconds(45);
        bool _peeking;
        Process? _setup;
        CancellationTokenSource? _net;   // the look or the download that runs

        string UpdateDir => Path.Combine(_dir, "update");
        string PackageFile(Release r) => Path.Combine(UpdateDir, r.Version + ".zip");
        string Stage(Release r) => Path.Combine(UpdateDir, r.Version.ToString());
        string MyVersion => _myVersion ??= Addon.Length > 0 ? Ota.Installed(Addon).ToString() : "";
        string? _myVersion;

        void ShowUpdate(FriendsView v)
        {
            v.Version = MyVersion;
            v.AutoUpdate = Data.AutoUpdate;
            v.Update = _updating;
            v.UpdateTo = _release?.Version.ToString() ?? "";
            v.UpdateNotes = _release?.Notes ?? "";
            v.UpdatePercent = _loaded;
        }

        /// <summary>why a new version cannot go in right now; "" when nothing is in the way. alone: nobody asked for it, so OpenSmash is closed, was opened a moment ago (then it opens again, up to date) or nobody is at the PC</summary>
        string InTheWay(bool alone)
        {
            if (_starting || OurGames.Any() || _game != null && Playing()) return "It is installed after the game.";
            if (Talk.State != CallState.None) return "It is installed after the call.";
            if (_modsBusy) return Mods.Name + " is being prepared: try again when it is done.";
            if (LauncherBusy() || File.Exists(Path.Combine(_root, "config", "update-game-build.pending"))) return "OpenSmash is busy or its own update is not finished: try again in a moment.";
            if (alone && (OpenSmashRuns() || _shell.InUse()) && !_shell.Spare()) return "It goes in by itself when OpenSmash is closed, or when you are away for a few minutes.";
            return "";
        }

        static bool OpenSmashRuns() { var p = Process.GetProcessesByName("OpenSmash"); foreach (var x in p) x.Dispose(); return p.Length > 0; }

        /// <summary>every tick outside a game</summary>
        void LookAfterUpdates()
        {
            if (Addon.Length == 0) return;
            if (_setup != null) { if (_setup.HasExited) { _setup.Dispose(); _setup = null; _updating = ""; Talk.Closed = false; ReadResult(); } return; }
            if (_updating.Length > 0) return;
            if (!Same(Data.UpdateFor, Addon))
            {   // (what another folder's setup did, or was told, counts for that one only)
                Data.UpdatesOf(Addon); Save();
            }
            ReadResult();   // (the setup that started this Friends writes it a moment later)
            if (DateTime.UtcNow >= _updateAt) { _ = CheckUpdate(false); return; }
            if (DateTime.UtcNow >= _pushAt && !_peeking) { _ = PeekPushUpdate(); }
            TickRuntimePatch();
            if (_release is not { } r) return;
            string version = r.Version.ToString();
            bool later = Data.UpdateLater == version && Data.UpdateLaterUntil > DateTime.UtcNow;
            if (Data.UpdateFailed == version || later) return;
            if (Data.AutoUpdate && !_ready) { _ = LoadUpdate(); return; }
            if (Data.AutoUpdate) { if (_ready && InTheWay(true).Length == 0) _ = InstallAlone(r); return; }
            if (_news != r.Sha256) { _news = r.Sha256; _shell.Offer(version, r.Sha256, r.Notes, false); }
        }
        bool _tidiedUpdates;

        int _laters;   // how often LATER was pressed: one that comes while an install waits for the network counts

        async Task InstallAlone(Release r) { int n = _laters; if (await Confirm(r, false) && _release == r && n == _laters && Data.AutoUpdate && InTheWay(true).Length == 0) { _shell.Updating(r.Version.ToString()); InstallUpdate(OpenSmashRuns()); } }

        static bool Same(string a, string b)
        {
            static string Whole(string x) { try { return x.Length > 0 ? Path.GetFullPath(x).TrimEnd('\\', '/') : ""; } catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return ""; } }
            return Whole(a).Equals(Whole(b), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>right before a package goes in: is it still the newest published one? A release that was taken back, or cannot be asked about, is not installed</summary>
        async Task<bool> Confirm(Release r, bool asked)
        {
            var (from, keys) = Ota.Source(Addon);
            if (_updating.Length > 0 || from.Length == 0) return false;
            _updating = "checking";
            var net = _net = new CancellationTokenSource();
            Changed();
            Release? now = null;
            string why = "";
            try { now = await Task.Run(() => Ota.Look(from, keys, net.Token)); }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException) { why = e.Message; }
            finally { _updating = ""; _wanted = false; }
            if (_disposed) return false;
            if (now != r)
            {
                _release = null; _ready = false;
                _updateAt = net.IsCancellationRequested || why.Length == 0 ? DateTime.UtcNow : DateTime.UtcNow + UpdateAgain;   // (another release, or a game began: looked at anew)
                Note("an update was held back: " + (why.Length > 0 ? "GitHub did not answer" : "it is not the newest release any more"));
                if (asked) Message = why.Length > 0 ? "GitHub could not be asked whether Friends " + r.Version + " is still the newest: " + why + " Nothing was changed." : "Friends " + r.Version + " is not the newest release any more: press UPDATE to look again.";
            }
            Changed();
            return now == r;
        }

        /// <summary>a game starts: no download beside it. It goes on after the game</summary>
        void PauseUpdate() { if (_updating is "checking" or "loading") _net?.Cancel(); }

        async Task PeekPushUpdate()
        {
            if (_peeking || _updating.Length > 0 || Addon.Length == 0) return;
            var (from, _) = Ota.Source(Addon);
            _pushAt = DateTime.UtcNow + PushEvery;
            if (from.Length == 0 || from.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return;
            _peeking = true;
            try
            {
                using var cts = new CancellationTokenSource();
                var tag = await Task.Run(() => Ota.PeekLatestTag(from, cts.Token));
                if (_disposed || tag == null) return;
                var current = _release != null && _release.Version > Ota.Installed(Addon) ? _release.Version : Ota.Installed(Addon);
                if (tag > current)
                {
                    _updateAt = DateTime.UtcNow;
                    _ = CheckUpdate(false);
                }
            }
            catch { }
            finally { _peeking = false; }
        }

        bool _wanted;   // the player pressed the button, also while Friends was looking by itself
        async Task CheckUpdate(bool asked)
        {
            _wanted |= asked;
            if (_updating.Length > 0) return;
            var (from, keys) = Ota.Source(Addon);
            _updateAt = DateTime.UtcNow + UpdateEvery;
            if (from.Length == 0) { _wanted = false; if (asked) Message = "This copy of Friends has no place to update from: ask who gave it to you."; return; }
            _updating = "checking";
            var net = _net = new CancellationTokenSource();
            Changed();
            try
            {
                var r = await Task.Run(() => Ota.Look(from, keys, net.Token));
                if (_disposed) return;
                if (r == null) { _updateAt = DateTime.UtcNow + UpdateAgain; Note("a release without a good signature was refused"); if (_wanted) Message = "The newest release is not signed by its owner: it was refused."; }
                else if (r.Version <= Ota.Installed(Addon)) { _release = null; if (_wanted) Message = "Friends " + MyVersion + " is the newest version."; }
                else
                {
                    if (_release?.Sha256 != r.Sha256) { _ready = false; _loaded = 0; }
                    _release = r;
                    if (_wanted) Message = "Friends " + r.Version + " is there: press UPDATE.";
                }
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
            {   // (no internet, GitHub is away, or nothing was ever published: all else goes on)
                _updateAt = net.IsCancellationRequested ? DateTime.UtcNow : DateTime.UtcNow + UpdateAgain;
                if (_wanted && !_disposed) Message = "GitHub could not be asked for updates: " + e.Message + " Friends works as before.";
            }
            finally { _updating = ""; _wanted = false; if (!_disposed) Changed(); }
        }

        async Task<bool> LoadUpdate()
        {
            if (_release is not { } r || _updating.Length > 0) return false;
            var (from, _) = Ota.Source(Addon);
            _updating = "loading";
            _loaded = 0;
            var net = _net = new CancellationTokenSource();
            Changed();
            string why = "";
            try
            {
                if (!Ota.HasRoom(_dir) || !Ota.HasRoom(Addon)) why = "1 GB of free disk space is needed";
                else
                {
                    CleanUpdates(r);
                    int shown = 0;
                    await Task.Run(() => Ota.Load(from, r, PackageFile(r), n => { if (n >= shown + 5) { shown = n; _home.Post(_ => { if (_disposed) return; _loaded = n; Changed(); }, null); } }, net.Token));
                    why = await Task.Run(() => Ota.Unpack(PackageFile(r), r, Stage(r)));
                    if (why.Length > 0) { Refuse(r); Data.UpdateFailed = r.Version.ToString(); Save(); }
                }
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or InvalidDataException or UnauthorizedAccessException) { why = e.Message; }
            finally { _updating = ""; }
            if (_disposed) return false;
            if (net.IsCancellationRequested) { _loaded = 0; Changed(); return false; }   // (after the game)
            _ready = why.Length == 0;
            if (!_ready)
            {
                Message = "Friends " + r.Version + " was not loaded: " + why + ". Nothing was changed.";
                Note("an update was not loaded");
                _release = null;   // (found again at the next look)
                _updateAt = DateTime.UtcNow + UpdateAgain;
            }
            Changed();
            return _ready;
        }

        void Refuse(Release r) { try { File.Delete(PackageFile(r)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

        // (all but this release's: what an earlier update left)
        void CleanUpdates(Release? but)
        {
            try
            {
                if (!Directory.Exists(UpdateDir)) return;
                foreach (var d in Directory.GetDirectories(UpdateDir)) if (but == null || d != Stage(but)) Directory.Delete(d, true);
                foreach (var f in Directory.GetFiles(UpdateDir)) if ((but == null || f != PackageFile(but)) && Path.GetFileName(f) != "result.txt") File.Delete(f);   // (a result that is still there is another folder's)
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        /// <summary>OpenSmash was opened: is there a newer version? (the last look can be some minutes ago)</summary>
        public void LookNow() { if (_updateAt > DateTime.UtcNow && _updateAt - DateTime.UtcNow < UpdateEvery - TimeSpan.FromMinutes(1)) _updateAt = DateTime.UtcNow; }

        void InstallUpdate(bool reopen)
        {
            if (_release is not { } r || !_ready || _setup != null) return;
            string why;
            try { why = Ota.Unpack(PackageFile(r), r, Stage(r)); }   // (once more from the signed package: nobody changed a file since)
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { why = e.Message; }
            if (why.Length > 0) { Message = "Friends " + r.Version + " was not installed: " + why + "."; _ready = false; _release = null; _updateAt = DateTime.UtcNow + UpdateAgain; return; }
            if (OurGames.Any()) return;   // a game may have started while the package was unpacked
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _dir };
            foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", Path.Combine(Stage(r), "friends_addon", "update.ps1"), "-Auto", "-To", Addon }) psi.ArgumentList.Add(a);
            if (reopen) psi.ArgumentList.Add("-Reopen");
            try { _setup = Process.Start(psi); }
            catch (System.ComponentModel.Win32Exception e) { Message = "Friends " + r.Version + " was not installed: " + e.Message; return; }
            _updating = "installing";
            Talk.Closed = true;
            Message = "Installing Friends " + r.Version + ": a minute or two. This window closes and opens again.";
            Note("an update is installed");
            Changed();
        }

        /// <summary>what the setup of a new version left: done, later (something was in the way), again (a build that did not finish), failed, or back (the player went back)</summary>
        void ReadResult()
        {
            string file = Path.Combine(UpdateDir, "result.txt");   // two lines: what|version|why, then the add-on's folder that it is about
            string[] said;
            try
            {
                string text = File.Exists(file) ? File.ReadAllText(file) : "";
                if (text.Length > 0 && !text.EndsWith('\n')) return;   // (it is being written)
                var lines = text.Split('\n', 2);
                if (lines.Length < 2 || !Same(lines[1].Trim(), Addon))
                {   // (not at once: the setup of the version that runs here can still be at work in that folder)
                    if (_release == null && !_tidiedUpdates && DateTime.UtcNow - _began > TimeSpan.FromHours(1)) { _tidiedUpdates = true; CleanUpdates(null); }
                    return;
                }
                said = lines[0].Trim().Split('|', 3);
                File.Delete(file);
                if (said.Length != 3) return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
            string version = said[1], why = Talk.Clean(said[2]);
            switch (said[0])
            {
                case "done": Message = "Friends " + version + " is installed. Your friends and settings are as before."; Data.UpdateFailed = Data.UpdateLater = ""; Data.UpdateTries = 0; CleanUpdates(null); _shell.Updated(version); break;
                case "back" when why.Length > 0: Message = "The files of Friends " + MyVersion + " are back, but it could not be built: " + why + " Open Install.cmd in friends_addon once."; Data.UpdateFailed = version; break;
                case "back": Message = "You are back on Friends " + MyVersion + ". " + version + " is not installed by itself again."; Data.UpdateFailed = version; break;
                case "later": case "again" when ++Data.UpdateTries < 3: Message = "Friends " + version + " waits: " + why; Data.UpdateLater = version; Data.UpdateLaterUntil = DateTime.UtcNow + TimeSpan.FromMinutes(10); break;
                default: Message = "Friends " + version + " could not be installed, and " + MyVersion + " is back as it was: " + why; Data.UpdateFailed = version; Data.UpdateTries = 0; break;
            }
            Save();
            Note("setup: " + said[0]);
        }

        /// <summary>the button: looks, or shows what is new and installs it</summary>
        async Task UpdateButton(IFriendsFront front, bool sure)
        {
            if (_updating.Length > 0) { _wanted = _updating == "checking"; return; }
            if (_release == null) { await CheckUpdate(true); if (_release == null || !sure) return; }
            var r = _release;
            int n = _laters;
            if (!sure && !(await front.Ask(new FriendsAsk
            {
                Text = $"Friends {r.Version} (you have {MyVersion})\n\n{(r.Notes.Length > 700 ? r.Notes[..700] + "..." : r.Notes)}\n\nIt takes a minute or two. OpenSmash closes for it and opens again. Your friends and settings stay, and if it does not work, this version comes back by itself.",
                Yes = "Update now", No = "Later",
            })).Yes) { Later(r); return; }
            if (_disposed || _release != r || !_ready && !await LoadUpdate()) return;
            if (InTheWay(false) is { Length: > 0 } no) { Message = no; return; }
            if (n != _laters || !await Confirm(r, true) || _release != r || n != _laters) return;
            if (InTheWay(false) is { Length: > 0 } now) { Message = now; return; }
            InstallUpdate(true);
        }

        void Later(Release r)
        {
            _laters++;
            Data.UpdateLater = r.Version.ToString();
            Data.UpdateLaterUntil = DateTime.UtcNow + TimeSpan.FromDays(1);
            Save();
            _news = "";   // (offered again tomorrow)
            Message = "Friends " + r.Version + " waits until tomorrow. UPDATE installs it any time.";
        }
    }
}
