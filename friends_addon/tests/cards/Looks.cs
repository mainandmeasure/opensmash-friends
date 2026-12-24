// Cards <built companion> <folder> looks: every page and window in every state, at every scale and width, drawn to PNGs for a
// look. Made-up names only; no device is opened.
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Windows.Forms;
using OpenSmash.FriendsCore;

static class Looks
{
    const BindingFlags All = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
    static void Set(object o, string field, object? value) => o.GetType().GetField(field, All)!.SetValue(o, value);
    static object? Get(object o, string field) => o.GetType().GetField(field, All)!.GetValue(o);
    static object? Call(object o, string method, params object?[] args) => o.GetType().GetMethod(method, All)!.Invoke(o, args);

    static FriendsView View(int friends)
    {
        var v = new FriendsView { GuideSeen = true, Logs = true, OpenLobby = true, AutoVoice = true, Funny = 1, ClipAsked = true, SteamAsked = true, State = FriendsState.Integrated, NetState = FriendsState.NetOk, Free = true, Online = true, Tray = true, Ports = true, Sound = true, GameChat = true, Version = "3.1.0", AutoUpdate = true,
            MyCode = "0FW00-28KKW", MyName = "Player", MyPicture = "mario", LastMatch = "Last match: rollback active  ·  input delay 2  ·  ping 31 ms" };
        string[] names = { "Alex", "Maximiliano-Bartholomew III", "🔥🐢 Turbo Turtle 👩‍🚒", "Bo", "Cy", "Dora", "WWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWW", "Emil", "Fay", "Gus", "Hana", "Ivo" };
        string[] states = { "ONLINE", "HOSTING  ·  31 MS  ·  10% LOST", "AWAY  ·  Zzz", "IN A GAME", "CHECKING", "OFFLINE OR UNREACHABLE", "ONLINE", "UNKNOWN", "" };
        for (int i = 0; i < friends; i++)
        {
            string state = states[i % states.Length];
            var r = new FriendRow { Name = i < names.Length ? names[i] : "Friend " + i, Code = state == "" ? "" : "0FW00-28K" + i, State = state, Up = state is "ONLINE" or "IN A GAME" || state.StartsWith("HOSTING") || state.StartsWith("AWAY"), Away = state.StartsWith("AWAY"),
                Picture = i % 3 == 0 ? "mario" : "", Detail = state == "" ? "no address yet" : "0FW00-28KKW  ·  played 22 Dec 15:06  ·  3 days together  ·  \"the one with the loud pad\"", Favorite = i == 0, Unread = i < 2 ? 12 : 0 };
            // (the list's parts, as the companion sorts them. LOOKS_ART: a folder with <number>.jpg, for a look with real pictures)
            string[] arts = Environment.GetEnvironmentVariable("LOOKS_ART") is { Length: > 0 } dir ? Directory.GetFiles(dir, "*.jpg") : Array.Empty<string>();
            if (state.StartsWith("HOSTING")) (r.Place, r.Game, r.Doing) = (0, "Super Smash Bros. Ultimate", "Hosting a lobby  ·  31 ms");
            else if (state == "IN A GAME") (r.Place, r.Game, r.Doing) = (0, "Super Smash Bros. Ultimate", "In a match");
            else if (state.StartsWith("AWAY")) (r.Place, r.Doing) = (2, "Away  ·  Zzz");
            else if (i % 9 == 0) (r.Place, r.Game, r.Since, r.Art) = (0, "Some Other Game With Quite A Long Name", DateTime.UtcNow.AddMinutes(-83), arts.ElementAtOrDefault(i / 9 % 3) ?? "");
            else if (state == "ONLINE") (r.Place, r.Doing) = (1, i > 6 ? "Online on Steam" : "Online");
            else r.LastOnline = state == "" ? "No address yet" : "Last online 8 h ago";
            if (i == 0) (r.Report, r.ReportOpens, r.ReportBad, r.Sends) = ("2 PROBLEMS", true, true, "yes");
            if (i == 1) { r.SteamAsk = "q1"; r.SteamName = "Max"; r.Report = "ALL GOOD"; r.ReportOpens = true; }
            if (i == 2) { r.Report = "ASKED FOR REPORTS"; r.AddSteam = true; }
            v.Friends.Add(r);
        }
        v.Friends = v.Friends.OrderBy(f => f.Place).ToList(); v.MyGame = "Super Smash Bros. Ultimate"; v.MyPlace = 0;
        return v;
    }

    // the panel over the game, every page of it
    public class Fake : DispatchProxy
    {
        public FriendsView V = new();
        protected override object? Invoke(MethodInfo? m, object?[]? args) => m!.Name switch
        {
            "get_View" => V, "get_Muted" => (bool?)false, "get_Level" => .6f, "get_Devices" => ("", ""), "get_Root" => "", "CopiedCard" => ("", "", 0UL),
            "Lines" => new List<(string, string)> { ("Alex", "one more? 😂"), ("", "you got lucky") }, "Mute" => (bool?)true, _ => null,
        };
    }
    static void Panel(Assembly app, string folder)
    {
        var host = DispatchProxy.Create(app.GetType("OpenSmash.Launcher.IGameMenuHost", true)!, typeof(Fake));
        var v = ((Fake)host).V = View(12);
        v.Recent = new() { new() { Name = "Turbo", Code = "A-1", Detail = "wants to be your friend  ·  22 Dec 15:06", Ask = "q" }, new() { Name = "Someone", Code = "A-2", Detail = "played online  ·  22 Dec 15:06" } };
        v.Steam = new() { new() { Name = "Alex", SteamId = 1, Detail = "in your friends", State = "FRIEND" }, new() { Name = "Dora", SteamId = 2, Detail = "not added yet" } };
        v.Tune = new() { new() { Key = "rollback", Label = "ROLLBACK", Now = "a", Best = "a", Shown = "ON", Next = "b", Why = "1v1 matches answer your presses at once. Both players need it." }, new() { Key = "scale", Label = "SHARPNESS", Now = "a", Best = "b", BestShown = "AS THE SCREEN", Shown = "NORMAL (1080P)", Next = "b", Why = "The last game was on time.", Graphics = true } };
        (v.AutoVoice, v.GroupOn, v.GroupNames, v.Message) = (true, true, "Alex, Bo", "Alex's PC received it.");
        using var menu = (Form)Activator.CreateInstance(app.GetType("OpenSmash.Launcher.GameMenu", true)!, All, null, new object[] { host }, null)!;
        foreach (var (name, row) in new[] { ("friends", "Bo"), ("lobby", ""), ("voice", "out"), ("more", "logs"), ("friend:Alex", ""), ("quick:Alex", ""), ("type:Alex", ""), ("recent", ""), ("player:Turbo", ""), ("steam", ""), ("setup", ""), ("help", "") })
            Call(menu, "Snap", Path.Combine(folder, "panel-" + name.Replace(':', '-') + ".png"), name, row, null);
        Call(menu, "Snap", Path.Combine(folder, "panel-ask.png"), "friends", "", new FriendsAsk { Text = "Close your game and join Alex's lobby?" });
        (v.InviteId, v.InviteFrom) = ("i", "Alex"); Call(menu, "Snap", Path.Combine(folder, "panel-invited.png"), "friends", "", null);
    }

    public static int Draw(Assembly app, string folder, bool bugsOnly = false)
    {
        Type T(string name) => app.GetType("OpenSmash.Launcher." + name, true)!;
        foreach (float s in new[] { 1f, 1.5f, 2f, 3.5f })
        {
            using var bug = (Form)Activator.CreateInstance(T("BugForm"), null, s, s == 1 ? "" : "crash")!;
            Window(bug, Path.Combine(folder, $"bug-s{(int)(s * 100)}.png"));
        }
        if (bugsOnly) return 0;
        var link = new Told { View = View(12) };
        var page = (Form)Activator.CreateInstance(T("FriendsWindow"), link, folder, SystemIcons.Application, (Action)(() => { }))!;
        var its = page.GetType().GetProperty("Page")!.GetValue(page)!;
        void Click(string id) => Call(its, "Click", id);
        void Page(string name, int w = 1280, int h = 720, string hover = "")
        {
            page.MaximumSize = Size.Empty; page.ClientSize = new Size(w, h);
            Set(page, "_hover", hover);
            using var bmp = new Bitmap(w, h);
            using (var g = Graphics.FromImage(bmp)) for (int i = 0; i < 2; i++) { Call(page, "OnPaint", new PaintEventArgs(g, new Rectangle(0, 0, w, h))); }
            bmp.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
        }
        foreach (int n in new[] { 0, 1, 12, 60 }) { link.View = View(n); Page("page-" + n); }
        link.View = View(12); Page("snap-half", 960, 1050); Page("snap-portrait", 864, 744); Page("snap-wide", 1536, 420);
        link.View = View(12);
        foreach (var (w, h) in new[] { (1600, 900), (1920, 1080), (2560, 1440) }) Page($"page-12-s{h * 100 / 720}", w, h);
        foreach (var (w, h) in new[] { (960, 720), (1100, 720), (1720, 720) }) Page($"page-12-w{w}", w, h);
        var v = View(12);
        (v.InviteId, v.InviteFrom, v.UpdateTo, v.Call, v.CallWith, v.CallId, v.CanAgain, v.LastHost, v.Collect, v.Playing, v.Running) = ("i1", "Maximiliano-Bartholomew III 🔥", "3.2.0", "Ringing", "Alex", "c1", true, true, true, true, "public");
        v.Message = "Friends could not open the router's ports: use TEST PORTS to see why, then ask your friend to host.";
        link.View = v; Page("page-busy"); Page("page-hover", hover: "fr:voice"); Page("page-hint", hover: "fr:clip");
        v = View(3); (v.Public, v.State, v.StateWhy, v.MyName, v.Mods) = (true, FriendsState.Standalone, "this launcher is newer than the add-on knows", "Maximiliano-Bartholomew III", true); link.View = v; Page("page-public");
        for (int i = 0; i < 40; i++) Call(its, "Wheel", -120);
        link.View = View(60); Page("page-60-first"); for (int i = 0; i < 40; i++) Call(its, "Wheel", -120); Page("page-60-end");
        v = View(3); v.GuideSeen = false; v.AutoVoice = false; v.Steam = new() { new() { Name = "Alex", SteamId = 1 } }; link.View = v; foreach (int step in new[] { 1, 2, 3, 4 }) { Click("fr:guide:" + step); Page("guide-" + step); } Click("fr:guide:0");
        v = View(3); v.AutoVoice = false; link.View = v; Page("voice-off");
        v = View(3); v.Steam = new() { new() { Name = "Alex", SteamId = 1 } }; v.Router = "Open"; link.View = v; Click("fr:tab:5"); Page("switches"); Page("switches-w960", 960, 720); Click("fr:tab:0");

        {   // right click on a name
            _ = page.Handle;
            v = View(3); link.View = v; Page("menu-page"); var f = v.Friends[0]; string id = "fr:row\u001f" + f.Name + "\u001f" + f.Code;
            bool opened = (bool)Call(its, "Menu", id, new Point(40, 40))!, nobody = (bool)Call(its, "Menu", "fr:host:private", new Point(40, 40))!, gone = (bool)Call(its, "Menu", "fr:row\u001fNobody\u001fX", new Point(40, 40))!;
            var menu = (ContextMenuStrip)Get(its, "_menu")!; var said = menu.Items.Cast<ToolStripItem>().Where(i => i is ToolStripMenuItem).Select(i => i.Text).ToArray();
            using (var bmp = new Bitmap(menu.Width, menu.Height)) { menu.DrawToBitmap(bmp, new Rectangle(0, 0, menu.Width, menu.Height)); bmp.Save(Path.Combine(folder, "menu.png"), ImageFormat.Png); }
            link.Sent.Clear(); menu.Items.Cast<ToolStripItem>().First(i => i.Text == "INVITE").PerformClick(); Application.DoEvents();
            bool ok = opened && !nobody && !gone && new[] { "JOIN LOBBY", "INVITE", "CALL", "EDIT", "UNSTAR", "REMOVE FRIEND", "BLOCK" }.All(said.Contains) && said.Any(t => t!.StartsWith("MESSAGE")) && link.Sent.Any(c => c.Op == "invite" && c.Name == f.Name && c.Code == f.Code);
            Console.WriteLine((ok ? "PASS " : "FAIL ") + "right click on a name: " + string.Join(", ", said) + "; INVITE goes to them; elsewhere nothing opens");
            menu.Close();
        }
        v = View(3); v.VoiceRoom = "fixture-room"; link.View = v; Page("group-opt-in");
        v.GroupOn = true; Page("group-waiting"); v.GroupNames = "Alex, Bo, Cy"; Page("group-active");
        v.GroupMuted = true; Page("group-muted"); Page("group-muted-w960", 960, 720);
        v = View(3);
        v.Recent = new() { new() { Name = "🔥🐢 Turbo Turtle 👩‍🚒", Code = "A-1", Detail = "wants to be your friend  ·  0FW00-28KKW  ·  22 Dec 15:06", Ask = "q" }, new() { Name = "WWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWW", Code = "A-2", Detail = "played 22 Dec" } };
        v.Blocked = new() { new() { Name = "Rude Randy", Code = "B-1", Detail = "blocked 22 Dec" } };
        v.Steam = new() { new() { Name = "Alex", SteamId = 1, Detail = "in your friends", State = "FRIEND", Up = true }, new() { Name = "WWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWW", SteamId = 2, Detail = "waits for their code: they paste yours, or send you theirs", State = "WAITING" }, new() { Name = "Emil", SteamId = 3, Detail = "not added yet" } };
        v.SteamHow = "AUTO-ADD is on: a Steam friend of yours who is also a friend of Alex is added by itself. Everybody else: ADD FRIEND.";
        v.Pc = "NVIDIA GeForce RTX 4070 Laptop GPU  ·  8 GB  ·  2560 x 1440, 144 Hz  ·  16 threads";
        TuneRow R(string key, string label, string shown, string why, bool graphics = false, string best = "") => new() { Key = key, Label = label, Now = "a", Shown = shown, Next = "b", Best = best.Length > 0 ? "c" : "a", BestShown = best, Why = why, Graphics = graphics };
        v.Tune = new() { R("rollback", "ROLLBACK", "ON", "1v1 matches answer your presses at once, private and public. Both players need it."), R("lobby", "SMASH'S ONLINE MENU", "PUBLIC LOBBY", "Private lobbies from FRIENDS are direct whatever this says."),
            R("region", "SERVER REGION", "AUTO (NEAREST)", "You meet the players of one region only."), R("delay", "DELAY WITH 3-4 PLAYERS", "AUTO", "These matches have no rollback. Rollback sets its own delay."),
            R("render_scale", "SHARPNESS", "NORMAL (1080P)", "The last game took 17.4 ms for a frame; 16.7 is on time.", true, "AS THE SCREEN"), R("latency", "FRAMES IN ADVANCE", "2", "Fewer: your presses show sooner. More: smoother on a slow PC.", true),
            R("pacing", "G-SYNC / FREESYNC SCREEN", "FOLLOWS THE SCREEN", "YES only if the screen has it and it is on.", true), R("window", "WINDOW", "BORDERLESS", "F11 changes it in the game too.", true) };
        link.View = v;
        foreach (var (tab, name) in new[] { (1, "recent"), (2, "blocked"), (3, "steam"), (4, "setup") }) { Click("fr:tab:" + tab); Page("tab-" + name); }
        Page("tab-setup-w960", 960, 720);
        page.Dispose();

        var voice = T("Voice");
        foreach (float s in new[] { 1f, 1.5f, 2f, 3.5f })
        {
            var form = (Form)Activator.CreateInstance(T("VoiceForm"), SystemIcons.Application, "gone", "", s, Delegate.CreateDelegate(typeof(Func<>).MakeGenericType(voice), typeof(Looks).GetMethod(nameof(None), All)!.MakeGenericMethod(voice)),
                (Action<string, string>)((_, _) => { }), (Action<bool>)(_ => { }), (Action)(() => { }), (Action<string>)(_ => { }))!;
            Window(form, Path.Combine(folder, $"voice-s{(int)(s * 100)}.png"));
            Console.WriteLine($"voice at {s * 100} %: {form.Height} px high, the screen has {Screen.PrimaryScreen!.WorkingArea.Height}");
            form.Dispose();
            using var friend = (Form)Activator.CreateInstance(T("FriendForm"), "Edit friend", "Maximiliano-Bartholomew III", "203.0.113.7:39420", "note", "", s)!;
            Window(friend, Path.Combine(folder, $"friend-s{(int)(s * 100)}.png"));
            using var picture = (Form)Activator.CreateInstance(T("PictureForm"), All, null, new object[] { "", "🔥 Turbo", folder, s }, null)!;
            Window(picture, Path.Combine(folder, $"picture-s{(int)(s * 100)}.png"));
        }

        // the invite card
        foreach (float s in new[] { 1f, 2f })
        {
            var card = (Form)Activator.CreateInstance(T("InviteCard"), "Maximiliano-Bartholomew III 🔥🐢", SystemIcons.Application, (Action)(() => { }))!;
            foreach (var (p, what) in new[] { ("Picture", "mario"), ("Root", Environment.GetEnvironmentVariable("LOOKS_ROOT") ?? folder), ("Extra", s > 1 ? "With HewDraw Remix's fighters: JOIN turns them on" : "") }) card.GetType().GetProperty(p)!.SetValue(card, what);
            float was = (float)Get(card, "_s")!; Set(card, "_s", s);
            card.Size = new Size((int)(card.Width / was * s), (int)(card.Height / was * s));
            foreach (string f in new[] { "_yes", "_no" }) { var r = (RectangleF)Get(card, f)!; Set(card, f, new RectangleF(r.X / was * s, r.Y / was * s, r.Width / was * s, r.Height / was * s)); }
            using var bmp = new Bitmap(card.Width, card.Height);
            using (var g = Graphics.FromImage(bmp)) { g.Clear(card.BackColor); Call(card, "OnPaint", new PaintEventArgs(g, card.ClientRectangle)); }
            bmp.Save(Path.Combine(folder, $"card-s{(int)(s * 100)}.png"), ImageFormat.Png);
            card.Dispose();
        }

        // the other cards of the same family
        foreach (var (name, who, says, extra, yes, no, tint) in new[] { ("request", "Alex", "wants to be your friend", "You are then on each other's friends list", "ACCEPT", "NO", ""), ("online", "Bo", "is online", "Playing Mario Kart World", "MESSAGE", "CLOSE", "Green"),
            ("message", "Cy", "one more? I will take my time and write a long line so that it has to go on 😂", "", "REPLY", "CLOSE", "Blue"), ("call", "Dora", "is calling you", "Voice chat. A headset is best", "ANSWER", "NO", "Green") })
        {
            using var card = (Form)Activator.CreateInstance(T("InviteCard"), who, SystemIcons.Application, (Action)(() => { }))!;
            void Put(string p, object v) => card.GetType().GetProperty(p)!.SetValue(card, v);
            Put("Picture", "mario"); Put("Root", Environment.GetEnvironmentVariable("LOOKS_ROOT") ?? folder); Put("Says", says); Put("Extra", extra); Put("Yes", yes); Put("No", no);
            if (tint != "") Put("Tint", T("Companion").GetField(tint, All)!.GetValue(null)!);
            using var bmp = new Bitmap(card.Width, card.Height);
            using (var g = Graphics.FromImage(bmp)) { g.Clear(card.BackColor); Call(card, "OnPaint", new PaintEventArgs(g, card.ClientRectangle)); }
            bmp.Save(Path.Combine(folder, "card-" + name + ".png"), ImageFormat.Png);
        }
        // a question of our own, with a switch
        {
            using var ask = (Form)Activator.CreateInstance(T("Sheet"), "This lobby has mods off", 420, 1f)!;
            Call(ask, "Words", "Your mods are on. Picking a modded fighter there crashes the game for both of you.", 15f, Color.White);
            var tick = (Control)Activator.CreateInstance(T("SwitchBox"), 420, 1f)!; tick.Text = "Do not ask again";
            T("Sheet").GetMethods(All).First(m => m.Name == "Add" && m.IsGenericMethod).MakeGenericMethod(typeof(Control)).Invoke(ask, new object[] { tick });
            Call(ask, "Row", new object[] { new (string, bool, Action)[] { ("TURN MODS OFF & JOIN", true, () => { }), ("NOT NOW", false, () => { }) } });
            ask.Show(); Application.DoEvents();
            using var bmp = new Bitmap(ask.Width, ask.Height); ask.DrawToBitmap(bmp, new Rectangle(Point.Empty, ask.Size)); bmp.Save(Path.Combine(folder, "ask.png"), ImageFormat.Png);
        }

        // the chat window
        foreach (float s in new[] { 1f, 1.5f, 2f })
        {
            const string who = "Maximiliano-Bartholomew III 🔥";
            var talk = new Talk(new Shell(), _ => null, _ => who);
            var chat = (Form)Activator.CreateInstance(T("ChatWindow"), who, talk, SystemIcons.Application, (Func<string, string>)(_ => "HOSTING  ·  31 MS"), (Action<string, string>)((_, _) => { }), (Action<string, string, string>)((_, _, _) => { }), (Func<bool?>)(() => null), null)!;
            chat.GetType().GetProperty("Face")!.SetValue(chat, (Func<string, (string, string, int)>)(_ => ("link", Environment.GetEnvironmentVariable("LOOKS_ROOT") ?? folder, 0)));
            Set(chat, "_s", s); chat.Size = new Size((int)(440 * s), (int)(600 * s));
            void Chat(string name)
            {
                chat.Show(); Application.DoEvents();
                using var bmp = new Bitmap(chat.Width, chat.Height);
                using (var g = Graphics.FromImage(bmp)) Call(chat, "OnPaint", new PaintEventArgs(g, chat.ClientRectangle));
                bmp.Save(Path.Combine(folder, $"chat-{name}-s{(int)(s * 100)}.png"), ImageFormat.Png);
            }
            Chat("empty");
            talk.Got(new Presence.Word(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 1), "msg", "0123456789ABCDEF", "rematch? 😂😂"));
            void State(CallState state) { foreach (var (p, o) in new (string, object)[] { ("With", who), ("State", state) }) typeof(Talk).GetProperty(p)!.GetSetMethod(true)!.Invoke(talk, new[] { o }); }
            talk.Say(who, "you got lucky 🍀 first to 3, loser hosts and picks the stage as well").Wait();
            Chat("messages");
            talk.Got(new Presence.Word(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 1), "msg", "0123456789ABCDEE", "ok ok")); talk.Got(new Presence.Word(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 1), "msg", "0123456789ABCDED", "one more?")); talk.Got(new Presence.Word(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 1), "msg", "0123456789ABCDEC", "🔥🔥"));
            talk.Got(new Presence.Word(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 1), "typing", "0123456789ABCDEB", "0000000000000000")); Set(chat, "_picker", true); Chat("picker"); Set(chat, "_picker", false);
            State(CallState.Calling); Chat("calling");
            State(CallState.Ringing); Chat("ringing");
            State(CallState.On); Chat("call"); Set(chat, "_muted", true); Set(chat, "_hover", "mute"); Chat("muted");
            chat.Close(); chat.Dispose();
        }
        return 0;
    }

    static T None<T>() where T : class => null!;

    // the whole window as it lays itself out, scrolled to its top
    static void Window(Form form, string file)
    {
        form.StartPosition = FormStartPosition.Manual; form.Location = Point.Empty;
        form.Show(); Application.DoEvents();
        using var bmp = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
        bmp.Save(file, ImageFormat.Png);
    }

    sealed class Shell : ITalkShell
    {
        public void Said(string friend, ChatLine line) { } public void ChatChanged() { } public void CallChanged(string friend, CallState state) { }
        public Action<byte[]>? OpenSound(Action<byte[]> send) => null; public void CloseSound() { }
    }
}
