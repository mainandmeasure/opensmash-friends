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
        public bool Mic = true, Funny = true, Discord = true;
        public bool Arrives = true;
        public int Volume = 100, Asked;
        public readonly List<string> Invited = new();
        public List<(string, string, bool)> Friends = new() { ("Kim", "In a Battle Arena", true), ("Sam", "Online", false), ("Alexandra the Great", "Playing Mario Kart World", false) };
        protected override object? Invoke(MethodInfo? m, object?[]? a)
        {
            switch (m!.Name)
            {
                case "get_Quick": return Activator.CreateInstance(_state, Mic, Volume, Funny, Discord, Friends);
                case "QuickMic": Mic = (bool)a![0]!; Asked++; break;
                case "QuickVolume": Volume = (int)a![0]!; Asked++; break;
                case "QuickFunny": Funny = (bool)a![0]!; Asked++; break;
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
        int At() => (int)type.GetProperty("At", All)!.GetValue(rows)!;
        bool People() => (bool)type.GetProperty("InPeople", All)!.GetValue(rows)!;
        type.GetMethod("Open", All)!.Invoke(rows, null);
        check(At() == 0 && Press("Yes") && !host.Mic, "It opens on the microphone, and one press mutes it");
        check(Press("Left") && !host.Mic && host.Asked == 1 && Press("Right") && host.Mic, "Left is off, right is on, twice is no change");
        check(Press("Up") && At() == 0, "Nothing above the first row");
        Press("Down Yes"); check(host.Volume == 100, "A press on the volume does nothing");
        Press("Right Right Right"); check(host.Volume == 200, "Louder ends at the loudest");
        Press("Left Left Left Left Left Left"); check(host.Volume == 0, "Quieter ends at silent");
        host.Volume = 300; Press("Left"); check(host.Volume == 150, "A volume of the old settings counts as the nearest step"); host.Volume = 100;
        Press("Down Yes"); check(!host.Funny, "Funny voices off");
        Press("Down Left"); check(!host.Discord, "Discord hears nothing in matches");
        Press("Down Down Down"); check(At() == 4, "Nothing below the last row");
        Press("Yes"); check(People(), "Play Together shows the friends");
        Press("Yes"); check(host.Invited.Count == 0, "Who is here already is not invited");
        Press("Down Yes Yes Yes"); check(host.Invited.SequenceEqual(new[] { "Sam" }), "One invite, however often it is pressed");
        host.Arrives = false; Press("Down Yes Yes"); check(host.Invited.Count == 3, "An invite that did not arrive can be pressed again"); host.Arrives = true;
        host.Friends.Insert(0, ("Zoe", "Online", false)); Press("Yes"); check(host.Invited.Count == 4 && host.Invited[3].StartsWith("Alex"), "Somebody comes: the chosen friend stays the chosen one");
        host.Friends.RemoveAt(3); Press("Up Down"); Press("Up"); host.Friends.RemoveAt(1); host.Invited.Clear();
        host.Friends.Clear(); host.Friends.Add(("Bo", "Online", false)); Press("Yes"); check(host.Invited.Count == 0, "The chosen friend is gone: nobody else gets the invite");
        Press("Yes"); check(host.Invited.SequenceEqual(new[] { "Bo" }), "The next press is for the one who is shown now");
        Press("Left"); check(!People(), "Left goes back");
        host.Friends.Clear(); Press("Yes Down Yes"); check(!People(), "Nobody online: a press goes back");
        check(!Press("Back"), "Back closes it");
        var soft = app.GetType("OpenSmash.Launcher.Chime", true)!.GetMethod("Softly", All)!;
        byte[] wave = new byte[44 + 8];
        BitConverter.GetBytes(0x46464952).CopyTo(wave, 0); BitConverter.GetBytes(0x45564157).CopyTo(wave, 8); BitConverter.GetBytes(0x20746d66).CopyTo(wave, 12);
        wave[16] = 16; wave[20] = 1; wave[22] = 1; wave[34] = 16; BitConverter.GetBytes(0x61746164).CopyTo(wave, 36); wave[40] = 8;
        foreach (var (v, i) in new short[] { 32000, -16000, 100, 0 }.Select((v, i) => (v, i))) BitConverter.GetBytes(v).CopyTo(wave, 44 + 2 * i);
        var quiet = (byte[])soft.Invoke(null, new object[] { wave })!;
        check(BitConverter.ToInt16(quiet, 44) is > 3500 and < 3700 && BitConverter.ToInt16(quiet, 46) is < -1750 and > -1850, "A loud notice becomes a quiet one, its shape stays");
        check(soft.Invoke(null, new object[] { new byte[60] }) == null, "What is no WAV is not played as one");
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
        Console.WriteLine($"mic {host.Mic} volume {host.Volume} funny {host.Funny} discord {host.Discord} invited {string.Join(",", host.Invited)}");
        return 0;
    }
}
