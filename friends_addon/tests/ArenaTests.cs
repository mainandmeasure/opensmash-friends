// SPDX-License-Identifier: GPL-3.0-or-later
using OpenSmash.FriendsCore;

static class ArenaTests
{
    public static int Run()
    {
        int checks = 0, count = 0;
        void Check(bool ok, string label)
        {
            checks++;
            if (!ok) throw new Exception(label);
        }
        long now = 0;
        const string host = "host", guest = "guest";
        ArenaRoom a = null!, b = null!;
        string last = "";
        a = new(true, (_, word) => b.Receive(host, word), () => now);
        b = new(false, (_, word) => { last = word; a.Receive(guest, word); }, () => now);
        a.Go += () => count++;
        b.Members([host]); a.Members([guest]);
        b.Configure(true, 1);
        a.Configure(true, 2);
        Check(!a.Enabled && !b.Enabled, "guest and bad limit rejected");
        a.Configure(true, 1);
        Check(b.Enabled && b.Limit == 1, "host rules shared");
        void Play(bool early = false)
        {
            a.Fight(0, 2); b.Fight(1, 2);
            if (early) b.Returned();
            a.Returned(); b.Returned();
        }
        Play(true);
        Check(a.Asking && b.Asking, "both asked");
        a.Vote(true); Check(count == 0, "wait for everyone");
        b.Vote(true); Check(count == 1 && !a.Asking && !b.Asking, "unanimous");
        string replay = last;
        Play(); Check(!a.Asking && !b.Asking, "cap");
        Play(); a.Vote(true); a.Receive(guest, replay);
        Check(count == 1 && b.Asking, "no replay");
        b.Vote(false); Check(!b.Asking && count == 1, "veto");
        Play(); now += 10000; b.Vote(true); a.Vote(true); a.Tick(); b.Tick();
        Check(!a.Asking && !b.Asking && count == 1, "silence means no");
        Play(); a.Members([]); b.Vote(true); a.Vote(true);
        Check(count == 1 && !a.Asking, "leave cancels");
        a.Members([guest]); a.Configure(true, 0);
        for (int i = 0; i < 7; i++) { Play(); b.Vote(true); a.Vote(true); }
        Check(count == 8, "unlimited");
        b.Receive("outside", "S05"); b.Receive(host, new string('S', 1000));
        Check(b.Enabled && b.Limit == 0, "outside and oversized ignored");
        foreach (int max in new[] { 3, 5 })
        {
            a.Configure(false, max); Play();
            Check(!a.Asking && !b.Asking, "off");
            a.Configure(true, max);
            int before = count;
            for (int i = 0; i <= max; i++) { Play(); a.Vote(true); b.Vote(true); }
            Check(count == before + max && !a.Asking && !b.Asking, "exact streak limit");
        }
        var peers = new Dictionary<string,ArenaRoom>();
        int restarts = 0;
        var owner = new ArenaRoom(true, (peer, text) => peers[peer].Receive(host, text), () => now);
        foreach (string role in new[] { "left", "right", "watch" })
            peers[role] = new ArenaRoom(false, (_, text) => owner.Receive(role, text), () => now);
        owner.Go += () => restarts++;
        owner.Members(peers.Keys.ToArray());
        foreach (var player in peers.Values) player.Members([host]);
        owner.Configure(true, 3);
        void Watched(bool duplicate)
        {
            owner.Fight(-1, 2);
            peers["left"].Fight(0, 2); peers["right"].Fight(1, 2);
            peers["watch"].Fight(1, 2);
            owner.Returned(new Dictionary<string,int> { ["left"] = 0, ["right"] = duplicate ? 0 : 1 });
            foreach (var player in peers.Values) player.Returned();
            Check(!peers["watch"].Asking && !owner.Asking, "spectators cannot vote");
            peers["left"].Vote(true); peers["watch"].Vote(true);
            Check(restarts == 0, "spectator cannot supply missing vote");
            peers["right"].Vote(true);
        }
        Watched(true); Check(restarts == 0, "ambiguous slots fail closed");
        now += 10001; owner.Tick();
        Watched(false); Check(restarts == 1, "host can watch two verified voters");
        using var voice = new LobbyVoice((_, _) => { });
        var end = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0);
        voice.Refresh(new() { [end] = guest }, false, new() { [end] = Guid.NewGuid().ToString() });
        Check(voice.LevelFor(guest, 25) == 25 && voice.LevelFor(guest, 200) == 25, "volume range");
        Check(voice.LevelFor(host) == 100, "volume belongs to one peer");
        voice.Refresh(new(), false);
        Check(voice.LevelFor(guest) == 100, "volume forgotten on leave");
        uint gathering = (uint)Random.Shared.Next(1, int.MaxValue);
        string code = Guid.NewGuid().ToString("N")[..5].ToUpperInvariant();
        string line = $"[friends lobby] arena ID of gathering {gathering}: {code}";
        Check(ArenaRoom.FromLog(line + "\r\n", gathering) == code, "exact display code");
        Check(ArenaRoom.FromLog(line + "\n", gathering + 1) == "" && ArenaRoom.FromLog(line, gathering) == "", "wrong gathering or incomplete line");
        Check(!ArenaRoom.ValidCode(code + "0") && !ArenaRoom.ValidCode(code[..4] + " ") &&
            ArenaRoom.FromLog("other " + line + "\n", gathering) == "", "no extra characters or embedded log text");
        ArenaAudioTests.Run(Check);
        ArenaPlanTests.Run(Check);
        Console.WriteLine($"Arena: {checks} checks passed");
        return 0;
    }
}
