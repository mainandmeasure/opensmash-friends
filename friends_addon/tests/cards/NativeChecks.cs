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

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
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
                case "Lines": return new List<(string, string)>();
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
            menuType?.GetConstructor(instance, null, [hostType, typeof(string)], null);
        var pressed = menuType?.GetMethod("Pressed", instance, null, [typeof(string[])], null);
        var text = menuType?.GetMethod("Text", instance, null, Type.EmptyTypes, null);
        if (ctor == null || pressed == null || text == null)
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

                IDisposable NewMenu() => (IDisposable)ctor.Invoke([host, dir]);
                void Press(params string[] e)
                {
                    SynchronizationContext.SetSynchronizationContext(null);
                    pressed.Invoke(menu, [e]);
                }
                void Choose(string key) => Press("choose", key == "yes" ? Page()[1][1] : key == "no" ? Page()[2][1] : key);
                void Back() => Press("back");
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
                const string arena = "go:SEQUENCE_ONLINE_MELEE_ROOM";   // (menu.lua takes it from there)

                stage = "Nobody yet";
                using (menu = NewMenu())
                {
                    host.View.Friends.Clear(); host.View.Recent.Clear(); host.View.Blocked.Clear();
                    Open();
                    Same("Two tiles without friends", "Add a Friend", "Settings");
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
                    Same("Four friends, then the two tiles, then the others", "P2", "P3", "P4", "P5", "Add a Friend", "Settings", "P6", "P7", "P8");
                    var p2 = v.Friends[0];
                    Choose("fP2");
                    Title("P2");
                    Same("What to do with a friend", "Invite", "Call", "Message", "Remove", "Block");
                    int before = host.Commands.Count;
                    Choose("invite");
                    Record(host.Commands.Count == before + 1 && host.Commands[^1].Op == "say" && host.Commands[^1].Name == "P2" && host.Commands[^1].Note == Engine.ComePlay
                        && Header()[4] == "P2 is invited.", "An invite is a message: the game does not start anew");
                    Press("typed", "message", "hi");
                    Record(host.Commands[^1].Op == "say" && host.Commands[^1].Note == "hi", "Write to a friend");
                    p2.State = "IN AN ARENA";
                    Same("In an arena: go there", "Join", "Call", "Message", "Remove", "Block");
                    Record(Row(arena)[3] == "their arena", "It is the game's own arena list");
                    NoCommand(() => Choose(arena), "The game's own menu needs no command");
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
                    Record(Row(ActionFor("Voice Chat"))[3] == "Off", "Show voice is off");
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
                    NoCommand(() => { Press("typed", "bug", "Audio cut out"); Choose("no"); }, "Cancel diagnostics");
                    Press("typed", "bug", "Audio cut out");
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
                    Record(Row(recent)[3] == "Add", "Recent player has one-press Add");
                    row.Code = Guid.NewGuid().ToString("N");
                    NoCommand(() => Choose(recent), "Changed recent player cannot be added by a stale press");
                    int count = host.Commands.Count;
                    Select("P2");
                    Record(host.Commands.Count == count + 1 && host.Commands[^1].Op == "save" && host.Commands[^1].Code == row.Code && host.Commands[^1].SteamId == row.SteamId, "Add the selected recent player only");
                    v.Friends.Add(new FriendRow { Name = "P2", Code = row.Code, Pending = true });
                    Record(!HasAction("P2"), "Whoever was asked is not offered again");
                    v.Friends.Clear();
                    row.Ask = "x";
                    Open();
                    Choose("askP2");
                    Same("A request: yes, no, or never", "Approve", "No", "Block");
                    Choose("yes");
                    v.Recent.Clear();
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
}
