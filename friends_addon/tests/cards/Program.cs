// Cards <built companion folder> [picture.png]: the invite's notification and the Friends window, the real ones, by reflection.
// Run it through apart.py: its windows are then on a desktop nobody sees. A press goes to the card's own click handler.
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Windows.Forms;
using OpenSmash.FriendsCore;

sealed class Told : IFriendsLink
{
    FriendsView _view = new();
    public FriendsView? Other;   // (set: every look at the view gives the other one of the two, as when a new one comes in just then)
    public FriendsView View { get { var v = _view; if (Other != null) (_view, Other) = (Other, _view); return v; } set => _view = value; }
    public bool Connected => true;
    public List<FriendsCommand> Sent = new();
    public void Send(FriendsCommand command) => Sent.Add(command);
}

static class P
{
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    sealed class Shell : ITalkShell
    {
        public void Said(string friend, ChatLine line) { } public void ChatChanged() { } public void CallChanged(string friend, CallState state) { }
        public Action<byte[]>? OpenSound(Action<byte[]> send) => null; public void CloseSound() { }
    }

    // Cards <companion> <folder> pictures: the chat window and the messages over the game, drawn with emojis, for a look
    static int Pictures(Assembly app, string folder, Action<bool, string> check)
    {
        const BindingFlags All = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
        var talk = new Talk(new Shell(), _ => null, _ => "Alex");
        void Got(string text) => talk.Got(new Presence.Word(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 1), "msg", Guid.NewGuid().ToString("N")[..16].ToUpperInvariant(), text));
        Got("rematch? 😂😂"); talk.Say("Alex", "you got lucky 🍀 first to 3, loser hosts").Wait(); Got("🐢💀🔥"); Got("I will take my time and write a long line so that it has to go onto the next one 👩‍🚒🏳️‍🌈 gg");
        var window = (Form)Activator.CreateInstance(app.GetType("OpenSmash.Launcher.ChatWindow", true)!, "Alex", talk, SystemIcons.Application, (Func<string, string>)(_ => "online"), (Action<string, string>)((_, _) => { }), (Action<string, string, string>)((_, _, _) => { }), (Func<bool?>)(() => null), null)!;
        var typing = window.GetType().GetField("_typing", All)!.GetValue(window)!; var add = typing.GetType().GetMethod("Add")!;
        window.GetType().GetField("_picker", All)!.SetValue(window, true); add.Invoke(typing, new object[] { "gg :fire" });
        void Save(string name) { window.Show(); Application.DoEvents(); using var bmp = new Bitmap(window.Width, window.Height); using (var g = Graphics.FromImage(bmp)) window.GetType().GetMethod("OnPaint", All)!.Invoke(window, new object[] { new PaintEventArgs(g, window.ClientRectangle) }); bmp.Save(Path.Combine(folder, name), ImageFormat.Png); }
        Save("chat.png");
        check((bool)typing.GetType().GetMethod("Take")!.Invoke(typing, new object[] { -1 })! && (string)typing.GetType().GetProperty("Text")!.GetValue(typing)! == "gg 🔥", "\":fire\" and Tab: 🔥");
        typing.GetType().GetMethod("Clear")!.Invoke(typing, null); add.Invoke(typing, new object[] { "a👩‍🚒" }); typing.GetType().GetMethod("Back")!.Invoke(typing, new object[] { false });
        check((string)typing.GetType().GetProperty("Text")!.GetValue(typing)! == "a", "Backspace takes a whole emoji");
        window.Close();
        ChatLookTests.Run(check);
        var over = (Form)Activator.CreateInstance(app.GetType("OpenSmash.Launcher.GameChat", true)!, (Func<List<string>>)(() => new List<string> { "Alex", "Bo" }), (Action<string, string>)((_, _) => { }), (Func<string, (string, string)>)(f => (f == "Alex" ? "kirby" : "link", Environment.GetEnvironmentVariable("LOOKS_ROOT") ?? "")), "", (Action<string>)(_ => { }))!;
        foreach (string state in new[] { "lines", "typing", "arrange", "stay-empty", "dots" }) over.GetType().GetMethod("Snap", All)!.Invoke(over, new object[] { Path.Combine(folder, "over_" + state + ".png"), state });
        over.Dispose();
        check(File.Exists(Path.Combine(folder, "over_lines.png")), "the messages over the game are drawn");
        var link = new Told { View = new FriendsView { ClipAsked = true, SteamAsked = true, State = FriendsState.Integrated, NetState = FriendsState.NetOk, Free = true, Online = true, Tray = true, Ports = true, Sound = true, GameChat = true, Version = "3.0.0", AutoUpdate = true, UpdateTo = "3.1.0", UpdateNotes = "Voice is clearer.", MyCode = "0FW00-28KKW", MyName = "Player", MyPicture = "mario", Friends = new()
        {
            new() { Name = "Alex", Picture = "mario", Code = "0FW00-28KKW", State = "ONLINE", Up = true, Unread = 2, Favorite = true, Detail = "0FW00-28KKW  ·  played 22 Dec 15:06  ·  3 days together" },
            new() { Name = "Bo", Picture = "link", Code = "0FW00-28KKX", State = "AWAY  ·  Zzz", Up = true, Away = true, Detail = "0FW00-28KKX" }, new() { Name = "Cy", Picture = "kirby", State = "", Detail = "no address yet" },
        } } };
        (link.View.Friends[0].Report, link.View.Friends[0].ReportOpens, link.View.Friends[0].ReportBad, link.View.Friends[0].Sends, link.View.Friends[0].AddSteam) = ("2 PROBLEMS", true, true, "yes", true);
        (link.View.Friends[1].Report, link.View.Friends[1].ReportOpens) = ("ALL GOOD", true); link.View.Friends[1].SteamAsk = "q1"; link.View.Friends[1].SteamName = "Bo B"; link.View.Friends[2].Report = "ASKED FOR REPORTS"; link.View.SteamHow = "AUTO-ADD is on: a Steam friend of yours who is also a friend of Alex is added by itself. Everybody else: ADD FRIEND.";
        link.View.Steam = new() { new() { Name = "Alex", SteamId = 1, Detail = "in your friends", State = "FRIEND", Up = true }, new() { Name = "Dora", SteamId = 2, Detail = "waits for their code: they paste yours, or send you theirs", State = "WAITING" }, new() { Name = "Emil", SteamId = 3, Detail = "not added yet" } }; link.View.Collect = true; link.View.Version = "3.1.0"; link.View.LastMatch = "Last match: rollback active  ·  input delay 2  ·  ping 31 ms";
        var page = (Form)Activator.CreateInstance(app.GetType("OpenSmash.Launcher.FriendsWindow", true)!, link, folder, SystemIcons.Application, (Action)(() => { }))!;
        using (var bmp = new Bitmap(page.ClientSize.Width, page.ClientSize.Height)) { using (var g = Graphics.FromImage(bmp)) for (int i = 0; i < 2; i++) page.GetType().GetMethod("OnPaint", All)!.Invoke(page, new object[] { new PaintEventArgs(g, page.ClientRectangle) }); bmp.Save(Path.Combine(folder, "page.png"), ImageFormat.Png); }
        TuneRow T(string key, string label, string shown, string why, bool graphics = false, string best = "") => new() { Key = key, Label = label, Now = "a", Shown = shown, Next = "b", Best = best.Length > 0 ? "c" : "a", BestShown = best, Why = why, Graphics = graphics };
        link.View.Pc = "NVIDIA GeForce RTX 4070 Laptop GPU  ·  8 GB  ·  2560 x 1440, 144 Hz  ·  16 threads";
        link.View.Tune = new() { T("rollback", "ROLLBACK", "ON", "1v1 matches answer your presses at once, private and public. Both players need it."), T("lobby", "SMASH'S ONLINE MENU", "PUBLIC LOBBY", "Private lobbies from FRIENDS are direct whatever this says."),
            T("region", "SERVER REGION", "AUTO (NEAREST)", "You meet the players of one region only."), T("delay", "DELAY WITH 3-4 PLAYERS", "AUTO", "These matches have no rollback. Rollback sets its own delay."),
            T("render_scale", "SHARPNESS", "NORMAL (1080P)", "The last game took 17.4 ms for a frame; 16.7 is on time.", true, "AS THE SCREEN"), T("latency", "FRAMES IN ADVANCE", "2", "Fewer: your presses show sooner. More: smoother on a slow PC.", true),
            T("pacing", "G-SYNC / FREESYNC SCREEN", "FOLLOWS THE SCREEN", "YES only if the screen has it and it is on.", true), T("window", "WINDOW", "BORDERLESS", "F11 changes it in the game too.", true) };
        var its = page.GetType().GetProperty("Page")!.GetValue(page)!; var click = its.GetType().GetMethod("Click")!; click.Invoke(its, new object[] { "fr:tab:4" });
        using (var bmp = new Bitmap(page.ClientSize.Width, page.ClientSize.Height)) { using (var g = Graphics.FromImage(bmp)) for (int i = 0; i < 2; i++) page.GetType().GetMethod("OnPaint", All)!.Invoke(page, new object[] { new PaintEventArgs(g, page.ClientRectangle) }); bmp.Save(Path.Combine(folder, "setup.png"), ImageFormat.Png); }
        void Look(string name) { using var bmp = new Bitmap(page.ClientSize.Width, page.ClientSize.Height); using (var g = Graphics.FromImage(bmp)) for (int i = 0; i < 2; i++) page.GetType().GetMethod("OnPaint", All)!.Invoke(page, new object[] { new PaintEventArgs(g, page.ClientRectangle) }); bmp.Save(Path.Combine(folder, name), ImageFormat.Png); }
        click.Invoke(its, new object[] { "fr:tab:3" }); Look("steam.png");
        click.Invoke(its, new object[] { "fr:tab:0" }); foreach (string more in new[] { "Dora", "Emil", "Fay" }) link.View.Friends.Add(new() { Name = more, Code = "0FW00-28KKZ", State = "OFFLINE OR UNREACHABLE", Detail = "0FW00-28KKZ" });
        Look("many.png"); string alex = "\u001f" + "Alex" + "\u001f" + "0FW00-28KKW";
        foreach (var id in new[] { "fr:report" + alex, "fr:reports:yes" + alex, "fr:reports:no" + alex, "fr:reportcopy" }) click.Invoke(its, new object[] { id });
        check(link.Sent.Select(c => c.Op + "/" + c.Name + "/" + c.Yes).SequenceEqual(new[] { "enter//False", "report/Alex/False", "reports/Alex/False", "reports/Alex/True", "reportcopy//False" }), "reports: a click shows a friend's, REPORTS turns one's own off and on, COPY REPORT copies it");
        link.Sent.RemoveRange(1, link.Sent.Count - 1); click.Invoke(its, new object[] { "fr:tab:4" }); link.Sent.RemoveAt(0);
        foreach (var id in new[] { "fr:tune:rollback:a", "fr:tunebest:net:delay=2>auto", "fr:tunebest:graphics:", "fr:tunescan" }) click.Invoke(its, new object[] { id });
        check(link.Sent.Select(c => c.Op + "/" + c.Name + "/" + c.Note).SequenceEqual(new[] { "enter//", "tune/rollback/a", "tunebest/net/delay=2>auto", "tunebest/graphics/", "tunescan//" }), "BEST SETUP is drawn, and its buttons say which setting they were drawn for");
        page.Dispose();
        // the microphone window: this PC's devices are only counted and named, none is opened
        var voiceType = app.GetType("OpenSmash.Launcher.Voice", true)!; var chosen = new List<string>(); bool heard = false;
        var sound = (Form)Activator.CreateInstance(app.GetType("OpenSmash.Launcher.VoiceForm", true)!, SystemIcons.Application, "gone", "", 1f, Delegate.CreateDelegate(typeof(Func<>).MakeGenericType(voiceType), typeof(P).GetMethod("NoVoice", All)!.MakeGenericMethod(voiceType)), (Action<string, string>)((m, o) => chosen.Add(m + "/" + o)), (Action<bool>)(on => heard = on), (Action)(() => { }), (Action<string>)(_ => { }))!;
        T Its<T>(string name) where T : Control => (T)sound.Controls.Find(name, true)[0];
        string Tuned() => voiceType.GetField("Tuned", All)!.GetValue(null)!.ToString()!;
        var mics = Its<ComboBox>("microphone");
        check(mics.SelectedIndex == mics.Items.Count - 1 && mics.Text.Contains("not plugged in") && Its<ComboBox>("speakers").SelectedIndex == 0 && mics.Items.Cast<object>().All(i => i.ToString()!.Length > 0), "microphone and speakers: this PC's are listed, a chosen one that is away stays chosen");
        mics.SelectedIndex = 0; Its<TrackBar>("mic-volume").Value = 150; Its<TrackBar>("sense").Value = 80; Its<TrackBar>("out-volume").Value = 60; Its<CheckBox>("hear").Checked = true; Its<CheckBox>("near").Checked = false;
        void Press(Keys k) { var a = new object[] { new Message(), k }; sound.GetType().GetMethod("ProcessCmdKey", All)!.Invoke(sound, a); }
        void Ask() => typeof(Button).GetMethod("OnClick", All)!.Invoke(Its<Button>("key"), new object[] { EventArgs.Empty });
        Ask(); Press(Keys.LWin); Press(Keys.V); string held = Tuned(), says2 = Its<Button>("key").Text; Ask(); Press(Keys.Escape);
        check(chosen.SequenceEqual(new[] { "/" }) && heard && held == "150,60,80,86,0,1" && says2.EndsWith("HOLD V") && Tuned() == "150,60,80,0,0,1", "volumes, sensitivity and a key to hold are taken at once; Escape takes the key away " + held + " " + Tuned());
        typeof(Control).GetMethod("CreateControl", All, new[] { typeof(bool) })!.Invoke(sound, new object[] { true }); using (var bmp = new Bitmap(sound.Width, sound.Height)) { using (var g = Graphics.FromImage(bmp)) g.Clear(sound.BackColor); sound.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size)); bmp.Save(Path.Combine(folder, "voice.png"), ImageFormat.Png); }
        sound.Dispose();
        var form = (Form)Activator.CreateInstance(app.GetType("OpenSmash.Launcher.PictureForm", true)!, All, null, new object[] { "mario", "Player", folder, 1f }, null)!;
        string tall = Path.Combine(folder, "tall.png");
        using (var bmp = new Bitmap(200, 400)) { using (var g = Graphics.FromImage(bmp)) { g.Clear(Color.Red); g.FillRectangle(Brushes.Lime, 0, 100, 200, 200); g.FillRectangle(Brushes.Blue, 0, 100, 100, 100); } bmp.Save(tall, ImageFormat.Png); }
        bool took = (bool)form.GetType().GetMethod("Take", All)!.Invoke(form, new object[] { tall })!, junk = (bool)form.GetType().GetMethod("Take", All)!.Invoke(form, new object[] { Path.Combine(folder, "missing.png") })!;
        var made = (byte[])form.GetType().GetMethod("Result", All)!.Invoke(form, null)!;
        int Pixel(int x, int y) => made[(y * 64 + x) * 2] | made[(y * 64 + x) * 2 + 1] << 8;
        check(took && !junk && made.Length == 8192 && Pixel(10, 10) == 0x001f && Pixel(50, 10) == 0x07e0 && Pixel(10, 50) == 0x07e0 && Pixel(32, 1) != 0xf800 && Pixel(5, 62) == 0x07e0, "a picture of one's own: the middle square, 64 x 64");
        form.CreateControl(); using (var bmp = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size)); bmp.Save(Path.Combine(folder, "form.png"), ImageFormat.Png); }
        form.Dispose(); File.Delete(tall);
        return 0;
    }

    static T NoVoice<T>() where T : class => null!;

    [STAThread]
    static int Main(string[] args)
    {
        int bad = 0;
        void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) bad++; }
        string app = Path.GetFullPath(args[0]);
        AssemblyLoadContext.Default.Resolving += (c, n) => File.Exists(Path.Combine(app, n.Name + ".dll")) ? c.LoadFromAssemblyPath(Path.Combine(app, n.Name + ".dll")) : null;
        var type = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(app, "OpenSmash.Friends.dll")).GetType("OpenSmash.Launcher.InviteCard", true)!;
        var before = GetForegroundWindow();
        if (args.Length > 2 && args[2] == "peer")
        {
            var match = typeof(Engine).GetMethod("Opponent", BindingFlags.NonPublic | BindingFlags.Static)!;
            var peerOne = new Friend { Name = "P1", Code = new string('0', 9) + "1" };
            var peerTwo = new Friend { Name = "P2", Code = new string('0', 9) + "2" };
            string Peer() => (string)match.Invoke(null, [new[] { peerOne, peerTwo }, System.Net.IPAddress.Any.ToString()])!;
            Check(Peer() == "", "Shared address hides opponent");
            peerTwo.By = "test";
            Check(Peer() == peerOne.Name, "Only one direct match");
            peerOne.Code = "";
            Check(Peer() == "", "No direct match");
            return bad;
        }
        if (args.Length > 2 && args[2] == "hud")
        {
            const BindingFlags All = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
            var log = new LobbyLog();
            string file = Path.Combine(args[1], Path.GetRandomFileName());
            try
            {
                File.WriteAllText(file, "[net] ping overlay: test pings P2 45\n");
                Check(log.Read(file, 1, true) && log.Ping == 45, "Read match ping");
                var cached = typeof(LobbyLog).GetField("Match", All)!;
                cached.SetValue(log, (1, "P2"));
                Check(log.Read(file, 1) && cached.GetValue(log) != null, "Keep opponent between log reads");
                File.AppendAllText(file, "[rb] results: done\n");
                Check(log.Read(file, 1, true) && log.Ping < 0, "Clear ping after results");
                Check(cached.GetValue(log) == null, "Refresh opponent with log");
            }
            finally { File.Delete(file); }
            var meter = new VoiceQueue();
            meter.Measure(new short[320]);
            Check(meter.Speaking == 0, "Silent samples");
            meter.Measure(Enumerable.Repeat((short)-900, 320).ToArray());
            Check(meter.Speaking == 900, "Speech level");
            Thread.Sleep(300);
            Check(meter.Speaking == 0, "Speech expires");
            var hud = type.Assembly.GetType("OpenSmash.Launcher.GameHud", true)!;
            string Link(int ping, int port) => (string)hud.GetMethod("Connection", All)!.Invoke(null, [ping, port])!;
            Check(Link(-1, 0) == "" && Link(45, 1) == "45 ms   Open Port" && Link(-1, 2) == "Port closed", "Connection labels");
            int pid = Environment.ProcessId;
            using var map = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(@"Local\osf_hud_" + pid, 64 + 64 * 56 + 36 * (16 + 768 * 240 * 4));
            using var view = map.CreateViewAccessor();
            view.Write(0, 0x3248534F);
            var rows = new List<(string, int, int)> { ("45 ms", 0, -1), ("P2", 900, -1) };
            using var display = (IDisposable)Activator.CreateInstance(hud, args[1], true, (Func<int>)(() => pid),
                (Func<string>)(() => "off"), (Action<string>)(_ => { }), (Func<bool>)(() => false),
                (Func<int, bool, List<(string, int, int)>>)((_, _) => rows), (Func<int>)(() => 0), (Func<string>)(() => ""))!;
            int Frame(int phase)
            {
                view.Write(20, phase);
                hud.GetMethod("Tick", All)!.Invoke(display, null);
                return view.ReadInt32(8);
            }
            Check(Frame(1) == 0 && Frame(2) == 3 && view.ReadSingle(64 + 112 + 16) == 30, "Fight only, two labels and level");
            rows.Clear();
            Check(Frame(2) == 0, "Clear empty frame");
            rows.Add(("P2", 120, -1));
            Check(Frame(2) == 2 && Frame(3) == 0, "Clear at match end");
            rows.Clear();
            rows.Add(("You", -1, -1));
            rows.Add(("P2", 900, -1));
            int Image(int index) => view.ReadInt32(64 + index * 56 + 44);
            Check(Frame(0) == 4 && Image(1) == 15 && Image(3) == 14, "Arena mute and speaking mic beside names");
            int speaker = Image(2);
            rows.RemoveAt(0);
            Check(Frame(0) == 2 && Image(0) == speaker && Image(1) == 14, "Stable speaker after unmute");
            rows[0] = ("P2", 0, -1);
            Check(Frame(0) == 0, "Silence is not mute");
            rows.Clear();
            Check(Frame(0) == 0, "Leave arena");
            return bad;
        }
        if (args.Length > 4 && args[2] == "quick") return QuickChecks.Live(type.Assembly, args[1], int.Parse(args[3]), int.Parse(args[4]));
        if (args.Length > 2 && args[2] == "quick") { QuickChecks.Run(type.Assembly, Check); return bad; }
        if (args.Length > 2 && args[2] == "native") { NativeChecks.Run(type.Assembly, args[1], Check); return bad; }
        if (args.Length > 2 && args[2] == "looks") return Looks.Draw(type.Assembly, args[1], args.Length > 3 && args[3] == "bugs");
        if (args.Length > 2) return Pictures(type.Assembly, args[1], Check);
        int joined = 0;
        Form Card(string who) { var f = (Form)Activator.CreateInstance(type, who, SystemIcons.Application, (Action)(() => joined++))!; f.FormClosed += (s, e) => f.Dispose(); f.Show(); Application.DoEvents(); return f; }
        void Press(Form f, string which)
        {
            var r = (RectangleF)type.GetField(which, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(f)!;
            type.GetMethod("OnMouseClick", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(f, new object[] { new MouseEventArgs(MouseButtons.Left, 1, (int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2), 0) });
            Application.DoEvents();
        }
        bool Apart(params Form[] all) => all.SelectMany((a, i) => all.Skip(i + 1).Select(b => (a, b))).All(x => !x.a.Bounds.IntersectsWith(x.b.Bounds));
        // These checks compare settled positions and immediate disposal. The live card animates both.
        Environment.SetEnvironmentVariable("OPENSMASH_FRIENDS_STILL", "1");
        Form a = Card("Alex"), b = Card("Bo"), c = Card("Cy");
        Check(Apart(a, b, c) && a.Bottom > b.Bottom && b.Bottom > c.Bottom, "three invites: three cards, one above the other");
        if (args.Length > 1) { using var bmp = new Bitmap(a.Width, a.Height); a.DrawToBitmap(bmp, new Rectangle(Point.Empty, a.Size)); bmp.Save(args[1], ImageFormat.Png); }
        Check(GetForegroundWindow() == before && Form.ActiveForm == null, "none of them takes the focus");
        Point lowest = a.Location, middle = b.Location;
        Press(a, "_no");
        Check(a.IsDisposed && joined == 0, "NOT NOW closes its card and joins nothing");
        var d = Card("Di");
        Check(Apart(b, c, d) && d.Location == lowest, "after the lowest was closed, the next card takes its place and covers no other");
        Press(b, "_yes");
        Check(b.IsDisposed && joined == 1 && !c.IsDisposed && !d.IsDisposed, "JOIN closes its card and joins once; the others stay");
        var e1 = Card("Ed"); var f1 = Card("Flo");
        Check(Apart(c, d, e1, f1) && e1.Location == middle, "a gap in the middle is filled, the one after goes on top");
        foreach (var x in new[] { c, d, e1, f1 }) x.Close();
        var gus = Card("Gus");
        Check(gus.Location == lowest, "with none left, the next is at the bottom again");
        bool Fits() => (bool)type.GetMethod("Fits")!.Invoke(null, null)!;
        int Places(int height, float s) => (int)type.GetMethod("Places", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object[] { height, s })!;
        var many = new List<Form> { gus }; while (Fits() && many.Count < 50) many.Add(Card("No. " + many.Count));
        var area = Screen.PrimaryScreen!.WorkingArea;
        Check(many.Count < 50 && Apart(many.ToArray()) && many.All(x => area.Contains(x.Bounds)), "as many as fit (" + many.Count + " here): all of them whole on the screen, and one more is not wanted");
        many[1].Close(); Check(Fits(), "one closed: there is room again"); foreach (var x in many) x.Close();
        Check(Places(1040, 1f) == 5 && Places(1040, 1.5f) == 3 && Places(1040, 1.75f) == 3 && Places(100, 1f) == 0
            && Places(187, 1f) == 0 && Places(188, 1f) == 1 && Places(376, 1f) == 2, "172 high and 16 clear: 5 at 100 %, 3 at 150 %, 3 at 175 %, including exact fits");

        // ---- the page: a press is for the one it was drawn for
        var link = new Told(); string root = Path.Combine(Path.GetTempPath(), "friends window " + Guid.NewGuid().ToString("N")[..6]); Directory.CreateDirectory(root);
        FriendRow Row(string name, string code, ulong steam = 0) => new() { Name = name, Code = code, SteamId = steam };
        FriendsView See(params FriendRow[] rows) => new() { GuideSeen = true, Friends = rows.ToList(), Steam = new() { Row("Same", "", 11), Row("Same", "", 22) }, ClipAsked = true, SteamAsked = true, State = FriendsState.Standalone, NetState = FriendsState.NetOk, Free = true };
        var wtype = type.Assembly.GetType("OpenSmash.Launcher.FriendsWindow", true)!;
        link.View = See(Row("Alex", "A-1"), Row("Bo", "B-2"), Row("Cy", "C-3"));
        var win = (Form)Activator.CreateInstance(wtype, link, root, SystemIcons.Application, (Action)(() => { }))!;
        var page = wtype.GetProperty("Page")!.GetValue(win)!;
        void Paint() { using var bmp = new Bitmap(win.ClientSize.Width, win.ClientSize.Height); using var g = Graphics.FromImage(bmp); wtype.GetMethod("OnPaint", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(win, new object[] { new PaintEventArgs(g, new Rectangle(Point.Empty, win.ClientSize)) }); }
        void New(params FriendRow[] rows) { link.View = See(rows); page.GetType().GetMethod("Changed")!.Invoke(page, new object[] { true }); }
        Point At(string what) { var hits = (System.Collections.IEnumerable)wtype.GetField("_hits", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(win)!; foreach (var o in hits) { var (id, r) = ((string, RectangleF))o; if (id == what || id.StartsWith(what + "\u001f") || id.StartsWith(what + ":")) return new Point((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2)); } throw new Exception("no " + what); }
        void Mouse(string which, Point p) => wtype.GetMethod(which, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(win, new object[] { new MouseEventArgs(MouseButtons.Left, 1, p.X, p.Y, 0) });
        void Down(string what) => Mouse("OnMouseDown", At(what));
        void Up(Point p) => Mouse("OnMouseUp", p);
        void Enter() => page.GetType().GetMethod("Key")!.Invoke(page, new object[] { new KeyEventArgs(Keys.Enter) });
        Paint(); var press = At("fr:invite"); Down("fr:invite"); Up(press);
        Check(link.Sent.Count == 1 && link.Sent[0] is { Op: "invite", Name: "Alex", Code: "A-1" }, "INVITE with nobody clicked yet: the first one, who is shown as chosen, with the address shown");
        foreach (var what in new[] { "invite", "join" })
        {
            link.Sent.Clear(); New(Row("Alex", "A-1"), Row("Bo", "B-2")); Paint(); press = At("fr:" + what); Down("fr:" + what); New(Row("Bo", "B-2"), Row("Alex", "A-1")); Paint(); Up(press);
            Check(link.Sent.All(x => x.Name == "Alex"), what + ": another friend came online between the press and the release: never that one");
            link.Sent.Clear(); Down("fr:" + what); New(Row("Bo", "B-2")); Paint(); Up(press); int none = link.Sent.Count;
            New(Row("Alex", "A-1"), Row("Bo", "B-2")); Paint(); Down("fr:row"); Up(At("fr:row")); Paint(); link.Sent.Clear(); Down("fr:" + what); New(Row("Alex", "A-9"), Row("Bo", "B-2")); Paint(); Up(press);
            Check(none == 0 && link.Sent.Count == 0, what + ": the friend was removed, or has another address, meanwhile: nothing is done");
        }
        New(Row("Alex", "A-1"), Row("Bo", "B-2")); Paint(); link.Sent.Clear(); New(Row("Bo", "B-2")); Enter(); int early = link.Sent.Count; Paint(); Enter();
        Check(early == 0 && link.Sent.Count == 1 && link.Sent[0].Name == "Bo", "ENTER joins the one the page shows as chosen, not one it has not shown yet");
        link.Sent.Clear(); New(Row("Alex", "A-1"), Row("Bo", "B-2")); Paint(); Down("fr:row"); Up(At("fr:row")); Paint(); New(Row("Alex", "A-9"), Row("Bo", "B-2")); Enter(); early = link.Sent.Count; Paint(); Enter();
        Check(early == 0 && link.Sent.Count == 1 && link.Sent[0].Code == "A-9", "nor to an address it has not shown yet; once it has, there");
        // more friends than fit: a row that is not on the screen is nobody to join
        FriendRow[] Ten(string code, int alex) { var l = Enumerable.Range(0, 9).Select(n => Row("F" + n, "F-" + n)).ToList(); l.Insert(alex, Row("Alex", code)); return l.ToArray(); }
        bool On(string what) { try { At(what); return true; } catch (Exception) { return false; } }
        void Wheel(int delta) => page.GetType().GetMethod("Wheel")!.Invoke(page, new object[] { delta });
        New(Ten("A-1", 0)); Paint(); Down("fr:row"); Up(At("fr:row")); Paint(); for (int i = 0; i < 3; i++) Wheel(-120);
        Paint(); New(Ten("A-9", 0)); Paint(); link.Sent.Clear(); Enter(); bool offers = On("fr:invite") || On("fr:join") || On("fr:remove"); for (int i = 0; i < 3; i++) Wheel(120); Paint(); Enter();
        Check(!offers && link.Sent.Count == 1 && link.Sent[0] is { Name: "Alex", Code: "A-9" }, "the chosen friend is scrolled out of sight: no button and no ENTER for him until he is seen again");
        New(Ten("A-9", 9)); Paint(); link.Sent.Clear(); Enter(); Check(On("fr:row\u001fAlex") && link.Sent.Count == 1 && link.Sent[0].Name == "Alex", "the list is sorted anew and he goes to its end: the page goes along");
        link.Sent.Clear(); New(Row("Alex", "")); Paint(); Enter(); Check(link.Sent.Count == 1 && link.Sent[0].Code == FriendsCommand.NoCode, "a friend shown without an address: that is said along");
        string thrown = ""; New(Row("Bo", "B-2")); Paint(); link.Other = See(Row("Bo", "B-2"), Row("Alex", "A-1")); New(Row("Alex", "A-1"), Row("Cy", "C-3"));
        try { for (int i = 0; i < 40; i++) { Paint(); if (i % 5 == 0) Enter(); } } catch (Exception e) { thrown = e.InnerException?.Message ?? e.Message; }
        link.Other = null; Check(thrown == "", "a new list that comes in while the page is drawn: it is drawn all the same " + thrown);
        link.Sent.Clear(); New(Row("Alex", "A-1"), Row("Bo", "B-2")); link.View.CanAgain = link.View.LastHost = true; Paint(); press = At("fr:again"); Down("fr:again"); link.View.Public = true; Paint(); Up(press); early = link.Sent.Count; Down("fr:again"); Up(press);
        Check(early == 0 && link.Sent.Count == 1 && link.Sent[0] is { Op: "again", Note: "public" }, "HOST AGAIN that became one for a public lobby under the mouse does nothing; it says which kind was shown");
        link.Sent.Clear(); New(Row("Alex", "A-1"), Row("Bo", "B-2")); Paint(); press = At("fr:row"); Down("fr:row"); New(Row("Cy", "C-3"), Row("Alex", "A-1"), Row("Bo", "B-2")); Paint(); Up(press); Paint(); Enter();
        Check(link.Sent.All(x => x.Name != "Cy"), "a row that moved under the mouse is not chosen");
        link.Sent.Clear(); Paint(); press = At("fr:vis"); Down("fr:vis"); link.View.Public = true; Paint(); Up(press); int flipped = link.Sent.Count; press = At("fr:host"); Down("fr:host"); Up(press);
        Check(flipped == 0 && link.Sent.Count == 1 && link.Sent[0] is { Op: "host", Note: "public" }, "MAKE PUBLIC that became MAKE PRIVATE under the mouse does nothing; HOST says which kind was shown");
        // Voice starts by itself: no JOIN button. MUTE belongs to the room and mute state drawn.
        New(Row("Alex", "A-1")); link.View.AutoVoice = true; link.View.VoiceRoom = "room-a"; Paint(); link.Sent.Clear();
        Check(On("fr:voiceauto:off") && !On("fr:groupjoin") && !On("fr:groupmute") && link.Sent.Count == 0, "voice starts by itself: no button to join, only the switch");
        link.View.GroupOn = true; link.View.VoiceRoom = "room-b"; Paint(); press = At("fr:groupmute"); Down("fr:groupmute"); Up(press);
        Check(link.Sent.Count == 1 && link.Sent[0] is { Op: "groupmute", Id: "room-b" }, "MUTE sends the drawn room identity");
        link.Sent.Clear(); Down("fr:groupmute"); link.View.VoiceRoom = "room-c"; Paint(); Up(press);
        Check(link.Sent.Count == 0, "changed room under a press does nothing");
        Down("fr:groupmute"); link.View.GroupMuted = true; Paint(); Up(press);
        Check(link.Sent.Count == 0, "changed mute state under a press does nothing");
        Down("fr:groupmute"); Up(At("fr:groupmute"));
        Check(link.Sent.Count == 1 && link.Sent[0] is { Op: "groupunmute", Id: "room-c" }, "UNMUTE keeps the drawn room identity");
        link.View.GroupOn = false; link.View.VoiceRoom = ""; Paint(); Check(!On("fr:groupmute"), "no voice running: no MUTE");
        link.View.Recent = new() { new() { Name = "New friend", Code = "N-1", Ask = "request-1", Detail = "wants to be your friend" } };
        page.GetType().GetMethod("Click")!.Invoke(page, new object[] { "fr:tab:1" }); Paint(); link.Sent.Clear();
        Check(On("fr:addrecent") && On("fr:decline"), "friend request exposes ACCEPT and DECLINE actions");
        Down("fr:decline"); Up(At("fr:decline"));
        Check(link.Sent.Count == 1 && link.Sent[0] is { Op: "refuse", Name: "New friend", Code: "N-1", Id: "request-1" }, "DECLINE refuses the displayed friend request");
        win.Dispose();
        NativeChecks.Run(type.Assembly, root, Check);
        Directory.Delete(root, true);
        Console.WriteLine(bad == 0 ? "ALL PASS" : bad + " FAILED");
        return bad == 0 ? 0 : 1;
    }
}
