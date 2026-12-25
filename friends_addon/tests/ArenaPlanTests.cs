// SPDX-License-Identifier: GPL-3.0-or-later
// The line, side matches, the tournament and the way out and back, without a game: words go straight from one plan to the other.
using OpenSmash.FriendsCore;

static class ArenaPlanTests
{
    public static void Run(Action<bool, string> check)
    {
        long now = 1000;
        Trips(check);

        var all = new Dictionary<string, ArenaPlan>();
        var off = new List<string>();
        var sent = new List<string>();
        var here = new HashSet<string> { "H", "A", "B", "C" };
        void Post(string from, string to, string word)
        {
            sent.Add(from + ">" + to + ":" + word);
            if (all.TryGetValue(to, out var p)) p.Hear(from, word);
        }
        foreach (string name in here) all[name] = new ArenaPlan(name == "H", name, (to, word) => Post(name, to, word), () => now);
        void Meet() { foreach (string n in here) all[n].Members(here.Where(x => x != n).Order().ToArray(), "H"); }
        foreach (string n in here) all[n].Off += (kind, with) => { off.Add(n + kind + with); here.Remove(n); };
        void Pass(int ms) { for (long end = now + ms; now < end;) { now += 250; foreach (string n in here.ToArray()) all[n].Tick(); } }
        void Match(string a, string b, char won = 'W', char lost = 'L', int players = 2)
        {
            all[a].Fight(); all[b].Fight(); Pass(4000);
            all[a].Fight(new FightEnd(0, players, won, 2)); all[b].Fight(new FightEnd(1, players, lost, 2)); Pass(2000);
        }
        Meet();
        var host = all["H"];

        var open = new FightEnd(1, 2, '?', 0);   // (nobody has won until the last stock is gone, which is seen after the end)
        check(open.Won(1, 2) == new FightEnd(1, 2, 'W', 2) && open.Won(0, 12) == new FightEnd(1, 2, 'L', 9) && FightEnd.Read(open.Won(0, 1).Text) == open.Won(0, 1), "a fight that is told who won it");

        // ---- the line and Training
        check(!host.Free && all["A"].Free, "the arena's host stays in it");
        Match("A", "B");
        check(host.Line.Take(2).SequenceEqual(new[] { "", "C" }) && all["A"].InRing && all["C"].Free && !all["B"].Free, "who fought is behind who waits");
        Match("H", "A");
        check(host.Line[0] == "C" && all["B"].Free && !host.Free, "another match: who sat it out waits again");
        all["B"].Train(); Meet();
        check(off.SequenceEqual(new[] { "BTraining" }) && host.IsAway("B") && host.Line.Contains("B"), "to Training, and the place is kept");
        check(all["C"].Board.Any(l => l.StartsWith("B trains")), "the others are told");
        sent.Clear(); Match("H", "A");
        check(!sent.Contains("H>B:N"), "not called while another waited longer");
        Match("H", "C");
        check(sent.Count(s => s == "H>B:N") == 1, "called when it is their turn");
        Match("H", "A");
        check(sent.Count(s => s == "H>B:N") == 1, "and only once");
        here.Add("B"); Meet(); Pass(500);
        check(!host.IsAway("B") && host.Line.Contains("B") && host.Board.Count == 0, "back again");
        host.Hear("B", "T"); here.Remove("B"); Meet(); Pass(61 * 60000);
        check(!host.Line.Contains("B"), "a place is not kept for ever");
        here.Add("B"); Meet(); off.Clear();

        // ---- a side match
        Match("H", "A"); sent.Clear();
        all["B"].AskSide("H"); all["B"].AskSide("nobody");
        check(sent.Count == 0, "not with the host, nor with who is not here");
        all["B"].AskSide("C");
        check(all["C"].SideFrom == "B", "C is asked");
        all["C"].AnswerSide(false);
        check(!all["B"].Busy && off.Count == 0, "no is no");
        all["B"].AskSide("C"); Pass(21000);
        check(all["C"].SideFrom == "" && !all["B"].Busy, "silence is no");
        all["B"].AskSide("C"); all["C"].AnswerSide(true); Meet(); Pass(500);
        check(off.Order().SequenceEqual(new[] { "BSideHostC", "CSideGuestB" }), "one opens the arena, the other comes in");
        check(all["A"].Board.SequenceEqual(new[] { "Undercard: B vs C" }), "everybody sees it");
        host.Hear("A", "SD");
        check(all["A"].Board.SequenceEqual(new[] { "Undercard: B vs C", "Up next: A vs D" }) && !sent.Contains("H>A:G"), "one at a time, the other is next");
        host.Hear("B", "D");
        check(sent.Contains("H>A:G") && host.Board[0] == "Undercard: A vs D", "then it begins");
        host.Hear("A", "D"); here.Add("B"); here.Add("C"); Meet(); Pass(500);
        check(host.Board.Count == 0 && host.Line.Count == 4, "all are back");

        // ---- not trusted
        int lines = host.Line.Count;
        foreach (string bad in new[] { "", "S", "E99W1", "E12W", "E00W3", new string('S', 5000), "N", "C\x1e", "U" }) { host.Hear("A", bad); host.Hear("outside", bad); host.Hear("outside", "T"); }
        check(host.Line.Count == lines && host.Board.Count == 0 && !host.IsAway("outside"), "nonsense and strangers change nothing");
        all["C"].Hear("A", "Uwrong"); all["C"].Hear("A", "K"); all["C"].Hear("H", "K"); all["C"].Hear("A", "O"); all["C"].Hear("A", "R");
        check(all["C"].Board.Count == 0 && !here.SetEquals(new[] { "H" }) && here.Contains("C"), "only the host says what is on, and nobody is sent away unasked");
        var odd = new ArenaPlan(false, "x", (_, _) => { }, () => now);
        odd.Members(["H", "A"], "H"); odd.Train(); now += 7000; odd.Tick();
        check(!odd.Busy && odd.Said.Contains("newest"), "an older Friends at the host: it is said, and nobody leaves");

        // ---- the tournament
        check(host.StartCup() && !all["A"].StartCup(), "the host starts it");
        check(all["A"].CupBoard is { Matches.Count: >= 3 } seen && seen.Matches.Count(m => m.State == 1) == 1, "everybody has the bracket, one match is now");
        string Who(string player) => player;
        var first = host.Now!;
        string pa = Who(first.PlayerA), pb = Who(first.PlayerB), pc = here.First(n => n != pa && n != pb);
        Match(pa, pc); check(host.Now!.Id == first.Id, "another pair's match does not count");
        Match(pa, pb, 'W', '?'); check(host.Now!.Id == first.Id, "one side alone is not enough");
        Match(pa, pb, 'W', 'W'); check(host.Now!.Id == first.Id, "nor are two winners");
        Match(pa, pb, 'W', 'L', 3); check(host.Now!.Id == first.Id, "nor a match of three");
        Match(pa, pb);
        check(host.Now!.Id != first.Id && all["C"].CupBoard!.Matches.Count(m => m.State == 2) == 1, "both say the same: it counts by itself");
        host.UndoCup(); check(host.Now!.Id == first.Id, "undone");
        host.Won(first.Id + 50, true); check(host.Now!.Id == first.Id, "a press for an old match does nothing");
        for (int i = 0; i < 9 && host.Now is { } m; i++) host.Won(m.Id, false);
        check(all["B"].CupBoard!.Winner.Length > 0, "played to the end by the host's presses");
        host.EndCup(); check(all["B"].CupBoard == null, "gone for everybody");
        foreach (string bad in new[] { "C", "C0", "C9\x1f" + "a\x1f" + "b\x1er\x1f0\x1f1\x1f0\x1f1", "C-1\x1f" + "a\x1f" + "b\x1er\x1f0\x1f7\x1f0\x1f1", "C-1\x1f" + "a\x1f" + "b\x1er\x1f0\x1f1\x1f5\x1f1", "C-1\x1f" + "a\x1f" + "b\x1er\x1f0" })
            check(CupView.Read(bad) == null, "a damaged bracket is none");
        for (int n = 2; n <= 8; n++)
        {
            string longest = "";
            var big = new ArenaPlan(true, new string('\u6f22', 40), (_, word) => longest = word, () => now);
            big.Members(Enumerable.Range(1, n - 1).Select(i => i + new string('\u6f22', 30)).ToArray(), "");
            check(big.StartCup() && big.CupBoard != null && System.Text.Encoding.UTF8.GetByteCount(longest) <= 780, n + " players with long names fit in one word");
        }
    }

    static void Trips(Action<bool, string> check)
    {
        const string ring = ArenaTrip.Arena, main = ArenaTrip.Main, door = ArenaTrip.Door, dojo = "MeleeScene";
        long now = 1000;
        var did = new List<string>();
        ArenaTrip New(TripKind kind) { did.Clear(); return new ArenaTrip(kind, 7, did.Add, () => now); }
        void See(ArenaTrip t, string scene, int ms, uint room = 0, int phase = 0, uint other = 0) { for (long end = now + ms; now < end; now += 50) t.Look(scene, phase, room, other); }
        bool Did(params string[] all) => did.SequenceEqual(all);

        var t = New(TripKind.Training);
        See(t, ring, 1000, 7); check(did.Count == 0, "the screen settles first");
        See(t, ring, 5000, 7); check(Did("press:out") && t.Card.Length > 0, "B once, and the player is told to say Yes");
        See(t, "", 2000); See(t, door, 4000); See(t, main, 3000);
        check(Did("press:out", "walk:training") && t.Card == "", "walked once");
        See(t, dojo, 60000, 0, 2); check(t.Step == TripStep.There && t.Card == "", "it leaves the player alone there");
        t.Call(); check(t.Card == "Your turn!" && t.Left > .99f, "called");
        See(t, dojo, 2500, 0, 2); check(t.Left is > .4f and < .6f, "five seconds");
        See(t, dojo, 3000, 0, 2); check(t.Step == TripStep.Returning && t.Card.Contains("Leave Training") && t.Left < 0, "then: leave it");
        See(t, main, 20000); check(Did("press:out", "walk:training", "home"), "the way back, once");
        See(t, ring, 3000, 7); check(t.Step == TripStep.Over && t.Home, "in the arena again");

        t = New(TripKind.Training); See(t, ring, 61000, 7); check(t.Step == TripStep.Over && t.Home && Did("press:out"), "said No: stays");
        t = New(TripKind.Training); See(t, ring, 500, 7); See(t, ring, 100, 7, 1); check(t.Step == TripStep.Over && did.Count == 0, "a match begins: stays");
        t = New(TripKind.Training); See(t, main, 3000); See(t, dojo, 3000, 0, 2); See(t, main, 6000);
        check(Did("walk:training", "home"), "who leaves Training is walked back");

        t = New(TripKind.SideHost); See(t, ring, 3000, 7); See(t, main, 3000); See(t, ring, 4000, 9);
        check(Did("press:out", "host") && t.Step == TripStep.There, "a second arena");
        See(t, ring, 9000, 9, 2); See(t, ring, 3000, 9); See(t, ring, 9000, 9, 2); check(t.Step == TripStep.There, "a rematch at once is theirs");
        See(t, ring, 12000, 9); check(Did("press:out", "host", "done", "press:out") && t.Card.Length > 0, "over: out of it");
        See(t, door, 3000); See(t, ring, 3000, 7); check(did[^1] == "home" && t.Home, "and home");

        t = New(TripKind.Training); See(t, main, 3000); See(t, dojo, 3000, 0, 2); See(t, main, 3000); See(t, ring, 4000);
        check(!did.Contains("press:out") && t.Card == "", "back in the arena before its number is known: B is not pressed");
        See(t, ring, 100, 7); check(t.Step == TripStep.Over && t.Home, "then it is home");
        t = New(TripKind.SideHost); See(t, main, 3000); See(t, ring, 3000, 9); t.Return(); See(t, ring, 64000, 9);
        check(t.Step == TripStep.Over && !t.Home, "said No in the side arena: left alone");

        t = New(TripKind.SideGuest); See(t, main, 3000, 0, 0, 9); See(t, ring, 3000, 9); See(t, ring, 3000, 9, 2); See(t, door, 3000, 9);
        See(t, ring, 6000, 9); check(!did.Contains("press:out") && t.Step == TripStep.Returning, "a match that broke off: home again, its number still the side arena's");
        See(t, ring, 100, 7); check(t.Step == TripStep.Over && t.Home, "and it stays there");
        t = New(TripKind.SideGuest); See(t, main, 3000, 0, 0, 9); See(t, ring, 3000, 9); See(t, door, 3000, 9); See(t, ring, 23000, 9); See(t, door, 3000); 
        check(Did("join", "home", "press:out", "home"), "really in the side arena again: out, and once more");

        t = New(TripKind.SideGuest); See(t, main, 4000, 0, 0, 7); check(did.Count == 0, "the partner is still in the old arena: wait");
        See(t, main, 1000, 0, 0, 9); check(Did("join"), "now there is another one");
        See(t, ring, 3000, 9); t.Return(); See(t, main, 3000); See(t, ring, 3000, 5); check(t.Step == TripStep.Over && !t.Home, "went to another arena: left alone");
    }
}
