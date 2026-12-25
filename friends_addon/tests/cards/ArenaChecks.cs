// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System.Reflection;
using System.Runtime.CompilerServices;
using OpenSmash.FriendsCore;

static class ArenaChecks
{
    public static void Run(Assembly app, Action<bool,string> check)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var type = app.GetType("OpenSmash.Launcher.NativeMenu", true)!;
        var host = (NativeChecks.Host)DispatchProxy.Create(app.GetType("OpenSmash.Launcher.IGameMenuHost", true)!, typeof(NativeChecks.Host));
        // No engine startup, game discovery, settings, voice device, or presence socket.
        var engine = host.Arena = (Engine)RuntimeHelpers.GetUninitializedObject(typeof(Engine));
        void Field(string name, object value) => typeof(Engine).GetField(name, flags)!.SetValue(engine, value);
        Field("<Data>k__BackingField", new Friends());
        Field("_silent", Array.Empty<string>());
        var room = new ArenaRoom(true, (_, _) => { });
        Field("<ArenaState>k__BackingField", room);
        using var group = new LobbyVoice((_, _) => { });
        Field("<Group>k__BackingField", group);
        var peer = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0);
        group.Refresh(new() { [peer] = "guest" }, false, new() { [peer] = Guid.NewGuid().ToString() });
        room.Members(["guest"]);
        host.View.Friends.Add(new FriendRow { Name = "guest", Picture = "#face" });
        host.View.Friends.Add(new FriendRow { Name = "away" });
        using var menu = (IDisposable)Activator.CreateInstance(type, host)!;
        void Press(params string[] words) => type.GetMethod("Pressed", flags)!.Invoke(menu, [words]);
        void Pick(string key) => Press("choose", key);
        string[][] Rows() => ((string)type.GetMethod("Text", flags)!.Invoke(menu, null)!).Split('\n').Skip(1).Select(s => s.Split('\x1f')).ToArray();
        bool Has(string label) => Rows().Any(r => r[2] == label);
        Press("open", "arena");
        check(Has("Player List") && Has("Rematch") && Has("Copy Room ID") && Has("Soundboard") && !Has("Kick"), "arena pages");
        Pick("people");
        var row = Rows().Single(r => r[2] == "guest");
        check(!Has("away") && Has("Add Friend") && row[^1].StartsWith("#face"), "in-room picture and Add Friend only");
        Pick(row[1]);
        Pick("mute"); Pick("volume");
        check(engine.Silent.Contains("guest") && group.LevelFor("guest") == 25 && Has("Invite"), "personal controls");
        Press("back"); Press("back"); Pick("sounds");
        check(Rows().Length == 10 && Has("Victory Song") && Has("Mute sounds"), "eight sounds plus song and mute");
        Pick("song"); check(Has("Use Copied WAV"), "song picker stays in menu");
        Press("back"); Press("back"); Pick("rules"); Pick("toggle"); Pick("limit");
        check(room.Enabled && room.Limit == 5, "host sets rules");
        Press("back");
        room.Fight(0, 2); room.Returned();
        void Frame() => type.GetMethod("ArenaTick", flags)!.Invoke(menu, [1, 0, true]);
        Frame();
        check((string)type.GetProperty("Title")!.GetValue(menu)! == "Rematch?" &&
            Rows()[(int)type.GetProperty("Chosen")!.GetValue(menu)!][2] == "No", "default is No");
        Pick("no"); Frame();
        check(!room.Asking, "veto closes vote");
        Field("<ArenaState>k__BackingField", new ArenaRoom(false, (_, _) => { }));
        Press("open", "arena");
        check(!Has("Rematch") && !Has("Kick"), "guest cannot change host rules");
    }
}
