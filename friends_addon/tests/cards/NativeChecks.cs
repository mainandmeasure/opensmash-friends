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

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
                case "get_View": return View;
                case "get_Muted": return null;
                case "get_Devices": return ("", "");
                case "get_ChatStays": return _stays;
                case "set_ChatStays": _stays = (bool)args![0]!; return null;
                case "CopiedCard": return ("", "", 0UL);
                case "Do":
                    var command = (FriendsCommand)args![0]!;
                    Commands.Add(command);
                    if (command.Op == "voiceauto") View.AutoVoice = command.Yes;
                    if (command.Op == "sound") View.Sound = !View.Sound;
                    return null;
                default: throw new InvalidOperationException();
            }
        }
    }

    public static void Run(Assembly app, string tempDir, Action<bool, string> check)
    {
        const BindingFlags instance =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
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
                void Choose(string key) => Press("choose", key);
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
                    Choose("watch");
                    Record(Header()[4].Contains("green stands", StringComparison.Ordinal),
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
                    Record(Row("voiceauto")[3] == "On", "Voice starts on");
                    Command("voiceauto", "voiceauto", yes: false);
                    Record(Row("voiceauto")[3] == "Off", "Show updated voice state");
                    Back();

                    Choose("settings");
                    Title("Settings");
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
                    Command("host", "host", "private");
                    Command("classic", "classic");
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
