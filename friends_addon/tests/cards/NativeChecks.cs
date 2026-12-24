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
        private bool _stays;
        public bool? Mic;
        public int Toggles;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
                case "get_View": return View;
                case "get_Root": return "";
                case "get_Muted": return Mic;
                case "Mute": ++Toggles; return Mic = !Mic;
                case "get_Devices": return ("", "");
                case "get_ChatStays": return _stays;
                case "set_ChatStays": _stays = (bool)args![0]!; return null;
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
                var save = Path.Combine(dir, "tourney.txt");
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
                void Tourney()
                {
                    Open();
                    Choose("hangout");
                    Title("Hang Out");
                    Choose("tourney");
                    Title("Tourney");
                }
                void PickWinner() => Choose(Page().Single(r =>
                    r[0] == "R" && r[1].StartsWith("win", StringComparison.Ordinal)
                    && r[2] == "P1")[1]);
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

                void VoiceCommandCheck(
                    string label, string op, bool confirm)
                {
                    int before = host.Commands.Count;
                    string room = host.View.VoiceRoom;

                    string state = FriendsView.HangoutState(
                        host.View.AutoVoice, host.View.GroupMuteState);

                    Select(label);

                    if (confirm)
                    {
                        Record(host.Commands.Count == before,
                            "Wait for confirmation of " + op);

                        Choose("yes");
                    }

                    Record(host.Commands.Count == before + 1 &&
                        host.Commands[^1].Op == op &&
                        host.Commands[^1].Id == room &&
                        host.Commands[^1].Note == state,
                        "Dispatch current room command " + op);
                }

                void CheerCheck(string label, string payload)
                {
                    NoCommand(() => Select("P2"),
                        "Selecting P2 sends nothing");

                    Title("React or Award");

                    int before = host.Commands.Count;
                    Select(label);

                    Record(host.Commands.Count == before + 1 &&
                        host.Commands[^1].Op == "say" &&
                        host.Commands[^1].Name == "P2" &&
                        host.Commands[^1].Code == host.View.Friends.Single().Code &&
                        host.Commands[^1].Note == payload,
                        "Send exact selected message " + label);

                    Title("Choose a Friend");
                }

                stage = "Start, confirm, and undo a tournament";
                using (menu = NewMenu())
                {
                    Tourney();
                    int before = host.Commands.Count;
                    Choose("begin");
                    Record(Header()[4] == "Pick at least two players." &&
                        !File.Exists(save), "Require two players");
                    Record(Row("guest")[7] == "Player name", "Expose player text entry");
                    Press("typed", "guest", "P1");
                    Press("typed", "guest", "P2");
                    Press("typed", "guest", "P1");
                    Record(Row("seed0")[2] == "P1" && Row("seed1")[2] == "P2", "Re-entry preserves seed order");
                    Record(!Cup.ValidName("\ud800"), "Reject invalid Unicode in player names");
                    Choose("begin");
                    string started = File.ReadAllText(save);
                    Record(started.Length > 0 &&
                        Header()[3].EndsWith("0 – 0", StringComparison.Ordinal),
                        "Start and save the bracket");

                    PickWinner();
                    Record(Header()[4] == "Record a win for P1?" &&
                        File.ReadAllText(save) == started, "Ask before saving a score");
                    Choose("no");
                    Record(File.ReadAllText(save) == started &&
                        Header()[3].EndsWith("0 – 0", StringComparison.Ordinal),
                        "Decline a score");

                    PickWinner();
                    Choose("yes");
                    Record(Header()[3] == "Winner · P1" &&
                        File.ReadAllText(save) != started, "Confirm and save a score");
                    Choose("undo");
                    Record(Header()[3].EndsWith("0 – 0", StringComparison.Ordinal),
                        "Undo the score");
                    PickWinner();
                    Choose("yes");
                    Record(Header()[3] == "Winner · P1" &&
                        host.Commands.Count == before, "Score again locally");
                }

                stage = "Reopen and clear the tournament";
                using (menu = NewMenu())
                {
                    Tourney();
                    Record(Header()[3] == "Winner · P1", "Reopen the saved winner");
                    Choose("reset");
                    Record(Header()[4] == "Clear this bracket and all its scores?",
                        "Ask before clearing");
                    Choose("no");
                    Record(Header()[3] == "Winner · P1" &&
                        new FileInfo(save).Length > 0, "Decline clearing");
                    Choose("reset");
                    Choose("yes");
                    Record(Row("begin")[2] == "Start Tourney" &&
                        new FileInfo(save).Length == 0, "Confirm clearing");
                }

                stage = "Reopen the cleared tournament";
                using (menu = NewMenu())
                {
                    Tourney();
                    Record(Header()[3] == "Local bracket · 0 of 16 players" &&
                        Row("begin")[2] == "Start Tourney", "Reopen the empty bracket");

                    Choose("format"); Choose("format"); Choose("format");
                    Press("typed", "guest", "P1");
                    Press("typed", "guest", "P2");
                    Choose("begin");
                    PickWinner(); Choose("yes");
                    Choose("end"); Choose("yes");
                    Record(Cup.Load(File.ReadAllText(save)).Finished, "Finish King of the Hill early");
                    File.WriteAllText(save, "changed");
                    Choose("reset"); Choose("yes");
                    Record(File.ReadAllText(save) == "changed", "Preserve externally changed bracket");

                    stage = "Exercise the help, add, voice, settings, chat, and lobby pages";
                    Back();
                    Record(Header()[3].Contains("green stands", StringComparison.Ordinal),
                        "Show watch instructions");
                    Back();
                    Choose("add");
                    Title("Add a Friend");
                    Record(Row("code")[7] == "Your friend's code", "Expose code entry");
                    Choose("copied");
                    Record(Header()[4].StartsWith("No friend code is copied.",
                        StringComparison.Ordinal), "Handle an empty synthetic card");
                    Back();

                    Choose("voice");
                    Title("Voice Chat");
                    Record(Row(ActionFor("Voice Chat"))[3] == "On", "Voice starts on");
                    int voiceBefore = host.Commands.Count;

                    Select("Voice Chat");
                    Record(Header()[4].Contains("Turn off automatic",
                        StringComparison.Ordinal) &&
                        host.Commands.Count == voiceBefore,
                        "Ask before changing automatic voice");

                    Choose("no");
                    Record(host.View.AutoVoice &&
                        host.Commands.Count == voiceBefore,
                        "Preserve automatic voice on decline");

                    Select("Voice Chat");
                    Command("yes", "voiceauto", FriendsView.HangoutState(true, null), yes: false);

                    Record(Row(ActionFor("Voice Chat"))[3] == "Off",
                        "Show confirmed voice state");
                    Back();

                    Choose("settings");
                    Title("Settings");
                    Record(Row("bug")[7] == "What went wrong?", "Offer native bug description input");
                    NoCommand(() => { Press("typed", "bug", "Audio cut out"); Choose("no"); }, "Cancel diagnostics");
                    Press("typed", "bug", "Audio cut out");
                    Command("yes", "bug", "Audio cut out");
                    Command("sound", "sound");
                    Record(Row("sound")[3] == "On", "Show updated sound setting");
                    Choose("chat");
                    Title("Chat on Screen");
                    Record(Row("stays")[3] == "Off", "Chat fades initially");
                    Choose("stays");
                    Record(host.View.GameChat && Row("stays")[3] == "On", "Keep chat on screen");
                    Back();
                    Choose("help");
                    Title("How It Works");
                    Record(Row("Talk")[4].Length > 0, "Show voice help");
                    Back();
                    Back();

                    Choose("lobby");
                    Title("Lobby");
                    Command(ActionFor("Open a Lobby"), "host", "private");
                    Record(!HasAction("Classic Lobby"), "Friends play in Battle Arenas: no Local Wireless lobby here");
                    host.View.Running = "private";
                    string rehost = ActionFor("New Lobby");
                    host.View.GameRevision++;
                    _ = Page();
                    NoCommand(() => Choose(rehost), "Ignore a stale arena replacement after refresh");
                    host.View.Running = "";
                    host.View.CanAgain = true;
                    string again = ActionFor("Last Lobby");
                    host.View.LastRevision++;
                    NoCommand(() => Choose(again), "Stale rejoin cannot open the next lobby");
                    host.View.LastHost = host.View.LastClassic = true;
                    string repeat = ActionFor("Host Again");
                    Record(Row(repeat)[3] == "Classic Lobby", "Label classic hosting on repeat");
                    Command(repeat, "again", "private");
                    host.View.CanAgain = false;
                    Back();
                    host.View.Call = "Ringing";
                    host.View.CallWith = "P2";
                    host.View.CallId = Guid.NewGuid().ToString("N");
                    string answer = ActionFor("P2");
                    host.View.CallId = Guid.NewGuid().ToString("N");
                    NoCommand(() => Choose(answer), "Do not answer the next call from the same person");
                    Command(ActionFor("P2"), "answercall");
                    Record(host.Commands[^1].Id == host.View.CallId, "Answer the displayed call");
                    host.View.Call = host.View.CallWith = "";
                    host.View.CallId = Guid.NewGuid().ToString("N");
                    host.Mic = false;
                    Choose("voice");
                    string mute = ActionFor("My Microphone");
                    host.View.CallId = "";
                    host.View.GroupOn = true;
                    host.Mic = true;
                    Choose(mute);
                    Record(host.Toggles == 0 && host.Mic == true, "Stale call tile cannot unmute a group");
                    host.Mic = null;
                    host.View.GroupOn = false;
                }

                stage = "Recent player actions";
                using (menu = NewMenu())
                {
                    var v = host.View;
                    var row = new FriendRow { Name = "P2", Code = Guid.NewGuid().ToString("N") };
                    v.Recent.Add(row);
                    Open();
                    Choose("add");
                    Choose("recent");
                    v.Blocked.Add(new FriendRow { Name = "P3", Code = row.Code });
                    Record(Row(ActionFor("P2"))[3] != "Y: Add", "Do not offer Add for a blocked address");
                    NoCommand(() => Press("key", "Y", ActionFor("P2")), "Blocked addresses cannot be quick-added");
                    v.Blocked.Clear();
                    row.SteamId = 1;
                    string oldAccount = ActionFor("P2");
                    row.SteamId++;
                    NoCommand(() => Press("key", "Y", oldAccount), "Changed account invalidates the old add action");
                    string recent = ActionFor("P2");
                    Record(Row(recent)[3] == "Y: Add", "Recent player has one-press Add");
                    row.Code = Guid.NewGuid().ToString("N");
                    NoCommand(() => Press("key", "Y", recent), "Changed recent player cannot be added by a stale press");
                    int count = host.Commands.Count;
                    Press("key", "Y", ActionFor("P2"));
                    Record(host.Commands.Count == count + 1 && host.Commands[^1].Op == "save" &&
                        host.Commands[^1].Code == row.Code && host.Commands[^1].SteamId == row.SteamId, "Add the selected recent player only");
                    var saved = new FriendRow { Name = "P2", Code = row.Code, Pending = true };
                    v.Friends.Add(saved);
                    Record(Row(ActionFor("P2"))[3] == "Request sent", "Show outgoing request");
                    Select("P2");
                    Record(Header()[3] == "Request sent", "Pending player details");
                    Back();
                    saved.Pending = false;
                    Record(Row(ActionFor("P2"))[3] == "Friend", "Show friend after acceptance");
                    bool online = v.Online;
                    v.Online = true;
                    saved.State = "IN AN ARENA";
                    Open();
                    const string arena = "go:SEQUENCE_ONLINE_MELEE_ROOM";   // (menu.lua takes it from there)
                    Choose("fP2");
                    Record(Row(arena) is [_, _, "Join", "their arena", ..] && !HasAction("Join their lobby") && Page().Count(l => l[0] == "R" && l[2] == "Join") == 1, "A friend's arena: the game's own menu leads there");
                    NoCommand(() => Choose(arena), "The game's own menu needs no command");
                    Back();
                    Choose("more");
                    Record(Row(arena)[2] == "Battle Arenas" && Page().All(l => l[1] != "arenas"), "No arena list beside the game's own");
                    Back();
                    v.Message = "";
                    v.Online = online;
                    v.Friends.Clear();
                    v.Recent.Clear();
                }

                stage = "Exercise Hang Out voice controls";

                using (menu = NewMenu())
                {
                    var v = host.View;

                    v.Friends.Clear();
                    v.Online = true;
                    v.AutoVoice = false;
                    v.GroupOn = false;
                    v.GroupMuted = false;
                    v.VoiceRoom = "";

                    Open();
                    Choose("hangout");
                    Title("Hang Out");

                    Choose("listen");
                    Title("Listen Through");
                    Choose("slot2");
                    Record(Row("listen")[3] == "Player 3", "Spectator picks an audio perspective");
                    Choose("listen");
                    Choose("flat");
                    Record(Row("listen")[3] == "Normal", "Return to ordinary spectator audio");
                    Record(!HasAction("Join Voice"),
                        "No voice join without a room");

                    v.VoiceRoom = Guid.NewGuid().ToString("N");

                    NoCommand(() => Select("Join Voice"),
                        "Joining waits for confirmation");

                    Record(Header()[4].Contains("automatic voice chat",
                        StringComparison.Ordinal),
                        "Explain automatic voice default change");

                    NoCommand(() => Choose("no"),
                        "Declining join sends nothing");

                    Record(!v.AutoVoice,
                        "Declining preserves explicit automatic voice off");

                    string staleJoin = ActionFor("Join Voice");
                    v.VoiceRoom = Guid.NewGuid().ToString("N");

                    NoCommand(() => Choose(staleJoin),
                        "Reject changed room before redraw");

                    staleJoin = ActionFor("Join Voice");
                    v.VoiceRoom = Guid.NewGuid().ToString("N");
                    _ = Page();

                    NoCommand(() => Choose(staleJoin),
                        "Reject changed room after redraw");

                    Select("Join Voice");
                    v.VoiceRoom = Guid.NewGuid().ToString("N");

                    NoCommand(() => Choose("yes"),
                        "Reject changed room during confirmation");

                    Select("Join Voice");
                    string oldYes = Page()[1][1], oldNo = Page()[2][1];
                    Choose("no");
                    Select("Join Voice");
                    Choose(oldNo);
                    Record(Header()[4].Contains("automatic voice chat"), "Old No cannot dismiss another prompt");
                    NoCommand(() => Choose(oldYes), "Old Yes cannot confirm a new question");
                    v.AutoVoice = true;

                    NoCommand(() => Choose("yes"),
                        "Reject changed default during confirmation");

                    v.AutoVoice = false;

                    VoiceCommandCheck(
                        "Join Voice", "groupjoin", true);

                    // Simulate authoritative state arriving after dispatch.
                    v.AutoVoice = true;
                    v.GroupOn = true;
                    v.GroupMuted = false;

                    Record(!HasAction("Join Voice") &&
                        HasAction("Mute Mic") &&
                        HasAction("Leave Voice"),
                        "Joined room exposes active controls");

                    string staleMute = ActionFor("Mute Mic");
                    v.GroupMuted = true;

                    NoCommand(() => Choose(staleMute),
                        "A stale mute cannot become an unmute");

                    NoCommand(() =>
                    {
                        Select("Unmute Mic");
                        Choose("no");
                    }, "Declining unmute preserves microphone off");

                    Record(v.GroupMuted == true,
                        "Microphone remains muted");

                    Select("Unmute Mic");
                    v.GroupMuted = false;

                    NoCommand(() => Choose("yes"),
                        "Reject stale unmute confirmation");

                    VoiceCommandCheck(
                        "Mute Mic", "groupmute", false);

                    v.GroupMuted = true;

                    VoiceCommandCheck(
                        "Unmute Mic", "groupunmute", true);

                    v.GroupMuted = false;

                    Select("Leave Voice");
                    v.GroupOn = false;
                    v.GroupMuted = false;

                    NoCommand(() => Choose("yes"),
                        "Reject leave after group disappears");

                    v.GroupOn = true;
                    v.GroupMuted = true;

                    VoiceCommandCheck(
                        "Leave Voice", "groupleave", true);

                    v.GroupOn = false;
                    v.GroupMuted = false;

                    Choose("voice");
                    Title("Voice Chat");

                    Back();
                    Title("Hang Out");

                    Back();
                    Title("Friends");

                    NoCommand(() => Press(),
                        "Ignore empty native event");

                    NoCommand(() => Press("typed", "missing"),
                        "Ignore incomplete text event");
                }

                stage = "Exercise explicit reactions and awards";

                using (menu = NewMenu())
                {
                    var v = host.View;

                    v.Friends.Clear();
                    v.Online = true;
                    v.GroupOn = false;
                    v.VoiceRoom = "";
                    v.GroupMuted = false;

                    Open();
                    Choose("hangout");

                    NoCommand(() => Choose("cheers"),
                        "Opening the recipient picker sends nothing");

                    Title("Choose a Friend");

                    Record(!HasAction("P2"),
                        "Empty picker selects nobody");

                    var p2 = new FriendRow
                    {
                        Name = "P2",
                        Code = Guid.NewGuid().ToString("N"),
                        Place = 1,
                        Up = true
                    };

                    v.Friends.Add(p2);
                    Back();
                    p2.Place = 1;
                    p2.Away = false;
                    Choose("cheers");

                    Record(HasAction("P2") &&
                        !HasAction("Wave"),
                        "One online friend still requires selection");

                    NoCommand(() =>
                    {
                        Select("P2");
                        Back();
                    }, "Cancelling message selection sends nothing");

                    Title("Choose a Friend");

                    CheerCheck("Wave", "\U0001F44B");
                    CheerCheck("Applause", "\U0001F44F");
                    CheerCheck("Thumbs Up", "\U0001F44D");

                    CheerCheck("Great Play",
                        "\u2B50 Great play!");

                    CheerCheck("Great Teammate",
                        "\U0001F3C6 Great teammate!");

                    CheerCheck("Good Sport",
                        "\U0001F3C6 Great sportsmanship!");

                    Select("P2");

                    string oldWave = ActionFor("Wave");
                    p2.Up = false;
                    p2.Place = 3;

                    NoCommand(() => Choose(oldWave),
                        "Reject recipient going offline");

                    Back();

                    Record(!HasAction("P2"),
                        "Exclude offline friend");

                    p2.Up = true;
                    p2.Place = 2;
                    p2.Away = true;

                    Record(!HasAction("P2"),
                        "Exclude away friend");

                    p2.Place = 1;
                    p2.Away = false;

                    Select("P2");

                    oldWave = ActionFor("Wave");
                    p2.Code = Guid.NewGuid().ToString("N");

                    NoCommand(() => Choose(oldWave),
                        "Reject same-name replacement");

                    Back();

                    string oldRecipient = ActionFor("P2");
                    p2.Code = Guid.NewGuid().ToString("N");
                    _ = Page();

                    NoCommand(() => Choose(oldRecipient),
                        "Reject stale recipient after redraw");

                    Title("Choose a Friend");

                    p2.Name = "P1";
                    Record(!HasAction("P1"),
                        "Exclude self");

                    p2.Name = "P2";

                    v.Friends.Add(new FriendRow
                    {
                        Name = "p2",
                        Code = Guid.NewGuid().ToString("N"),
                        Up = true,
                        Place = 1
                    });

                    Record(!HasAction("P2") && !HasAction("p2"),
                        "Reject ambiguous friend names");

                    v.Friends.RemoveAt(1);

                    p2.Name = "P2\n";
                    Record(!HasAction("Wave") && HasAction("Nobody online"),
                        "Reject row separator in recipient name");

                    p2.Name = "P2\u001F";
                    Record(!HasAction("Wave") && HasAction("Nobody online"),
                        "Reject field separator in recipient name");

                    p2.Name = "P2\uD800";
                    Record(!HasAction("Wave") && HasAction("Nobody online"),
                        "Reject malformed Unicode recipient");

                    p2.Name = "P2";

                    v.Blocked.Add(new FriendRow { Name = "P2" });

                    Record(!HasAction("P2"),
                        "Exclude blocked friend");

                    v.Blocked.Clear();

                    Select("P2");

                    oldWave = ActionFor("Wave");
                    Back();

                    NoCommand(() => Choose(oldWave),
                        "Old message cannot send after Back");

                    Select("P2");
                    oldWave = ActionFor("Wave");

                    v.Friends.Clear();

                    NoCommand(() => Choose(oldWave),
                        "Reject removed friend");

                    Back();
                    Title("Choose a Friend");

                    Back();
                    Title("Hang Out");

                    Back();
                    Title("Friends");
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
