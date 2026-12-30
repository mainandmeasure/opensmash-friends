// SPDX-License-Identifier: GPL-3.0-or-later
// THE PLAYER'S GAMES: Switch 1 and Switch 2 games in the folders their emulators are set to, and recompiled games beside this one
// or known to RecompLauncher. Only looked at: nothing is moved, changed, unpacked or sent anywhere, and no key file is opened. What
// the player chose (a cover, a name, a game added by hand, when it was played) is in library.json in Friends' own folder.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenSmash.FriendsCore
{
    public sealed class GameEntry
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore] public uint SteamId { get; set; }
        public string Kind { get; set; } = "";      // "Recomp", "Switch", "Switch 2" or "PC"
        public string File { get; set; } = "";      // the program, or the game file for an emulator
        public string Folder { get; set; } = "";
        public List<string> Args { get; set; } = new();
        public Dictionary<string, string> Env { get; set; } = new();
        public string Emulator { get; set; } = "";  // the program that opens File
        public string Cover { get; set; } = "";     // a picture on this PC, a program whose icon it is, or ""
        public string CatalogCover { get; set; } = "";
        public string Repo { get; set; } = "";      // owner/name on GitHub, where its versions are
        public bool Own { get; set; }               // added by hand
        [System.Text.Json.Serialization.JsonIgnore] public string Newer { get; set; } = "";   // the version that is out, when this one is older
        [System.Text.Json.Serialization.JsonIgnore] public string Version { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore] public string Checked { get; set; } = "";   // see Updates.Look; "" not yet
        [System.Text.Json.Serialization.JsonIgnore] public bool FilesLost { get; set; }       // Mario Kart World: its own files are not where it looks
        [System.Text.Json.Serialization.JsonIgnore] public bool NeedsCover { get; set; }      // true only when no custom, local, emulator, or auto-cached cover exists
        public DateTime Played { get; set; }
    }

    public sealed class GameLibrary
    {
        sealed class Kept
        {
            public Dictionary<string, string> Covers { get; set; } = new();     // id: file in covers\
            public Dictionary<string, DateTime> Played { get; set; } = new();
            public List<GameEntry> Own { get; set; } = new();
            public List<string> Hidden { get; set; } = new();
            public Dictionary<string, string> Told { get; set; } = new();       // id: the newest version the player was told of
            public Dictionary<string, string> Emulators { get; set; } = new();  // "Switch", "Switch 2": a program chosen by hand
        }

        readonly string _folder, _file;
        readonly object _lock = new();
        Kept _kept = new();
        bool _broken;   // (a file that cannot be read is never written over)

        public GameLibrary(string folder)
        {
            _folder = folder; _file = Path.Combine(folder, "library.json");
            try { if (System.IO.File.Exists(_file)) _kept = JsonSerializer.Deserialize<Kept>(System.IO.File.ReadAllText(_file)) ?? new(); }
            catch (JsonException) { try { System.IO.File.Copy(_file, _file + ".broken", true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _broken = true; } }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _broken = true; }
        }

        bool Save()
        {
            if (_broken) return false;
            try
            {
                Directory.CreateDirectory(_folder);
                System.IO.File.WriteAllText(_file + ".new", JsonSerializer.Serialize(_kept, new JsonSerializerOptions { WriteIndented = true }));
                System.IO.File.Move(_file + ".new", _file, true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }

        // ---- what the player chose

        string CoverFile(string id) => Path.Combine(_folder, "covers", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(id)).AsSpan(0, 12)));

        /// <summary>png: the picture, made small already; null: the original one again</summary>
        public bool SetCover(string id, byte[]? png)
        {
            lock (_lock)
            {
                try
                {
                    if (_kept.Covers.TryGetValue(id, out var before) && Path.GetDirectoryName(before) is "" && System.IO.File.Exists(Path.Combine(_folder, "covers", before))) System.IO.File.Delete(Path.Combine(_folder, "covers", before));
                    _kept.Covers.Remove(id);
                    if (png != null)
                    {   // (a new name each time: a picture that is shown now is not written over)
                        string file = CoverFile(id) + "-" + Guid.NewGuid().ToString("N")[..6] + ".png";
                        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                        System.IO.File.WriteAllBytes(file, png);
                        _kept.Covers[id] = Path.GetFileName(file);
                    }
                    return Save();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
            }
        }
        public bool OwnCover(string id) { lock (_lock) return _kept.Covers.TryGetValue(id, out var own) && System.IO.File.Exists(Path.Combine(_folder, "covers", own)); }

        /// <summary>true once for each version that is out: the player hears of it one time</summary>
        public bool FirstToldOf(GameEntry g) { lock (_lock) { if (g.Newer.Length == 0 || _kept.Told.GetValueOrDefault(g.Id) == g.Newer) return false; _kept.Told[g.Id] = g.Newer; Save(); return true; } }

        public void WasPlayed(string id) { lock (_lock) { _kept.Played[id] = DateTime.UtcNow; Save(); } }
        public void SetEmulator(string kind, string program) { lock (_lock) { _kept.Emulators[kind] = program; Save(); } }
        public void Hide(string id) { lock (_lock) { if (_kept.Own.RemoveAll(g => g.Id == id) == 0 && !_kept.Hidden.Contains(id)) _kept.Hidden.Add(id); Save(); } }
        public int HiddenCount { get { lock (_lock) return _kept.Hidden.Count; } }
        public void ShowAll() { lock (_lock) { _kept.Hidden.Clear(); Save(); } }

        /// <summary>a game chosen by hand: a program, a shortcut to one, or a Switch game's file; "" when it is none of them</summary>
        public string Add(string file)
        {
            string end = Path.GetExtension(file).ToLowerInvariant();
            var game = end is ".exe" or ".lnk" ? new GameEntry { Id = "own|" + file.ToLowerInvariant(), Name = Clean(Path.GetFileNameWithoutExtension(file)), Kind = "PC", File = file, Folder = Path.GetDirectoryName(file) ?? "", Cover = file }
                : Classics.SystemOf(file) is {Length:>0} system ? new GameEntry { Id="classic|"+file.ToLowerInvariant(),Name=Path.GetFileNameWithoutExtension(file),Kind=system,File=file,Folder=Path.GetDirectoryName(file)??"" }
                : OfFile(file);
            if (game == null) return "";
            lock (_lock)
            {
                _kept.Hidden.Remove(game.Id);
                _kept.Own.RemoveAll(g => g.Id == game.Id);
                game.Own = true;
                _kept.Own.Add(game);
                Save();
            }
            return game.Id;
        }

        // Only inspect the completed download. Do not execute its setup, shortcuts, scripts or launch metadata.
        public GameEntry? ImportDownload(string folder, string title, string cover = "")
        {
            if (!Directory.Exists(folder) || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return null;
            var files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions {
                RecurseSubdirectories = true, MaxRecursionDepth = 12, IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
            });
            var candidates = new List<(GameEntry Game, int Score)>();
            foreach (string file in files)
            {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext is not (".nsp" or ".xci" or ".exe")) continue;
                string relative = Path.GetRelativePath(folder, file);
                if (Regex.IsMatch(relative, @"(?:^|[\\/])(?:_?redist[^\\/]*|prereqs?|installer|support|tools|extras|dlc|updates?|__macosx|_commonredist|directx|vcredist|crack|uninstall)(?:[\\/]|$)", RegexOptions.IgnoreCase)) continue;
                if (ext != ".exe")
                {
                    if (OfFile(file) is { } rom) candidates.Add((rom, 90));
                    continue;
                }
                string stem = Path.GetFileNameWithoutExtension(file);
                if (Regex.IsMatch(stem, @"setup|install|unins|updat|patch|redist|prereq|crash|reporter|unpack|config|helper|benchmark|server|dxsetup|vcredist|anticheat|unrealcef|vc_redist|bootstrap|opensmash|repair|diagnostic|dotnet|webview|^verify|^check", RegexOptions.IgnoreCase)) continue;
                using var f = File.OpenRead(file);
                if (f.Length < 64 || f.ReadByte() != 'M' || f.ReadByte() != 'Z') continue;
                f.Position = 60;
                using var reader = new BinaryReader(f);
                int pe = reader.ReadInt32();
                if (pe < 64 || pe > f.Length - 24) continue;
                f.Position = pe;
                if (reader.ReadUInt32() != 0x4550) continue;
                f.Position = pe + 22;
                if ((reader.ReadUInt16() & 0x2002) != 2) continue;
                var known = Known.FirstOrDefault(k => k.Exe.Equals(Path.GetFileName(file), StringComparison.OrdinalIgnoreCase));
                string name = known.Name ?? Clean(stem);
                bool recomp = known.Name != null;
                var entry = new GameEntry {
                    Id = recomp ? "recomp|" + name.ToLowerInvariant() : "own|" + file.ToLowerInvariant(),
                    File = file, Folder = Path.GetDirectoryName(file)!, Kind = recomp ? "Recomp" : "PC",
                    Name = name, Repo = known.Repo ?? ""
                };
                int score = recomp ? 100 : Plain(stem) == Plain(title) ? 80 :
                    stem.EndsWith("-Win64-Shipping", StringComparison.OrdinalIgnoreCase) ? 60 : 10;
                candidates.Add((entry, score));
            }
            if (candidates.Count == 0) return null;
            var best = candidates.OrderByDescending(x => x.Score).ToList();
            if (best.Count > 1 && best[0].Score == best[1].Score) return null;
            var game = best[0].Game;
            if (game.Kind != "Recomp" && !string.IsNullOrWhiteSpace(title)) game.Name = GameIndex.Title(title);
            game.Own = true;
            if (File.Exists(cover) && Path.GetExtension(cover).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp")
                game.CatalogCover = cover;
            lock (_lock)
            {
                var previous = _kept.Own.FirstOrDefault(o => o.Id == game.Id || o.File.Equals(game.File, StringComparison.OrdinalIgnoreCase));
                if (previous != null && File.Exists(previous.File))
                {
                    if (!File.Exists(previous.CatalogCover) && game.CatalogCover.Length > 0)
                    {
                        var oldCover = previous.CatalogCover;
                        previous.CatalogCover = game.CatalogCover;
                        if (!Save())
                        {
                            previous.CatalogCover = oldCover;
                            throw new IOException("The downloaded cover could not be saved to the library.");
                        }
                    }
                    previous.Cover = CoverOf(previous, new List<string>(), localOnly: true);
                    return previous;
                }
                if (_kept.Hidden.Contains(game.Id)) return null;
                if (previous != null) _kept.Own.Remove(previous);
                game.Emulator = _kept.Emulators.GetValueOrDefault(game.Kind, "");
                _kept.Own.Add(game);
                if (!Save())
                {
                    _kept.Own.Remove(game);
                    if (previous != null) _kept.Own.Add(previous);
                    throw new IOException("The game was unpacked, but the library could not be saved.");
                }
            }
            game.Cover = CoverOf(game, new List<string>(), localOnly: true);
            return game;
        }

        // ---- the look around

        // Recompiled games that say nothing about themselves in their folder: program, name, GitHub
        static readonly (string Exe, string Name, string Repo)[] Known =
        {
            ("mkw.exe", "Mario Kart World", ""), ("totk.exe", "The Legend of Zelda: Tears of the Kingdom", ""), ("dkb.exe", "Donkey Kong Bananza", ""), ("kar.exe", "Kirby Air Riders", ""),
            ("mtf-recomp.exe", "Mario Tennis Fever", ""), ("fefw-launcher.exe", "Fire Emblem: Fortune's Weave", ""), ("heylisten.exe", "The Legend of Zelda: Ocarina of Time", ""),
            ("Zelda64Recompiled.exe", "The Legend of Zelda: Majora's Mask", "Zelda64Recomp/Zelda64Recomp"), ("soh.exe", "Ship of Harkinian", "HarbourMasters/Shipwright"), ("2ship.exe", "2 Ship 2 Harkinian", "HarbourMasters/2ship2harkinian"),
            ("Starfox64.exe", "Starship", "HarbourMasters/Starship"), ("Spaghettify.exe", "SpaghettiKart", "HarbourMasters/SpaghettiKart"),
        };
        /// <summary>GET MORE: recompiled games whose makers publish them on GitHub. None holds a game: each asks for the player's own copy</summary>
        public static readonly (string Name, string Repo, string Why)[] More =
        {
            ("Mario Kart World", "adriadam10/mkw-recomp", "Needs your own copy of the Switch 2 game"), ("Kirby Air Riders", "Duck912/kar-ns2-recomp", "Needs your own copy of the Switch 2 game"),
            ("Mario Tennis Fever", "InfinityMP/mtf-recompiled", "Needs your own copy of the Switch 2 game"), ("The Legend of Zelda: Ocarina of Time", "Sacrappy/HeyListen", "Needs your own copy of the Switch 2 game"),
            ("The Legend of Zelda: Majora's Mask", "Zelda64Recomp/Zelda64Recomp", "Needs your own copy of the N64 game"), ("Ship of Harkinian", "HarbourMasters/Shipwright", "Ocarina of Time. Needs your own N64 copy"),
            ("Starship", "HarbourMasters/Starship", "Star Fox 64. Needs your own N64 copy"), ("SpaghettiKart", "HarbourMasters/SpaghettiKart", "Mario Kart 64. Needs your own N64 copy"),
        };
        static readonly Regex Skip = new(@"backup|rollback|previous|staging|removed|isolation|portable|_repo|_test|-copy|\bcopy\b|receipt|^\.|^(node_modules|romfs|exefs|shaders?|cache|logs?|saves?|user|third_party|build-kit|python|llvm|runtime|reshade.*|mods|docs|tests|src|deps|friends_addon|windows|program files.*|users|\$recycle\.bin)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>smash: OpenSmash's folder. kart: Mario Kart's program when Friends knows it. Takes a moment: not on a window's thread</summary>
        public List<GameEntry> Look(string smash, string kart = "", string tennis = "")
        {
            var all = new List<GameEntry>();
            if (System.IO.File.Exists(Path.Combine(smash, "OpenSmash.exe")))
                all.Add(new GameEntry { Id = "smash", Name = "Super Smash Bros. Ultimate", Kind = "Recomp", File = Path.Combine(smash, "OpenSmash.exe"), Folder = smash, Cover = First(Path.Combine(smash, "Smash-Ultimate.ico"), Path.Combine(smash, "OpenSmash.exe")) });
            if (kart.Length > 0 && System.IO.File.Exists(kart)) Recomp(all, Path.GetDirectoryName(kart)!, "mkw.exe");
            if (Tennis.Executable(tennis) && System.IO.File.Exists(tennis)) Recomp(all, Path.GetDirectoryName(tennis)!, "mtf-recomp.exe");
            FromRecompLauncher(all);
            var clock = Stopwatch.StartNew();
            int seen = 0;
            var been = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in Around(smash)) Walk(root, 0);
            void Walk(string folder, int deep)
            {
                if (deep > 5 || seen > 3000 || clock.ElapsedMilliseconds > 6000) return;
                if (!been.Add(folder)) return;
                seen++;
                try
                {
                    if (Recomp(all, folder)) return;
                    foreach (string next in Directory.EnumerateDirectories(folder))
                        if (!Skip.IsMatch(Path.GetFileName(next)) && (new DirectoryInfo(next).Attributes & FileAttributes.ReparsePoint) == 0 && !SameFolder(next, smash)) Walk(next, deep + 1);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }

            foreach (var o in all) if (Path.GetFileName(o.File).Equals("mkw.exe", StringComparison.OrdinalIgnoreCase)) o.FilesLost = !KartFiles.Works(o.File, out _);
            var set = Emulators();
            var programs = new Dictionary<string, string>();
            lock (_lock) foreach (var (kind, program) in _kept.Emulators) programs[kind] = program;
            foreach (var (_, folders, program) in set)
            {
                if (program.Length > 0) programs.TryAdd("Switch", program);
                foreach (string folder in folders)
                {
                    FromFolder(all, folder);
                    if (Path.GetDirectoryName(folder) is not { } above) continue;
                    foreach (string near in new[] { above }.Concat(Beside(above))) if (!_arts.Contains(near) && Directory.Exists(Path.Combine(near, "Artwork"))) _arts.Add(near);
                    if (!programs.ContainsKey("Switch") && Near(Path.GetDirectoryName(above) is { } top && Path.GetPathRoot(top) != top ? top : above) is { Length: > 0 } found) programs["Switch"] = found;
                }
            }
            lock (_lock)
            {
                foreach (var own in _kept.Own) if (!all.Any(g => g.Id == own.Id || g.File.Equals(own.File, StringComparison.OrdinalIgnoreCase)) && (System.IO.File.Exists(own.File) || Directory.Exists(own.File))) all.Add(own);
                all.RemoveAll(g => _kept.Hidden.Contains(g.Id));
                foreach (var g in all)
                {
                    if (g.Kind.StartsWith("Switch") && g.Emulator.Length == 0) g.Emulator = programs.GetValueOrDefault(g.Kind, "");
                    if (g.Emulator.Length > 0 && !System.IO.File.Exists(g.Emulator)) g.Emulator = "";
                }
            }
            if (GameIndex.Live) GameIndex.Discover(all);
            lock (_lock) {
                all.RemoveAll(g => _kept.Hidden.Contains(g.Id));
                foreach(var g in all) g.Played=_kept.Played.GetValueOrDefault(g.Id);
            }
            foreach (var g in all)
            {
                if (g.SteamId == 0) g.Name = GameIndex.Title(g.Name);
                if (CoverArt.ReadInfo(_folder,g.Name) is {Title.Length:>0} info && CoverArt.TitleKey(info.Title)==CoverArt.TitleKey(g.Name)) g.Name=info.Title;
                g.Cover = CoverOf(g, set.Select(e => e.Folder).ToList());
            }
            return all.OrderByDescending(g => g.Played).ThenBy(g => g.Id == "smash" ? 0 : g.Kind == "Recomp" ? 1 : g.Kind == "PC" ? 3 : 2).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static string First(params string[] files) => files.FirstOrDefault(System.IO.File.Exists) ?? "";
        static bool SameFolder(string a, string b) => string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        /// <summary>the folder that holds the games beside this one: up to three above it, never a whole drive or a personal folder</summary>
        static IEnumerable<string> Around(string smash)
        {
            var personal = new[] { Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }.Select(Environment.GetFolderPath).Where(p => p.Length > 0).ToList();
            var at = Directory.GetParent(Path.GetFullPath(smash).TrimEnd('\\'));
            for (int i = 0; i < 3 && at?.Parent != null; i++, at = at.Parent)
            {
                if (personal.Any(p => SameFolder(p, at.FullName) || p.StartsWith(at.FullName.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) || at.Name.Equals("Downloads", StringComparison.OrdinalIgnoreCase) && personal.Any(p => SameFolder(p, at.Parent.FullName))) break;
                yield return at.FullName;   // (the nearest first: a big folder above never hides what is beside the game)
            }
        }

        // A recompiled game's folder: its own recomplauncher.json (that format is public), or a program that is known. One of each game:
        // the first one found stays, so the one in use comes before the others.
        static bool Recomp(List<GameEntry> all, string folder, string only = "")
        {
            string about = Path.Combine(folder, "recomplauncher.json");
            JsonDocument? told = null;
            try { if (new FileInfo(about) is { Exists: true, Length: < 1 << 20 }) told = JsonDocument.Parse(System.IO.File.ReadAllText(about)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
            using (told)
            {
                var known = Known.FirstOrDefault(k => (only.Length == 0 || k.Exe == only) && System.IO.File.Exists(Path.Combine(folder, k.Exe)));
                string name = known.Name ?? "", repo = known.Repo ?? "", program = known.Exe ?? "";
                var game = new GameEntry { Kind = "Recomp", Folder = folder };
                if (told?.RootElement is { ValueKind: JsonValueKind.Object } root)
                {
                    if (name.Length == 0) name = Text(root, "name");
                    if (repo.Length == 0 && Regex.IsMatch(Text(root, "repo"), @"\A[\w.-]{1,60}/[\w.-]{1,90}\z")) repo = Text(root, "repo");
                    if (root.TryGetProperty("start", out var start) && start.ValueKind == JsonValueKind.Object)
                    {
                        if (program.Length == 0 && start.TryGetProperty("program", out var p) && p.ValueKind == JsonValueKind.Array)
                            program = p.EnumerateArray().Select(One).FirstOrDefault(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Inside(folder, f)) ?? "";
                        if (program.Length > 0 && start.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Array && known.Exe == null)
                            game.Args = a.EnumerateArray().Take(20).Select(x => One(x).Replace("{install}", folder)).Where(x => x.Length > 0).ToList();
                        if (start.TryGetProperty("env", out var e) && e.ValueKind == JsonValueKind.Object)
                            foreach (var one in e.EnumerateObject().Take(20)) if (Regex.IsMatch(one.Name, @"\A[A-Z][A-Z0-9_]{2,60}\z") && one.Name is not ("PATH" or "PATHEXT" or "COMSPEC")) game.Env[one.Name] = One(one.Value);
                    }
                }
                if (name.Length == 0 || program.Length == 0 || name.Contains("OpenSmash", StringComparison.OrdinalIgnoreCase)) return false;
                (game.Id, game.Name, game.Repo, game.File) = ("recomp|" + name.ToLowerInvariant(), name, repo, Path.Combine(folder, program));
                if (!all.Any(g => g.Id == game.Id || repo.Length > 0 && g.Repo == repo)) all.Add(game);
                return true;
            }
        }
        static string One(JsonElement e) => e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
        static string Text(JsonElement of, string key) => of.TryGetProperty(key, out var v) && One(v) is { Length: > 0 and <= 120 } s ? s : "";
        static bool Inside(string folder, string file)
        {
            try { return !Path.IsPathRooted(file) && Path.GetFullPath(Path.Combine(folder, file)).StartsWith(Path.GetFullPath(folder).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(Path.Combine(folder, file)); }
            catch (ArgumentException) { return false; }
        }

        void FromRecompLauncher(List<GameEntry> all)
        {
            string file = Path.Combine(Data("com.recomplauncher.app"), "library.json");
            try
            {
                if (new FileInfo(file) is not { Exists: true, Length: < 16 << 20 }) return;
                using var json = JsonDocument.Parse(System.IO.File.ReadAllText(file));
                if (!json.RootElement.TryGetProperty("installed", out var installed) || installed.ValueKind != JsonValueKind.Object) return;
                foreach (var one in installed.EnumerateObject())
                {
                    if (one.Value.ValueKind != JsonValueKind.Object) continue;
                    string folder = Text(one.Value, "path"), name = Text(one.Value, "name"), exe = Text(one.Value, "exe"), repo = Text(one.Value, "repo");
                    if (folder.Length == 0 || name.Length == 0 || !Path.IsPathFullyQualified(folder) || !Inside(folder, exe) || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    var known = Known.FirstOrDefault(k => k.Exe.Equals(Path.GetFileName(exe), StringComparison.OrdinalIgnoreCase));
                    if (known.Name != null) name = known.Name;
                    if (!all.Any(g => g.Id == "recomp|" + name.ToLowerInvariant() || repo.Length > 0 && g.Repo == repo))
                        all.Add(new GameEntry { Id = "recomp|" + name.ToLowerInvariant(), Name = name, Kind = "Recomp", Folder = folder, File = Path.Combine(folder, exe), Repo = repo });
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        }

        // (AppData; OSF_LIBRARY_DATA: another folder, for the tests)
        static string Data(string name) => Path.Combine(Environment.GetEnvironmentVariable("OSF_LIBRARY_DATA") is { Length: > 0 } dir ? dir : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), name);

        static readonly (string Folder, string[] Exe)[] Families =
        {
            ("eden", new[] { "eden.exe" }), ("citron", new[] { "citron.exe" }), ("yuzu", new[] { "yuzu.exe" }), ("suyu", new[] { "suyu.exe" }), ("sudachi", new[] { "sudachi.exe" }), ("torzu", new[] { "yuzu.exe", "torzu.exe" }), ("Ryujinx", new[] { "Ryujinx.exe" }),
        };

        /// <summary>each emulator that was used here: its data, the game folders it is set to, and its program when a shortcut names it</summary>
        static List<(string Folder, List<string> Games, string Program)> Emulators()
        {
            var all = new List<(string, List<string>, string)>();
            List<string>? links = null;
            foreach (var (name, exe) in Families)
            {
                string data = Data(name);
                var games = new List<string>();
                try
                {
                    if (name == "Ryujinx")
                    {
                        string config = Path.Combine(data, "Config.json");
                        if (!System.IO.File.Exists(config)) continue;
                        using var json = JsonDocument.Parse(System.IO.File.ReadAllText(config));
                        if (json.RootElement.TryGetProperty("game_dirs", out var dirs) && dirs.ValueKind == JsonValueKind.Array) games.AddRange(dirs.EnumerateArray().Select(One));
                    }
                    else
                    {
                        string config = Path.Combine(data, "config", "qt-config.ini");
                        if (!System.IO.File.Exists(config)) continue;
                        foreach (string line in System.IO.File.ReadLines(config))
                            if (Regex.Match(line, @"^Paths\\gamedirs\\\d+\\path=(.+)$") is { Success: true } m) games.Add(m.Groups[1].Value.Trim().Trim('"').Replace(@"\\", @"\").Replace('/', '\\'));
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
                links ??= Shortcuts.Programs();
                string program = links.FirstOrDefault(l => exe.Contains(Path.GetFileName(l), StringComparer.OrdinalIgnoreCase)) ?? "";
                all.Add((data, games.Where(f => f.Length > 3 && Path.IsPathFullyQualified(f) && Directory.Exists(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), program));
            }
            return all;
        }

        static IEnumerable<string> Beside(string folder)
        {
            try { return Path.GetDirectoryName(folder) is { } above && Path.GetPathRoot(above) != above ? Directory.GetDirectories(above).Take(100) : Array.Empty<string>(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
        }

        /// <summary>an emulator's program near its games: the one written last</summary>
        static string Near(string top)
        {
            var found = new List<FileInfo>();
            var names = Families.SelectMany(f => f.Exe).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var clock = Stopwatch.StartNew();
            void Go(string folder, int deep)
            {
                if (clock.ElapsedMilliseconds > 2500) return;
                try
                {
                    foreach (string exe in Directory.EnumerateFiles(folder, "*.exe").Take(200)) if (names.Contains(Path.GetFileName(exe))) found.Add(new FileInfo(exe));
                    if (deep < 4) foreach (string next in Directory.EnumerateDirectories(folder).Take(200)) if (!Skip.IsMatch(Path.GetFileName(next))) Go(next, deep + 1);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            Go(top, 0);
            return found.OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName ?? "";
        }

        static void FromFolder(List<GameEntry> all, string folder)
        {
            try
            {
                var how = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint };
                foreach (string file in Directory.EnumerateFiles(folder, "*", how).Take(20000))
                    if (OfFile(file) is { } game && !all.Any(g => g.Id == game.Id)) all.Add(game);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        /// <summary>the game in a file, by its name: its title number when it is there. Updates and extras are none</summary>
        public static GameEntry? OfFile(string file)
        {
            if (Path.GetExtension(file).ToLowerInvariant() is not (".xci" or ".nsp")) return null;
            string bare = Path.GetFileNameWithoutExtension(file);
            string title = Regex.Match(bare, @"(?<![0-9A-Fa-f])0[14]00[0-9A-Fa-f]{12}(?![0-9A-Fa-f])").Value.ToUpperInvariant();
            if (title.Length > 0 && !title.EndsWith("000") || Regex.IsMatch(bare, @"\[v[1-9]\d*\]|\b(update|dlc)\b", RegexOptions.IgnoreCase)) return null;
            string name = Clean(bare);
            if (name.Length == 0) return null;
            bool two = title.StartsWith("0400") || title.Length == 0 && Regex.IsMatch(file, @"switch ?2|\bns2\b", RegexOptions.IgnoreCase);
            return new GameEntry { Id = "switch|" + Plain(name), Name = name, Kind = two ? "Switch 2" : "Switch", File = file, Folder = Path.GetDirectoryName(file) ?? "", Env = title.Length > 0 ? new() { ["title"] = title } : new() };
        }

        /// <summary>"Legend of Zelda, The - Skyward (World) [0100...][v0]" as "The Legend of Zelda: Skyward"</summary>
        public static string Clean(string name)
        {
            name = Regex.Replace(name, @"\[[^\]]*\]|\([^)]*\)", " ");
            name = Regex.Replace(name.Replace('_', ' '), @"\s+", " ").Trim(' ', '-', '.');
            name = Regex.Replace(name, @"\A(.+?), (The|A)\b(.*)\z", "$2 $1$3");
            name = Regex.Replace(name, @" - ", ": ");
            return name.Length > 80 ? name[..80] : name;
        }
        static string Plain(string name) => Regex.Replace(name.ToLowerInvariant(), @"[^\p{L}\p{N}]+", "");

        // The picture: the player's own, else one that is on this PC already: beside the game, in a folder Artwork, as the emulator kept
        // it, the unpacked game's own icon, a locally cached auto-fetched cover, or the program's icon (marking NeedsCover for async lookup).
        string CoverOf(GameEntry g, List<string> emulators, bool localOnly = false)
        {
            g.NeedsCover = false;
            lock (_lock) if (_kept.Covers.TryGetValue(g.Id, out var own) && System.IO.File.Exists(Path.Combine(_folder, "covers", own))) return Path.Combine(_folder, "covers", own);
            if (g.SteamId!=0 && System.IO.File.Exists(g.Cover)) return g.Cover;
            try
            {
                if ((g.Env.TryGetValue("title", out var title) ? title : g.Id == "smash" ? "01006A800016E000" : null) is { } known)
                    foreach (string data in emulators)
                        foreach (string end in new[] { ".jpeg", ".jpg", ".png" })
                            if (System.IO.File.Exists(Path.Combine(data, "cache", "game_list", known + end))) return Path.Combine(data, "cache", "game_list", known + end);
                foreach (string place in new[] { g.Folder, Path.Combine(g.Folder, "Artwork"), Path.Combine(Path.GetDirectoryName(g.Folder) ?? g.Folder, "Artwork") }.Concat(localOnly ? Array.Empty<string>() : _arts.Select(a => Path.Combine(a, "Artwork"))))
                {
                    if (!Directory.Exists(place)) continue;
                    var pictures = Directory.EnumerateFiles(place).Take(3000).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg").ToList();
                    string plain = Plain(g.Name);
                    var mine = pictures.Where(f => Plain(Path.GetFileNameWithoutExtension(f)) == plain).OrderBy(f => f.Contains("cover", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(f => f.Length).FirstOrDefault()
                        ?? (g.Kind == "Recomp" || g.Own ? pictures.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant() is "cover" or "boxart" or "library_600x900" or "portrait") : null);
                    if (mine != null) return mine;
                }
                if (!g.Kind.StartsWith("Switch"))
                {
                    foreach (string place in new[] { g.Folder, Path.Combine(g.Folder, "control"), Path.Combine(g.Folder, "dump", "control") })
                        if (First(Path.Combine(place, "icon_AmericanEnglish.dat"), Path.Combine(place, "icon_BritishEnglish.dat"), Path.Combine(place, "icon_Japanese.dat")) is { Length: > 0 } icon) return icon;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            // Preserve dedicated local .ico covers (such as Smash-Ultimate.ico) without fetching online.
            if (g.Cover.Length > 0 && Path.GetExtension(g.Cover).Equals(".ico", StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(g.Cover)) return g.Cover;
            // Offline-ready local cache of previously fetched official box art (replaces generic steam-art placeholders like MKW's checkered flag).
            if (g.Own && File.Exists(g.CatalogCover)) return g.CatalogCover;
            if (CoverArt.CachedPath(_folder, CoverArt.PosterKey(g.Name)) is { Length: > 0 } poster) return poster;
            if (CoverArt.CachedPath(_folder, g.Name) is { Length: > 0 } cached) return cached;
            g.NeedsCover = CoverArt.SanitizeTitle(g.Name).Length > 0;
            if (g.Kind.StartsWith("Switch")) return "";
            // Temporary fallback to local steam-art while official box art downloads (keeping NeedsCover = true)
            string steamArt = Path.Combine(g.Folder, "steam-art");
            if (Directory.Exists(steamArt))
            {
                string? fallback = Directory.EnumerateFiles(steamArt).FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant() is "cover" or "boxart" or "library_600x900" or "portrait");
                if (fallback != null) return fallback;
            }
            return g.Cover.Length > 0 ? g.Cover : g.File;
        }
        readonly List<string> _arts = new();   // folders beside the emulators' games that have a folder Artwork

        // ---- newer versions

        /// <summary>the version that is here: a file VERSION, or a folder named "... v1.2.3"; "" when nothing says it</summary>
        public static string VersionOf(GameEntry g)
        {
            try
            {
                foreach (string name in new[] { "VERSION", "version.txt" })
                    if (new FileInfo(Path.Combine(g.Folder, name)) is { Exists: true, Length: < 200 } f && Regex.Match(System.IO.File.ReadAllText(f.FullName), @"\A\s*v?(\d+(\.\d+){1,3})\b") is { Success: true } m) return m.Groups[1].Value;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            string? at = g.Folder;
            for (int i = 0; i < 3 && !string.IsNullOrEmpty(at); i++, at = Path.GetDirectoryName(at))
                if (Regex.Match(Path.GetFileName(at), @"(?<![\d.])v(\d+(\.\d+){1,3})", RegexOptions.IgnoreCase) is { Success: true } m) return m.Groups[1].Value;
            return "";
        }
        public static bool IsNewer(string tag, string here) =>
            Regex.Match(tag, @"\Av?(\d+(\.\d+){1,3})\z") is { Success: true } m && Version.TryParse(m.Groups[1].Value, out var there) && Version.TryParse(here, out var mine) && there > mine;

        // ---- the start

        /// <summary>starts it; "" when that went well, else what to tell the player. Smash is the launcher's own to start</summary>
        public string Start(GameEntry g)
        {
            if (SteamLibrary.Play(g)) { WasPlayed(g.Id); return ""; }
            if (g.SteamId != 0) return "Steam could not start this game";
            var how = new ProcessStartInfo { WorkingDirectory = g.Folder, UseShellExecute = false };
            if (g.Kind.StartsWith("Switch"))
            {
                if (g.Emulator.Length == 0) return "emulator";
                how.FileName = g.Emulator; how.WorkingDirectory = Path.GetDirectoryName(g.Emulator) ?? "";
                foreach (string a in Path.GetFileName(g.Emulator).ToLowerInvariant() is "ryujinx.exe" ? new[] { "--fullscreen", g.File } : new[] { "-f", "-g", g.File }) how.ArgumentList.Add(a);
            }
            else if (Path.GetExtension(g.File).Equals(".lnk", StringComparison.OrdinalIgnoreCase)) (how.FileName, how.UseShellExecute) = (g.File, true);
            else
            {
                how.FileName = g.File;
                foreach (string a in g.Args) how.ArgumentList.Add(a);
                foreach (var (k, v) in g.Env) how.Environment[k] = v;
                how.Environment.Remove("SSBU_MODS"); how.Environment.Remove("OSF_ROUTE");   // (Smash's own)
            }
            if (!System.IO.File.Exists(how.FileName)) return g.Name + " is not there any more";
            try { Process.Start(how)?.Dispose(); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { return g.Name + " did not start"; }
            WasPlayed(g.Id);
            return "";
        }
    }

    /// <summary>which programs the player's shortcuts open: read from the shortcuts, nothing is started</summary>
    public static class Shortcuts
    {
        public static List<string> Programs()
        {
            var all = new List<string>();
            if (Environment.GetEnvironmentVariable("OSF_LIBRARY_DATA") is { Length: > 0 }) return all;
            var how = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };
            foreach (var place in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu, Environment.SpecialFolder.CommonDesktopDirectory })
                try
                {
                    string folder = Environment.GetFolderPath(place);
                    if (folder.Length == 0 || !Directory.Exists(folder)) continue;
                    foreach (string link in Directory.EnumerateFiles(folder, "*.lnk", how).Take(1500)) if (Target(link) is { Length: > 0 } t && File.Exists(t)) all.Add(t);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return all;
        }

        /// <summary>the local path in a .lnk file (MS-SHLLINK: header, id list, link info)</summary>
        public static string Target(string link)
        {
            try
            {
                if (new FileInfo(link).Length > 1 << 20) return "";
                var b = File.ReadAllBytes(link);
                if (b.Length < 0x4c || BitConverter.ToInt32(b, 0) != 0x4c) return "";
                int flags = BitConverter.ToInt32(b, 0x14), at = 0x4c;
                if ((flags & 1) != 0) at += 2 + BitConverter.ToUInt16(b, at);
                if ((flags & 2) == 0) return "";
                int header = BitConverter.ToInt32(b, at + 4), local = BitConverter.ToInt32(b, at + 16);
                if ((BitConverter.ToInt32(b, at + 8) & 1) == 0) return "";
                string Read(int from, bool wide)
                {
                    int end = from;
                    if (wide) { while (BitConverter.ToUInt16(b, end) != 0) end += 2; return System.Text.Encoding.Unicode.GetString(b, from, end - from); }
                    while (b[end] != 0) end++;
                    return System.Text.Encoding.Default.GetString(b, from, end - from);
                }
                return header >= 0x24 ? Read(at + BitConverter.ToInt32(b, at + 0x1c), true) : Read(at + local, false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or IndexOutOfRangeException) { return ""; }
        }
    }
}
