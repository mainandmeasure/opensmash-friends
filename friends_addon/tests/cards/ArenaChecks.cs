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

        // ---- while you wait: Training, a side match, the tournament
        void Plan(ArenaPlan plan) => Field("<Plan>k__BackingField", plan);
        bool Buttons(params string[] all) => all.All(Has);
        string Under() => (string)type.GetProperty("Under")!.GetValue(menu)!;
        var told = new List<string>();
        var guest = new ArenaPlan(false, "P1", (to, word) => told.Add(to + ":" + word));
        guest.Members(["guest", "third"], "guest");
        Plan(guest);
        Press("open", "arena");
        check(Buttons("Training While You Wait", "Undercard", "Tournament"), "who waits has all three");
        Pick("under");
        row = Rows().Single(r => r[6] == "Ask");
        check(row[2] == "third", "a side match with who waits, not with the arena's host");
        Pick(row[1]);
        check(told[^1] == "third:?" && Under() == "Asking third" && Rows().All(r => r[6] != "Ask"), "asked once");
        Press("back");
        check(!Has("Training While You Wait"), "one thing at a time");
        guest = new ArenaPlan(false, "P1", (to, word) => told.Add(to + ":" + word));
        guest.Members(["guest", "third"], "guest"); guest.Fight();
        Plan(guest);
        Press("open", "arena");
        check(!Has("Training While You Wait") && !Has("Undercard") && Has("Tournament"), "not for who is in the ring");
        guest.Hear("guest", "W"); guest.Hear("third", "?");
        Press("open", "arena"); Frame();
        check((string)type.GetProperty("Title")!.GetValue(menu)! == "Side Match?" && Rows()[(int)type.GetProperty("Chosen")!.GetValue(menu)!][2] == "No", "a side match asks, No is chosen first");
        Pick("yes");
        check(told[^1] == "third:Y", "yes goes back");
        var owner = new ArenaPlan(true, "P1", (to, word) => told.Add(to + ":" + word));
        owner.Members(["guest", "third"], "");
        Plan(owner);
        Press("open", "arena"); Pick("cup"); Pick("start");
        check(owner.Now != null && Under().StartsWith("Now: ") && Rows().Count(r => r[2].Contains(" vs ")) == 2 && Buttons("Undo", "End"), "three players: two matches");
        string who = Rows().First(r => r[2].EndsWith(" won"))[2];
        Pick(Rows().First(r => r[2] == who)[1]);
        Pick(Rows().First(r => r[2].EndsWith(" won"))[1]);
        check(Under().EndsWith("wins the tournament!") && Rows().All(r => !r[2].EndsWith(" won")), "one press for each result, and it ends");
        Field("<Plan>k__BackingField", null!);
        Press("open", "myarena"); Pick("cup");
        check(!Has("On This PC"), "the game's own bracket: only from its main menu");
        type.GetProperty("Scene")!.SetValue(menu, "MainMenuScene");
        Press("open", "myarena"); Pick("cup");
        check(Has("On This PC"), "there it is");
    }
}
