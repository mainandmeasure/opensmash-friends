#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using OpenSmash.FriendsCore;

public static class NativeChecks
{
    public class Host : DispatchProxy
    {
        public readonly FriendsView View = new() { MyName = "P1", GameChat = true, AutoVoice = true };
        public readonly List<FriendsCommand> Commands = new();
        public bool? Mic;
        public Engine? Arena;
        public readonly Dictionary<string, (string From, string Text, DateTime At)> Said = new();

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
                case "get_ArenaEngine": return Arena;
                case "get_ArenaSpeaking": return false;
                case "get_View": return View;
                case "get_Root": return "";
                case "get_Muted": return Mic;
                case "Invite": Commands.Add(new FriendsCommand { Op = "say", Name = (string)args![0]!, Note = Engine.ComePlay }); return Task.FromResult(true);
                case "get_Devices": return ("", "");
                case "CopiedCard": return ("", "", 0UL);
                case "Do":
                    var command = (FriendsCommand)args![0]!;
                    Commands.Add(command);
                    if (command.Op == "voiceauto") View.AutoVoice = command.Yes;
                    if (command.Op == "sound") View.Sound = !View.Sound;
                    if (command.Op == "join") View.Message = "No current arena";
                    return null;
                case "Lines": return Said.TryGetValue((string)args![0]!, out var one) ? new List<(string, string)> { (one.From, one.Text) } : new List<(string, string)>();
                case "Last": return Said.TryGetValue((string)args![0]!, out var last) ? last : ("", "", default(DateTime));
                case "Mic": Mic = !(bool)args![0]!; return null;
                case "Leaving" or "Choose": return null;
                default: throw new InvalidOperationException();
            }
        }
    }

    public static void Run(Assembly app, string tempDir, Action<bool, string> check)
    {
        const BindingFlags instance =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var hud = app.GetType("OpenSmash.Launcher.GameHud")!;
        const BindingFlags fixedOnes = BindingFlags.Static | BindingFlags.NonPublic;
        object Hud(string name, params object[] with) => hud.GetMethod(name, fixedOnes)!.Invoke(null, with)!;
        (float X, float Y, float Wide)? Icon(int present, int seat) => ((float, float, float)?)Hud("Icon", present, seat);
        check(Icon(0b11, 0) is (-494, -427, 120) && Icon(0b11, 1) is (246, -427, 120) && Icon(0b100001, 5) == Icon(0b11, 1), "The voice bars: on the two fighters' pictures, whatever their numbers");
        check(Icon(0b1, 0) == null && Icon(0b11, 2) == null && Icon(0b11, -1) == null && Icon(0x1ff, 8) == null && Icon(0xff, 7) is (771, -452, 78), "The voice bars: nowhere for who is not in the match");
        check(Enumerable.Range(2, 7).All(n => Enumerable.Range(0, n).Select(i => Icon((1 << n) - 1, i)!.Value.X).Aggregate((Last: -961f, Ok: true), (a, x) => (x, a.Ok && x > a.Last && x < 960)).Ok), "The voice bars: left to right for two to eight fighters");
        check((string)Hud("PadOf", "[input] player 1: \"A (B) Pad\" (xboxone, GUID 03)\n[input] player 2: \"C\" (ps4, GUID 04)\n[input] player 1: \"D\" (ps5, GUID 05, x)\n") == "ps5" && (string)Hud("PadOf", "") == "", "The controller of player 1, by the game's log");
        check((((string, string))Hud("MinusOf", "xboxone")).Item1 == "VIEW" && (((string, string))Hud("MinusOf", "switchpro")).Item1 == "", "The real button in the Discord question");
        var menuType = app.GetType("OpenSmash.Launcher.NativeMenu");
        var hostType = app.GetType("OpenSmash.Launcher.IGameMenuHost");
        var ctor = hostType == null ? null :
            menuType?.GetConstructor(instance, null, [hostType], null);
        var pressed = menuType?.GetMethod("Pressed", instance, null, [typeof(string[])], null);
        var text = menuType?.GetMethod("Text", instance, null, Type.EmptyTypes, null);
        var press = menuType?.GetMethod("Press", instance);
        var keys = app.GetType("OpenSmash.Launcher.DropKey");
        if (ctor == null || pressed == null || text == null || press == null || keys == null)
        {
            check(false, "NativeMenu exposes the constructor, Pressed, and Text");
            return;
        }

        // apart.py supplies the private window station. No message pump runs while the menu is alive.
        var previous = SynchronizationContext.Current;
        var stage = "Menu";
        void Record(bool passed, string label) => check(passed, label);
        try
        {
            stage = "Create synthetic host proxy";
            var host = (Host)DispatchProxy.Create(hostType!, typeof(Host));
            stage = "Create temporary menu data directory";
            var dir = Path.Combine(tempDir, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                IDisposable menu = null!;

                IDisposable NewMenu() { var made = (IDisposable)ctor.Invoke([host]); menuType!.GetProperty("AtMenu", instance)!.SetValue(made, true); return made; }
                void Press(params string[] e)
                {
                    SynchronizationContext.SetSynchronizationContext(null);
                    pressed.Invoke(menu, [e]);
                }
                void Choose(string key) => Press("choose", key == "yes" ? Page()[1][1] : key == "no" ? Page()[2][1] : key);
                void Back() => Press("back");
                // the controller's buttons; false: the menu closes
                bool Pad(string key) { SynchronizationContext.SetSynchronizationContext(null); return (bool)press.Invoke(menu, [Enum.Parse(keys!, key)])!; }
                T Has<T>(string name) => (T)menuType!.GetProperty(name, instance)!.GetValue(menu)!;
                string On() => Page().Skip(1).ElementAt(Has<int>("Chosen"))[1];
                void To(string key) { for (int i = 0; i < 40 && On() != key; i++) { int at = Has<int>("Chosen"); Pad("Down"); if (Has<int>("Chosen") == at) Pad("Right"); if (Has<int>("Chosen") == at) break; } Record(On() == key, "The controller gets to " + key); }
                void Write(string key, string what) { To(key); Pad("Yes"); Record(Has<bool>("Typing"), "The keyboard is asked for"); Press("typing"); Press("typed", what); Record(!Has<bool>("Typing"), "The keyboard is done"); }
                string[][] Page() => ((string)text.Invoke(menu, null)!)
                    .Split('\n').Select(line => line.Split('\x1f')).ToArray();
                string[] Header() => Page()[0];
                string[] Row(string key) => Page().Single(r => r[0] == "R" && r[1] == key);
                void Title(string title) => Record(
                    Header() is ["P", _, var actual, ..] && actual == title, title);
                void Open()
                {
                    Press("open", "friends");
                    Title("Friends");
                }
                void Command(string key, string op, string note = "", bool yes = false)
                {
                    int before = host.Commands.Count;
                    Choose(key);
                    Record(host.Commands.Count == before + 1 &&
                        host.Commands[^1].Op == op && host.Commands[^1].Note == note &&
                        host.Commands[^1].Yes == yes, "Dispatch " + op);
                }

                string ActionFor(string label) =>
                    Page().Single(r =>
                        r[0] == "R" && r[2] == label)[1];

                bool HasAction(string label) =>
                    Page().Any(r =>
                        r[0] == "R" && r[2] == label);

                void Select(string label) =>
                    Choose(ActionFor(label));

                void NoCommand(Action action, string label)
                {
                    int before = host.Commands.Count;
                    action();
                    Record(host.Commands.Count == before, label);
                }

                void Same(string label, params string[] names) => Record(Page().Skip(1).Select(r => r[2]).SequenceEqual(names), label);

                stage = "Nobody yet";
                using (menu = NewMenu())
                {
                    host.View.Friends.Clear(); host.View.Recent.Clear(); host.View.Blocked.Clear();
                    Open();
                    Same("Two buttons without friends", "+ Add Friend", "Settings");
                    Choose("add");
                    Title("Add a Friend");
                    Same("Adding needs two tiles", "Use Copied Code", "Copy My Code");
                    Choose("copied");
                    Record(Header()[4].StartsWith("No friend code is copied.", StringComparison.Ordinal), "Handle an empty synthetic card");
                    Back();
                    Title("Friends");
                    NoCommand(() => Press(), "Ignore empty native event");
                    NoCommand(() => Press("typed", "missing"), "Ignore incomplete text event");
                }

                stage = "A friend's page";
                using (menu = NewMenu())
                {
                    var v = host.View;
                    for (int i = 2; i < 9; i++) v.Friends.Add(new FriendRow { Name = "P" + i, Code = Guid.NewGuid().ToString("N"), Place = 1, Up = true });
                    Open();
                    Same("The friends, then the two buttons", "P2", "P3", "P4", "P5", "P6", "P7", "P8", "+ Add Friend", "Settings");
                    Record(Row("fP2")[6] == "Invite", "A friend online: one press invites");
                    To("settings");
                    Pad("Left");
                    Record(On() == "add", "Left goes to the button beside it");
                    Pad("Up");
                    Record(On() == "fP8", "Up goes to the last friend");
                    Pad("Next"); Title("Recents"); Pad("Next"); Title("Inbox"); Pad("Next"); Title("Friends"); Pad("Previous"); Title("Inbox"); Pad("Right"); Title("Friends");
                    Record(On() == "fP2", "Another tab starts at its top");
                    var p2 = v.Friends[0];
                    Pad("More");
                    Title("P2");
                    Same("What to do with a friend", "Invite", "Message", "Call", "Remove", "Block");
                    int before = host.Commands.Count;
                    Choose("invite");
                    Record(host.Commands.Count == before + 1 && host.Commands[^1].Op == "say" && host.Commands[^1].Name == "P2" && host.Commands[^1].Note == Engine.ComePlay
                        && Header()[4] == "P2 is invited.", "An invite is a message: the game does not start anew");
                    Choose("message");
                    Title("P2");
                    Write("message", "hi");
                    Record(host.Commands[^1].Op == "say" && host.Commands[^1].Note == "hi" && host.Commands[^1].Name == "P2", "Write to a friend");
                    Choose("Sure!");
                    Record(host.Commands[^1].Op == "say" && host.Commands[^1].Note == "Sure!", "A quick answer is one press");
                    Pad("Back");
                    Title("P2");
                    p2.State = "IN AN ARENA";
                    Same("In an arena: go there", "Join", "Message", "Call", "Remove", "Block");
                    menuType!.GetProperty("AtMenu", instance)!.SetValue(menu, false);
                    Choose("join");
                    Record(host.Commands[^1] is { Op: "join", Name: "P2" }, "In an arena or a match: Friends goes there when it can");
                    Record(menuType.GetMethod("Lead")!.Invoke(menu, new object[] { false, "x" }) is false, "Nothing is walked away from a match");
                    bool left = false;
                    menuType!.GetProperty("AtMenu", instance)!.SetValue(menu, true);
                    menuType.GetProperty("Leave", instance)!.SetValue(menu, (Action)(() => left = true));
                    Choose("join");
                    menuType.GetMethod("Walk", instance)!.Invoke(menu, new object[] { "join", "Joining P2" });
                    Record(left, "The menu makes room for it");
                    p2.State = "HOSTING";
                    _ = Page();
                    Command("join", "join");
                    (p2.State, p2.Up, p2.Place) = ("", false, 3);
                    Same("Offline: no invite", "Message", "Remove", "Block");
                    p2.Pending = true;
                    Same("Not accepted yet", "Remove", "Block");
                    p2.Pending = false;
                    NoCommand(() => { Choose("remove"); Choose("no"); }, "Nobody is removed without a yes");
                    Choose("remove");
                    string oldYes = Page()[1][1], oldNo = Page()[2][1];
                    Choose("no");
                    Choose("remove");
                    Choose(oldNo);
                    Record(Header()[4].Contains("Remove P2"), "Old No cannot dismiss another prompt");
                    NoCommand(() => Choose(oldYes), "Old Yes cannot confirm a new question");
                    Command("yes", "remove");
                    v.Friends.Clear();
                    Title("Friends");
                }

                stage = "A call";
                using (menu = NewMenu())
                {
                    host.View.Call = "Ringing";
                    host.View.CallWith = "P2";
                    host.View.CallId = Guid.NewGuid().ToString("N");
                    Open();
                    string answer = ActionFor("P2");
                    host.View.CallId = Guid.NewGuid().ToString("N");
                    NoCommand(() => Choose(answer), "Do not answer the next call from the same person");
                    Command(ActionFor("P2"), "answercall");
                    Record(host.Commands[^1].Id == host.View.CallId, "Answer the displayed call");
                    host.View.Call = host.View.CallWith = host.View.CallId = "";
                }

                stage = "Settings";
                using (menu = NewMenu())
                {
                    var v = host.View;
                    (v.AutoVoice, v.GroupOn, v.VoiceRoom, v.Online) = (true, false, "", true);
                    Open();
                    Choose("settings");
                    Title("Settings");
                    Same("One page of settings, and the logs", "Voice Chat", "Microphone", "Headset", "Hear Friends", "Sounds", "Show Me Online", "Report a Bug", "Session Logs");
                    string old = ActionFor("Voice Chat");
                    v.VoiceRoom = Guid.NewGuid().ToString("N");
                    NoCommand(() => Choose(old), "Reject changed room before redraw");
                    v.VoiceRoom = "";
                    Command(ActionFor("Voice Chat"), "voiceauto", FriendsView.HangoutState(true, v.GroupMuteState), yes: false);
                    v.AutoVoice = false;
                    Record(Row(ActionFor("Voice Chat"))[6] == "Off", "Show voice is off");
                    Command(ActionFor("Voice Chat"), "voiceauto", FriendsView.HangoutState(false, v.GroupMuteState), yes: true);
                    v.AutoVoice = false;
                    v.VoiceRoom = Guid.NewGuid().ToString("N");
                    Command(ActionFor("Voice Chat"), "groupjoin", FriendsView.HangoutState(false, v.GroupMuteState));
                    Record(host.Commands[^1].Id == v.VoiceRoom, "Voice on, in an arena: joins at once");
                    v.AutoVoice = v.GroupOn = true;
                    Command(ActionFor("Voice Chat"), "groupleave", FriendsView.HangoutState(true, v.GroupMuteState));
                    Record(host.Commands[^1].Id == v.VoiceRoom, "Voice off, in an arena: leaves at once");
                    (v.GroupOn, v.VoiceRoom) = (false, "");
                    Command("sound", "sound");
                    Command("logs", "logs");
                    Command("online", "online");
                    Record(Row("bug")[7] == "What went wrong?", "Offer native bug description input");
                    NoCommand(() => { Write("bug", "Audio cut out"); Choose("no"); }, "Cancel diagnostics");
                    Write("bug", "Audio cut out");
                    Command("yes", "bug", "Audio cut out");
                    v.Blocked.Add(new FriendRow { Name = "P9" });
                    _ = Page();
                    Choose("blocked");
                    Title("Blocked");
                    Choose("P9");
                    Record(host.Commands[^1].Op == "unblock" && host.Commands[^1].Name == "P9", "Unblock");
                    v.Blocked.Clear();
                }

                stage = "Recent players";
                using (menu = NewMenu())
                {
                    var v = host.View;
                    var row = new FriendRow { Name = "P2", Code = Guid.NewGuid().ToString("N") };
                    v.Recent.Add(row);
                    Open();
                    Choose("add");
                    v.Blocked.Add(new FriendRow { Name = "P3", Code = row.Code });
                    Record(!HasAction("P2"), "Do not offer a blocked address");
                    v.Blocked.Clear();
                    row.SteamId = 1;
                    string oldAccount = ActionFor("P2");
                    row.SteamId++;
                    NoCommand(() => Choose(oldAccount), "Changed account invalidates the old add action");
                    string recent = ActionFor("P2");
                    Record(Row(recent)[6] == "Add", "Recent player has one-press Add");
                    row.Code = Guid.NewGuid().ToString("N");
                    NoCommand(() => Choose(recent), "Changed recent player cannot be added by a stale press");
                    int count = host.Commands.Count;
                    Select("P2");
                    Record(host.Commands.Count == count + 1 && host.Commands[^1].Op == "save" && host.Commands[^1].Code == row.Code && host.Commands[^1].SteamId == row.SteamId, "Add the selected recent player only");
                    v.Friends.Add(new FriendRow { Name = "P2", Code = row.Code, Pending = true });
                    Record(!HasAction("P2"), "Whoever was asked is not offered again");
                    v.Friends.Clear();
                    row.Ask = "x";
                    Press("open", "inbox");
                    Title("Inbox");
                    Record(Row(ActionFor("P2"))[6] == "Accept", "A request is in the inbox");
                    Pad("More");
                    Same("A request: yes, no, or never", "Accept", "No", "Block");
                    Choose("yes");
                    Record(host.Commands[^1].Op == "befriend", "Accept a request");
                    host.Commands.Clear();
                    v.Recent.Clear();
                }

                stage = "Inbox";
                using (menu = NewMenu())
                {
                    var v = host.View;
                    var friend = new FriendRow { Name = "P2", Code = Guid.NewGuid().ToString("N"), Place = 1, Up = true, Unread = 2 };
                    v.Friends.Clear(); v.Friends.Add(friend); v.Friends.Add(new FriendRow { Name = "P3", Code = Guid.NewGuid().ToString("N"), Place = 3 });
                    Press("open", "inbox");
                    Same("Only a new message without any", "No messages", "New Message");
                    host.Said["P2"] = ("P2", Engine.ComePlay, DateTime.UtcNow);
                    Record(Row("mP2")[6] == "Reply" && Has<int>("Waiting") == 2, "Who wrote, and how many wait");
                    Choose("mP2");
                    Record(HasAction("Join") && HasAction("Join me"), "An invite in the chat has its Join");
                    Pad("Back");
                    Choose("new");
                    Title("New Message");
                    Same("Who to", "P2", "P3");
                    Choose("nP3");
                    Title("P3");
                    Record(!HasAction("Join me"), "Nobody who is offline is invited");
                    Pad("Back");
                    Title("Inbox");
                    Record(!Pad("Back"), "Back on the first page closes it");
                    host.Said.Clear();
                }

                stage = "The tile that was the Vault";
                using (menu = NewMenu())
                {
                    host.View.Friends.Clear();
                    host.View.Friends.Add(new FriendRow { Name = "P2", Code = "x", Place = 1, Up = true });
                    bool left = false;
                    menuType!.GetProperty("Leave", instance)!.SetValue(menu, (Action)(() => left = true));
                    Press("open", "myarena");
                    Title("My Arena");
                    Same("Everything of an arena, and the Vault", "Open My Arena", "My Setup", "Join Friends", "Invite Friends", "Replays", "Tournament", "Vault");
                    Choose("vault");
                    Record(left, "The Vault is still there: the menu goes and the game opens it");
                    Choose("friends");
                    Title("Join Friends");
                    Record(HasAction("Invite Friends"), "Nobody has an arena: invite somebody");
                    host.View.Friends[0].State = "IN AN ARENA";
                    Record(HasAction("P2"), "A friend's arena is there to walk into");
                    host.View.Friends[0].State = "";
                    Back(); Choose("ask");
                    Same("Who can come", "P2");
                    Back(); left = false; Choose("open");
                    Record(left, "The own arena opens");
                }
                var opens = app.GetType("OpenSmash.Launcher.GameHud", true)!.GetMethod("Opens", BindingFlags.NonPublic | BindingFlags.Static)!;
                string At(int button, bool arena, int waiting) => (string)opens.Invoke(null, [button, arena, waiting])!;
                Record(At(1, false, 0) == "inbox" && At(3, false, 5) == "myarena" && At(2, true, 0) == "invite" && At(0, true, 3) == "arena" && At(0, false, 1) == "inbox" && At(0, false, 0) == "friends", "Each button opens its own page");
                if (Environment.GetEnvironmentVariable("OSF_PICTURES") is { Length: > 0 } pictures)
                    foreach (var (name, args) in new (string, object[])[] { ("ArenaOf", []), ("ButtonOf", ["Arena Menu", "\u2212"]), ("ButtonOf", ["Invite", "ZL"]), ("ButtonOf", ["Arena Menu", "BACK"]) })
                        using (var made = (System.Drawing.Bitmap)app.GetType("OpenSmash.Launcher.DropPanel", true)!.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args)!)
                            made.Save(Path.Combine(pictures, name + args.Length + (args.Length > 1 ? (string)args[0] + ((string)args[1]).Length : "") + ".png"));

                stage = "In an arena";
                using (menu = NewMenu())
                {
                    host.Mic = null;
                    Press("open", "arena");
                    Title("Arena Menu");
                    Same("No microphone outside the voice chat", "Invite Friends", "Player List", "Soundboard", "Messages", "Settings & Controls");
                    Choose("people"); Title("Player List"); Back();
                    Choose("sounds"); Title("Soundboard"); Back();
                    host.Mic = false;
                    Record(Row("mic")[6] == "On", "The microphone is on");
                    Choose("mic");
                    Record(host.Mic == true && Row("mic")[6] == "Off", "One press mutes it");
                    Choose("friends");
                    Same("Only who is online can be invited", "P2");
                    int before = host.Commands.Count;
                    Choose("iP2");
                    Record(host.Commands.Count == before + 1 && host.Commands[^1].Note == Engine.ComePlay, "Invite into the arena");
                    menuType!.GetProperty("AtMenu", instance)!.SetValue(menu, false);
                    Back();
                    host.View.Friends.Add(new FriendRow { Name = "P2", Code = "x", Place = 1, Up = true });
                    host.Said["P2"] = ("P2", "hi", DateTime.UtcNow);
                    Choose("inbox"); Choose("mP2");
                    Record(!HasAction("Type a message") && HasAction("Good game!"), "No keyboard in an arena: more quick answers");
                    host.Said.Clear();
                    host.View.Friends.Clear();
                }
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (Exception e) { check(false, stage + " " + e.GetBaseException().Message + " " + e.GetBaseException().StackTrace); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    /// <summary>beside a hidden game: made-up friends in its drop-down, for pictures of it</summary>
    public static int Live(Assembly app, string folder, int game, int seconds)
    {
        var hostType = app.GetType("OpenSmash.Launcher.IGameMenuHost")!;
        var host = (Host)DispatchProxy.Create(hostType, typeof(Host));
        var v = host.View;
        foreach (var (name, place, state, unread) in new[] { ("Yoshi_44", 1, "IN AN ARENA", 0), ("PixelPenguin", 1, "", 2), ("Captain Long Name", 2, "", 0), ("Mochi", 3, "", 0), ("Bramble", 3, "", 0) })
            v.Friends.Add(new FriendRow { Name = name, Code = Guid.NewGuid().ToString("N"), Place = place, Up = place < 3, State = state, Unread = unread });
        v.Recent.Add(new FriendRow { Name = "Newcomer", Code = Guid.NewGuid().ToString("N"), Ask = "x" });
        v.Recent.Add(new FriendRow { Name = "Rival7", Code = Guid.NewGuid().ToString("N"), Detail = "played today" });
        host.Said["PixelPenguin"] = ("PixelPenguin", "Want to play a few rounds? I found a good stage", DateTime.UtcNow);
        host.Said["Mochi"] = ("", "gg", DateTime.UtcNow.AddHours(-2));
        host.Mic = false;
        var menuType = app.GetType("OpenSmash.Launcher.NativeMenu", true)!;
        using var menu = (IDisposable)Activator.CreateInstance(menuType, host)!;
        var type = app.GetType("OpenSmash.Launcher.GameHud", true)!;
        using var hud = (IDisposable)Activator.CreateInstance(type, folder, true, (Func<int>)(() => game), (Func<string>)(() => "off"), (Action<string>)(_ => { }), (Func<bool>)(() => false),
            (Func<int, bool, List<(string, int, int)>>)((_, _) => new()), (Func<int>)(() => 0), (Func<string>)(() => "switchpro"))!;
        type.GetProperty("Friends")!.SetValue(hud, menu);
        // the arena's TV, without a sound; the "copied" link is the one in tv.txt
        var tvType = app.GetType("OpenSmash.Launcher.Tv", true)!;
        var made = tvType.GetConstructors()[0];
        var page = Delegate.CreateDelegate(made.GetParameters()[4].ParameterType, app.GetType("OpenSmash.Launcher.TvPage", true)!.GetMethod("Open")!);
        string link = Path.Combine(folder, "tv.txt");
        using var tv = (IDisposable)made.Invoke(new object?[] { true, (Action<string>)(t => Console.WriteLine("tv tells " + t)), (Func<string>)(() => File.Exists(link) ? File.ReadAllText(link) : ""),
            (Func<(uint, OpenSmash.FriendsCore.Near.Scene, IReadOnlyDictionary<int, string>)>)(() => (1u, OpenSmash.FriendsCore.Near.Scene.None, new Dictionary<int, string>())), page, null });
        tvType.GetMethod("Louder")!.Invoke(tv, new object[] { -100 });
        tvType.GetProperty("Changed")!.SetValue(tv, (Action)(() => menuType.GetMethod("News")!.Invoke(menu, null)));
        menuType.GetProperty("Tv")!.SetValue(menu, tv);
        type.GetProperty("Tv")!.SetValue(hud, tv);
        type.GetProperty("Learned")!.SetValue(hud, Path.Combine(folder, "never", "quickmenu.txt"));
        var end = new System.Windows.Forms.Timer { Interval = seconds * 1000 };
        end.Tick += (_, _) => System.Windows.Forms.Application.ExitThread();
        end.Start();
        System.Windows.Forms.Application.Run();
        Console.WriteLine(string.Join("\n", host.Commands.Select(c => $"{c.Op} {c.Name} {c.Note}")));
        return 0;
    }
}
