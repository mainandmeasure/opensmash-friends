// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Collections.Generic;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

/// <summary>the quick menu: what each button does in it, and (with a game's number) it as it looks in that game</summary>
public static class QuickChecks
{
    const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static Type _state = null!;

    public class Host : DispatchProxy
    {
        public bool Mic = true, Funny = true;
        public bool Arrives = true;
        public bool? Discord = true;
        public string Invite = "", Answer = "";
        public int Volume = 100, Asked, MicAt, Picked;
        public string[] Mics = { "Automatic: Shure MV6", "Shure MV6", "Parsec Virtual Audio", "NVIDIA Broadcast" };
        public string Wrong = "";
        public readonly List<string> Silent = new();
        public readonly List<string> Invited = new();
        public List<(string, string, bool)> Friends = new() { ("Kim", "In a Battle Arena", true), ("Sam", "Online", false), ("Alexandra the Great", "Playing Mario Kart World", false) };
        protected override object? Invoke(MethodInfo? m, object?[]? a)
        {
            switch (m!.Name)
            {
                case "get_Quick":
                    var s = Activator.CreateInstance(_state, Mic, Volume, Funny, Friends)!;
                    foreach (var (what, value) in new (string, object)[] { ("Mics", Mics), ("MicAt", MicAt), ("MicWrong", Wrong), ("Level", 3), ("Discord", Discord!), ("Invite", Invite), ("InviteFrom", "Kim"), ("Silent", Silent.ToArray()) }) _state.GetProperty(what)!.SetValue(s, value);
                    return s;
                case "QuickMicrophone": MicAt = (int)a![0]!; Picked++; break;
                case "QuickSilence": if ((bool)a![1]!) Silent.Add((string)a[0]!); else Silent.Remove((string)a[0]!); break;
                case "QuickMic": Mic = (bool)a![0]!; Asked++; break;
                case "QuickVolume": Volume = (int)a![0]!; Asked++; break;
                case "QuickFunny": Funny = (bool)a![0]!; Asked++; break;
                case "QuickAnswer": Answer += a![0] + ":" + a[1] + " "; break;
                case "QuickDiscord": Discord = (bool)a![0]!; Asked++; break;
                case "QuickInvite": Invited.Add((string)a![0]!); return System.Threading.Tasks.Task.FromResult(Arrives);
                case "get_QuickButton": return "+";
                case "get_QuickLabels": return false;
            }
            return null;
        }
    }

    static Host Make(Assembly app)
    {
        _state = app.GetType("OpenSmash.Launcher.QuickState", true)!;
        return (Host)DispatchProxy.Create(app.GetType("OpenSmash.Launcher.IQuickHost", true)!, typeof(Host));
    }

    public static void Run(Assembly app, Action<bool, string> check)
    {
        var host = Make(app);
        var type = app.GetType("OpenSmash.Launcher.QuickRows", true)!;
        var key = app.GetType("OpenSmash.Launcher.QuickKey", true)!;
        object rows = Activator.CreateInstance(type, All, null, new object[] { host }, null)!;
        bool Press(string keys) { bool stays = true; foreach (var k in keys.Split(' ')) stays = (bool)type.GetMethod("Press", All)!.Invoke(rows, new[] { Enum.Parse(key, k) })!; return stays; }
        void Tick(bool now) => type.GetMethod("Tick", All)!.Invoke(rows, new object[] { now });
        int At() => (int)type.GetProperty("At", All)!.GetValue(rows)!;
        bool People() => (bool)type.GetProperty("InPeople", All)!.GetValue(rows)!;
        type.GetMethod("Open", All)!.Invoke(rows, null);
        check(At() == 0 && Press("Yes") && !host.Mic, "It opens on the microphone, and one press mutes it");
        check(Press("Left") && !host.Mic && host.Asked == 1 && Press("Right") && host.Mic, "Left is off, right is on, twice is no change");
        check(Press("Up") && At() == 0, "Nothing above the first row");
        Press("Down Right"); check(host.Picked == 0, "The next microphone is shown, not opened yet");
        Press("Right Right"); Tick(true); check(host.MicAt == 3 && host.Picked == 1, "Three steps open one microphone: the one they stopped at");
        Press("Right"); Tick(true); check(host.MicAt == 0, "After the last one comes the one by itself");
        Press("Left"); host.Mics = new[] { "Automatic: Shure MV6", "Shure MV6" }; Tick(true); check(host.MicAt == 0 && host.Picked == 2, "A microphone that is pulled out meanwhile is not opened");
        host.Mics = Array.Empty<string>(); Press("Yes"); Tick(true); check(host.Picked == 2, "No microphone: nothing happens");
        Press("Down Yes"); check(host.Volume == 100, "A press on the volume does nothing");
        Press("Right Right Right"); check(host.Volume == 200, "Louder ends at the loudest");
        Press("Left Left Left Left Left Left"); check(host.Volume == 0, "Quieter ends at silent");
        host.Volume = 300; Press("Left"); check(host.Volume == 150, "A volume of the old settings counts as the nearest step"); host.Volume = 100;
        Press("Down Yes"); check(!host.Funny, "Funny voices off");
        int asked = host.Asked; Press("Down Yes"); check(host.Discord == false && host.Asked == asked + 1, "Discord does not hear the player: one press of its button");
        Press("Left"); check(host.Asked == asked + 1, "Off already: it is not pressed again"); Press("Right"); check(host.Discord == true, "and on again");
        host.Discord = null; Press("Yes Left Right"); check(host.Asked == asked + 2, "Discord is closed: nothing is pressed"); host.Discord = true;
        Press("Down Down Down"); check(At() == 5, "Nothing below the last row");
        Press("Yes"); check(People(), "Play Together shows the friends");
        Press("Yes"); check(host.Invited.Count == 0 && host.Silent.SequenceEqual(new[] { "Kim" }), "Who is here already is not invited but muted"); Press("Yes"); check(host.Silent.Count == 0, "and heard again");
        Press("Down Yes Yes Yes"); check(host.Invited.SequenceEqual(new[] { "Sam" }), "One invite, however often it is pressed");
        host.Arrives = false; Press("Down Yes Yes"); check(host.Invited.Count == 3, "An invite that did not arrive can be pressed again"); host.Arrives = true;
        host.Friends.Insert(0, ("Zoe", "Online", false)); Press("Yes"); check(host.Invited.Count == 4 && host.Invited[3].StartsWith("Alex"), "Somebody comes: the chosen friend stays the chosen one");
        host.Friends.RemoveAt(3); Press("Up Down"); Press("Up"); host.Friends.RemoveAt(1); host.Invited.Clear();
        host.Friends.Clear(); host.Friends.Add(("Bo", "Online", false)); Press("Yes"); check(host.Invited.Count == 0, "The chosen friend is gone: nobody else gets the invite");
        Press("Yes"); check(host.Invited.SequenceEqual(new[] { "Bo" }), "The next press is for the one who is shown now");
        Press("Left"); check(!People(), "Left goes back");
        host.Friends.Clear(); Press("Yes Down Yes"); check(!People(), "Nobody online: a press goes back");
        check(!Press("Back"), "Back closes it");
        void Open() => type.GetMethod("Open", All)!.Invoke(rows, null);
        bool mic = host.Mic; host.Invite = "i1"; Open(); check(!Press("Yes") && host.Answer == "i1:True " && host.Mic == mic, "Opened while an invite waits: one press joins, and the menu closes");
        host.Answer = ""; Open(); check(!Press("Down Yes") && host.Answer == "i1:False ", "One down is Decline");
        host.Answer = ""; Open(); host.Invite = "i2"; check(Press("Yes") && host.Answer == "" && host.Mic == mic, "Another invite came meanwhile: that press answers neither");
        Open(); host.Invite = ""; check(Press("Yes") && host.Answer == "" && host.Mic == mic, "The invite ended meanwhile: the press does nothing else");
        host.Invite = "i3"; type.GetProperty("Match", All)!.SetValue(rows, true); Open(); check(Press("Yes") && host.Answer == "" && host.Mic != mic, "In a match nobody is pulled out: the usual menu"); type.GetProperty("Match", All)!.SetValue(rows, false); host.Invite = "";
        var device = app.GetType("OpenSmash.Launcher.SoundDevice", true)!;
        var auto = device.GetMethods(All).Single(m => m.Name == "Auto" && m.GetParameters().Length == 2);
        string Best(int own, params string[] names)
        {
            var all = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(device))!;
            for (int i = 0; i < names.Length; i++) all.Add(Activator.CreateInstance(device, (uint)i, "id" + i, names[i]));
            return auto.Invoke(null, new object[] { all, own }) is { } d ? (string)device.GetProperty("Name")!.GetValue(d)! : "";
        }
        check(Best(0, "Microphone (Parsec Virtual Audio)", "Stereo Mix (Card)", "Microphone (2- Shure MV6)") == "Microphone (2- Shure MV6)", "Parsec's silent microphone is passed over by itself");
        check(Best(2, "Microphone (Shure MV6)", "Stereo Mix (Card)", "Microphone (NVIDIA Broadcast)") == "Microphone (NVIDIA Broadcast)", "A real one that Windows uses stays");
        check(Best(0, "Microphone (Parsec Virtual Audio)") == "Microphone (Parsec Virtual Audio)" && Best(-1) == "", "Parsec when there is no other, and none is none");
        var shorter = device.GetMethod("Short", All)!;
        check((string)shorter.Invoke(null, new object[] { "Microphone (2- Shure MV6)" })! == "Shure MV6" && (string)shorter.Invoke(null, new object[] { "Headset" })! == "Headset", "A microphone has the name on its box");
        var soft = app.GetType("OpenSmash.Launcher.Chime", true)!.GetMethod("Softly", All)!;
        byte[] wave = new byte[44 + 8];
        BitConverter.GetBytes(0x46464952).CopyTo(wave, 0); BitConverter.GetBytes(0x45564157).CopyTo(wave, 8); BitConverter.GetBytes(0x20746d66).CopyTo(wave, 12);
        wave[16] = 16; wave[20] = 1; wave[22] = 1; wave[34] = 16; BitConverter.GetBytes(0x61746164).CopyTo(wave, 36); wave[40] = 8;
        foreach (var (v, i) in new short[] { 32000, -16000, 100, 0 }.Select((v, i) => (v, i))) BitConverter.GetBytes(v).CopyTo(wave, 44 + 2 * i);
        var quiet = (byte[])soft.Invoke(null, new object[] { wave })!;
        check(BitConverter.ToInt16(quiet, 44) is > 3500 and < 3700 && BitConverter.ToInt16(quiet, 46) is < -1750 and > -1850, "A loud notice becomes a quiet one, its shape stays");
        check(soft.Invoke(null, new object[] { new byte[60] }) == null, "What is no WAV is not played as one");
    }

    /// <summary>stands for Discord's button</summary>
    public class Button : DispatchProxy
    {
        public bool? Muted = false;
        public int Presses, Slow;
        protected override object? Invoke(MethodInfo? m, object?[]? a)
        {
            if (Slow > 0) System.Threading.Thread.Sleep(Slow);
            if (m!.Name == "Set" && Muted != null && Muted != (bool)a![0]!) { Muted = (bool)a[0]!; Presses++; }
            return Muted;
        }
    }

    public static void Discord(Assembly app, string folder, Action<bool, string> check)
    {
        var button = (Button)DispatchProxy.Create(app.GetType("OpenSmash.Launcher.IDiscordButton", true)!, typeof(Button));
        var type = app.GetType("OpenSmash.Launcher.DiscordSwitch", true)!;
        string file = System.IO.Path.Combine(folder, "discordbutton.txt");
        object New() => Activator.CreateInstance(type, button, file)!;
        object it = New();
        void Do(string what, params object[] with) => type.GetMethod(what)!.Invoke(it, with);
        bool? Says() => (bool?)type.GetProperty("Muted")!.GetValue(it);
        void Wait() { System.Threading.Thread.Sleep(60 + 4 * button.Slow); }
        check(Says() == null, "Not looked yet: nothing is said"); Do("Look"); Wait(); check(Says() == false && button.Presses == 0, "A look presses nothing");
        button.Slow = 80; Do("Set", true); check(Says() == true, "The switch shows it at once"); Wait(); check(button.Muted == true && button.Presses == 1, "Muted with one press");
        Do("End"); Wait(); check(button.Muted == false && button.Presses == 2, "The game is closed: Discord hears again"); Do("End"); Wait(); check(button.Presses == 2, "once");
        button.Muted = true; Do("Look"); Wait(); Do("End"); Wait(); check(button.Muted == true && button.Presses == 2, "What the player muted in Discord stays muted");
        Do("Set", true); Wait(); Do("End"); Wait(); check(button.Presses == 2, "also when the switch says the same"); Do("Set", false); Wait(); check(button.Muted == false && button.Presses == 3, "until they open it");
        Do("Set", true); Do("Set", false); Do("Set", true); Wait(); Wait(); check(button.Muted == true && button.Presses is 4 or 6, "Pressed quickly: it ends where the switch is"); int n = button.Presses;
        it = New(); Do("End"); Wait(); check(button.Muted == false && button.Presses == n + 1, "Friends ended without a goodbye: the next one opens it");
        Do("Set", true); Wait(); button.Muted = false; Do("Look"); Wait(); button.Muted = true; n = button.Presses; Do("End"); Wait(); check(button.Presses == n, "Opened and muted anew in Discord: that mute is the player's");
        button.Muted = null; Do("Set", true); Wait(); check(Says() == null && !System.IO.File.Exists(file), "Discord is closed: the switch goes back to nothing");
    }

    /// <summary>in that game, for so long: keys come from the game's side</summary>
    public static int Live(Assembly app, string folder, int game, int seconds)
    {
        var host = Make(app);
        var type = app.GetType("OpenSmash.Launcher.GameHud", true)!;
        using var hud = (IDisposable)Activator.CreateInstance(type, folder, true, (Func<int>)(() => game), (Func<string>)(() => "off"), (Action<string>)(_ => { }), (Func<bool>)(() => false),
            (Func<int, bool, List<(string, int, int)>>)((_, _) => new()), (Func<int>)(() => 0), (Func<string>)(() => "switchpro"))!;
        type.GetProperty("Quick")!.SetValue(hud, host);
        type.GetProperty("Learned")!.SetValue(hud, System.IO.Path.Combine(folder, "never", "quickmenu.txt"));
        var end = new System.Windows.Forms.Timer { Interval = seconds * 1000 };
        end.Tick += (_, _) => Application.ExitThread();
        end.Start();
        Application.Run();
        Console.WriteLine($"mic {host.Mic} volume {host.Volume} funny {host.Funny} invited {string.Join(",", host.Invited)}");
        return 0;
    }
}
