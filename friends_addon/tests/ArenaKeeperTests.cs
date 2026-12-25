// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using OpenSmash.FriendsCore;
using static OpenSmash.FriendsCore.ArenaKeeper;

static class ArenaKeeperTests
{
    static readonly string Room = Random.Shared.Next(1, int.MaxValue) + "|" + Ticket();
    static readonly string Other = Random.Shared.Next(1, int.MaxValue) + "|" + Ticket();
    static readonly string Host = Ticket(), First = Ticket(), Second = Ticket(), Third = Ticket(), Fourth = Ticket();
    static Peer In(string room) => new(room, true, true);
    static string Word(string kind, string ticket) => "1|" + Room + "|" + kind + "|" + ticket;

    sealed class Inbox : ITalkShell
    {
        public int Count;
        public void Said(string friend, ChatLine line) => Count++;
        public void ChatChanged() { }
        public void CallChanged(string friend, CallState state) { }
        public Action<byte[]>? OpenSound(Action<byte[]> send) => throw new InvalidOperationException();
        public void CloseSound() => throw new InvalidOperationException();
    }

    public static int Run()
    {
        int count = 0, failed = 0;
        void Check(bool ok, string label)
        {
            count++;
            if (!ok) { failed++; Console.WriteLine("FAIL " + label); }
        }
        var moves = new List<Walk>();
        bool Menu(Walk w) { moves.Add(w); return true; }
        bool Match(Walk w) => false;
        var peers = new Dictionary<string, Peer> { [Host] = In(Room) };
        ArenaKeeper Guest()
        {
            var g = new ArenaKeeper();
            g.Expect(false, Host, 1);
            g.Step(2, Room, peers, true, Menu);
            return g;
        }
        var guest = Guest();
        guest.Step(10, "", peers, true, Menu);
        guest.Step(3010, "", peers, true, Match);
        Check(guest.Returning && moves.Count == 0, "waits through a fight");
        guest.Step(4010, "", peers, true, Menu);
        guest.Step(5010, "", peers, true, Menu);
        Check(moves.SequenceEqual(new[] { new Walk(false, Host) }), "one return even with an old host");
        moves.Clear();
        var world = new Dictionary<string, Peer> { [Host] = In(Room) };
        var slow = new ArenaKeeper();
        slow.Expect(false, Host, 1);
        slow.Step(2, Room, world, true, Menu);
        string own = slow.Drain().Single(l => l.Text.Contains("|member|")).Text.Split('|')[^1];
        slow.Hear(Host, Ticket(), Word("next", own), 10, world);
        world[Host] = In("");
        for (long t = 1000; t <= 40000; t += 1000) slow.Step(t, Room, world, true, Menu);
        slow.Step(41000, "", world, true, Menu);
        slow.Step(44000, "", world, true, Menu);
        Check(moves.SequenceEqual(new[] { new Walk(true, "") }), "the next host reads the error for forty seconds, and still opens the new arena");
        moves.Clear();
        guest = Guest();
        guest.Drain();
        guest.Step(1000, "", peers, true, Menu, false, false);
        guest.Step(5000, "", peers, true, Menu, false, false);
        Check(!guest.Pending && moves.Count == 0, "who left themselves is not brought back");
        guest.Step(13000, "", peers, true, Menu, false, false);
        guest.Step(14000, "", peers, true, Menu, false, true);
        Check(guest.Drain().Any(l => l.Text.Contains("|leave|")) && moves.Count == 0, "and their place is free");
        guest = Guest();
        guest.Step(1000, "", peers, true, Menu, false, false);
        guest.Step(5000, "", peers, true, Menu, false, true);
        Check(moves.SequenceEqual(new[] { new Walk(false, Host) }), "the game showed an error: back in");
        moves.Clear();
        guest = Guest();
        string me = guest.Drain().Single().Text.Split('|')[^1];
        guest.Hear(Host, Ticket(), Word("next", me), 500, peers);
        guest.Step(1000, "", peers, true, Match, false, true);
        guest.Hear(Host, Ticket(), Word("open", Ticket()), 15000, peers);
        guest.Step(20000, "", peers, true, Menu, false, true);
        Check(moves.SequenceEqual(new[] { new Walk(false, Host) }), "back after twenty seconds, to a host who is still there");
        moves.Clear();
        guest = Guest();
        guest.Hear(Host, Ticket(), Word("next", guest.Drain().Single().Text.Split('|')[^1]), 500, peers);
        guest.Step(1000, "", peers, true, Menu, false, false);
        guest.Step(30000, "", peers, true, Menu, false, false);
        guest.Step(31000, "", peers, true, Menu, false, false);
        Check(moves.Count == 0 && !guest.Pending, "who left themselves opens no arena either");
        var byHand = new ArenaKeeper();
        byHand.Step(2, Room, peers, true, Menu);
        byHand.Drain();
        byHand.Step(5010, Room, peers, true, Menu, true);
        Check(!byHand.Guest && byHand.Drain().Any(l => l.Text.Contains("|next|")), "who opened it in the game's own menu keeps it");
        guest = Guest();
        guest.Cancel();
        guest.Step(10, "", peers, true, Menu);
        guest.Step(4010, "", peers, true, Menu);
        Check(!guest.Returning && moves.Count == 0, "deliberate leave");
        guest = Guest();
        guest.Step(10, "", peers, true, Menu);
        guest.Cancel();
        guest.Step(4010, "", peers, true, Menu);
        Check(!guest.Pending && moves.Count == 0, "B during the card");
        guest = Guest();
        guest.Step(10, "", peers, true, Menu);
        guest.Step(60010, "", peers, true, Menu);
        Check(!guest.Pending && moves.Count == 0, "return expires exactly at sixty seconds");
        guest = Guest();
        guest.Step(10, "", peers, true, Menu);
        peers.Clear();
        guest.Step(4010, "", peers, true, Menu);
        Check(!guest.Pending && moves.Count == 0, "blocked during return");
        peers[Host] = In(Room);
        var q = new ArenaKeeper();
        Check(!q.Hear(First, Ticket(), Word("full", Ticket()), 1, peers), "liar outside the friend list");
        Check(!q.Hear(Host, Ticket(), "0|" + Room + "|full|" + Ticket(), 1, peers) &&
              !q.Hear(Host, Ticket(), new string('x', 65), 1, peers) &&
              !q.Hear(Host, Ticket(), Word("full", "x"), 1, peers) && !q.Queue(Host, Room, 2), "old versions and malformed words");
        Check(q.Hear(Host, Ticket(), Word("full", Ticket()), 1, peers) && q.Queue(Host, Room, 2), "full arena offers waiting");
        q.Step(3, "", peers, false, Menu);
        var request = q.Drain().Single();
        Check(!q.Hear(Host, Ticket(), Word("go", Ticket()), 4, peers), "offer bound to waiting ticket");
        q.Cancel();
        Check(q.Drain().Single().Text.Contains("|cancel|") && !q.Hear(Host, Ticket(), request.Text.Replace("|wait|", "|go|"), 5, peers), "cancel rejects late offers");
        q.Queue(Host, Room, 6);
        q.Step(600006, "", peers, false, Menu);
        Check(!q.Pending && moves.Count == 0, "ten minute cap");
        q.Hear(Host, Ticket(), Word("full", Ticket()), 700000, peers);
        q.Queue(Host, Room, 700001);
        q.Step(700002, "", peers, false, Menu);
        var wait = q.Drain().Single(x => x.Text.Contains("|wait|"));
        q.Hear(Host, Ticket(), wait.Text.Replace("|wait|", "|go|"), 700003, peers);
        q.Step(700004, "", peers, false, Match);
        q.Step(700005, "", peers, false, Menu);
        q.Step(700006, "", peers, false, Menu);
        Check(moves.SequenceEqual(new[] { new Walk(false, Host) }) && !q.Pending, "one automatic join on offer");
        moves.Clear();

        var crowd = new Dictionary<string, Peer> { [First] = In(Room), [Second] = In(Room), [Third] = In(""), [Fourth] = In("") };
        var host = new ArenaKeeper(3);
        host.Expect(true, "", 1);
        host.Step(2, Room, crowd, true, Menu);
        Check(host.Drain().Count(x => x.Text.Contains("|full|")) == 4, "host advertises full");
        string ticket = Ticket(), later = Ticket(), envelope = Ticket();
        host.Hear(Third, envelope, Word("wait", ticket), 3, crowd);
        host.Hear(Fourth, Ticket(), Word("wait", later), 4, crowd);
        host.Hear(Third, envelope, Word("wait", ticket), 5, crowd);
        crowd[First] = crowd[Second] = In("");
        for (long t = 10; t < 60010; t += 5000)
        {
            host.Hear(Third, Ticket(), Word("wait", ticket), t, crowd);
            host.Hear(Fourth, Ticket(), Word("wait", later), t, crowd);
            host.Step(t, Room, crowd, true, Menu);
            Check(!host.Drain().Any(x => x.Text.Contains("|go|")), "two dropouts keep their places");
        }
        host.Step(60010, Room, crowd, true, Menu);
        Check(host.Drain().Where(x => x.Text.Contains("|go|")).Select(x => x.To).SequenceEqual(new[] { Third, Fourth }),
            "two places released in arrival order with no repeat");
        host = new ArenaKeeper(2);
        host.Expect(true, "", 1);
        host.Step(2, Room, crowd, true, Menu);
        host.Drain();
        host.Hear(Third, Ticket(), Word("wait", ticket), 5, crowd);
        host.Hear(Fourth, Ticket(), Word("wait", later), 6, crowd);
        host.Step(7, Room, crowd, true, Menu);
        Check(host.Drain().Single(x => x.Text.Contains("|go|")).To == Third, "one opening cannot go to both");
        host.Hear(Third, Ticket(), Word("cancel", ticket), 8, crowd);
        Check(!host.Hear(Third, Ticket(), Word("wait", ticket), 9, crowd), "late request cannot undo a cancellation");
        host.Step(10, Room, crowd, true, Menu);
        Check(host.Drain().Single(x => x.Text.Contains("|go|")).To == Fourth, "cancel releases the offer immediately");
        crowd[Second] = In("") with { Share = false };
        Check(!host.Hear(Second, Ticket(), Word("wait", Ticket()), 11, crowd), "closed door refuses a wait request");

        guest = Guest();
        string mine = guest.Drain().Single().Text.Split('|').Last();
        guest.Hear(Host, Ticket(), Word("next", mine), 10, peers);
        guest.Hear(Host, Ticket(), Word("open", Ticket()), 11, peers);
        guest.Step(20, "", peers, true, Menu);
        guest.Step(3020, "", peers, true, Menu);
        Check(moves.Count == 0, "a stale room alone cannot trigger a return to a silent host");
        guest.Step(16011, "", peers, true, Menu);
        Check(moves.SequenceEqual(new[] { new Walk(true, "") }), "silent host has one designated successor");
        moves.Clear();
        guest = Guest();
        guest.Hear(Host, Ticket(), Word("next", Ticket()), 10, peers);
        guest.Step(20, "", peers, true, Menu);
        guest.Hear(Host, Ticket(), Word("open", Ticket()), 2000, peers);
        guest.Step(3020, "", peers, true, Menu);
        Check(moves.SequenceEqual(new[] { new Walk(false, Host) }), "a live host keeps the original room");
        moves.Clear();
        var a = Guest();
        var b = Guest();
        var pa = new Dictionary<string, Peer>(peers) { [Second] = In(Room) };
        var pb = new Dictionary<string, Peer>(peers) { [First] = In(Room) };
        host = new ArenaKeeper();
        host.Expect(true, "", 1);
        crowd.Clear();
        crowd[First] = In(Room);
        host.Step(2, Room, crowd, true, Menu);
        host.Drain();
        crowd[Second] = In(Room);
        a.Step(5010, Room, pa, true, Menu);
        b.Step(5010, Room, pb, true, Menu);
        string first = a.Drain().First().Text, second = b.Drain().First().Text;
        host.Hear(Second, Ticket(), second, 5011, crowd);
        host.Hear(First, Ticket(), first, 5011, crowd);
        b.Hear(First, Ticket(), first, 5011, pb);
        a.Hear(Second, Ticket(), second, 5011, pa);
        host.Step(5012, Room, crowd, true, Menu);
        foreach (var letter in host.Drain())
            if (letter.To == First) a.Hear(Host, Ticket(), letter.Text, 5013, pa);
            else b.Hear(Host, Ticket(), letter.Text, 5013, pb);
        crowd[First] = In(Room) with { Open = false };
        host.Step(10013, Room, crowd, true, Menu);
        Check(host.Drain().Where(x => x.Text.Contains("|next|")).Select(x => x.Text.Split('|').Last())
            .SequenceEqual(new[] { second.Split('|').Last(), second.Split('|').Last() }), "host skips the longest guest with a closed port");
        pa[Host] = pb[Host] = In("");
        a.Step(6000, "", pa, true, Menu);
        b.Step(6000, "", pb, true, Menu);
        a.Step(9000, "", pa, false, Menu);
        b.Step(9000, "", pb, true, Menu);
        Check(moves.Count == 0, "closed port and runner-up both stay put");
        a.Step(10000, "", pa, true, Menu);
        b.Step(10000, "", pb, true, Menu);
        Check(moves.SequenceEqual(new[] { new Walk(true, "") }), "two ready hosts, only longest present opens");
        a.Step(11000, Other, pa, true, Menu);
        pb[First] = In(Other);
        foreach (var letter in a.Drain().Where(x => x.To == Second)) b.Hear(First, Ticket(), letter.Text, 11001, pb);
        b.Step(12000, "", pb, true, Menu);
        Check(moves.Count == 2 && moves.Last() == new Walk(false, First), "follower waits for the new arena");

        var inbox = new Inbox();
        var talk = new Talk(inbox, _ => null, _ => First);
        var msg = new Presence.Word(new System.Net.IPEndPoint(System.Net.IPAddress.None, 0), "msg", Ticket(), "Ready?");
        for (int i = 0; i < 8; i++) talk.Got(msg);
        Check(inbox.Count == 1, "OSF3 retries count once");
        talk.Messages.Toggle(First);
        var quiet = msg with { Id = Ticket() };
        talk.Got(quiet);
        talk.Messages.Toggle(First);
        talk.Got(quiet);
        Check(inbox.Count == 1, "muted retry stays dropped");
        for (int i = 0; i < 5; i++) talk.Got(msg with { Id = Ticket() });
        Check(inbox.Count == 5 && talk.Unread(First) == 5, "sixth message has no card or unread count");

        var messages = new ArenaMessages();
        Check(Enumerable.Range(0, 5).All(i => messages.Allow(First, i)) && !messages.Allow(First, 9999) &&
              messages.Allow(Second, 9999) && messages.Allow(First, 10000) && !messages.Allow(First, 10000), "sliding per-person window");
        messages.Toggle(First);
        messages.Rename(First, Third);
        Check(!messages.Allow(Third, 30000) && messages.Allow(Second, 30000), "mute follows rename and is per person");
        messages.Toggle(Third);
        Check(messages.Allow(Third, 30000), "unmute");
        Console.WriteLine($"Arena keeper: {count} checks, {failed} failed");
        return failed == 0 ? 0 : 1;
    }
}
