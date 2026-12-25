// Tests ... games: the player's games are found in made-up folders: recompiled ones, an emulator's, ones added by hand. No network.
using OpenSmash.FriendsCore;

static class GamesTests
{
    static int _bad;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) _bad++; }

    public static int Run()
    {
        Check(OurGames.Runs(new[] { "none of them", System.Diagnostics.Process.GetCurrentProcess().ProcessName }) && !OurGames.Runs(new[] { "none of them" }), "a race that runs is seen, by its program's name");
        string box = Path.Combine(Path.GetTempPath(), "osf games " + Guid.NewGuid().ToString("N")[..8]), data = Path.Combine(box, "appdata"), mine = Path.Combine(box, "friends");
        string Put(string file, string text = "x") { file = Path.Combine(box, file); Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, text); return file; }
        Environment.SetEnvironmentVariable("OSF_LIBRARY_DATA", data);
        try
        {
            string smash = Path.GetDirectoryName(Put(@"games\smash\OpenSmash.exe"))!;
            Put(@"games\one v1.2.0\star\star.exe"); Put(@"games\one v1.2.0\star\recomplauncher.json", """{"format":1,"name":"Star Runner","repo":"somebody/star","start":{"program":["star.exe"],"args":["--here","{install}"],"env":{"STAR_X":"1","PATH":"C:\\evil"}}}""");
            Put(@"games\one v1.2.0\star\cover.png");
            Put(@"games\copy\star\star.exe"); Put(@"games\copy\star\recomplauncher.json", """{"name":"Star Runner","start":{"program":["star.exe"]}}""");
            Put(@"games\bad\recomplauncher.json", """{"name":"Out","start":{"program":["..\\..\\smash\\OpenSmash.exe"]}}"""); Put(@"games\torn\recomplauncher.json", "{ not json");
            Put(@"games\kirby\kar.exe"); Put(@"games\kirby\VERSION", "0.2.9\n");
            Put(@"roms\Moss Island [0100ABCDEF012000][v0].xci"); Put(@"roms\Moss Island [0100ABCDEF012800][v65536].nsp"); Put(@"roms\Legend of Tests, The - Second (World).nsp"); Put(@"roms\Extra dlc.nsp"); Put(@"roms\prod.keys"); Put(@"roms\notes.txt");
            Put(@"appdata\eden\config\qt-config.ini", "[UI]\nPaths\\gamedirs\\1\\path=SDMC\nPaths\\gamedirs\\2\\path=" + Path.Combine(box, "roms").Replace('\\', '/') + "\n");
            string icon = Put(@"appdata\eden\cache\game_list\0100ABCDEF012000.jpg");

            var library = new GameLibrary(mine);
            var all = library.Look(smash, "");
            GameEntry? Of(string name) => all.FirstOrDefault(g => g.Name == name);
            foreach (var g in all) Console.WriteLine($"     {g.Kind}: {g.Name}");
            Check(all.Count == 5, "five games: Smash, two recompiled, two of the emulator's; no update, extra, key or broken folder");
            Check(Of("Star Runner") is { Repo: "somebody/star" } s && s.Cover.EndsWith("cover.png") && s.Args.SequenceEqual(new[] { "--here", s.Folder }) && s.Env.ContainsKey("STAR_X") && !s.Env.ContainsKey("PATH"), "a game's own words: arguments and settings, never the search path; the picture beside it");
            string ico = Put(@"games\smash\Smash-Ultimate.ico"); Check(library.Look(smash, "").First(g => g.Id == "smash").Cover == ico, "Smash: the cover in its own folder");
            string kept2 = Put(@"appdata\eden\cache\game_list\01006A800016E000.jpeg"); Check(library.Look(smash, "").First(g => g.Id == "smash").Cover == kept2, "Smash: its original cover, as the player's emulator kept it");
            Check(all.Count(g => g.Name == "Star Runner") == 1, "a second copy is not shown again");
            Check(!all.Any(g => g.Name == "Out"), "a program outside of its folder is refused");
            Check(Of("Moss Island")?.Cover == icon, "the emulator's picture of a game");
            Check(Of("The Legend of Tests: Second") != null, "a name in the usual words");
            Check(library.Start(Of("Moss Island")!) == "emulator", "no emulator known: the player is asked");
            Check(GameLibrary.VersionOf(Of("Star Runner")!) == "1.2.0" && GameLibrary.VersionOf(Of("Kirby Air Riders")!) == "0.2.9", "versions: of the folder's name and of the file VERSION");
            {
                var asked = new System.Collections.Generic.List<string>(); var real = Updates.Ask; Updates.Forget();
                Updates.Ask = repo => { asked.Add(repo); return System.Threading.Tasks.Task.FromResult(repo switch { "a/new" => "v2.0.0", "a/same" => "v1.2.0", "a/odd" => "nightly", _ => "" }); };
                string at = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "updates " + Environment.ProcessId); GameEntry One(string folder, string repo) { System.IO.Directory.CreateDirectory(System.IO.Path.Combine(at, folder)); return new GameEntry { Id = folder, Name = folder, Kind = "Recomp", Folder = System.IO.Path.Combine(at, folder), Repo = repo }; }
                var six = new[] { One("one-1.2.0", "a/new"), One("two-1.2.0", "a/same"), One("three", "a/new"), One("four-1.2.0", "a/odd"), One("five-1.2.0", ""), One("six-1.2.0", "a/quiet") };
                Updates.Look(six).Wait(); Updates.Look(six).Wait(); Updates.Ask = real; Updates.Forget(); System.IO.Directory.Delete(at, true);
                Check(string.Join(",", six.Select(g => g.Checked)) == "newer,latest,noversion,noversion,norepo,noanswer" && six[0].Newer == "v2.0.0" && asked.Count == 4, "updates: newer, latest, and what cannot be told; each page asked once " + string.Join(",", six.Select(g => g.Checked)) + " " + asked.Count);
                Check(Updates.Words(six[2]).Says == "Can't check" && Updates.Words(six[0]).Says == "Get It" && Updates.Words(six[1]).Says == "Up to date", "updates: in words");
            }
            Check(GameLibrary.IsNewer("v1.10.0", "1.9.2") && !GameLibrary.IsNewer("v1.2.0", "1.2.0") && !GameLibrary.IsNewer("nightly", "1.2.0") && !GameLibrary.IsNewer("v2.0", ""), "what is newer; nothing is said when a version is not known");

            string emulator = Put(@"tools\eden.exe"); library.SetEmulator("Switch", emulator);
            string id = Of("Moss Island")!.Id;
            Check(library.SetCover(id, new byte[] { 1, 2, 3 }) && library.OwnCover(id), "an own cover");
            library.WasPlayed(id); library.Hide(Of("Kirby Air Riders")!.Id);
            string added = library.Add(Put(@"else\My Game.exe"));
            all = new GameLibrary(mine).Look(smash, "");
            Check(all[0].Id == id && File.ReadAllBytes(all[0].Cover).Length == 3 && all[0].Emulator == emulator, "after a restart: played last comes first, with the own cover and the emulator");
            Check(Of("Kirby Air Riders") == null && File.Exists(Path.Combine(box, @"games\kirby\kar.exe")), "removed from the list only: the game is there");
            Check(Of("My Game")?.Id == added, "a game added by hand");
            library = new GameLibrary(mine); library.SetCover(id, null);
            Check(library.Look(smash, "").First(g => g.Id == id).Cover == icon && !Directory.EnumerateFiles(Path.Combine(mine, "covers")).Any(), "the original cover again");
            File.WriteAllText(Path.Combine(mine, "library.json"), "{ torn");
            Check(new GameLibrary(mine).Look(smash, "").Count == 5 && File.Exists(Path.Combine(mine, "library.json.broken")), "a torn list: kept aside, and the games are found anew");
            // Mario Kart World from another PC
            string kart = Put(@"kart\game\mkw.exe"), ini = Path.Combine(box, @"kart\game\mkw.ini"); string Files(string at) { foreach (string d in new[] { "StaffGhost", "RSDB", "System", "GameData", "Model", "Layout", "Sound" }) Directory.CreateDirectory(Path.Combine(box, at, d)); Put(Path.Combine(at, "RSDB", "a")); return Path.Combine(box, at); }
            void Ini(string text) => File.WriteAllBytes(ini, System.Text.Encoding.UTF8.GetBytes(text));
            Ini("\ufeff# \u00fcber\r\nwidth = 1920\r\nromfs = \"Q:\\Old PC\\romfs\"\r\nlast = 1\r\n");
            Check(KartFiles.Works(kart, out _), "Mario Kart that is not set up yet: its own start asks"); Put(@"kart\game\exefs\main.npdm");
            Check(!KartFiles.Works(kart, out var fits) && fits.Count == 0 && library.Look(smash, kart).First(g => g.File == kart).FilesLost, "the path of another PC, and no folder fits: the game's card says it");
            Directory.CreateDirectory(Path.Combine(box, @"kart\romfs")); Check(!KartFiles.Works(kart, out fits) && fits.Count == 0, "an empty romfs folder does not fit");
            string beside = Files(@"kart\romfs"); Check(!KartFiles.Works(kart, out fits) && fits.SequenceEqual(new[] { beside }), "the folder beside it fits");
            byte[] was = File.ReadAllBytes(ini); Check(KartFiles.Set(kart, beside) && KartFiles.Works(kart, out _), "taken: it works");
            Check(File.ReadAllText(ini) == "# \u00fcber\r\nwidth = 1920\r\nromfs = " + beside + "\r\nlast = 1\r\n" && Directory.GetFiles(Path.GetDirectoryName(ini)!, "*.bak") is { Length: 1 } kept && File.ReadAllBytes(kept[0]).SequenceEqual(was), "only that value changed, the old file is kept");
            Ini("romfs = Q:\\x\n"); Files(@"kart\game\romfs"); Check(!KartFiles.Works(kart, out fits) && fits.Count == 2 && File.ReadAllText(ini) == "romfs = Q:\\x\n", "two fit: nothing is chosen for the player");
            Ini("width = 1\n"); Check(KartFiles.Works(kart, out _), "no line, and the files are in its folder: the game takes them"); Ini("romfs = ..\\romfs\n"); Check(KartFiles.Works(kart, out _), "a path from its own folder");
        }
        finally { try { Directory.Delete(box, true); } catch (IOException) { } }
        Console.WriteLine(_bad == 0 ? "ALL PASS" : _bad + " FAILED");
        return _bad;
    }
}
