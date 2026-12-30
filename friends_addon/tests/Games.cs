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
            Check(!GameIndex.Live && GameIndex.Title("End of Abyss v22954 [FitGirl]")=="End of Abyss" &&
                GameIndex.Title("HeyListen")=="The Legend of Zelda: Ocarina of Time","isolated scan and title cleanup");
            Check(CoverArt.ValidClip(620,"620/3746/"+new string('a',40)+"/1750108721/microtrailer.mp4") &&
                !CoverArt.ValidClip(620,"../other.mp4"),"video URL limited to the matched Steam game");
            {
                var config=Directory.CreateDirectory(Path.Combine(box,"fake steam")).FullName;
                var path=Path.Combine(config,"shortcuts.vdf");
                var game=new GameEntry {Id="test",Name="One",File=Put(@"shortcuts\One.exe"),Folder=box,Args=new(){"--flag","two words"}};
                string Merge(bool running,params GameEntry[] games)=>(string)typeof(SteamLibrary).GetMethods(System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static).Single(m=>m.Name=="Merge" && m.GetParameters().Length==3)
                    .Invoke(null,new object[]{config,games,(Func<bool>)(()=>running)})!;
                Check(Merge(false,new GameEntry {Id="missing",Name="Missing",FilesLost=true}).Contains("skipped") && !File.Exists(path),"Steam reports skipped items without claiming sync");
                Check(Merge(true,game).Contains("queued")&&!File.Exists(path),"Steam running queues shortcuts");
                var firstAccount = config;
                config = Directory.CreateDirectory(Path.Combine(box,"second steam")).FullName;
                var second = Path.Combine(config,"shortcuts.vdf");
                Merge(true,new GameEntry { Id="other",Name="Other account",File=game.File,Folder=box });
                Merge(false);
                Check(File.ReadAllText(second).Contains("Other account") && !File.Exists(path) &&
                    SteamLibrary.ReadQueue().Any(q=>q.AccountConfig==firstAccount),"only the second account replayed its pending shortcut");
                config = firstAccount;
                Merge(false);
                Check(File.ReadAllText(path).Contains("One") && !SteamLibrary.ReadQueue().Any(q=>q.AccountConfig==firstAccount),
                    "an empty catalog can replay the first account");
                Merge(false,game,new GameEntry {Id="alias",Name="Alias",File=game.File,Folder=box,Args=game.Args});
                Check(System.Text.RegularExpressions.Regex.Matches(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path)), "appid").Count == 1, "one shortcut for equivalent launches in a batch");
                var first=File.ReadAllBytes(path);
                Merge(false,game);
                Check(first.SequenceEqual(File.ReadAllBytes(path)) && System.Text.Encoding.UTF8.GetString(first).Contains("\"two words\""),"idempotent Steam shortcut preserves arguments");
                // A title refresh must preserve the rest of the player's Steam record byte for byte.
                var custom = System.Text.Encoding.UTF8.GetBytes("Custom Tags");
                var modified = (byte[])first.Clone();
                custom.CopyTo(modified, modified.AsSpan().IndexOf("Lumina Play"u8));
                File.WriteAllBytes(path, modified);
                var renamed = new GameEntry { Id=game.Id,Name="Renamed",File=game.File,Folder=box,Args=game.Args };
                Merge(true,renamed);
                Check(File.ReadAllBytes(path).SequenceEqual(modified),"Steam defers title changes while open");
                Merge(false,renamed);
                int titleAt = modified.AsSpan().IndexOf("One\0"u8);
                Check(File.ReadAllBytes(path).SequenceEqual(modified.Take(titleAt).Concat("Renamed"u8.ToArray()).Concat(modified.Skip(titleAt+3))),"Steam title refresh preserves custom metadata");
                File.WriteAllBytes(path,first);
                Merge(false,game,new GameEntry {Id="test2",Name="Two",File=Put(@"shortcuts\Two.exe"),Folder=box});
                Check(File.ReadAllBytes(path+".lumina.bak").SequenceEqual(first)&&File.ReadAllBytes(path).Take(first.Length-2).SequenceEqual(first.SkipLast(2)),"Steam append keeps original records and backup");
            }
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

            // Automatic online cover fetching: sanitization, allowlist, WebP->PNG thumb, validation, scoring, deadline, throttling, caching, backoff, custom/local preservation
            {
                Check(!new FriendsView().AutoCovers, "uninitialized FriendsView defaults AutoCovers to false until companion settings arrive");
                Check(CoverArt.SanitizeTitle(@"C:\Users\markj\Games\Mario Kart 8 (USA) [0100152000022000].nsp") == "Mario Kart 8", "cover title strips paths, brackets, and extensions");
                Check(CoverArt.SanitizeTitle("Mario Kart 8 0100152000022000.xci") == "Mario Kart 8", "unbracketed Switch title IDs are stripped for network queries");
                Check(CoverArt.SanitizeTitle("Star_Runner_DEADBEEF_v2") == "Star Runner", "underscore-separated hex IDs and version tokens are stripped");
                Check(CoverArt.SanitizeTitle(@"C:\Users\markj\Games\Mario Kart 8\") == "Mario Kart 8" && CoverArt.SanitizeTitle("0100152000022000") == "" && CoverArt.SanitizeTitle(@"C:\") == "", "trailing path separators and identifier-only names are handled safely");

                // Persistent library identity must NOT regress for unbracketed or ID-only filenames (R2-H2)
                var idOnly = GameLibrary.OfFile(@"C:\roms\0100152000022000.xci");
                var unbrackA = GameLibrary.OfFile(@"C:\roms\Mario Kart 8 0100152000022000.xci");
                var unbrackB = GameLibrary.OfFile(@"C:\roms\Mario Kart 8 0100152000033000.xci");
                Check(idOnly != null && idOnly.Id == "switch|0100152000022000" && unbrackA != null && unbrackB != null && unbrackA.Id != unbrackB.Id, "GameLibrary preserves persistent IDs for ID-only and unbracketed filenames");

                Check(CoverArt.ScoreCandidate("Completely Unknown Title", "Some Other Game", "2026 video game", 1) == 0, "unrelated Wikipedia results cannot qualify via description or rank alone");
                Check(CoverArt.ScoreCandidate("Mario Kart 8", "Mario Kart 7", "2011 video game", 1) == 0
                    && CoverArt.ScoreCandidate("Mario Kart 8", "Mario Kart", "Video game series", 1) == 0
                    && CoverArt.ScoreCandidate("Mario Kart", "Mario Kart 8", "2014 video game", 1) == 0
                    && CoverArt.ScoreCandidate("Super Mario Galaxy", "Super Mario Galaxy 2", "2010 video game", 1) == 0
                    && CoverArt.ScoreCandidate("Left 4 Dead", "Left 4 Dead 2", "2009 video game", 1) == 0
                    && CoverArt.ScoreCandidate("Final Fantasy XIII", "Final Fantasy XIV", "2010 video game", 1) == 0
                    && CoverArt.ScoreCandidate("Final Fantasy XIV", "Final Fantasy XV", "2016 video game", 1) == 0
                    && CoverArt.ScoreCandidate("Final Fantasy V", "Final Fantasy X", "2001 video game", 1) == 0
                    && CoverArt.ScoreCandidate("GTA V", "GTA IV", "2008 video game", 1) == 0
                    && CoverArt.ScoreCandidate("Mario", "Mario Tennis Fever", "2026 video game", 1) == 0, "conflicting Arabic/Roman sequels, unnumbered->numbered mismatches, and weak prefixes are rejected");
                Check(CoverArt.ScoreCandidate("GTA Vice City Stories", "Grand Theft Auto: Vice City Stories", "2006 video game", 1) >= 80 && CoverArt.ScoreCandidate("Mario Kart 8", "Mario Kart 8 Deluxe", "2017 video game", 1) >= 70, "matching game titles and editions score high");
                Check(CoverArt.IsAllowedUri(new Uri("https://en.wikipedia.org/w/api.php")) && CoverArt.IsAllowedUri(new Uri("https://upload.wikimedia.org/wikipedia/en/a/ab/x.jpg")) && CoverArt.IsAllowedUri(new Uri("https://thumb.wikimedia.org/wikipedia/en/thumb/1/1a/MarioTennisFever.webp/330px-MarioTennisFever.webp.png")), "allowlisted Wikimedia HTTPS hosts accepted");
                Check(!CoverArt.IsAllowedUri(new Uri("http://en.wikipedia.org/w/api.php")) && !CoverArt.IsAllowedUri(new Uri("https://evil.example/cover.png")) && !CoverArt.IsAllowedUri(new Uri("https://en.wikipedia.org:8443/w/api.php")), "HTTP downgrade, unknown hosts, and non-default ports refused");

                var webpUrls = CoverArt.BuildImageUrls("https://upload.wikimedia.org/wikipedia/en/1/1a/MarioTennisFever.webp?utm_source=en.wikipedia.org", "");
                Check(webpUrls.Count == 2 && webpUrls[0].AbsoluteUri == "https://thumb.wikimedia.org/wikipedia/en/thumb/1/1a/MarioTennisFever.webp/330px-MarioTennisFever.webp.png" && webpUrls[1].AbsoluteUri.EndsWith("/250px-MarioTennisFever.webp.png"), "Wikimedia WebP converts to portable PNG thumbnail URLs without tracking query");
                var svgUrls = CoverArt.BuildImageUrls("https://upload.wikimedia.org/wikipedia/commons/e/e1/Logo.svg", "");
                Check(svgUrls.Count == 0, "raw SVG URLs are skipped");

                static byte[] MakePng(int w, int h, bool complete = true, bool badStream = false, byte color = 2)
                {
                    using var ms = new MemoryStream();
                    void Be32(uint v) { ms.WriteByte((byte)(v >> 24)); ms.WriteByte((byte)(v >> 16)); ms.WriteByte((byte)(v >> 8)); ms.WriteByte((byte)v); }
                    ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
                    void Chunk(string key, byte[] bytes)
                    {
                        Be32((uint)bytes.Length);
                        uint crc = uint.MaxValue;
                        foreach (byte b in System.Text.Encoding.ASCII.GetBytes(key).Concat(bytes))
                        {
                            ms.WriteByte(b);
                            crc ^= b;
                            for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320u);
                        }
                        Be32(~crc);
                    }
                    Chunk("IHDR", new byte[] {0,0,(byte)(w >> 8),(byte)w,0,0,(byte)(h >> 8),(byte)h,8,color,0,0,0});
                    if (complete)
                    {
                        using var packed = new MemoryStream();
                        using (var z = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Fastest, true))
                        {
                            byte[] row = new byte[1 + (color == 3 ? 1 : 3) * w];
                            for (int i = 0; i < h && i < 4096; i++) z.Write(row);
                        }
                        var compressed = packed.ToArray();
                        if (badStream) compressed[0] = 0;
                        Chunk("IDAT", compressed);
                        Chunk("IEND", Array.Empty<byte>());
                    }
                    return ms.ToArray();
                }
                static byte[] MakeJpeg(int w, int h, bool complete = true)
                {
                    using var ms = new MemoryStream();
                    ms.Write(new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x0B, 8, (byte)(h >> 8), (byte)h, (byte)(w >> 8), (byte)w, 1, 1, 0x11, 0 });
                    if (complete) { ms.Write(new byte[] { 0xFF, 0xDA, 0x00, 0x08, 1, 1, 0, 0, 63, 0 }); ms.Write(new byte[48]); ms.Write(new byte[] { 0xFF, 0xD9 }); }
                    else ms.Write(new byte[48]);
                    return ms.ToArray();
                }
                var goodPng = MakePng(330, 330, true);
                var broken = goodPng.ToArray();
                broken[41] ^= 1;
                Check(!CoverArt.ValidateImage(broken, out _), "PNG with corrupt IDAT rejected");
                Check(!CoverArt.ValidateImage(MakePng(64,128,badStream:true), out _), "invalid zlib stream with valid chunk CRC rejected");
                Check(!CoverArt.ValidateImage(MakePng(64,128,color:3), out _), "indexed PNG without palette rejected");
                var goodJpg = MakeJpeg(250, 353, true);
                var cacheRoot = Path.Combine(box, "poster-cache");
                var autoPath = Directory.CreateDirectory(CoverArt.AutoDir(cacheRoot)).FullName;
                string heroUrl = "https://example.org/hero.jpg";
                string heroBase = Path.Combine(autoPath, CoverArt.HeroCacheKey(heroUrl));
                File.WriteAllBytes(heroBase + ".png", broken);
                File.WriteAllBytes(heroBase + ".jpg", goodJpg);
                Check(CoverArt.DirectArt(cacheRoot, "hero|demo", heroUrl, default).GetAwaiter().GetResult() == heroBase + ".jpg",
                    "corrupt hero skipped for valid alternate extension");
                string posterAlias = CoverArt.PosterKey("Demo");
                var badFile = Path.Combine(autoPath, CoverArt.TitleKey(posterAlias) + ".png");
                File.WriteAllBytes(badFile, broken);
                CoverArt.InvalidateCached(cacheRoot, "Demo", badFile);
                Check(CoverArt.RetryAfterUtc(cacheRoot, posterAlias) > DateTime.UtcNow, "broken poster backs off under its own key");
                Check(CoverArt.ValidateImage(goodPng, out var extP) && extP == ".png" && CoverArt.ValidateImage(goodJpg, out var extJ) && extJ == ".jpg", "complete PNG and JPEG structures accepted");
                Check(!CoverArt.ValidateImage(MakePng(330, 330, false), out _) && !CoverArt.ValidateImage(MakeJpeg(250, 353, false), out _), "truncated PNG and JPEG missing IDAT/IEND or SOS/EOI rejected");
                Check(!CoverArt.ValidateImage(System.Text.Encoding.UTF8.GetBytes("<html><body>404</body></html>" + new string(' ', 150)), out _) && !CoverArt.ValidateImage(MakePng(8, 8), out _) && !CoverArt.ValidateImage(MakePng(5000, 5000), out _), "HTML, tiny, and oversized images rejected");

                // Real TCP loopback test exercising LiveGetWithDeadlineAsync on a body stalled AFTER 200 OK headers (H3)
                {
                    using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                    listener.Start();
                    int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
                    using var stopSrv = new CancellationTokenSource();
                    var srv = Task.Run(async () =>
                    {
                        try
                        {
                            using var cli = await listener.AcceptTcpClientAsync(stopSrv.Token);
                            using var ns = cli.GetStream();
                            var reqBuf = new byte[1024];
                            _ = await ns.ReadAsync(reqBuf, stopSrv.Token);
                            var hdrs = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: image/png\r\nContent-Length: 4096\r\n\r\n");
                            await ns.WriteAsync(hdrs, stopSrv.Token);
                            await ns.FlushAsync(stopSrv.Token);
                            await Task.Delay(5000, stopSrv.Token);   // stall body after headers!
                        }
                        catch (Exception) { }
                    });
                    var swBody = System.Diagnostics.Stopwatch.StartNew();
                    bool timedOut = false;
                    try { CoverArt.LiveGetWithDeadlineAsync(new Uri($"http://127.0.0.1:{port}/stall.png"), CoverArt.MaxImageBytes, TimeSpan.FromMilliseconds(200), CancellationToken.None).GetAwaiter().GetResult(); }
                    catch (OperationCanceledException) { timedOut = true; }
                    swBody.Stop();
                    stopSrv.Cancel();
                    listener.Stop();
                    Check(timedOut && swBody.ElapsedMilliseconds < 2500, $"real HTTP response body stalled after 200 OK headers aborts at deadline ({swBody.ElapsedMilliseconds} ms)");
                }

                var prevTransport = CoverArt.TransportForTest;
                var prevSkip = CoverArt.SkipPacingForTest;
                CoverArt.SkipPacingForTest = true;
                CoverArt.ClearCooldownForTest();
                string artDir = Path.Combine(box, "artfriends");
                var seenUris = new List<Uri>();
                int overlapCalls = 0;
                var overlapStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var overlapRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                try
                {
                    CoverArt.TransportForTest = async (uri, ct) =>
                    {
                        lock (seenUris) seenUris.Add(uri);
                        string u = uri.AbsoluteUri;
                        if (u.Contains("Mario%20Tennis%20Fever"))
                            return new CoverArt.FetchReply(System.Net.HttpStatusCode.OK, System.Text.Encoding.UTF8.GetBytes("""{"query":{"pages":{"1":{"index":1,"title":"Mario Tennis Fever","description":"2026 video game","thumbnail":{"source":"https://upload.wikimedia.org/wikipedia/en/1/1a/MarioTennisFever.webp?utm_source=test"}}}}}"""));
                        if (u.EndsWith("/330px-MarioTennisFever.webp.png"))
                            return new CoverArt.FetchReply(System.Net.HttpStatusCode.OK, goodPng);
                        if (u.Contains("GTA%20Vice%20City%20Stories"))
                            return new CoverArt.FetchReply(System.Net.HttpStatusCode.OK, System.Text.Encoding.UTF8.GetBytes("""{"query":{"pages":{"1":{"index":1,"title":"Grand Theft Auto: Vice City Stories","description":"2006 video game","thumbnail":{"source":"https://upload.wikimedia.org/wikipedia/en/3/3e/GTA_Vice_City_Stories_PSP_boxart.jpg"}}}}}"""));
                        if (u.EndsWith("GTA_Vice_City_Stories_PSP_boxart.jpg"))
                            return new CoverArt.FetchReply(System.Net.HttpStatusCode.OK, goodJpg);
                        if (u.Contains("Mario%20Kart%208"))
                            return new CoverArt.FetchReply(System.Net.HttpStatusCode.OK, System.Text.Encoding.UTF8.GetBytes("""{"query":{"pages":{"1":{"index":1,"title":"Mario Kart 8","description":"2014 video game","thumbnail":{"source":"https://upload.wikimedia.org/wikipedia/en/b/b5/MarioKart8Boxart.jpg"}}}}}"""));
                        if (u.EndsWith("MarioKart8Boxart.jpg"))
                            return new CoverArt.FetchReply(System.Net.HttpStatusCode.OK, goodJpg);
                        if (u.Contains("EvilRedirectGame"))
                            return new CoverArt.FetchReply(System.Net.HttpStatusCode.Redirect, Array.Empty<byte>(), new Uri("https://evil.example/pwn.png"));
                        if (u.Contains("OfflineGame"))
                            throw new System.Net.Http.HttpRequestException("offline");
                        if (u.Contains("StalledGame"))
                        {
                            await Task.Delay(5000, ct);
                            return new CoverArt.FetchReply(System.Net.HttpStatusCode.OK, goodPng);
                        }
                        if (u.Contains("ThrottleTrigger"))
                            return new CoverArt.FetchReply(System.Net.HttpStatusCode.TooManyRequests, Array.Empty<byte>(), null, TimeSpan.FromSeconds(30));
                        if (u.Contains("OverlapBarrierGame"))
                        {
                            Interlocked.Increment(ref overlapCalls);
                            overlapStarted.TrySetResult();
                            await overlapRelease.Task;
                            return new CoverArt.FetchReply(System.Net.HttpStatusCode.OK, System.Text.Encoding.UTF8.GetBytes("""{"query":{"pages":{}}}"""));
                        }
                        return new CoverArt.FetchReply(System.Net.HttpStatusCode.OK, System.Text.Encoding.UTF8.GetBytes("""{"query":{"pages":{}}}"""));
                    };

                    string mtf = CoverArt.EnsureAsync(artDir, "Mario Tennis Fever").Result;
                    string gta = CoverArt.EnsureAsync(artDir, "GTA Vice City Stories").Result;
                    string mk8 = CoverArt.EnsureAsync(artDir, "Mario Kart 8 0100152000022000.xci").Result;
                    Check(mtf.EndsWith(".png") && File.Exists(mtf) && gta.EndsWith(".jpg") && File.Exists(gta) && mk8.EndsWith(".jpg") && File.Exists(mk8), "missing examples fetched, validated, and cached locally (including WebP->PNG)");
                    var queries = seenUris.Where(u => u.Host == "en.wikipedia.org").Select(u => Uri.UnescapeDataString(u.Query)).ToList();
                    Check(queries.All(q => !q.Contains(box, StringComparison.OrdinalIgnoreCase) && !q.Contains("0100152000022000", StringComparison.OrdinalIgnoreCase)), "decoded outgoing queries contain only sanitized titles, never paths or title IDs");

                    int beforeCached = seenUris.Count;
                    Check(CoverArt.EnsureAsync(artDir, "Mario Tennis Fever").Result == mtf && seenUris.Count == beforeCached, "cached cover is returned offline with zero network calls");

                    Check(CoverArt.EnsureAsync(artDir, "EvilRedirectGame").Result == "", "off-domain redirect is rejected cleanly");
                    Check(CoverArt.EnsureAsync(artDir, "OfflineGame").Result == "", "offline failure falls back cleanly without throwing");
                    int afterOffline = seenUris.Count;
                    Check(CoverArt.EnsureAsync(artDir, "OfflineGame").Result == "" && seenUris.Count == afterOffline && CoverArt.RetryAfterUtc(artDir, "OfflineGame") > DateTime.UtcNow, "offline error backoff prevents immediate retry spam");

                    // True overlapping concurrent in-flight deduplication via barrier (M6)
                    var ov1 = CoverArt.EnsureAsync(artDir, "OverlapBarrierGame");
                    overlapStarted.Task.Wait(2000);
                    var ov2 = CoverArt.EnsureAsync(artDir, "OverlapBarrierGame");
                    overlapRelease.TrySetResult();
                    Task.WaitAll(ov1, ov2);
                    Check(overlapCalls == 1, "overlapping concurrent calls share a single in-flight request");

                    // Real pacing enabled: HTTP 429 cooldown is respected and does not poison unrelated queued titles (M5)
                    CoverArt.SkipPacingForTest = false;
                    Check(CoverArt.EnsureAsync(artDir, "ThrottleTrigger").Result == "", "HTTP 429 handled cleanly with pacing enabled");
                    Check(CoverArt.EnsureAsync(artDir, "InnocentQueuedGame").Result == "", "queued title yields during global throttle");
                    CoverArt.ClearCooldownForTest();
                    CoverArt.SkipPacingForTest = true;
                    Check(CoverArt.RetryAfterUtc(artDir, "InnocentQueuedGame") <= DateTime.UtcNow, "globally throttled title was not written as a 30-min individual error");

                    // Corrupt locked/undeletable auto-cache file is still excluded by CachedPath (R2-M1)
                    using (var lockHold = new FileStream(gta, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        CoverArt.InvalidateCached(artDir, "GTA Vice City Stories", gta, backoff: false);
                        Check(File.Exists(gta) && CoverArt.CachedPath(artDir, "GTA Vice City Stories") == "", "locked undeletable corrupt auto-cache file is still excluded from positive cache");
                    }

                    // Corrupt auto-cache invalidation removes deletable bad file and records backoff
                    CoverArt.InvalidateCached(artDir, "Mario Tennis Fever", mtf, backoff: true);
                    Check(!File.Exists(mtf) && CoverArt.RetryAfterUtc(artDir, "Mario Tennis Fever") > DateTime.UtcNow, "InvalidateCached removes corrupt auto-cache file and records backoff");

                    // Missing custom-cover file: OwnCover matches CoverOf semantics (R2-M5)
                    string missingOwnId = Of("Moss Island")!.Id;
                    library.SetCover(missingOwnId, goodPng);
                    Check(library.OwnCover(missingOwnId), "OwnCover true when custom cover file exists");
                    foreach (var f in Directory.GetFiles(Path.Combine(mine, "covers"))) File.Delete(f);
                    Check(!library.OwnCover(missingOwnId), "OwnCover false when custom cover file was deleted on disk");

                    // Custom and local art preservation: GameLibrary must never override local or custom covers with covers\auto\
                    string fakeAutoDir = CoverArt.AutoDir(mine); Directory.CreateDirectory(fakeAutoDir);
                    File.WriteAllBytes(Path.Combine(fakeAutoDir, CoverArt.TitleKey("Star Runner") + ".png"), goodPng);
                    File.WriteAllBytes(Path.Combine(fakeAutoDir, CoverArt.TitleKey("The Legend of Tests: Second") + ".png"), goodPng);
                    var relook = new GameLibrary(mine).Look(smash, "");
                    var starAfter = relook.First(g => g.Name == "Star Runner");
                    var testsAfter = relook.First(g => g.Name == "The Legend of Tests: Second");
                    Check(starAfter.Cover.EndsWith("cover.png") && !starAfter.NeedsCover, "local game cover takes precedence over auto-cached cover");
                    Check(testsAfter.Cover.Contains(Path.Combine("covers", "auto")) && !testsAfter.NeedsCover, "missing game cover uses auto-cached cover offline");
                }
                finally
                {
                    CoverArt.TransportForTest = prevTransport;
                    CoverArt.SkipPacingForTest = prevSkip;
                    CoverArt.ClearCooldownForTest();
                }
            }

            // Custom feed catalog: SQLite schema, ETag/cursor preservation, conditional upsert, parsers, 304/429, SHA-256 & .backups
            {
                Check(FeedFetcher.NormalizeTitleKey("Fire Emblem: Fortune's Weave") == "fire-emblem-fortunes-weave"
                    && FeedFetcher.NormalizeTitleKey("Fire Emblem: Fortune\u2019s Weave (v1.0.4)") == "fire-emblem-fortunes-weave"
                    && FeedFetcher.NormalizeTitleKey("MKW Recomp v0.2.14") == "mkw-recomp"
                    && FeedFetcher.NormalizeTitleKey("Super Mario 3D World\u2122 + Bowser's Fury") == "super-mario-3d-world-bowsers-fury",
                    "FeedFetcher.NormalizeTitleKey strips punctuation, trademarks, and trailing versions");

                var gh = FeedFetcher.ParseGitHubReleases("""
                    [
                      {
                        "id": 9001,
                        "tag_name": "v0.6.5",
                        "name": "Super Smash Bros. Ultimate v0.6.5",
                        "html_url": "https://github.com/recomp/opensmash/releases/tag/v0.6.5",
                        "body": "Safe update\nSHA256: aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                        "published_at": "2026-12-25T10:00:00Z",
                        "updated_at": "2026-12-25T11:00:00Z",
                        "draft": false,
                        "assets": [
                          { "name": "opensmash-linux.tar.gz", "browser_download_url": "https://example.com/linux.tar.gz" },
                          { "name": "opensmash-win64.zip", "browser_download_url": "https://example.com/win64.zip" }
                        ]
                      },
                      { "id": 9002, "tag_name": "v0.6.6-draft", "draft": true, "assets": [] }
                    ]
                    """, "https://api.github.com/repos/recomp/opensmash/releases");
                Check(gh.Count == 1 && gh[0].SourcePostId == "9001" && gh[0].TitleKey == "super-smash-bros-ultimate"
                    && gh[0].Version == "v0.6.5" && gh[0].DownloadUrl == "https://example.com/win64.zip"
                    && gh[0].Sha256 == new string('a', 64),
                    "FeedFetcher.ParseGitHubReleases parses releases, skips drafts, picks win64 zip & sha256");

                var multi = FeedFetcher.ParseGitHubReleases("""
                    [{"id":7,"tag_name":"v1.2","assets":[
                      {"name":"x-Linux-Flatpak-X64.zip","browser_download_url":"https://example.org/linux.zip"},
                      {"name":"x-mac-intel-x64.zip","browser_download_url":"https://example.org/mac.zip"},
                      {"name":"internal-updater-win64.zip","browser_download_url":"https://example.org/tool.zip"},
                      {"name":"x-Windows-x64-ModDev.zip","browser_download_url":"https://example.org/dev.zip"},
                      {"name":"x-Windows.zip","browser_download_url":"https://example.org/game.zip"}]},
                     {"id":8,"tag_name":"v1.1","assets":[
                      {"name":"x-AppImage-X64.zip","browser_download_url":"https://example.org/linux.zip"}]}]
                    """, "https://api.github.com/repos/test/demo/releases");
                Check(multi[0].DownloadUrl == "https://example.org/game.zip" && multi[1].DownloadUrl == null,
                    "Windows game package beats other platforms and tools, unsupported releases stay manual");

                // Release deduplication & diag/builder-parts filtering
                var noisyGh = FeedFetcher.ParseGitHubReleases("""
                    [
                      { "id": 1, "tag_name": "v0.4.4-diag4", "name": "HeyListen v0.4.4-diag4", "draft": false, "assets": [] },
                      { "id": 2, "tag_name": "builder-parts", "name": "builder-parts", "draft": false, "assets": [] },
                      { "id": 3, "tag_name": "v0.1.27", "name": "v0.1.27", "published_at": "2026-12-25T12:00:00Z", "draft": false, "assets": [] },
                      { "id": 4, "tag_name": "v0.1.26", "name": "v0.1.26", "published_at": "2026-12-24T12:00:00Z", "draft": false, "assets": [] }
                    ]
                    """, "https://api.github.com/repos/Sacrappy/HeyListen/releases");
                Check(noisyGh.Count == 2 && noisyGh.All(r => r.TitleKey == "heylisten"),
                    "FeedFetcher filters out diag/builder-parts tags and groups bare version tags under repo key");
                using (var dedupDb = CatalogDb.OpenMemory())
                {
                    var ds = dedupDb.AddSource("HeyListen", "https://api.github.com/repos/Sacrappy/HeyListen/releases", "github_releases", true);
                    foreach (var item in noisyGh) dedupDb.UpsertGameRelease(ds.Id, item);
                    var shown = dedupDb.ListCatalog();
                    Check(shown.Count == 1 && shown[0].Version == "v0.1.27",
                        "CatalogDb.ListCatalog collapses multiple repo tags into ONE clean card showing latest version");
                }

                var rss = FeedFetcher.ParseRss("""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <rss version="2.0" xmlns:media="http://search.yahoo.com/mrss/">
                      <channel><title>Feed</title>
                        <item>
                          <guid>rss-fefw-104</guid>
                          <title>Fire Emblem: Fortune's Weave v1.0.4</title>
                          <link>https://recomp.example/fefw</link>
                          <pubDate>Fri, 25 Dec 2026 12:00:00 GMT</pubDate>
                          <description>SHA bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb</description>
                          <enclosure url="https://recomp.example/fefw.zip" type="application/zip" />
                          <media:thumbnail url="https://recomp.example/fefw.png" />
                        </item>
                      </channel>
                    </rss>
                    """, "https://recomp.example/feed.xml");
                Check(rss.Count == 1 && rss[0].SourcePostId == "rss-fefw-104" && rss[0].TitleKey == "fire-emblem-fortunes-weave"
                    && rss[0].Version == "v1.0.4" && rss[0].DownloadUrl == "https://recomp.example/fefw.zip"
                    && rss[0].CoverUrl == "https://recomp.example/fefw.png" && rss[0].Sha256 == new string('b', 64),
                    "FeedFetcher.ParseRss parses RSS 2.0 items, enclosures, media thumbnails, and sha256");

                var jf = FeedFetcher.ParseJsonFeed("""
                    {
                      "version": "https://jsonfeed.org/version/1.1",
                      "items": [
                        {
                          "id": "jf-mkw-0214",
                          "url": "https://ports.example/mkw",
                          "title": "MKW Recomp (v0.2.14)",
                          "date_published": "2026-12-25T09:00:00Z",
                          "date_modified": "2026-12-25T10:30:00Z",
                          "image": "https://ports.example/mkw.jpg",
                          "version": "v0.2.14",
                          "sha256": "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
                          "attachments": [{ "url": "https://ports.example/mkw.zip", "mime_type": "application/zip" }]
                        }
                      ]
                    }
                    """, "https://ports.example/feed.json");
                Check(jf.Count == 1 && jf[0].SourcePostId == "jf-mkw-0214" && jf[0].TitleKey == "mkw-recomp"
                    && jf[0].Version == "v0.2.14" && jf[0].DownloadUrl == "https://ports.example/mkw.zip"
                    && jf[0].CoverUrl == "https://ports.example/mkw.jpg" && jf[0].Sha256 == new string('c', 64),
                    "FeedFetcher.ParseJsonFeed parses JSON Feed v1.1 items, attachments, and sha256");

                var importDir = Path.Combine(box, "download-library");
                var imported = new GameLibrary(importDir);
                string appFile = Put(@"ready-game\bin\Orbit.exe");
                File.Copy(Environment.ProcessPath!, appFile, true);
                File.Copy(appFile, Put(@"ready-game\setup.exe"), true);
                File.Copy(appFile, Put(@"ready-game\bin\CrashReporter.exe"), true);
                string catalogArt = Put(@"metadata\orbit.png");
                var coverless = imported.ImportDownload(Path.Combine(box, "ready-game"), "Orbit");
                Check(coverless != null && coverless.CatalogCover.Length == 0, "coverless first import");
                var pc = imported.ImportDownload(Path.Combine(box, "ready-game"), "Orbit", catalogArt);
                Check(pc is { Name: "Orbit", Kind: "PC" } && pc.File == appFile && pc.Cover == catalogArt,
                    "Auto-add finds the game in a nested folder and uses catalog cover, skipping setup and crash helpers");
                imported.ImportDownload(Path.Combine(box, "ready-game"), "Orbit", catalogArt);
                Check(new GameLibrary(importDir).Look(smash).Count(g => g.File == appFile && g.Cover == catalogArt) == 1,
                    "Auto-added game survives restart with its cover and no duplicate");
                File.Copy(appFile, Put(@"installer-only\setup.exe"), true);
                Check(imported.ImportDownload(Path.Combine(box, "installer-only"), "Demo") == null, "Never register an installer as a game");
                File.Copy(appFile, Put(@"ambiguous\a.exe"), true);
                File.Copy(appFile, Put(@"ambiguous\b.exe"), true);
                Check(imported.ImportDownload(Path.Combine(box, "ambiguous"), "Demo") == null, "Ambiguous executables require a player choice");
                string baseGame = Put(@"ready-rom\First [0100000000000000][v0].nsp");
                Put(@"ready-rom\First [0100000000000800][v2].nsp");
                Put(@"ready-rom\DLC.nsp");
                string localArt = Put(@"ready-rom\cover.png");
                imported.SetEmulator("Switch", emulator);
                var addedRom = imported.ImportDownload(Path.Combine(box, "ready-rom"), "First Game", catalogArt);
                Check(addedRom?.File == baseGame && addedRom.Emulator == emulator && addedRom.Cover == localArt,
                    "Auto-add uses the base game, configured emulator and local art ahead of catalog art");
                using (var due = CatalogDb.OpenMemory())
                {
                    var fresh = due.AddSource("Fresh", "https://example.org/fresh", "json_feed");
                    due.RecordSyncOk(fresh.Id, null, null);
                    Check(CatalogSync.SyncAllAsync(due, onlyDue: true).GetAwaiter().GetResult().SourcesChecked == 0,
                        "Fresh feeds skip repeat background scan on restart");
                }

                var mirrors = ArchivePart.Group(new[] { "one.example", "two.example" }
                    .SelectMany(host => Enumerable.Range(1, 20).Reverse().Select(n => new Uri($"https://{host}/demo.part{n}.rar?ticket={n}"))));
                Check(mirrors.Count == 2 && mirrors.All(m => m.Length == 20 && m[9].Name == "demo.part10.rar" &&
                    m.Select(p => p.Link.Host).Distinct().Count() == 1), "Select All keeps 20 numbered volumes in order per mirror");
                ArchivePart.Validate(mirrors[0]);
                var mirrorHtml = string.Concat(Enumerable.Range(1, 20).Reverse().Select(n =>
                    $"<details><a href='https://datanodes.to/id{n}/Demo.part{n:00}.rar'>file</a>" +
                    $"<a href='https://fuckingfast.co/id{n}#Demo.part{n:00}.rar'>file</a>" +
                    $"<a href='https://filekeeper.net/id{n}/Demo.part{n:00}.rar'>file</a></details>"));
                var choices = ArchivePart.Group(FeedFetcher.ArchiveLinks(mirrorHtml, new Uri("https://catalog.example/")));
                Check(choices.Select(g => g[0].BrowserMirror).SequenceEqual(new[] { "DataNodes", "FuckingFast", "FileKeeper.net" }) &&
                    choices.All(g => g.Length == 20 && g[0].Name == "Demo.part01.rar" && g[19].Number == 20) &&
                    choices[1][0].Link.Fragment == "#Demo.part01.rar" &&
                    ArchivePart.Parse(new Uri("https://filekeeper.net.example/Demo.rar")).BrowserMirror == null,
                    "Three browser mirrors preserve filenames, separate parts and reject lookalike hosts");
                foreach (var choice in choices) ArchivePart.Validate(choice);
                bool gap = false, mix = false;
                try { ArchivePart.Validate(mirrors[0].Where(p => p.Number != 8).ToArray()); } catch (InvalidDataException) { gap = true; }
                try { ArchivePart.Validate(new[] { mirrors[0][0], mirrors[1][1] }); } catch (InvalidDataException) { mix = true; }
                Check(gap && mix, "Unpacking rejects missing volumes and mixed sources");
                var split = FeedFetcher.ArchiveLinks("""
                    <a href="demo.7z.002">2</a><a href="demo.7z.001">1</a><a href="next.zip.001">1</a>
                    """, new Uri("https://one.example/"));
                var fragment = ArchivePart.Parse(new Uri("https://mirror.example/ref#Title%20Demo.part20.rar"));
                Check(fragment.Number == 20 && fragment.Name == "Title Demo.part20.rar", "Mirror fragment filenames support multipart selection");
                var sets = ArchivePart.Group(split);
                Check(sets.Count == 2 && sets[0][0].Name == "demo.7z.001", "Numbered ZIP and 7z sets stay separate on the same host");
                using (var multiDb = CatalogDb.OpenMemory())
                {
                    foreach (var host in new[] { "one.example", "two.example" })
                    {
                        var srcRow = multiDb.AddSource(host, "https://" + host, "json_feed");
                        multiDb.UpsertGameRelease(srcRow.Id, new CatalogReleaseInput
                            { SourcePostId = "one", Title = "Same Title", TitleKey = "same-title", SourceUrl = srcRow.Url, RawJson = "{}" });
                    }
                    Check(multiDb.ListCatalog().Single().OtherSources.Count == 1, "One catalog card retains both source choices");
                }
                if (OperatingSystem.IsWindows() && File.Exists(Path.Combine(Environment.SystemDirectory, "archiveint.dll")))
                {
                    string archive = Path.Combine(box, "fixture.zip");
                    byte[] baseline = new byte[256000];
                    new Random(73).NextBytes(baseline);
                    using (var z = System.IO.Compression.ZipFile.Open(archive, System.IO.Compression.ZipArchiveMode.Create))
                    using (var stream = z.CreateEntry("folder/demo.bin").Open()) stream.Write(baseline);
                    byte[] bytes = File.ReadAllBytes(archive);
                    string[] volumes = Enumerable.Range(0, 20).Select(n =>
                    {
                        string file = archive + "." + (n+1).ToString("D3");
                        File.WriteAllBytes(file, bytes[(n*bytes.Length/20)..((n+1)*bytes.Length/20)]);
                        return file;
                    }).ToArray();
                    string ready = Path.Combine(box, "ready");
                    ArchiveReader.Unpack(volumes, ready, CancellationToken.None);
                    Check(File.ReadAllBytes(Path.Combine(ready, "folder", "demo.bin")).SequenceEqual(baseline), "20-part ZIP joins and unpacks byte-for-byte");
                    string rejected = Path.Combine(box, "must-not-exist");
                    bool incomplete = false, canceled = false, traversal = false;
                    try { ArchiveReader.Unpack(volumes[..^1], rejected, CancellationToken.None); }
                    catch (InvalidDataException) { incomplete = true; }
                    try { ArchiveReader.Unpack(volumes, rejected, new CancellationToken(true)); }
                    catch (OperationCanceledException) { canceled = true; }
                    string unsafeZip = Path.Combine(box, "escape.zip");
                    using (var z = System.IO.Compression.ZipFile.Open(unsafeZip, System.IO.Compression.ZipArchiveMode.Create))
                        z.CreateEntry("../escape-me");
                    try { ArchiveReader.Unpack(new[] { unsafeZip }, rejected, CancellationToken.None); }
                    catch (InvalidDataException) { traversal = true; }
                    Check(incomplete && canceled && traversal && !Directory.Exists(rejected) &&
                        !File.Exists(Path.Combine(box, "escape-me")) && !Directory.EnumerateDirectories(box, "must-not-exist.partial-*").Any(),
                        "Incomplete, canceled and traversal archives leave no unpacked folder");
                }

                var files = FeedFetcher.ArchiveLinks("""
                    <a href="/files/game.zip?ticket=abc&amp;expires=2">file</a>
                    <a href="/files/game.zip?ticket=abc&amp;expires=2">same</a>
                    <a href="http://example.org/bad.zip">HTTP</a><a href="https://localhost/x.rar">local</a>
                    <a href="https://example.org/landing">html</a><a href="https://example.org/game.part1.rar">part</a>
                    """, new Uri("https://example.org/item"));
                Check(files.Count == 2 && FeedFetcher.IsZipPackage(files[0].AbsoluteUri) &&
                    files[0].Query == "?ticket=abc&expires=2" && !FeedFetcher.IsZipPackage(files[1].AbsoluteUri),
                    "In-app picker accepts archive links with signed queries and rejects pages and insecure links");
                var direct = FeedFetcher.ParseJsonFeed("""
                    {"items":[{"id":1,"title":"Demo","download_url":"https://example.org/g.7z"}]}
                    """, "https://example.org/feed");
                Check(direct.Single().DownloadUrl == "https://example.org/g.7z", "Direct file field passes through to Downloads");
                var downloadTest = Path.Combine(box, "downloads-test");
                Directory.CreateDirectory(downloadTest);
                string tmpFile = Path.Combine(downloadTest, "test.tmp");
                File.WriteAllText(tmpFile, "<html>confirm</html>");
                bool refusedHtml = false;
                try { CatalogSync.SaveDownloadedFile(tmpFile, downloadTest, files[0].AbsoluteUri); }
                catch (InvalidDataException) { refusedHtml = true; }
                Check(refusedHtml && !File.Exists(Path.Combine(downloadTest, "game.zip")), "Download rejects HTML pretending to be a ZIP");
                File.Delete(tmpFile);
                using (var demo = System.IO.Compression.ZipFile.Open(tmpFile, System.IO.Compression.ZipArchiveMode.Create))
                    demo.CreateEntry("sample.txt");
                string savedFile = CatalogSync.SaveDownloadedFile(tmpFile, downloadTest, files[0].AbsoluteUri);
                Check(File.Exists(savedFile) && !File.Exists(Path.Combine(downloadTest, "sample.txt")), "Discovered archives save without extraction");
                File.Copy(savedFile, tmpFile);
                bool duplicateRefused = false;
                try { CatalogSync.SaveDownloadedFile(tmpFile, downloadTest, files[0].AbsoluteUri); }
                catch (IOException) { duplicateRefused = true; }
                Check(duplicateRefused, "In-app downloads never overwrite a previous file");

                var indexItems = FeedFetcher.ParseJsonFeed("""
                    [{"id":72,"title":"Sample","image":{},"thumbnail":"https://example.org/thumb.png"},null,{"id":false}]
                    """, "https://example.org/index.json");
                Check(indexItems.Count == 1 && indexItems[0].SourcePostId == "72" &&
                    indexItems[0].CoverUrl == "https://example.org/thumb.png", "Numeric index IDs and thumbnail fallback");
                var elAmigos = FeedFetcher.ParseElAmigosList(
                    "<div>05.12.2026</div><a href='/data/Test-Game.html'><b>Test Game</b> DOWNLOAD</a>", "https://www.elamigos.site/");
                Check(elAmigos.Count == 1 && elAmigos[0].SourcePostId == "Test-Game" && elAmigos[0].Title == "Test Game" &&
                    elAmigos[0].PublishedAt == "2026-12-05T12:00:00", "ElAmigos dated HTML list parser");
                var jsonIndex = FeedFetcher.ParseJsonFeed(
                    "[{\"id\":\"entry-1\",\"title\":\"Sized\",\"url\":\"https://example.org/post\",\"size\":\"2.1 GB\"}]",
                    "https://example.org/index.json");
                Check(jsonIndex.Count == 1 && jsonIndex[0].SourcePostId == "entry-1" && jsonIndex[0].SourceUrl == "https://example.org/post" &&
                    jsonIndex[0].Version == "2.1 GB", "String index IDs, url fallback, and size metadata");

                string feedFolder = Path.Combine(box, "feed-upgrade");
                using (var existing = new CatalogDb(Path.Combine(feedFolder, "catalog.sqlite3")))
                    existing.AddSource("Personal", "https://example.org/custom", "rss", false);
                using (var upgraded = CatalogDb.OpenInFolder(feedFolder))
                {
                    var sources = upgraded.ListSources();
                    Check(sources.Count(x => x.Kind == "json_feed" && x.Enabled) == 6 &&
                        CatalogExtras.Feeds().All(feed=>sources.Any(x=>x.Name==feed.Name && x.Enabled)) &&
                        new[]{"SteamRIP","Sakura Shop","NXbrew","DODI Repacks","Ziperto","Romslab Switch"}.All(name=>sources.Any(x=>x.Name==name && x.Enabled)) &&
                        sources.Any(x => x.Name == "Personal" && !x.Enabled), "Built-in metadata feeds preserve custom sources");
                    upgraded.DeleteSource(sources.Single(x => x.Name == "GameDrive").Id);
                    upgraded.ToggleSource(sources.Single(x => x.Name == "NSWVault").Id, false);
                }
                using (var reopened = CatalogDb.OpenInFolder(feedFolder))
                    Check(!reopened.ListSources().Any(x => x.Name == "GameDrive") &&
                        !reopened.ListSources().Single(x => x.Name == "NSWVault").Enabled, "Deleted and disabled feeds stay that way on reopen");

                using (var wp = CatalogDb.OpenMemory())
                {
                    var source = wp.AddSource("Posts", "https://example.org/wp-json/wp/v2/posts?categories=5&order=desc", "json_feed");
                    var originalTransport = FeedFetcher.TestTransport;
                    bool skip = FeedFetcher.SkipBackoffDelayForTest;
                    try
                    {
                        FeedFetcher.SkipBackoffDelayForTest = true;
                        var queries = new List<string>();
                        FeedFetcher.TestTransport = (uri, _, _) =>
                        {
                            queries.Add(uri.Query);
                            string page = uri.Query.Contains("orderby=modified")
                                ? """[{"id":1,"title":{"rendered":"Day &amp; Night"},"date_gmt":"2025-01-02T00:00:00","modified_gmt":"2025-01-09T00:00:00"}]"""
                                : uri.Query.Contains("page=2")
                                ? """[{"id":101,"title":"Next","date_gmt":"2025-01-03T00:00:00"}]"""
                                : System.Text.Json.JsonSerializer.Serialize(Enumerable.Range(1,100).Select(k =>
                                    new { id = k, title = "Sample " + k, date_gmt = "2025-01-02T00:00:00" }));
                            return Task.FromResult((System.Net.HttpStatusCode.OK, page, (string)null, (TimeSpan?)null));
                        };
                        var first = CatalogSync.SyncAllAsync(wp).GetAwaiter().GetResult();
                        Check(first.Errors.Count == 0 && wp.CountReleases() == 101 && queries.Count == 3 &&
                            queries.All(q => q.Contains("categories=5")) && wp.ListCatalog().Any(r => r.Title == "Day & Night" && r.DownloadUrl == null),
                            "WordPress pages, category filters, deduplication and modified sweep");
                        queries.Clear();
                        var again = CatalogSync.SyncAllAsync(wp).GetAwaiter().GetResult();
                        Check(again.ChangedCount == 0 && queries[0].Contains("after=2025-01-02T23%3A59%3A59Z") &&
                            !queries.Last().Contains("after="), "WordPress checkpoint resumes with boundary overlap");
                        FeedFetcher.TestTransport = (_, _, _) => throw new System.Net.Http.HttpRequestException("offline");
                        Check(CatalogSync.SyncAllAsync(wp).GetAwaiter().GetResult().Errors.Count == 1 &&
                            wp.GetSyncState(source.Id)?.Cursor == "2025-01-03T00:00:00Z" && wp.CountReleases() == 101,
                            "WordPress failures retain the committed checkpoint and cached posts");
                    }
                    finally { FeedFetcher.TestTransport = originalTransport; FeedFetcher.SkipBackoffDelayForTest = skip; }
                }

                using var db = new CatalogDb(Path.Combine(box, "catalogdb", "catalog.sqlite3"));
                var s1 = db.AddSource("GH", "https://api.github.com/repos/a/b/releases", "github_releases", true);
                db.RecordSyncOk(s1.Id, "\"etag-1\"", "cursor-1");
                db.RecordSyncError(s1.Id, "HTTP 429");
                var st = db.GetSyncState(s1.Id);
                Check(st != null && st.Etag == "\"etag-1\"" && st.Cursor == "cursor-1" && st.LastOkAt != null && st.LastError == "HTTP 429",
                    "CatalogDb.RecordSyncError preserves valid etag, cursor, and last_ok_at");

                Check(db.UpsertGameRelease(s1.Id, gh[0]) == 1 && db.UpsertGameRelease(s1.Id, gh[0]) == 0,
                    "CatalogDb.UpsertGameRelease skips conflict update when version & modified_at are unchanged");
                var ghV2 = new CatalogReleaseInput
                {
                    SourcePostId = gh[0].SourcePostId, SourceUrl = gh[0].SourceUrl, Title = gh[0].Title,
                    TitleKey = gh[0].TitleKey, Version = "v0.6.6", DownloadUrl = gh[0].DownloadUrl,
                    Sha256 = gh[0].Sha256, PublishedAt = gh[0].PublishedAt, ModifiedAt = gh[0].ModifiedAt, RawJson = gh[0].RawJson
                };
                Check(db.UpsertGameRelease(s1.Id, ghV2) == 1, "CatalogDb.UpsertGameRelease updates row when version changes");

                // SyncAllAsync with 304 Not Modified and 429 retry + CatalogUpdated gating
                var prevFeed = FeedFetcher.TestTransport;
                bool prevSkipBackoff = FeedFetcher.SkipBackoffDelayForTest;
                int catalogEvents = 0;
                Action<int> onUpd = n => { if (n > 0) catalogEvents += n; };
                CatalogSync.CatalogUpdated += onUpd;
                try
                {
                    FeedFetcher.SkipBackoffDelayForTest = true;
                    int calls = 0;
                    FeedFetcher.TestTransport = (uri, inm, ct) =>
                    {
                        calls++;
                        if (calls == 1) return Task.FromResult((System.Net.HttpStatusCode.TooManyRequests, "", (string?)null, (TimeSpan?)TimeSpan.FromSeconds(1)));
                        return Task.FromResult((System.Net.HttpStatusCode.NotModified, "", (string?)"\"etag-1\"", (TimeSpan?)null));
                    };
                    var sync304 = CatalogSync.SyncAllAsync(db).GetAwaiter().GetResult();
                    Check(calls == 2 && sync304.ChangedCount == 0 && sync304.Errors.Count == 0 && catalogEvents == 0,
                        "CatalogSync backs off on 429, handles 304 Not Modified without parsing body, and does not emit CatalogUpdated when changed_count == 0");
                }
                finally
                {
                    CatalogSync.CatalogUpdated -= onUpd;
                    FeedFetcher.TestTransport = prevFeed;
                    FeedFetcher.SkipBackoffDelayForTest = prevSkipBackoff;
                }

                db.DeleteSource(s1.Id);
                Check(db.CountReleases() == 0 && db.CountSyncStates() == 0, "CatalogDb PRAGMA foreign_keys cascades deletes across sync_state and game_release");

                // Update integrity: VerifySha256, BackupUserSaves -> .backups, ExtractZipSafe + zip-slip guard
                string updDir = Path.Combine(box, "updgame");
                string savesDir = Path.Combine(updDir, "saves");
                Directory.CreateDirectory(savesDir);
                File.WriteAllText(Path.Combine(savesDir, "slot1.sav"), "save-payload");
                string payloadFile = Path.Combine(box, "payload.bin");
                File.WriteAllBytes(payloadFile, System.Text.Encoding.UTF8.GetBytes("recomp-bytes"));
                string expectedHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("recomp-bytes"))).ToLowerInvariant();
                Check(CatalogSync.VerifySha256(payloadFile, expectedHash, out _) && !CatalogSync.VerifySha256(payloadFile, new string('0', 64), out _),
                    "CatalogSync.VerifySha256 enforces SHA-256 digest match");

                string? backup = CatalogSync.BackupUserSaves(updDir);
                Check(backup != null && backup.Contains(".backups") && File.ReadAllText(Path.Combine(backup, "saves", "slot1.sav")) == "save-payload",
                    "CatalogSync.BackupUserSaves backs up user saves into .backups before extraction");

                string goodZip = Path.Combine(box, "good.zip");
                using (var z = System.IO.Compression.ZipFile.Open(goodZip, System.IO.Compression.ZipArchiveMode.Create))
                {
                    var e = z.CreateEntry("bin/game.exe");
                    using var sw = new StreamWriter(e.Open());
                    sw.Write("new-exe");
                }
                CatalogSync.ExtractZipSafe(goodZip, updDir);
                Check(File.ReadAllText(Path.Combine(updDir, "bin", "game.exe")) == "new-exe",
                    "CatalogSync.ExtractZipSafe extracts valid archive into target folder");

                string evilZip = Path.Combine(box, "evil.zip");
                using (var z = System.IO.Compression.ZipFile.Open(evilZip, System.IO.Compression.ZipArchiveMode.Create))
                {
                    var e = z.CreateEntry("../escape.txt");
                    using var sw = new StreamWriter(e.Open());
                    sw.Write("bad");
                }
                bool blockedSlip = false;
                try { CatalogSync.ExtractZipSafe(evilZip, updDir); } catch (InvalidDataException) { blockedSlip = true; }
                Check(blockedSlip, "CatalogSync.ExtractZipSafe refuses zip-slip traversal entries");

                // Games-first title resolution hides raw recomp/release codenames
                Check(FeedFetcher.ResolveGameTitle(new CatalogReleaseRow { SourceKind = "github_releases", SourceName = "Mario Kart World", Title = "mkw-recomp" }) == "Mario Kart World"
                    && FeedFetcher.ResolveGameTitle(new CatalogReleaseRow { SourceKind = "github_releases", SourceName = "Ship of Harkinian", Title = "Dewey Delta 9.3.3" }) == "The Legend of Zelda: Ocarina of Time"
                    && FeedFetcher.ResolveGameTitle(new CatalogReleaseRow { SourceKind = "github_releases", SourceName = "Mario Tennis Fever", Title = "MTF Recomp v1.1.0" }) == "Mario Tennis Fever"
                    && FeedFetcher.ResolveGameTitle(new CatalogReleaseRow { SourceKind = "github_releases", SourceName = "HeyListen", Title = "HeyListen v0.4.4" }) == "The Legend of Zelda: Ocarina of Time"
                    && FeedFetcher.ResolveGameTitle(new CatalogReleaseRow { SourceKind = "github_releases", SourceName = "SpaghettiKart", Title = "Bolognese Alfa 1.0.0" }) == "Mario Kart 64"
                    && FeedFetcher.ResolveGameTitle(new CatalogReleaseRow { SourceKind = "github_releases", SourceName = "Starship", Title = "Starship - Barnard Alfa" }) == "Star Fox 64",
                    "FeedFetcher.ResolveGameTitle maps raw recomp/release codenames to actual game titles");

                // Default seeding expands past 8 cards, repairs broken 404 Kirby URL, and persists local cover paths
                using var seedDb = CatalogDb.OpenMemory();
                var legacyKar = seedDb.AddSource("Kirby Air Riders", "https://api.github.com/repos/gooner-team/kar-recomp/releases", "github_releases", true);
                seedDb.RecordSyncError(legacyKar.Id, "HTTP 404 Not Found");
                seedDb.SeedDefaultsIfEmpty();
                var seededSources = seedDb.ListSources();
                var repairedKar = seededSources.FirstOrDefault(s => s.Name == "Kirby Air Riders");
                var seededCatalog = seedDb.ListCatalog();
                Check(seededSources.Count >= 18 && seededCatalog.Count >= 18
                    && repairedKar != null && repairedKar.Url.Contains("Duck912/kar-ns2-recomp") && string.IsNullOrEmpty(repairedKar.LastError),
                    $"CatalogDb seeds multi-row catalog ({seededCatalog.Count} games) and repairs broken Kirby Air Riders 404 URL");
                if (seededCatalog.Count > 0)
                {
                    seedDb.UpdateCoverPath(seededCatalog[0].Id, @"C:\cache\cover.jpg");
                    Check(seedDb.ListCatalog().First(r => r.Id == seededCatalog[0].Id).CoverUrl == @"C:\cache\cover.jpg",
                        "CatalogDb persists local cover path in SQLite for instant offline loads");
                }

                // QA R1 fixes: safe URL validation, safe folder slug, two-phase ZIP rollback, unique backups, source edit reset, deleted-default persistence
                Check(FeedFetcher.IsSafeHttpsUrl("https://github.com/org/repo/releases")
                    && !FeedFetcher.IsSafeHttpsUrl("http://example.com/file.zip")
                    && !FeedFetcher.IsSafeHttpsUrl("file:///C:/Windows/System32/calc.exe")
                    && !FeedFetcher.IsSafeHttpsUrl(@"C:\Windows\System32\calc.exe"),
                    "FeedFetcher.IsSafeHttpsUrl accepts only absolute HTTPS URLs");
                Check(FeedFetcher.SafeFolderSlug("!!!", 42) == "game-42"
                    && FeedFetcher.SafeFolderSlug("CON", 7) == "game-7"
                    && FeedFetcher.SafeFolderSlug("日本語", 9) == "game-9"
                    && FeedFetcher.SafeFolderSlug("Mario Kart World", 1) == "mario-kart-world",
                    "FeedFetcher.SafeFolderSlug always yields a safe non-empty child directory name");

                // Two-phase ZIP extraction: valid entry followed by traversal leaves existing live file untouched
                string liveDir = Path.Combine(box, "livegame");
                Directory.CreateDirectory(Path.Combine(liveDir, "bin"));
                Directory.CreateDirectory(Path.Combine(liveDir, "saves"));
                File.WriteAllText(Path.Combine(liveDir, "bin", "game.exe"), "original-good-exe");
                File.WriteAllText(Path.Combine(liveDir, "saves", "slot1.sav"), "my-precious-save");
                string partialEvilZip = Path.Combine(box, "partial-evil.zip");
                using (var z = System.IO.Compression.ZipFile.Open(partialEvilZip, System.IO.Compression.ZipArchiveMode.Create))
                {
                    using (var sw = new StreamWriter(z.CreateEntry("bin/game.exe").Open())) sw.Write("corrupted-overwrite");
                    using (var sw = new StreamWriter(z.CreateEntry("../../escape.txt").Open())) sw.Write("evil");
                }
                bool partialBlocked = false;
                try { CatalogSync.ExtractZipSafe(partialEvilZip, liveDir); } catch (InvalidDataException) { partialBlocked = true; }
                Check(partialBlocked && File.ReadAllText(Path.Combine(liveDir, "bin", "game.exe")) == "original-good-exe",
                    "CatalogSync.ExtractZipSafe never partially overwrites live files when a later ZIP entry fails validation");

                // Back-to-back backups within same second never collide or overwrite each other
                string? bk1 = CatalogSync.BackupUserSaves(liveDir);
                string? bk2 = CatalogSync.BackupUserSaves(liveDir);
                Check(bk1 != null && bk2 != null && !string.Equals(bk1, bk2, StringComparison.OrdinalIgnoreCase)
                    && File.ReadAllText(Path.Combine(bk1, "saves", "slot1.sav")) == "my-precious-save"
                    && File.ReadAllText(Path.Combine(bk2, "saves", "slot1.sav")) == "my-precious-save",
                    "CatalogSync.BackupUserSaves creates unique non-overwriting backup directories");

                // UpdateSource clears stale releases & etag when URL changes; UpsertGameRelease updates on sha256/download_url change; deleted default stays deleted
                var delTarget = seedDb.ListSources().First();
                int countBeforeDel = seedDb.ListSources().Count;
                seedDb.DeleteSource(delTarget.Id);
                seedDb.SeedDefaultsIfEmpty();
                Check(seedDb.ListSources().Count == countBeforeDel - 1, "CatalogDb does not resurrect user-deleted default sources on restart");

                var editSrc = seedDb.ListSources().First();
                seedDb.RecordSyncOk(editSrc.Id, "\"etag-old\"", "cursor-old");
                seedDb.UpsertGameRelease(editSrc.Id, new CatalogReleaseInput
                {
                    SourcePostId = "p-upd",
                    SourceUrl = "https://github.com/a/b/releases/tag/v1",
                    Title = "Game X",
                    TitleKey = "game-x",
                    Version = "v1.0.0",
                    DownloadUrl = "https://github.com/a/b/releases/download/v1/old.zip",
                    Sha256 = new string('a', 64),
                    ModifiedAt = "2026-01-01T00:00:00Z",
                    RawJson = "{}"
                });
                int shaChanged = seedDb.UpsertGameRelease(editSrc.Id, new CatalogReleaseInput
                {
                    SourcePostId = "p-upd",
                    SourceUrl = "https://github.com/a/b/releases/tag/v1",
                    Title = "Game X",
                    TitleKey = "game-x",
                    Version = "v1.0.0",
                    DownloadUrl = "https://github.com/a/b/releases/download/v1/new.zip",
                    Sha256 = new string('b', 64),
                    ModifiedAt = "2026-01-01T00:00:00Z",
                    RawJson = "{}"
                });
                Check(shaChanged == 1, "CatalogDb.UpsertGameRelease updates when download_url or sha256 changes");
                seedDb.UpdateSource(editSrc.Id, editSrc.Name, "https://api.github.com/repos/other/repo/releases", "github_releases", true);
                var stAfterEdit = seedDb.GetSyncState(editSrc.Id);
                Check(stAfterEdit != null && stAfterEdit.Etag == null && stAfterEdit.Cursor == null && !seedDb.ListCatalog().Any(r => r.SourceId == editSrc.Id),
                    "CatalogDb.UpdateSource clears stale releases and sync_state when source URL changes");

                // QA R2 regression checks: trusted GitHub API slug, canonical protected saves & duplicate ZIP entries, stale mid-fetch commit guard
                Check(FeedFetcher.TrustedGitHubApiRepo("https://api.github.com/repos/Zelda64Recomp/Zelda64Recomp/releases") == "Zelda64Recomp/Zelda64Recomp"
                    && FeedFetcher.TrustedGitHubApiRepo("https://evil.example/github.com/repos/a/b/releases") == null
                    && FeedFetcher.TrustedGitHubApiRepo("https://api.github.com/repos/a/b/releases/latest") == null
                    && FeedFetcher.IsTrustedGitHubAssetUrl("https://github.com/a/b/releases/download/v1/x.zip")
                    && !FeedFetcher.IsTrustedGitHubAssetUrl("https://evil.example/a/b/x.zip"),
                    "FeedFetcher.TrustedGitHubApiRepo and IsTrustedGitHubAssetUrl strictly validate GitHub hosts and paths");

                string dotSaveZip = Path.Combine(box, "dotsave.zip");
                using (var z = System.IO.Compression.ZipFile.Open(dotSaveZip, System.IO.Compression.ZipArchiveMode.Create))
                {
                    using (var sw = new StreamWriter(z.CreateEntry("./saves/slot1.sav").Open())) sw.Write("clobbered");
                    using (var sw = new StreamWriter(z.CreateEntry("bin/ok.txt").Open())) sw.Write("ok");
                }
                CatalogSync.ExtractZipSafe(dotSaveZip, liveDir);
                Check(File.ReadAllText(Path.Combine(liveDir, "saves", "slot1.sav")) == "my-precious-save"
                    && File.ReadAllText(Path.Combine(liveDir, "bin", "ok.txt")) == "ok",
                    "CatalogSync.ExtractZipSafe protects canonical ./saves/ paths from archive overwrite");

                string dupZip = Path.Combine(box, "dup.zip");
                using (var z = System.IO.Compression.ZipFile.Open(dupZip, System.IO.Compression.ZipArchiveMode.Create))
                {
                    using (var sw = new StreamWriter(z.CreateEntry("bin/dup.txt").Open())) sw.Write("first");
                    using (var sw = new StreamWriter(z.CreateEntry("bin/./dup.txt").Open())) sw.Write("second");
                }
                bool dupBlocked = false;
                try { CatalogSync.ExtractZipSafe(dupZip, liveDir); } catch (InvalidDataException) { dupBlocked = true; }
                Check(dupBlocked && !File.Exists(Path.Combine(liveDir, "bin", "dup.txt")),
                    "CatalogSync.ExtractZipSafe rejects duplicate canonical archive destinations before publication");

                // Stale mid-fetch CommitFeedSync with old expectedUrl is discarded cleanly
                int staleCommitted = seedDb.CommitFeedSync(editSrc.Id, new[]
                {
                    new CatalogReleaseInput { SourcePostId = "stale-1", SourceUrl = "https://github.com/old/repo/releases/tag/v1", Title = "Stale", TitleKey = "stale", RawJson = "{}" }
                }, "\"etag-stale\"", "c-stale", expectedUrl: "https://api.github.com/repos/OLD/repo/releases", expectedKind: "github_releases");
                Check(staleCommitted == 0 && !seedDb.ListCatalog().Any(r => r.SourceId == editSrc.Id),
                    "CatalogDb.CommitFeedSync discards stale results when source URL changed mid-fetch");

                // QA R3 regression checks: strict JSON top-level slug ownership & atomic setup config rollback
                string ownEmpty = Path.Combine(box, "own-empty"); Directory.CreateDirectory(ownEmpty);
                string ownForeign = Path.Combine(box, "own-foreign"); Directory.CreateDirectory(ownForeign); File.WriteAllText(Path.Combine(ownForeign, "other.txt"), "x");
                string ownSpoof = Path.Combine(box, "own-spoof"); Directory.CreateDirectory(ownSpoof); File.WriteAllText(Path.Combine(ownSpoof, "osf-setup.json"), "{\"nested\":{\"slug\":\"my-game\"}}");
                string ownBroken = Path.Combine(box, "own-broken"); Directory.CreateDirectory(ownBroken); File.WriteAllText(Path.Combine(ownBroken, "osf-setup.json"), "{ not-json \"slug\": \"my-game\"");
                string ownValid = Path.Combine(box, "own-valid"); Directory.CreateDirectory(ownValid); File.WriteAllText(Path.Combine(ownValid, "osf-setup.json"), "{\"slug\":\"my-game\"}");
                Check(CatalogSync.IsDestinationOwnedOrEmpty(ownEmpty, "my-game")
                    && CatalogSync.IsDestinationOwnedOrEmpty(ownValid, "my-game")
                    && !CatalogSync.IsDestinationOwnedOrEmpty(ownForeign, "my-game")
                    && !CatalogSync.IsDestinationOwnedOrEmpty(ownSpoof, "my-game")
                    && !CatalogSync.IsDestinationOwnedOrEmpty(ownBroken, "my-game")
                    && !CatalogSync.IsDestinationOwnedOrEmpty(Path.GetPathRoot(box)!, "my-game"),
                    "CatalogSync.IsDestinationOwnedOrEmpty strictly validates top-level JSON slug and rejects drive roots, foreign folders, malformed JSON, and nested spoof slugs");

                // QA R4 regression check (M6): rollback removes newly created empty directories in reverse depth order so H4 ownership still passes
                string nestedZip = Path.Combine(box, "nested-rollback.zip");
                using (var z = System.IO.Compression.ZipFile.Open(nestedZip, System.IO.Compression.ZipArchiveMode.Create))
                {
                    using (var sw = new StreamWriter(z.CreateEntry("sub/nested/app.bin").Open())) sw.Write("payload");
                }
                using (var cts = new CancellationTokenSource())
                {
                    bool canceled = false;
                    try
                    {
                        CatalogSync.ExtractZipSafe(nestedZip, ownEmpty, cts.Token, "{\"slug\":\"my-game\"}",
                            rel => { if (rel.Equals("osf-setup.json", StringComparison.OrdinalIgnoreCase)) cts.Cancel(); });
                    }
                    catch (OperationCanceledException) { canceled = true; }
                    Check(canceled
                        && !File.Exists(Path.Combine(ownEmpty, "sub", "nested", "app.bin"))
                        && !Directory.Exists(Path.Combine(ownEmpty, "sub"))
                        && !Directory.EnumerateFileSystemEntries(ownEmpty).Any()
                        && CatalogSync.IsDestinationOwnedOrEmpty(ownEmpty, "my-game"),
                        "CatalogSync.ExtractZipSafe rolls back newly created nested directories on cancellation so empty destination stays owned/empty");
                }

                string newNonExistentDest = Path.Combine(box, "brand-new-dest");
                bool failedMidPublish = false;
                try
                {
                    CatalogSync.ExtractZipSafe(nestedZip, newNonExistentDest, CancellationToken.None, "{\"slug\":\"my-game\"}",
                        rel => { if (rel.Equals("osf-setup.json", StringComparison.OrdinalIgnoreCase)) throw new IOException("simulated config write failure"); });
                }
                catch (IOException) { failedMidPublish = true; }
                Check(failedMidPublish
                    && !Directory.Exists(newNonExistentDest)
                    && CatalogSync.IsDestinationOwnedOrEmpty(newNonExistentDest, "my-game"),
                    "CatalogSync.ExtractZipSafe removes newly created target and nested directories on mid-publication IO failure");

                // Ad-redirect / popunder host blocking & strict same-site navigation checks
                Check(FeedFetcher.IsBlockedAdHost("vault11.link-vault.org")
                    && FeedFetcher.IsBlockedAdHost("free.helloword123.uk")
                    && FeedFetcher.IsBlockedAdHost("link-vault.org")
                    && !FeedFetcher.IsBlockedAdHost("github.com")
                    && !FeedFetcher.IsArchiveLink("https://vault11.link-vault.org/file.zip")
                    && FeedFetcher.IsAllowedSameSiteNavigation(new Uri("https://github.com/a/b"), new Uri("https://www.github.com/a/b/releases"))
                    && !FeedFetcher.IsAllowedSameSiteNavigation(new Uri("https://github.com/a/b"), new Uri("https://free.helloword123.uk/offer")),
                    "FeedFetcher blocks ad-locker hosts (link-vault.org, helloword123.uk) and cross-site redirects");

                // Strict poster key versioning & GTA community leaderboard comparability + metadata refresh tests
                Check(CoverArt.PosterKey("End of Abyss").StartsWith("catalogposter2", StringComparison.Ordinal),
                    "CoverArt.PosterKey uses v2 namespace so stale pre-strict mismatched posters are never served");

                var gtaProjects = GtaCommunity.DefaultProjects();
                var gtaBench = GtaCommunity.DefaultBenchmarks();
                var bFox = gtaBench.Single(b => b.Id == "foxhound-20261128");
                var bVic = gtaBench.Single(b => b.Id == "victory-nvidia-20261130");
                var bXcl = gtaBench.Single(b => b.Id == "xcl-unmeasured");
                var bDrv = gtaBench.Single(b => b.Id == "foxhound-083-drives");
                Check(gtaProjects.Any(p => p.Id == "victory-nvidia" && p.PipelineBookSupport)
                    && gtaProjects.Any(p => p.Id == "foxhound" && p.PipelineBookSupport)
                    && gtaProjects.Any(p => p.Id == "anyxboxx")
                    && gtaProjects.Any(p => p.Id == "xcl" && p.License.Contains("GPL-2.0"))
                    && gtaProjects.All(p => FeedFetcher.IsSafeHttpsUrl(p.OfficialRepoUrl) && !FeedFetcher.IsBlockedAdHost(new Uri(p.OfficialRepoUrl).Host))
                    && GtaCommunity.AreDirectlyComparable(bFox, bVic)
                    && !GtaCommunity.AreDirectlyComparable(bFox, bXcl)
                    && !GtaCommunity.AreDirectlyComparable(bFox, bDrv),
                    "GtaCommunity registry verifies official maintainer URLs, VICTORY_PIPELINE_BOOK support, and strict leaderboard comparability");

                string gtaCacheDir = Path.Combine(box, "gta-cache");
                var origGtaTransport = GtaCommunity.TestTransport;
                try
                {
                    GtaCommunity.TestTransport = (uri, _) =>
                    {
                        if (uri.AbsolutePath.Contains("readmet3xt-lab/foxhound", StringComparison.OrdinalIgnoreCase))
                            return Task.FromResult((System.Net.HttpStatusCode.OK,
                                """[{"tag_name":"v0.8.4","published_at":"2026-12-27T10:00:00Z","html_url":"https://github.com/readmet3xt-lab/foxhound/releases/tag/v0.8.4"}]"""));
                        return Task.FromResult((System.Net.HttpStatusCode.NotFound, "[]"));
                    };
                    var refresh = GtaCommunity.RefreshMetadataAsync(gtaCacheDir, gtaProjects).GetAwaiter().GetResult();
                    var reloadedGta = GtaCommunity.LoadProjectsWithCache(gtaCacheDir);
                    var fhReloaded = reloadedGta.Single(p => p.Id == "foxhound");
                    Check(refresh.Updated == 1 && fhReloaded.LatestVersion == "v0.8.4" && fhReloaded.UpdatedDate == "2026-12-27"
                        && fhReloaded.ReleasesUrl == "https://github.com/readmet3xt-lab/foxhound/releases/tag/v0.8.4",
                        "GtaCommunity.RefreshMetadataAsync safely refreshes and caches official GitHub release metadata only");
                }
                finally { GtaCommunity.TestTransport = origGtaTransport; }
            }
        }
        finally { try { Directory.Delete(box, true); } catch (IOException) { } }
        Console.WriteLine(_bad == 0 ? "ALL PASS" : _bad + " FAILED");
        return _bad;
    }
}
