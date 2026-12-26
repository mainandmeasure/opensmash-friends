// Look <built companion folder> <pictures folder>: every screen of the FRIENDS page drawn into pictures, with made-up friends,
// and the checks of its marker. Run it through apart.py: no window is shown and no sound is played.
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.Loader;
using System.Windows.Forms;
using OpenSmash.FriendsCore;

sealed class Told : IFriendsLink
{
    public FriendsView View { get; set; } = new();
    public bool Connected => true;
    public List<FriendsCommand> Sent = new();
    public void Send(FriendsCommand command) => Sent.Add(command);
}

static class P
{
    const BindingFlags All = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
    [STAThread]
    static int Main(string[] args)
    {
        int bad = 0;
        void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) bad++; }
        string app = Path.GetFullPath(args[0]), to = Path.GetFullPath(args[1]);
        AssemblyLoadContext.Default.Resolving += (c, n) => File.Exists(Path.Combine(app, n.Name + ".dll")) ? c.LoadFromAssemblyPath(Path.Combine(app, n.Name + ".dll")) : null;
        var it = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(app, "OpenSmash.Friends.dll"));
        it.GetType("OpenSmash.Launcher.Taps", true)!.GetField("Quiet", All)!.SetValue(null, true);
        string Heard() => (string)it.GetType("OpenSmash.Launcher.Taps", true)!.GetField("Last", All)!.GetValue(null)!;
        FriendRow F(string name, int place, string game = "", string doing = "", int unread = 0, bool star = false, string state = "") => new() { Name = name, Code = "0FW00-28KK" + name[0], Place = place, Up = place < 3, Away = place == 2, Game = game, Doing = doing, Unread = unread, Favorite = star, State = state.Length > 0 ? state : place < 3 ? "ONLINE" : "OFFLINE", Since = place == 0 ? DateTime.UtcNow.AddMinutes(-41) : default, LastOnline = place == 3 ? "Last online 2 h ago" : "", Detail = "Played together 3 days" };
        var link = new Told { View = new FriendsView { GuideSeen = true, ClipAsked = true, SteamAsked = true, State = FriendsState.Integrated, NetState = FriendsState.NetOk, Free = true, Online = true, Sound = true, AutoVoice = true, Ports = true, Tray = true, MyName = "Player", Version = "0.0.0" } };
        link.View.Friends = new() { F("Alex", 0, "Mario Kart World", "In a race", 2, true), F("Bo", 1), F("Cy", 2), F("Dora", 0, "Super Smash Bros. Ultimate", "In a Battle Arena", state: "IN AN ARENA"), F("Emil", 3), F("Fay", 3) };
        link.View.Steam = new() { new() { Name = "Gus", SteamId = 3, Detail = "On your Steam list" }, new() { Name = "Hana", SteamId = 4, State = "WAITING", Detail = "waits" }, new() { Name = "Ivo", SteamId = 5, State = "FRIEND", Up = true } };
        var window = (Form)Activator.CreateInstance(it.GetType("OpenSmash.Launcher.FriendsWindow", true)!, link, to, SystemIcons.Application, (Action)(() => { }))!;
        window.ClientSize = new Size(1600, 900);
        var page = window.GetType().GetProperty("Page")!.GetValue(window)!;
        var paint = window.GetType().GetMethod("OnPaint", All)!;
        using var bmp = new Bitmap(1600, 900, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        double worst = 0, sum = 0; int n = 0;
        void Frames(int count) { for (int i = 0; i < count; i++) { var w = Stopwatch.StartNew(); paint.Invoke(window, new object[] { new PaintEventArgs(g, new Rectangle(0, 0, 1600, 900)) }); double ms = w.Elapsed.TotalMilliseconds; sum += ms; n++; if (n > 5) worst = Math.Max(worst, ms); Thread.Sleep((int)Math.Max(1, 16 - ms)); } }
        void Save(string name) => bmp.Save(Path.Combine(to, name + ".png"), ImageFormat.Png);
        void Look(string name) { Frames(70); Save(name); }
        void Key(Keys k) => page.GetType().GetMethod("Key")!.Invoke(page, new object[] { new KeyEventArgs(k) });
        void Click(string id) => page.GetType().GetMethod("Click")!.Invoke(page, new object[] { id });
        string[] Spots() => ((System.Collections.IEnumerable)page.GetType().GetField("_spots", All)!.GetValue(page)!).Cast<object>().Select(s => (string)s.GetType().GetProperty("Id")!.GetValue(s)!).ToArray();
        string Focus() => (string)page.GetType().GetField("_focus", All)!.GetValue(page)!;

        Frames(6); Save("home_in"); Look("home");
        Check(Focus().StartsWith("fr:tile\u001fAlex"), "the first friend is marked at the start " + Focus().Split('\u001f')[0]);
        foreach (var k in new[] { Keys.Right, Keys.Right, Keys.Right }) { Key(k); Frames(3); }
        Check(Focus().StartsWith("fr:tile\u001fDora") && Heard() == "move", "right three times: the fourth friend, brought in sight"); Look("home_slid");
        Key(Keys.Down); Frames(3); Check(Focus().StartsWith("fr:") && !Focus().StartsWith("fr:tile"), "down: a round button " + Focus());
        Key(Keys.Up); Frames(3); Check(Focus().StartsWith("fr:tile"), "up: a friend again");
        Key(Keys.Enter); Frames(8); Save("card_in"); Look("card"); Check(Focus().Contains('\u001f'), "ENTER opens their card; its first line is marked: " + Focus().Split('\u001f')[0] + ", " + Heard());
        Key(Keys.Escape); Frames(3); Check(Heard() == "back" && Focus().StartsWith("fr:tile\u001f"), "back: the friend is marked as before");
        foreach (var screen in new[] { "messages", "add", "menu", "options" }) { Click("fr:go:" + screen); Look(screen); Key(Keys.Escape); }
        foreach (int tab in new[] { 1, 3, 5 }) { Click("fr:tab:" + tab); Look("tab" + tab); }
        for (int i = 0; i < 12; i++) { Key(Keys.Down); Frames(3); } Look("tab5_down");
        Key(Keys.Escape); Frames(2); Key(Keys.Escape); Frames(2);
        for (int i = 1; i <= 3; i++) { Click("fr:guide:" + i); Look("guide" + i); } Click("fr:guide:0");
        // a friend who is in Mario Kart: one press goes there
        link.View.KartExe = Path.Combine(to, "mkw.exe"); var racer = link.View.Friends[1]; (string, int) idle = (racer.Doing, racer.Place); (racer.Doing, racer.Place) = ("In Mario Kart", 0);
        Frames(3); Click("fr:tile\u001f" + racer.Name + "\u001f" + racer.Code); Look("card_kart"); link.Sent.Clear();
        Check(Focus().StartsWith("fr:kart\u001f"), "a friend in Mario Kart: Hop In is marked " + Focus().Split('\u001f')[0]); Click(Focus());
        Check(link.Sent is [{ Op: "kartjoin" }] && link.Sent[0].Name == racer.Name, "Hop In: one press " + string.Join(" ", link.Sent.Select(s => s.Op)));
        Click("fr:kartnotes"); Check(link.Sent.Last().Op == "kartnotes", "the notices' switch is no start of the game");
        (racer.Doing, racer.Place) = idle; link.View.KartExe = ""; Frames(3);
        link.View.GuideSeen = false; Look("first"); Check(!Spots().Any(s => s.StartsWith("fr:guide:") && s != "fr:guide:0") && Spots().Contains("fr:guide:0"), "the first start: one page, one press to play: " + string.Join(" ", Spots()));
        link.View.GuideSeen = true; Frames(3);
        // a request that came is the first thing on Add Friend: one press answers it, one press asks somebody from Steam
        link.View.Recent.Insert(0, new FriendRow { Name = "June", Code = "J-1", Ask = "ask1", Detail = "wants to be your friend" });
        Click("fr:go:add"); Look("add_asked"); var adds = Spots(); Check(adds[0] == "fr:approve:ask1" && adds.Contains("fr:addsteam:3") && adds.Contains("fr:addsteam:4") && !adds.Contains("fr:addsteam:5"), "Add Friend: who asks first, then Steam friends who are not friends yet: " + string.Join(" ", adds));
        link.Sent.Clear(); Click("fr:approve:ask1"); Click("fr:addsteam:3");
        Check(link.Sent.Select(s => s.Op).SequenceEqual(new[] { "befriend", "save", "steamcard" }) && link.Sent[0].Id == "ask1" && link.Sent[2].SteamId == 3, "one press each: " + string.Join(" ", link.Sent.Select(s => s.Op)));
        link.View.Recent.RemoveAt(0); Key(Keys.Escape); Frames(2);
        // nobody is signed in to OpenSmash: nothing else can be reached
        var gate = window.GetType().GetField("Gate", All)!;
        Click("fr:go:menu"); gate.SetValue(window, (true, false, "")); Look("signin"); Check(Focus() == "fr:signin", "not signed in: only Sign In is there " + Focus());
        foreach (var k in new[] { Keys.Down, Keys.Right, Keys.X, Keys.Up }) { Key(k); Frames(2); } Check(Focus() == "fr:signin", "no key leads around it " + Focus());
        gate.SetValue(window, (true, true, "")); Look("signin_waits"); gate.SetValue(window, (true, false, "Cannot reach the accounts server")); Look("signin_trouble");
        gate.SetValue(window, (false, false, "")); Frames(5); Check(Focus() != "fr:signin", "signed in: the page as it was " + Focus()); Key(Keys.Escape); Frames(2);
        window.GetType().GetField("Name1", All)!.SetValue(window, "Marky"); Click("fr:go:menu"); Look("menu_account"); Check(Spots().Any(s => s.StartsWith("fr:signout")), "Settings: Sign Out, for another account"); Key(Keys.Escape); Frames(2);
        link.View.SteamApp = "ready"; Click("fr:go:menu"); Frames(3); Check(Spots().Contains("fr:fixsteam") && !Spots().Contains("fr:steamguide"), "Settings: Smash's place in Steam");
        link.View.SteamApp = "trouble It did not close. Nothing was changed."; Look("menu_steam"); link.Sent.Clear(); Click("fr:fixsteam"); Check(link.Sent is [{ Op: "fixsteam" }], "Fix Steam: one press");
        Click("fr:steamguide"); Look("steamguide"); Check(Focus() == "fr:steamfile", "how to do it by hand " + Focus()); Key(Keys.Escape); Frames(2); Check(Spots().Contains("fr:fixsteam"), "back: Settings"); Key(Keys.Escape); Frames(2);
        // the games: made-up ones
        string shots = Path.Combine(to, "made"); Directory.CreateDirectory(shots);
        var games = new List<GameEntry>();
        string[] names = { "Star Runner", "Cloud Kart", "Moss Island", "The Long Way to the Lighthouse", "Pocket Dragons", "Tennis Club", "Deep Blue", "Night Market", "Paper Planes", "Robo Garden", "Snow Day", "Tiny Trains" };
        for (int i = 0; i < names.Length; i++)
        {
            string cover = i % 3 == 2 ? "" : Path.Combine(shots, i + ".png");
            if (cover.Length > 0) { using var c = new Bitmap(300, i % 2 == 0 ? 300 : 450); using (var cg = Graphics.FromImage(c)) { using var b = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, 300, 460), Color.FromArgb(255, 40 + i * 17, 120, 230 - i * 14), Color.FromArgb(255, 250, 200 - i * 9, 60 + i * 9), 60f); cg.FillRectangle(b, 0, 0, 300, 450); cg.FillEllipse(Brushes.White, 90, 90, 120, 120); } c.Save(cover); }
            games.Add(new GameEntry { Id = "recomp|" + i, Name = names[i], Kind = i % 4 == 1 ? "Switch 2" : i % 4 == 2 ? "Switch" : "Recomp", Cover = cover, File = "x", Played = i < 3 ? DateTime.UtcNow.AddHours(-1 - i * 20) : default });
        }
        // a cover that is kept as an .ico (Smash's own): it fills its tile, and is no small icon on a white one
        string ico = Path.Combine(shots, "cover.ico");
        using (var c = new Bitmap(256, 256)) { using (var cg = Graphics.FromImage(c)) { cg.Clear(Color.FromArgb(200, 30, 60)); cg.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy; using var soft = new Pen(Color.FromArgb(130, 200, 30, 60)); cg.DrawRectangle(soft, 0, 0, 255, 255); } using var m = new MemoryStream(); c.Save(m, ImageFormat.Png); using var w = new BinaryWriter(File.Create(ico)); w.Write(new byte[] { 0, 0, 1, 0, 1, 0, 0, 0, 0, 0, 1, 0, 32, 0 }); w.Write((int)m.Length); w.Write(22); w.Write(m.ToArray()); }
        var load = page.GetType().GetMethod("Load", All)!;
        var (tile, small) = ((Bitmap?, bool))load.Invoke(null, new object[] { ico, 200 })!; Check(tile != null && !small && tile.GetPixel(2, 2).R == 200, "a cover in an .ico fills its tile");
        using (var c = new Bitmap(256, 256)) { using (var cg = Graphics.FromImage(c)) cg.FillEllipse(Brushes.Red, 20, 20, 200, 200); using var m = new MemoryStream(); c.Save(m, ImageFormat.Png); using var w = new BinaryWriter(File.Create(ico)); w.Write(new byte[] { 0, 0, 1, 0, 1, 0, 0, 0, 0, 0, 1, 0, 32, 0 }); w.Write((int)m.Length); w.Write(22); w.Write(m.ToArray()); }
        (_, small) = ((Bitmap?, bool))load.Invoke(null, new object[] { ico, 200 })!; Check(small, "a program's icon stays one");
        if (Environment.GetEnvironmentVariable("LOOK_COVER") is { Length: > 0 } real) (games[0].Id, games[0].Name, games[0].Cover) = ("smash", "Super Smash Bros. Ultimate", real);
        page.GetType().GetField("_looked", All)!.SetValue(page, DateTime.UtcNow); page.GetType().GetField("_games", All)!.SetValue(page, games);
        window.CreateControl(); _ = window.Handle;
        foreach (var (at, state, here, newer) in new[] { (0, "newer", "1.2.0", "v1.3.0"), (3, "latest", "0.9.1", ""), (4, "norepo", "", ""), (7, "noanswer", "2.0.0", "") }) (games[at].Checked, games[at].Version, games[at].Newer) = (state, here, newer);
        page.GetType().GetField("_kartMod", All)!.SetValue(page, new KartMod("x", "2.0.21.4", "2.0.21.5", "2.0.21.3", true, false));
        link.View.UpdateTo = "3.8.0"; Click("fr:go:menu"); Frames(2); Click("fr:go:updates"); Look("updates"); link.Sent.Clear(); Click("fr:update"); Check(link.Sent is [{ Op: "update", Note: "now" }], "Updates: one press installs");
        Key(Keys.Escape); Frames(2); Check(Spots().Contains("fr:go:updates"), "back: Settings"); Key(Keys.Escape); Frames(2); link.View.UpdateTo = "";
        Click("fr:go:games"); for (int i = 0; i < 20; i++) { Frames(3); Application.DoEvents(); } Look("games");
        Check(Focus().StartsWith("fr:game:last:"), "Games: the one played last is marked " + Focus());
        Key(Keys.X); Look("game_card"); Check(Focus().StartsWith("fr:game:play:"), "X: its card, Play first"); Key(Keys.Escape); Frames(2);
        games[0].FilesLost = true; Key(Keys.X); Look("game_files"); Check(Focus().StartsWith("fr:gamefiles:"), "its files are lost: the card asks for the folder"); Key(Keys.Escape); Frames(2); games[0].FilesLost = false;
        for (int i = 0; i < 2; i++) { Key(Keys.Down); Frames(3); } for (int i = 0; i < 10; i++) { Frames(3); Application.DoEvents(); } Look("games_down"); Check(Focus().StartsWith("fr:game:play:"), "down: the library " + Focus());
        // Selection outline clipping: selecting a partially clipped bottom tile must never draw cyan pixels across Y(830) into the footer, across scales
        static int CountCyanPixels(Bitmap image, int yStart)
        {
            int hits = 0;
            for (int py = Math.Clamp(yStart, 0, image.Height); py < image.Height; py++)
                for (int px = 0; px < image.Width; px++)
                {
                    var p = image.GetPixel(px, py);
                    if (p.R < 95 && p.G > 170 && p.B > 205) hits++;
                }
            return hits;
        }
        var stillField = page.GetType().GetField("StillForTest", All)!;
        stillField.SetValue(null, true);
        foreach (var (sw, sh, tag) in new[] { (1600, 900, "100"), (1280, 720, "80"), (1920, 1080, "120") })
        {
            window.ClientSize = new Size(sw, sh);
            page.GetType().GetField("_slide", All)!.SetValue(page, 0f);
            page.GetType().GetField("_focus", All)!.SetValue(page, "fr:game:play:recomp|0");
            page.GetType().GetField("_steer", All)!.SetValue(page, false);
            using var sbmp = new Bitmap(sw, sh, PixelFormat.Format32bppPArgb);
            using var sg = Graphics.FromImage(sbmp);
            for (int i = 0; i < 4; i++) { paint.Invoke(window, new object[] { new PaintEventArgs(sg, new Rectangle(0, 0, sw, sh)) }); Application.DoEvents(); }
            if (sw == 1600) sbmp.Save(Path.Combine(to, "games_clipped.png"), ImageFormat.Png);
            int footerTop = (int)Math.Ceiling(sh * 831f / 900f);
            int cyan = CountCyanPixels(sbmp, footerTop);
            Check(cyan == 0, $"games selection outline clipped above footer at {sw}x{sh} ({tag}%): cyan={cyan}");
        }
        stillField.SetValue(null, null);
        window.ClientSize = new Size(1600, 900);
        // Modal GameCard outline must remain unclipped & visible
        page.GetType().GetField("_focus", All)!.SetValue(page, "fr:game:last:recomp|0");
        Frames(4); Key(Keys.X); Frames(15);
        int cardCyan = 0;
        for (int py = 360; py < 560; py++) for (int px = 480; px < 1120; px++) { var p = bmp.GetPixel(px, py); if (p.R < 95 && p.G > 170 && p.B > 205) cardCyan++; }
        Check(cardCyan > 200, $"modal GameCard outline remains unclipped: cyan={cardCyan}");
        Key(Keys.Escape); Frames(3);
        // Frosted glass tint follows selected cover accent & respects reduced motion (no needless background rebuilds when Still)
        var airRebuilds = page.GetType().GetProperty("AirRebuilds", All)!;
        string redCover = Path.Combine(shots, "tint_red.png"), blueCover = Path.Combine(shots, "tint_blue.png");
        using (var rb = new Bitmap(200, 200)) { using (var rg = Graphics.FromImage(rb)) rg.Clear(Color.FromArgb(220, 30, 40)); rb.Save(redCover, ImageFormat.Png); }
        using (var bb = new Bitmap(200, 200)) { using (var bg = Graphics.FromImage(bb)) bg.Clear(Color.FromArgb(30, 80, 225)); bb.Save(blueCover, ImageFormat.Png); }
        games[0].Cover = redCover; games[1].Cover = blueCover;
        stillField.SetValue(null, true);
        page.GetType().GetField("_focus", All)!.SetValue(page, "fr:game:last:recomp|0");
        for (int i = 0; i < 12; i++) { Frames(1); Application.DoEvents(); Thread.Sleep(10); }
        var pxRed = bmp.GetPixel(1540, 200);
        int buildsBeforeIdle = (int)airRebuilds.GetValue(page)!;
        for (int i = 0; i < 8; i++) { Frames(1); Thread.Sleep(10); }
        int buildsAfterIdle = (int)airRebuilds.GetValue(page)!;
        page.GetType().GetField("_focus", All)!.SetValue(page, "fr:game:last:recomp|1");
        for (int i = 0; i < 12; i++) { Frames(1); Application.DoEvents(); Thread.Sleep(10); }
        var pxBlue = bmp.GetPixel(1540, 200);
        stillField.SetValue(null, null);
        Check(pxRed.R - pxRed.B > pxBlue.R - pxBlue.B + 4, $"frosted glass tint shifts with selected cover (red={pxRed.R},{pxRed.G},{pxRed.B} vs blue={pxBlue.R},{pxBlue.G},{pxBlue.B})");
        Check(buildsAfterIdle == buildsBeforeIdle, $"reduced motion stops idle backdrop rebuilds ({buildsBeforeIdle} -> {buildsAfterIdle})");
        // ReducedMotion checks both UIEffectsEnabled and SPI_GETCLIENTAREAANIMATION
        var redMotion = page.GetType().GetMethod("ReducedMotion", All)!;
        Check((bool)redMotion.Invoke(null, new object[] { true, false })! && (bool)redMotion.Invoke(null, new object[] { false, true })! && !(bool)redMotion.Invoke(null, new object[] { true, true })!, "ReducedMotion respects both UIEffectsEnabled and client-area animation flag");
        // Offscreen selected game after wheel scroll: pressing OK reveals it instead of launching invisibly
        stillField.SetValue(null, true);
        page.GetType().GetField("_focus", All)!.SetValue(page, "fr:game:last:recomp|0");
        page.GetType().GetField("_slide", All)!.SetValue(page, 600f);
        page.GetType().GetField("_steer", All)!.SetValue(page, false);
        Frames(2);
        string beforeStart = (string)page.GetType().GetField("_starting", All)!.GetValue(page)!;
        Click("fr:ok");
        bool steered = (bool)page.GetType().GetField("_steer", All)!.GetValue(page)!;
        string afterStart = (string)page.GetType().GetField("_starting", All)!.GetValue(page)!;
        stillField.SetValue(null, null);
        Check(steered && beforeStart == "" && afterStart == "", "offscreen selected item reveals instead of activating invisibly");
        // Transparent PNG cover (including small localized interior hole) keeps card backing (Opaque == false) while solid cover is Opaque == true
        string transCover = Path.Combine(shots, "trans.png"), holeCover = Path.Combine(shots, "hole.png");
        using (var tb = new Bitmap(200, 200, PixelFormat.Format32bppArgb)) { using (var tg = Graphics.FromImage(tb)) { tg.Clear(Color.Transparent); tg.FillEllipse(Brushes.Blue, 50, 50, 100, 100); } tb.Save(transCover, ImageFormat.Png); }
        using (var hb = new Bitmap(192, 192, PixelFormat.Format32bppArgb)) { using (var hg = Graphics.FromImage(hb)) { hg.Clear(Color.Red); hg.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy; hg.FillRectangle(Brushes.Transparent, 97, 97, 12, 12); } hb.Save(holeCover, ImageFormat.Png); }
        var loadCore = page.GetType().GetMethod("LoadCore", All)!;
        var resTrans = loadCore.Invoke(null, new object[] { transCover, 192, true, false })!;
        var resHole = loadCore.Invoke(null, new object[] { holeCover, 192, true, false })!;
        var resSolid = loadCore.Invoke(null, new object[] { redCover, 192, true, false })!;
        bool transOpaque = (bool)resTrans.GetType().GetField("Item3")!.GetValue(resTrans)!;
        bool holeOpaque = (bool)resHole.GetType().GetField("Item3")!.GetValue(resHole)!;
        bool solidOpaque = (bool)resSolid.GetType().GetField("Item3")!.GetValue(resSolid)!;
        Check(!transOpaque && !holeOpaque && solidOpaque, $"transparent and localized-hole covers retain backing (trans={transOpaque}, hole={holeOpaque}) while solid cover uses fast path (solid={solidOpaque})");
        // Offscreen friend-sheet context action reveals item instead of opening card invisibly (R2-M3)
        Key(Keys.Escape); Frames(2);
        var savedFriends = link.View.Friends.ToList();
        for (int i = 0; i < 8; i++) link.View.Friends.Add(F("Extra" + i, 3));
        Click("fr:go:messages"); stillField.SetValue(null, true); Frames(2);
        string firstMsg = Focus();
        page.GetType().GetField("_slide", All)!.SetValue(page, 600f);
        page.GetType().GetField("_steer", All)!.SetValue(page, false);
        Frames(2);
        Key(Keys.X);
        string sheetCard = (string)page.GetType().GetField("_card", All)!.GetValue(page)!;
        bool sheetSteered = (bool)page.GetType().GetField("_steer", All)!.GetValue(page)!;
        stillField.SetValue(null, null);
        link.View.Friends = savedFriends;
        Check(firstMsg.StartsWith("fr:chat") && sheetCard == "" && sheetSteered, "offscreen friend-sheet context action reveals item instead of opening invisible card");
        Key(Keys.Escape); Frames(2); Key(Keys.Up); Frames(2);
        link.View.Friends.Clear(); Look("empty"); Key(Keys.Up); Key(Keys.Up); Frames(2);
        Check(Focus() is "fr:go:add" or "fr:picture", "no friends: adding one is marked");
        Console.WriteLine($"a picture takes {sum / n:0.0} ms, at most {worst:0.0} ms");
        window.Dispose();
        int retainedCovers = ((System.Collections.ICollection)page.GetType().GetField("_covers", All)!.GetValue(page)!).Count;
        int retainedAccents = ((System.Collections.ICollection)page.GetType().GetField("_coverAccents", All)!.GetValue(page)!).Count;
        Check(retainedCovers == 0 && retainedAccents == 0, $"disposing FriendsWindow releases cached cover resources ({retainedCovers}, {retainedAccents})");
        return bad;
    }
}
