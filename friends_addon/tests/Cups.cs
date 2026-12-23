using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using OpenSmash.FriendsCore;

static class CupTests
{
    public static void Run(Action<bool, string> check)
    {
        foreach (CupKind kind in Enum.GetValues<CupKind>())
        {
            for (int size = 2; size <= 16; size++)
            {
                foreach (int bestOf in new[] { 1, 3, 5 })
                {
                    int seed = 1000 * (int)kind + 10 * size + bestOf;

                    PlayCup(kind, size, bestOf, seed, check);
                }
            }
        }

        Seeding(check);
        DoubleElimination(check);
        Disputes(check);
        Undo(check);
        RoundRobinTies(check);
        HillAndCrew(check);
        Departures(check);
        Awards(check);
        DamagedSaves(check);
    }

    private static string[] Names(int n) =>
        Enumerable.Range(1, n).Select(i => $"P{i:00}").ToArray();

    private static string Snapshot(Cup cup)
    {
        string matches = string.Join("|", cup.Matches.Select(m =>
            $"{m.Id}/{m.Round}/{m.PlayerA}/{m.PlayerB}/" +
            $"{m.WinsA}/{m.WinsB}/{m.State}/{m.Disputed}/" +
            $"{m.Forfeit}/{m.Winner}/{m.StocksA}/{m.StocksB}/{m.StocksLeft}"));

        string now = string.Join(",", cup.Now.Select(m => m.Id));

        string places = string.Join(",", cup.Places
            .OrderBy(p => p.Key)
            .Select(p => $"{p.Key}={p.Value}"));

        string next = string.Join("|", cup.Players.Select(cup.Next));

        return $"{cup.Winner}:{matches}:{now}:{places}:{next}";
    }

    private static Cup RoundTrip(
        Cup cup, Action<bool, string> check, string label)
    {
        string save = cup.Save();
        Cup copy = Cup.Load(save);

        check(copy != null, $"{label}: load");

        if (copy == null)
            throw new InvalidOperationException($"{label}: load failed");

        check(copy.Save() == save, $"{label}: identical save");
        check(Snapshot(copy) == Snapshot(cup), $"{label}: identical state");

        return copy;
    }

    private static void CheckNow(Cup cup, Action<bool, string> check)
    {
        var assigned = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

        foreach (CupMatch m in cup.Now)
        {
            check(m.PlayerA != null && m.PlayerB != null,
                "Playable match has both players");

            check(assigned.Add(m.PlayerA), "Player A scheduled once");
            check(assigned.Add(m.PlayerB), "Player B scheduled once");

            check(!m.Disputed, "Disputed match is unavailable");

            check(m.State == CupMatchState.Ready ||
                  m.State == CupMatchState.Playing,
                  "Playable match state");
        }
    }

    private static void PlayCup(
        CupKind kind, int size, int bestOf, int seed,
        Action<bool, string> check)
    {
        var random = new Random(seed);

        Cup cup = RoundTrip(
            new Cup(kind, Names(size), bestOf, random),
            check, "Initial state");

        string label = $"{kind}, {size} players, BO{bestOf}";

        int games = 0;
        int limit = 1500;

        while (!cup.Finished && games < limit)
        {
            CheckNow(cup, check);

            check(cup.Now.Count > 0, $"{label}: cup can progress");

            if (cup.Now.Count == 0)
                throw new InvalidOperationException($"{label}: stalled");

            CupMatch m = cup.Now[random.Next(cup.Now.Count)];

            int id = m.Id;

            if (m.State == CupMatchState.Ready)
            {
                check(cup.Start(id) == "", $"{label}: start game");
                cup = RoundTrip(cup, check, "Started game");
            }

            m = cup.Matches.Single(x => x.Id == id);

            bool aWins = random.Next(2) == 0;
            string winner = aWins ? m.PlayerA : m.PlayerB;
            string reporter = random.Next(2) == 0
                ? m.PlayerA : m.PlayerB;

            int stockLimit = aWins ? m.StocksA : m.StocksB;
            int stocks = random.Next(1, stockLimit + 1);

            check(cup.Report(reporter, id, winner, stocks) == "",
                $"{label}: valid report");

            string before = cup.Save();

            check(cup.Report(reporter, id, winner, stocks) == "",
                $"{label}: duplicate accepted");

            check(cup.Save() == before,
                $"{label}: duplicate has no effect");

            cup = RoundTrip(cup, check, "Reported game");
            games++;
        }

        check(cup.Finished, $"{label}: finished");
        check(cup.Winner != null, $"{label}: winner exists");
        check(cup.Now.Count == 0, $"{label}: no remaining matches");
        check(cup.Places.Count == size, $"{label}: all players ranked");

        if (!cup.Finished)
            throw new InvalidOperationException($"{label}: game limit");

        CupMatch[] done = cup.Matches
            .Where(m => m.State == CupMatchState.Done).ToArray();

        var losses = cup.Players.ToDictionary(p => p, p => 0);
        var wins = cup.Players.ToDictionary(p => p, p => 0);

        foreach (CupMatch m in done)
        {
            wins[m.Winner]++;
            losses[m.Winner == m.PlayerA ? m.PlayerB : m.PlayerA]++;

            int required = kind == CupKind.Crew ? 1 : bestOf / 2 + 1;

            check(Math.Max(m.WinsA, m.WinsB) == required,
                $"{label}: correct series score");

            check(Math.Min(m.WinsA, m.WinsB) < required,
                $"{label}: series stopped when won");
        }

        if (kind != CupKind.Crew)
        {
            check(cup.Places.Count(p => p.Value == 1) == 1,
                $"{label}: one champion");

            check(cup.Places[cup.Winner] == 1,
                $"{label}: champion ranked first");
        }

        switch (kind)
        {
            case CupKind.Single:
                check(done.Length == size - 1,
                    $"{label}: single elimination match count");

                foreach (string p in cup.Players)
                    check(losses[p] == (p == cup.Winner ? 0 : 1),
                        $"{label}: single elimination loss count");

                break;

            case CupKind.Double:
                bool reset = done.Any(m => m.Round == "Grand final reset");

                check(done.Length == 2 * size - 2 + (reset ? 1 : 0),
                    $"{label}: double elimination match count");

                foreach (string p in cup.Players)
                {
                    check(losses[p] == (p == cup.Winner
                            ? reset ? 1 : 0
                            : 2),
                        $"{label}: double elimination loss count");
                }

                check(cup.Save().Length <= 3072,
                    $"{label}: compact double elimination save");

                break;

            case CupKind.RoundRobin:
                check(done.Length == size * (size - 1) / 2,
                    $"{label}: every pair played");

                var pairs = new HashSet<string>();

                foreach (CupMatch m in done)
                {
                    string pair = string.Join("/",
                        new[] { m.PlayerA, m.PlayerB }.OrderBy(p => p));

                    check(pairs.Add(pair), $"{label}: pair played once");
                }

                check(wins[cup.Winner] == wins.Values.Max(),
                    $"{label}: most wins takes cup");

                break;

            case CupKind.KingOfTheHill:
                VerifyHill(cup, done, check);
                break;

            case CupKind.Crew:
                VerifyCrew(cup, done, check);
                break;
        }
    }

    private static void VerifyHill(
        Cup cup, CupMatch[] done, Action<bool, string> check)
    {
        var queue = cup.Players.ToList();

        string last = null;
        int streak = 0;

        for (int i = 0; i < done.Length; i++)
        {
            CupMatch m = done[i];

            check(m.PlayerA == queue[0] && m.PlayerB == queue[1],
                "Hill queue order");

            string loser = m.Winner == m.PlayerA
                ? m.PlayerB : m.PlayerA;

            queue.RemoveAt(0);
            queue.RemoveAt(0);
            queue.Insert(0, m.Winner);
            queue.Add(loser);

            streak = last == m.Winner ? streak + 1 : 1;
            last = m.Winner;

            check(streak < cup.TargetStreak || i == done.Length - 1,
                "Hill stops at target streak");
        }

        check(streak == cup.TargetStreak, "Hill target reached");
        check(last == cup.Winner, "Hill streak champion");
    }

    private static void VerifyCrew(
        Cup cup, CupMatch[] done, Action<bool, string> check)
    {
        var a = new Queue<string>(
            cup.Players.Where(p => cup.Team(p) == 1));

        var b = new Queue<string>(
            cup.Players.Where(p => cup.Team(p) == 2));

        var stocks = cup.Players.ToDictionary(p => p, p => 3);

        foreach (CupMatch m in done)
        {
            check(a.Count > 0 && b.Count > 0, "Both crews have a fighter");

            check(a.Peek() == m.PlayerA && b.Peek() == m.PlayerB,
                "Crew fighters in team order");

            check(m.StocksA == stocks[m.PlayerA] &&
                  m.StocksB == stocks[m.PlayerB],
                  "Crew winner carries remaining stocks");

            stocks[m.Winner] = m.StocksLeft;

            if (m.Winner == m.PlayerA)
                b.Dequeue();
            else
                a.Dequeue();
        }

        check((a.Count == 0) != (b.Count == 0), "One crew wins");

        int winnerTeam = a.Count > 0 ? 1 : 2;

        check(cup.Winner == $"Team {winnerTeam}", "Correct winning crew");

        check(done.Length == cup.Players.Count - a.Count - b.Count,
            "Exactly one crew fighter eliminated per match");

        foreach (string p in cup.Players)
            check(cup.Places[p] == (cup.Team(p) == winnerTeam ? 1 : 2),
                "Crew team placement");
    }

    private static void Seeding(Action<bool, string> check)
    {
        for (int n = 2; n <= 16; n++)
        {
            var cup = new Cup(CupKind.Single, Names(n));

            int size = 1;
            while (size < n)
                size *= 2;

            int byes = size - n;

            CupMatch[] first = cup.Matches.Where(m =>
                m.Round == "Round 1" ||
                (size == 4 && m.Round == "Semifinal") ||
                (size == 2 && m.Round == "Final")).ToArray();

            var firstPlayers = first
                .SelectMany(m => new[] { m.PlayerA, m.PlayerB })
                .Where(p => p != null)
                .ToHashSet();

            for (int i = 0; i < byes; i++)
                check(!firstPlayers.Contains(cup.Players[i]),
                    "Top seed receives bye");

            check(first.Count(m => m.State == CupMatchState.Ready)
                    == n - size / 2,
                "Correct number of opening matches");
        }

        string[] players = Names(16);

        var a = new Cup(CupKind.Double, players, 3, new Random(42));
        var b = new Cup(CupKind.Double, players, 3, new Random(42));

        check(a.Players.SequenceEqual(b.Players), "Deterministic shuffle");
        check(a.Starter == players[0], "Shuffle preserves starter");
        check(a.Save() == b.Save(), "Same shuffle gives identical save");

        bool rejected = false;

        try
        {
            new Cup(CupKind.Single, new[] { "Ace", "ACE" });
        }
        catch (ArgumentException)
        {
            rejected = true;
        }

        check(rejected, "Case-insensitive duplicate names rejected");
    }

    private static void DoubleElimination(Action<bool, string> check)
    {
        foreach (bool forceReset in new[] { false, true })
        {
            for (int n = 2; n <= 16; n++)
            {
                var cup = new Cup(CupKind.Double, Names(n));

                while (!cup.Finished)
                {
                    CupMatch m = cup.Now[0];

                    string winner = m.Round == "Grand final" && forceReset
                        ? m.PlayerB : m.PlayerA;

                    check(cup.Report(m.PlayerA, m.Id, winner, 2) == "",
                        "Directed double elimination report");

                    cup = RoundTrip(cup, check, "Directed bracket");
                }

                check(cup.Matches.Any(m => m.Round == "Grand final reset" &&
                           m.State == CupMatchState.Done) == forceReset,
                    "Grand final reset occurs exactly when necessary");
            }
        }
    }

    private static void Disputes(Action<bool, string> check)
    {
        string[] players = { "Ace", "Bo", "Cleo", "Dora" };
        var cup = new Cup(CupKind.Single, players);

        CupMatch match = cup.Now.Single(m =>
            m.PlayerA != "Ace" && m.PlayerB != "Ace");

        int id = match.Id;
        string a = match.PlayerA;
        string b = match.PlayerB;

        check(cup.Report("Ace", id, a, 1) != "",
            "Starter cannot originate another player's result");

        check(cup.Report("Nobody", id, a, 1) != "",
            "Stranger cannot report");

        check(cup.Report(a, id, "Nobody", 1) != "",
            "Invalid winner rejected");

        check(cup.Report(a, id, a, 0) != "",
            "Invalid stock count rejected");

        check(cup.Report(a, id, a, 1) == "",
            "First player's result counts immediately");

        check(match.State == CupMatchState.Done,
            "First result completes BO1");

        string unchanged = cup.Save();

        check(cup.Report(b, id, a, 1) == "",
            "Agreement accepted");

        check(cup.Save() == unchanged,
            "Agreement does not change history");

        check(cup.Report(b, id, b, 2) == "",
            "Conflicting result recorded");

        check(match.Disputed, "Dispute marked");
        check(match.State != CupMatchState.Done, "Result reopened");
        check(!cup.Now.Any(m => m.Id == id), "Dispute blocks gameplay");

        cup = RoundTrip(cup, check, "Disputed result");

        check(cup.Report(b, id, a, 2) != "",
            "Ordinary player cannot settle dispute");

        check(cup.Report("Ace", id, b, 2) == "",
            "Starter settles dispute");

        match = cup.Matches.Single(m => m.Id == id);

        check(!match.Disputed && match.Winner == b,
            "Starter's verdict replaces provisional result");

        check(cup.Report(a, id, a, 1) != "",
            "Settled result cannot be disputed again");

        CupMatch other = cup.Now.Single();

        check(cup.Report(other.PlayerA, other.Id, other.PlayerA, 3) == "",
            "Other semifinal completes");

        check(cup.Start(cup.Now.Single().Id) == "",
            "Next match starts");

        check(cup.Report(a, id, a, 3) != "",
            "Previous match is closed after successor starts");

        cup = new Cup(CupKind.Single, players, 3);
        match = cup.Now.First();
        id = match.Id;

        check(cup.Report(match.PlayerA, id, match.PlayerA, 2) == "",
            "First game reported");

        check(match.WinsA == 1 && match.State == CupMatchState.Ready,
            "BO3 continues");

        check(cup.Report(match.PlayerB, id, match.PlayerA, 1) == "",
            "Different stock count disputes result");

        check(match.Disputed, "Stock dispute marked");

        check(cup.Report("Ace", id, match.PlayerA, 2) == "",
            "Starter settles game");

        check(cup.Start(id) == "", "Next game opens");

        check(cup.Report(match.PlayerA, id, match.PlayerA, 2) == "",
            "Same winner may win a new game");

        check(match.State == CupMatchState.Done && match.WinsA == 2,
            "Repeated winner completes BO3");
    }

    private static void Undo(Action<bool, string> check)
    {
        foreach (CupKind kind in Enum.GetValues<CupKind>())
        {
            var cup = new Cup(kind, Names(4), 1, 5);

            string before = cup.Save();
            CupMatch m = cup.Now[0];

            check(cup.Report(m.PlayerA, m.Id, m.PlayerA, 1) == "",
                $"{kind}: report before undo");

            check(cup.Undo(), $"{kind}: undo accepted");
            check(cup.Save() == before, $"{kind}: exact undo");
            check(!cup.Undo(), $"{kind}: no report remains");

            RoundTrip(cup, check, "Undo state");
        }

        var dispute = new Cup(CupKind.Single, Names(4));
        CupMatch match = dispute.Now.Single(m => m.PlayerA != dispute.Starter);

        dispute.Report(match.PlayerA, match.Id, match.PlayerA, 1);
        string first = dispute.Save();

        dispute.Report(match.PlayerB, match.Id, match.PlayerB, 2);
        string conflicting = dispute.Save();

        dispute.Report(dispute.Starter, match.Id, match.PlayerB, 2);

        check(dispute.Undo() && dispute.Save() == conflicting,
            "Undo settlement restores dispute");

        check(dispute.Undo() && dispute.Save() == first,
            "Undo conflict restores first report");

        var successor = new Cup(CupKind.KingOfTheHill, Names(4), 1, 5);
        CupMatch opening = successor.Now.Single();

        successor.Report(opening.PlayerA, opening.Id, opening.PlayerA, 2);
        successor.Start(successor.Now.Single().Id);

        check(successor.Undo(), "Undo after successor starts");
        check(successor.Now.Single().Id == opening.Id,
            "Dependent successor start rolls back");
    }

    private static void RoundRobinTies(Action<bool, string> check)
    {
        var cup = new Cup(CupKind.RoundRobin, Names(3));

        while (!cup.Finished)
        {
            CupMatch m = cup.Now[0];

            // A beats B, B beats C, C beats A.
            string winner =
                (m.PlayerA == "P01" && m.PlayerB == "P02") ||
                (m.PlayerA == "P02" && m.PlayerB == "P03") ||
                (m.PlayerA == "P03" && m.PlayerB == "P01")
                    ? m.PlayerA : m.PlayerB;

            cup.Report(m.PlayerA, m.Id, winner, 2);
        }

        check(cup.Winner == "P01", "Seed resolves tied championship");

        check(cup.Places["P02"] == 2 && cup.Places["P03"] == 2,
            "Remaining tied players share placement");
    }

    private static void HillAndCrew(Action<bool, string> check)
    {
        var hill = new Cup(CupKind.KingOfTheHill, Names(4), 1, 10);

        for (int i = 0; i < 4; i++)
        {
            CupMatch m = hill.Now.Single();

            string winner = i < 3 ? m.PlayerA : m.PlayerB;

            hill.Report(m.PlayerA, m.Id, winner, 1);
        }

        check(hill.End(), "Hill can end manually");
        check(hill.Winner == "P01", "Longest streak beats latest winner");

        hill = RoundTrip(hill, check, "Manual hill ending");

        var crew = new Cup(CupKind.Crew, Names(4), 5);

        CupMatch first = crew.Now.Single();

        crew.Report(first.PlayerA, first.Id, first.PlayerA, 1);

        CupMatch next = crew.Now.Single();

        check(next.PlayerA == first.PlayerA && next.StocksA == 1,
            "Crew survivor starts next bout with one stock");

        check(crew.Report(next.PlayerA, next.Id, next.PlayerA, 2) != "",
            "Crew cannot gain stocks");

        next = crew.Matches.First(m => m.Id == next.Id);

        crew.Report(next.PlayerB, next.Id, next.PlayerB, 2);

        CupMatch third = crew.Now.Single();

        check(third.PlayerB == next.PlayerB && third.StocksB == 2 &&
              third.PlayerA == "P03" && third.StocksA == 3,
            "Crew replacement receives three stocks");

        RoundTrip(crew, check, "Crew stock carry");
    }

    private static void Departures(Action<bool, string> check)
    {
        foreach (CupKind kind in Enum.GetValues<CupKind>())
        {
            foreach (string state in new[]
            {
                "ready", "playing", "disputed", "reported", "queued"
            })
            {
                var cup = new Cup(kind, Names(6), 3, 4);
                CupMatch m = cup.Now[0];

                string departing = m.PlayerA;

                if (state == "playing")
                    cup.Start(m.Id);

                if (state == "reported" || state == "disputed")
                    cup.Report(m.PlayerA, m.Id, m.PlayerA, 2);

                if (state == "disputed")
                    cup.Report(m.PlayerB, m.Id, m.PlayerB, 1);

                if (state == "queued")
                    departing = cup.Players.First(p =>
                        p != m.PlayerA && p != m.PlayerB);

                check(cup.Leave(departing), $"{kind}: leave {state}");

                check(!cup.Leave(departing),
                    $"{kind}: duplicate leave rejected");

                cup = RoundTrip(cup, check, "Departure state");

                int steps = 0;

                while (!cup.Finished && steps++ < 500)
                {
                    CheckNow(cup, check);

                    if (cup.Now.Count == 0)
                    {
                        check(false, $"{kind}: departure stalled cup");
                        break;
                    }

                    CupMatch next = cup.Now[0];

                    check(next.PlayerA != departing &&
                          next.PlayerB != departing,
                          $"{kind}: departed player never plays again");

                    check(cup.Start(next.Id) == "" ||
                          next.State == CupMatchState.Playing,
                          $"{kind}: start after departure");

                    check(cup.Report(next.PlayerA, next.Id,
                            next.PlayerA, 1) == "",
                          $"{kind}: play after departure");
                }

                check(cup.Finished, $"{kind}: finishes after {state} departure");

                RoundTrip(cup, check, "Finished after departure");
            }
        }

        var waiting = new Cup(CupKind.Single, Names(5));

        check(waiting.Next("P01").Contains("winner"),
            "Bye player waits for next opponent");

        check(waiting.Leave("P01"), "Bye player may leave while waiting");

        while (!waiting.Finished)
        {
            CupMatch m = waiting.Now[0];
            waiting.Report(m.PlayerA, m.Id, m.PlayerA, 1);
        }

        check(waiting.Winner != "P01", "Departed seed cannot take final");
        check(!waiting.Leave(waiting.Winner), "Finished cup stays frozen");

        var afterWin = new Cup(CupKind.Double, Names(4));
        CupMatch opening = afterWin.Now.First();

        afterWin.Report(opening.PlayerA, opening.Id, opening.PlayerA, 2);
        afterWin.Leave(opening.PlayerA);

        check(opening.Winner == opening.PlayerA && !opening.Forfeit,
            "Departure preserves completed results");

        RoundTrip(afterWin, check, "Departure after completed result");
    }

    private static void Awards(Action<bool, string> check)
    {
        var cup = new Cup(CupKind.Single, new[] { "Ace", "Bo" }, 3);
        CupMatch m = cup.Now.Single();

        cup.Report("Ace", m.Id, "Ace", 1);
        cup.Start(m.Id);
        cup.Report("Bo", m.Id, "Ace", 1);

        var fun = new Dictionary<string, (int, int, double)>
        {
            ["Ace"] = (1, 0, 20),
            ["Bo"] = (8, 4, 660)
        };

        string[] awards = Cup.Awards(cup.Matches, fun).ToArray();

        check(awards.Length >= 3 && awards.Length <= 6, "Award count");

        check(awards.Any(s => s.Contains("Clutch") &&
                              s.Contains("2 times")),
            "Clutch reflects actual last-stock wins");

        check(awards.Any(s => s.Contains("Bo") &&
                              s.Contains("11 minutes")),
            "Talk award uses actual duration");

        check(awards.Any(s => s.Contains("Bo") &&
                              s.Contains("4 falls")),
            "Fall award uses actual count");

        string[] empty = Cup.Awards(
            Array.Empty<CupMatch>(),
            new Dictionary<string, (int, int, double)>
            {
                ["Ace"] = (0, -1, double.NaN),
                ["Bo"] = (0, 0, double.PositiveInfinity)
            }).ToArray();

        check(empty.Length == 0, "No fabricated awards");
    }

    private static void DamagedSaves(Action<bool, string> check)
    {
        var random = new Random(71913);

        var cup = new Cup(CupKind.Double, Names(16), 5);

        while (!cup.Finished)
        {
            CupMatch m = cup.Now[0];

            cup.Start(m.Id);
            cup.Report(m.PlayerA, m.Id,
                random.Next(2) == 0 ? m.PlayerA : m.PlayerB,
                random.Next(1, 4));
        }

        string save = cup.Save();

        check(Cup.Load(null) == null, "Null save");
        check(Cup.Load("") == null, "Empty save");
        check(Cup.Load("2:" + save.Substring(2)) == null, "Unknown version");
        check(Cup.Load(new string('A', 40000)) == null, "Oversized save");

        check(Cup.Load(save + "A") == null, "Trailing data rejected");
        check(Cup.Load("1:!!!!") == null, "Malformed base64 rejected");

        for (int i = 0; i < 20000; i++)
        {
            string damaged;

            switch (i % 4)
            {
                case 0:
                    damaged = save.Substring(0, random.Next(save.Length));
                    break;

                case 1:
                    char[] chars = save.ToCharArray();
                    int at = random.Next(chars.Length);
                    chars[at] = chars[at] == 'A' ? 'B' : 'A';
                    damaged = new string(chars);
                    break;

                case 2:
                    byte[] bytes = Convert.FromBase64String(save.Substring(2));
                    int offset = random.Next(bytes.Length);
                    bytes[offset] ^= (byte)(1 << random.Next(8));
                    damaged = "1:" + Convert.ToBase64String(bytes);
                    break;

                default:
                    byte[] raw = new byte[random.Next(1, 512)];
                    random.NextBytes(raw);
                    damaged = WithChecksum(raw);
                    break;
            }

            Cup loaded = Cup.Load(damaged);

            check(loaded == null, $"Damaged save {i} rejected");
        }

        // Recomputed checksums must not bypass semantic validation.
        byte[] valid = Convert.FromBase64String(save.Substring(2));
        byte[] payload = valid.Take(valid.Length - 32).ToArray();

        var badKind = (byte[])payload.Clone();
        badKind[0] = 255;

        var badBestOf = (byte[])payload.Clone();
        badBestOf[1] = 4;

        var badCount = (byte[])payload.Clone();
        badCount[4] = 255;

        var badStarter = (byte[])payload.Clone();
        badStarter[3] = 255;

        check(Cup.Load(WithChecksum(badKind)) == null, "Invalid kind");
        check(Cup.Load(WithChecksum(badBestOf)) == null, "Invalid best of");
        check(Cup.Load(WithChecksum(badCount)) == null, "Invalid player count");
        check(Cup.Load(WithChecksum(badStarter)) == null, "Invalid starter");

        // An extra end command is impossible in a completed double cup.
        byte[] extra = payload.Concat(new byte[] { 192 }).ToArray();

        check(Cup.Load(WithChecksum(extra)) == null,
            "Invalid command rejected despite valid checksum");

        RoundTrip(cup, check, "Undamaged save still works");
    }

    private static string WithChecksum(byte[] payload)
    {
        byte[] bytes = payload.Concat(SHA256.HashData(payload)).ToArray();
        return "1:" + Convert.ToBase64String(bytes);
    }
}
