using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace OpenSmash.FriendsCore
{
    public enum CupKind
    {
        Single, Double, RoundRobin, KingOfTheHill, Crew
    }

    public enum CupMatchState
    {
        Waiting, Ready, Playing, Done
    }

    internal sealed class CupGame
    {
        internal int From, Winner, Stocks;
        internal int Other = -1, OtherWinner, OtherStocks;
        internal bool Locked, Disputed;
    }

    public sealed class CupMatch
    {
        public int Id { get; internal set; }
        public string Round { get; internal set; }

        public string PlayerA { get; internal set; }
        public string PlayerB { get; internal set; }

        public int WinsA { get; internal set; }
        public int WinsB { get; internal set; }

        public int StocksA { get; internal set; } = 3;
        public int StocksB { get; internal set; } = 3;
        public int StocksLeft { get; internal set; }

        public CupMatchState State { get; internal set; }
        public bool Disputed { get; internal set; }
        public bool Forfeit { get; internal set; }
        public string Winner { get; internal set; }

        internal int A = -2, B = -2, Won = -2;
        internal int Forced = -1;
        internal int EliminationStage;
        internal bool Open;

        internal readonly List<CupGame> Games = new List<CupGame>();

        internal CupGame LastGame =>
            Games.Count == 0 ? null : Games[Games.Count - 1];

        internal int Loser =>
            Won < 0 ? -2 : Won == A ? B : A;
    }

    public sealed class Cup
    {
        private const int Unknown = -2;
        private const int MaxEvents = 4096;
        private const int MaxText = 32768;

        private static readonly UTF8Encoding Utf8 =
            new UTF8Encoding(false, true);

        private readonly string[] names;
        private readonly Dictionary<string, int> index;
        private readonly int starter;
        private readonly int needed;

        private bool[] left;
        private List<CupMatch> matches;
        private List<Fixture> fixtures;
        private List<Command> history;

        private CupMatch final;
        private CupMatch reset;
        private bool resetActive;
        private bool manualEnd;

        private int[] longest;
        private Dictionary<string, int> places;

        public CupKind Kind { get; }
        public int BestOf { get; }
        public int TargetStreak { get; }

        public IReadOnlyList<string> Players { get; }
        public string Starter => names[starter];

        public string Winner { get; private set; }
        public bool Finished => Winner != null;

        public IReadOnlyDictionary<string, int> Places =>
            new ReadOnlyDictionary<string, int>(places);

        public IReadOnlyList<CupMatch> Matches =>
            matches.Where(m => m != reset || resetActive).ToArray();

        public IReadOnlyList<CupMatch> Now =>
            Finished ? Array.Empty<CupMatch>() :
            matches.Where(m =>
                !m.Disputed &&
                (m.State == CupMatchState.Ready ||
                 m.State == CupMatchState.Playing)).ToArray();

        // A slot is either an original seed or the result of a real match.
        // Empty bracket positions are removed when the bracket is built.
        private sealed class Slot
        {
            internal int Seed;
            internal CupMatch Match;
            internal bool Loser;

            internal int Value =>
                Match == null ? Seed :
                Match.State != CupMatchState.Done ? Unknown :
                Loser ? Match.Loser : Match.Won;
        }

        private sealed class Fixture
        {
            internal CupMatch Match;
            internal Slot A, B;
        }

        private readonly record struct Command(
            int Type, int Id, int From = 0,
            int Side = 0, int Stocks = 0);

        private const int ReportCommand = 0;
        private const int StartCommand = 1;
        private const int LeaveCommand = 2;
        private const int EndCommand = 3;

        public Cup(CupKind kind, IEnumerable<string> players,
                   int bestOf = 1, int targetStreak = 3)
            : this(kind, ReadPlayers(players), bestOf,
                   targetStreak, 0)
        {
        }

        public Cup(CupKind kind, IEnumerable<string> players,
                   int bestOf, Random random, int targetStreak = 3)
            : this(kind, Shuffle(players, random),
                   bestOf, targetStreak)
        {
        }

        private Cup(CupKind kind, (string[] Names, int Starter) shuffled,
                    int bestOf, int targetStreak)
            : this(kind, shuffled.Names, bestOf,
                   targetStreak, shuffled.Starter)
        {
        }

        private Cup(CupKind kind, string[] players, int bestOf,
                    int targetStreak, int starterIndex)
        {
            if (!Enum.IsDefined(kind))
                throw new ArgumentException("Unknown cup kind.");

            if (bestOf != 1 && bestOf != 3 && bestOf != 5)
                throw new ArgumentException("Best of must be 1, 3 or 5.");

            if (targetStreak < 1 || targetStreak > 100)
                throw new ArgumentException("The target streak must be 1 to 100.");

            if (players.Length < 2 || players.Length > 16 ||
                starterIndex < 0 || starterIndex >= players.Length)
                throw new ArgumentException("A cup needs 2 to 16 players.");

            Kind = kind;
            BestOf = bestOf;
            TargetStreak = targetStreak;
            needed = kind == CupKind.Crew ? 1 : bestOf / 2 + 1;

            names = (string[])players.Clone();
            starter = starterIndex;
            Players = Array.AsReadOnly(names);

            index = new Dictionary<string, int>(
                StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < names.Length; i++)
            {
                string name = names[i];

                if (!ValidName(name) || !index.TryAdd(name, i))
                    throw new ArgumentException("Invalid or duplicate player name.");
            }

            left = new bool[names.Length];
            matches = new List<CupMatch>();
            fixtures = new List<Fixture>();
            history = new List<Command>();
            places = NewPlaces();
            longest = new int[names.Length];

            if (kind == CupKind.Single || kind == CupKind.Double)
                BuildBracket();
            else if (kind == CupKind.RoundRobin)
                BuildRoundRobin();

            Refresh();
        }

        private static string[] ReadPlayers(IEnumerable<string> players)
        {
            if (players == null)
                throw new ArgumentNullException(nameof(players));

            return players.Take(17).ToArray();
        }

        private static (string[] Names, int Starter) Shuffle(
            IEnumerable<string> players, Random random)
        {
            if (random == null)
                throw new ArgumentNullException(nameof(random));

            string[] list = ReadPlayers(players);

            if (list.Length < 2 || list.Length > 16)
                throw new ArgumentException("A cup needs 2 to 16 players.");

            int first = 0;

            for (int i = list.Length - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);

                (list[i], list[j]) = (list[j], list[i]);

                if (first == i)
                    first = j;
                else if (first == j)
                    first = i;
            }

            return (list, first);
        }

        private Dictionary<string, int> NewPlaces() =>
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        private int Find(string name) =>
            name != null && index.TryGetValue(name, out int i) ? i : -1;

        private string Name(int i) => i < 0 ? null : names[i];

        private CupMatch GetMatch(int id) =>
            id > 0 && id <= matches.Count ? matches[id - 1] : null;

        private static Slot Seed(int i) => new Slot { Seed = i };

        private CupMatch NewMatch(string round)
        {
            var m = new CupMatch
            {
                Id = matches.Count + 1,
                Round = round
            };

            matches.Add(m);
            return m;
        }

        private (Slot Win, Slot Lose) Pair(
            Slot a, Slot b, string round, int eliminationStage = 0)
        {
            if (a == null || b == null)
                return (a ?? b, null);

            CupMatch m = NewMatch(round);
            m.EliminationStage = eliminationStage;

            fixtures.Add(new Fixture { Match = m, A = a, B = b });

            return (
                new Slot { Match = m },
                new Slot { Match = m, Loser = true }
            );
        }

        private static string WinnerRound(
            int round, int total, bool single)
        {
            if (round == total)
                return single ? "Final" : "Winners' final";

            if (round == total - 1)
                return single ? "Semifinal" : "Winners' semifinal";

            return single
                ? $"Round {round}"
                : $"Winners' round {round}";
        }

        private void BuildBracket()
        {
            var order = new List<int> { 0, 1 };
            int rounds = 1;

            // Mirrored seeding gives every available bye to a top seed.
            while (order.Count < names.Length)
            {
                int size = order.Count * 2;
                order = order.SelectMany(s =>
                    new[] { s, size - 1 - s }).ToList();
                rounds++;
            }

            Slot[] winners = order.Select(s =>
                s < names.Length ? Seed(s) : null).ToArray();

            var drops = new List<Slot[]>();

            for (int r = 1; r <= rounds; r++)
            {
                var next = new Slot[winners.Length / 2];
                var losers = new Slot[next.Length];

                for (int i = 0; i < next.Length; i++)
                {
                    var pair = Pair(winners[2 * i], winners[2 * i + 1],
                        WinnerRound(r, rounds, Kind == CupKind.Single),
                        Kind == CupKind.Single ? r : 0);

                    next[i] = pair.Win;
                    losers[i] = pair.Lose;
                }

                drops.Add(losers);
                winners = next;
            }

            Slot undefeated = winners[0];

            if (Kind == CupKind.Single)
            {
                final = undefeated.Match;
                return;
            }

            Slot[] lower = drops[0];
            int stage = 0;

            for (int r = 1; r < rounds; r++)
            {
                // First reduce the lower bracket to the size of the
                // next winners round, then admit that round's losers.
                stage++;
                lower = Contract(lower, $"Losers' round {stage}", stage);

                stage++;
                var merged = new Slot[lower.Length];

                for (int i = 0; i < merged.Length; i++)
                {
                    // Cross adjacent bracket regions to avoid immediate rematches.
                    int other = merged.Length > 1 ? i ^ 1 : i;

                    string round = r == rounds - 1
                        ? "Losers' final"
                        : $"Losers' round {stage}";

                    merged[i] = Pair(lower[i], drops[r][other],
                        round, stage).Win;
                }

                lower = merged;
            }

            Slot challenger = lower[0];

            var grand = Pair(undefeated, challenger, "Grand final");
            final = grand.Win.Match;

            reset = Pair(grand.Win, grand.Lose,
                "Grand final reset").Win.Match;
        }

        private Slot[] Contract(Slot[] slots, string round, int stage)
        {
            var output = new Slot[slots.Length / 2];

            for (int i = 0; i < output.Length; i++)
                output[i] = Pair(slots[2 * i], slots[2 * i + 1],
                    round, stage).Win;

            return output;
        }

        private void BuildRoundRobin()
        {
            var circle = Enumerable.Range(0, names.Length).ToList();

            if (circle.Count % 2 != 0)
                circle.Add(-1);

            int rounds = circle.Count - 1;

            for (int r = 0; r < rounds; r++)
            {
                for (int i = 0; i < circle.Count / 2; i++)
                {
                    int a = circle[i];
                    int b = circle[circle.Count - 1 - i];

                    if (a >= 0 && b >= 0)
                        Pair(Seed(a), Seed(b), $"Round {r + 1}");
                }

                int last = circle[circle.Count - 1];
                circle.RemoveAt(circle.Count - 1);
                circle.Insert(1, last);
            }
        }

        private void LockPrevious(CupMatch current)
        {
            foreach (CupMatch m in matches)
            {
                if (m == current || m.State != CupMatchState.Done)
                    continue;

                if (m.A == current.A || m.A == current.B ||
                    m.B == current.A || m.B == current.B)
                {
                    if (m.LastGame != null)
                        m.LastGame.Locked = true;
                }
            }
        }

        private void Begin(CupMatch m)
        {
            LockPrevious(m);

            if (m.LastGame != null)
                m.LastGame.Locked = true;

            m.Open = true;
        }

        private void UpdateMatch(
            CupMatch m, int a, int b, bool eligible = true,
            int stockA = 3, int stockB = 3)
        {
            if ((m.A != a || m.B != b) &&
                (m.Games.Count != 0 || m.Open || m.Forced >= 0))
                throw new InvalidOperationException("A started match changed players.");

            m.A = a;
            m.B = b;
            m.PlayerA = Name(a);
            m.PlayerB = Name(b);
            m.StocksA = stockA;
            m.StocksB = stockB;

            m.WinsA = 0;
            m.WinsB = 0;
            m.StocksLeft = 0;
            m.Won = Unknown;
            m.Winner = null;
            m.Forfeit = false;
            m.Disputed = false;

            if (a < 0 || b < 0 || !eligible)
            {
                m.State = CupMatchState.Waiting;
                return;
            }

            foreach (CupGame g in m.Games)
            {
                if (g.Disputed)
                {
                    m.Disputed = true;
                    continue;
                }

                if (g.Winner == a)
                    m.WinsA++;
                else
                    m.WinsB++;

                m.StocksLeft = g.Stocks;
            }

            if (m.Forced < 0 && !m.Disputed)
            {
                if (m.WinsA >= needed)
                    m.Won = a;
                else if (m.WinsB >= needed)
                    m.Won = b;
            }

            // Completed results survive subsequent departures.
            if (m.Won < 0 && m.Forced < 0 && (left[a] || left[b]))
            {
                LockPrevious(m);

                m.Forced = left[a] && left[b]
                    ? Math.Min(a, b)
                    : left[a] ? b : a;

                if (m.LastGame != null)
                    m.LastGame.Locked = true;

                m.Open = false;
            }

            if (m.Forced >= 0)
            {
                m.Won = m.Forced;
                m.Forfeit = true;
                m.Disputed = false;

                if (m.Won == a)
                    m.WinsA = needed;
                else
                    m.WinsB = needed;

                m.StocksLeft = Kind == CupKind.Crew
                    ? m.Won == a ? stockA : stockB
                    : 0;
            }

            if (m.Won >= 0)
            {
                m.State = CupMatchState.Done;
                m.Winner = Name(m.Won);
            }
            else
            {
                m.State = m.Open || m.Disputed
                    ? CupMatchState.Playing
                    : CupMatchState.Ready;
            }
        }

        private void Refresh()
        {
            Winner = null;
            places = NewPlaces();

            switch (Kind)
            {
                case CupKind.Single:
                case CupKind.Double:
                    RefreshBracket();
                    break;

                case CupKind.RoundRobin:
                    RefreshRoundRobin();
                    break;

                case CupKind.KingOfTheHill:
                case CupKind.Crew:
                    RefreshDynamic();
                    break;
            }
        }

        private void RefreshBracket()
        {
            resetActive = false;

            foreach (Fixture f in fixtures)
            {
                if (f.Match == reset)
                {
                    resetActive =
                        final.State == CupMatchState.Done &&
                        final.Won == final.B;

                    UpdateMatch(reset,
                        resetActive ? f.A.Value : Unknown,
                        resetActive ? f.B.Value : Unknown);

                    continue;
                }

                UpdateMatch(f.Match, f.A.Value, f.B.Value);
            }

            CupMatch deciding = resetActive ? reset : final;

            if (deciding.State != CupMatchState.Done)
                return;

            Winner = Name(deciding.Won);
            places[Winner] = 1;

            if (Kind == CupKind.Double)
                places[Name(deciding.Loser)] = 2;

            foreach (CupMatch m in matches)
            {
                if (m.EliminationStage > 0 &&
                    m.State == CupMatchState.Done)
                    places[Name(m.Loser)] = EliminationPlace(m);
            }
        }

        private int EliminationPlace(CupMatch m)
        {
            int later = matches.Count(other =>
                other.EliminationStage > m.EliminationStage);

            return later + (Kind == CupKind.Double ? 3 : 2);
        }

        private void RefreshRoundRobin()
        {
            var blocked = new bool[names.Length];
            var wins = new int[names.Length];

            bool done = true;

            foreach (Fixture f in fixtures)
            {
                int a = f.A.Value;
                int b = f.B.Value;

                CupMatch m = f.Match;

                UpdateMatch(m, a, b, !blocked[a] && !blocked[b]);

                if (m.State == CupMatchState.Done)
                {
                    wins[m.Won]++;
                }
                else
                {
                    blocked[a] = true;
                    blocked[b] = true;
                    done = false;
                }
            }

            if (done)
                FinishByScore(wins);
        }

        private void FinishByScore(int[] score)
        {
            int[] order = Enumerable.Range(0, names.Length)
                .OrderBy(i => left[i])
                .ThenByDescending(i => score[i])
                .ThenBy(i => i)
                .ToArray();

            Winner = names[order[0]];
            places[Winner] = 1;

            int place = 2;

            for (int i = 1; i < order.Length; i++)
            {
                int player = order[i];
                int previous = order[i - 1];

                if (i == 1 ||
                    score[player] != score[previous] ||
                    left[player] != left[previous])
                    place = i + 1;

                places[names[player]] = place;
            }
        }

        private void TrimMatches(int count)
        {
            if (matches.Count <= count)
                return;

            for (int i = count; i < matches.Count; i++)
            {
                CupMatch m = matches[i];

                if (m.Open || m.Games.Count != 0 || m.Forced >= 0)
                    throw new InvalidOperationException("A started match was removed.");
            }

            matches.RemoveRange(count, matches.Count - count);
        }

        private void RefreshDynamic()
        {
            var queue = Enumerable.Range(0, names.Length).ToList();
            var stocks = Enumerable.Repeat(3, names.Length).ToArray();

            longest = new int[names.Length];

            int hill = -1;
            int streak = 0;
            int i = 0;

            // Rebuild derived queue and stock totals from completed bouts.
            // A disputed result can replace only its untouched successor.
            while (i < matches.Count)
            {
                CupMatch m = matches[i];

                UpdateMatch(m, m.A, m.B, true,
                    Kind == CupKind.Crew ? stocks[m.A] : 3,
                    Kind == CupKind.Crew ? stocks[m.B] : 3);

                if (m.State != CupMatchState.Done)
                {
                    TrimMatches(i + 1);

                    if (manualEnd && Kind == CupKind.KingOfTheHill)
                        FinishByScore(longest);

                    return;
                }

                int winner = m.Won;
                int loser = m.Loser;

                if (Kind == CupKind.Crew)
                {
                    stocks[winner] = m.StocksLeft;
                    stocks[loser] = 0;
                }
                else
                {
                    queue.Remove(winner);
                    queue.Remove(loser);
                    queue.Insert(0, winner);
                    queue.Add(loser);

                    streak = hill == winner ? streak + 1 : 1;
                    hill = winner;

                    longest[winner] = Math.Max(longest[winner], streak);

                    if (streak >= TargetStreak)
                    {
                        TrimMatches(i + 1);
                        FinishByScore(longest);
                        return;
                    }
                }

                i++;
            }

            if (Kind == CupKind.Crew)
            {
                int a = Enumerable.Range(0, names.Length)
                    .FirstOrDefault(p =>
                        p % 2 == 0 && !left[p] && stocks[p] > 0, -1);

                int b = Enumerable.Range(0, names.Length)
                    .FirstOrDefault(p =>
                        p % 2 == 1 && !left[p] && stocks[p] > 0, -1);

                if (a < 0 || b < 0)
                {
                    FinishCrew(a >= 0 ? 0 : 1);
                    return;
                }

                CupMatch m = NewMatch($"Crew match {i + 1}");
                UpdateMatch(m, a, b, true, stocks[a], stocks[b]);
            }
            else
            {
                queue.RemoveAll(p => left[p]);

                if (manualEnd || queue.Count < 2)
                {
                    FinishByScore(longest);
                    return;
                }

                CupMatch m = NewMatch($"Hill match {i + 1}");
                UpdateMatch(m, queue[0], queue[1]);
            }
        }

        private void FinishCrew(int team)
        {
            Winner = $"Team {team + 1}";

            for (int i = 0; i < names.Length; i++)
                places[names[i]] = i % 2 == team ? 1 : 2;
        }

        public int Team(string name)
        {
            int p = Find(name);

            return Kind == CupKind.Crew && p >= 0 ? p % 2 + 1 : 0;
        }

        public string Start(int match)
        {
            if (history.Count >= MaxEvents - 17)
                return "The cup has reached its report limit.";

            if (!ApplyStart(match))
                return "This match cannot start now.";

            history.Add(new Command(StartCommand, match));
            return "";
        }

        private bool ApplyStart(int id)
        {
            CupMatch m = GetMatch(id);

            if (Finished || m == null || m.Disputed ||
                m.State != CupMatchState.Ready)
                return false;

            Begin(m);
            m.State = CupMatchState.Playing;
            return true;
        }

        public string Report(
            string from, int match, string winner, int stocksLeft)
        {
            int reporter = Find(from);
            int won = Find(winner);
            CupMatch m = GetMatch(match);

            if (reporter < 0)
                return "This player is not in the cup.";

            if (m == null || m.A < 0 || m.B < 0)
                return "This match is not ready.";

            if (won < 0 || (won != m.A && won != m.B))
                return "The winner must be one of the two players.";

            int available = won == m.A ? m.StocksA : m.StocksB;

            if (stocksLeft < 1 || stocksLeft > available)
                return "The winner's remaining stocks are invalid.";

            if (history.Count >= MaxEvents - 17)
                return "The cup has reached its report limit.";

            string error = ApplyReport(m, reporter, won,
                stocksLeft, out bool changed);

            if (changed)
            {
                history.Add(new Command(ReportCommand, match,
                    reporter, won == m.A ? 0 : 1, stocksLeft));

                Refresh();
            }

            return error;
        }

        private string ApplyReport(CupMatch m, int from, int winner,
                                   int stocks, out bool changed)
        {
            changed = false;

            bool participant = from == m.A || from == m.B;
            CupGame last = m.LastGame;

            if (!participant && from != starter)
                return "Only the two players can report this match.";

            if (!m.Open && last != null)
            {
                bool same = last.Winner == winner &&
                            last.Stocks == stocks;

                if (last.Disputed && !last.Locked &&
                    !m.Forfeit && !manualEnd)
                {
                    if (from == starter)
                    {
                        last.Winner = winner;
                        last.Stocks = stocks;
                        last.Disputed = false;
                        last.Locked = true;
                        changed = true;

                        return "";
                    }

                    if (same || (from == last.Other &&
                        winner == last.OtherWinner &&
                        stocks == last.OtherStocks))
                        return "";

                    return "The starter must settle this dispute.";
                }

                if (same && (participant || from == starter))
                    return "";

                if (last.Locked || m.Forfeit || manualEnd)
                    return "This game result is already closed.";

                if (!participant)
                    return "Only the two players can report this match.";

                if (from == last.From)
                    return "You have already reported this game.";

                last.Other = from;
                last.OtherWinner = winner;
                last.OtherStocks = stocks;
                last.Disputed = true;
                changed = true;

                return "";
            }

            if (!participant)
                return "Only the two players can report this match.";

            if (Finished || m.Forfeit ||
                (m.State != CupMatchState.Ready &&
                 m.State != CupMatchState.Playing))
                return "This match cannot be reported now.";

            if (!m.Open)
                Begin(m);

            m.Games.Add(new CupGame
            {
                From = from,
                Winner = winner,
                Stocks = stocks
            });

            m.Open = false;
            changed = true;

            return "";
        }

        public bool Leave(string name)
        {
            int p = Find(name);

            if (history.Count >= MaxEvents || !ApplyLeave(p))
                return false;

            history.Add(new Command(LeaveCommand, p));
            return true;
        }

        private bool ApplyLeave(int player)
        {
            if (Finished || player < 0 || player >= names.Length ||
                left[player] || left.Count(p => !p) <= 1)
                return false;

            left[player] = true;
            Refresh();

            return true;
        }

        public bool End()
        {
            if (history.Count >= MaxEvents || !ApplyEnd())
                return false;

            history.Add(new Command(EndCommand, 0));
            return true;
        }

        private bool ApplyEnd()
        {
            if (Kind != CupKind.KingOfTheHill || Finished ||
                matches.Any(m => m.Disputed))
                return false;

            manualEnd = true;

            foreach (CupMatch m in matches)
            {
                if (m.LastGame != null)
                    m.LastGame.Locked = true;
            }

            Refresh();
            return true;
        }

        public bool Undo()
        {
            int last = history.FindLastIndex(c => c.Type == ReportCommand);

            if (last < 0)
                return false;

            var restored = new Cup(Kind, names, BestOf,
                TargetStreak, starter);

            for (int i = 0; i < last; i++)
            {
                if (!restored.Replay(history[i]))
                    throw new InvalidOperationException("Invalid cup history.");
            }

            // Keep later departures. Starts and an ending that depended
            // on the removed report must be made again.
            for (int i = last + 1; i < history.Count; i++)
            {
                if (history[i].Type == LeaveCommand)
                    restored.Replay(history[i]);
            }

            left = restored.left;
            matches = restored.matches;
            fixtures = restored.fixtures;
            history = restored.history;
            final = restored.final;
            reset = restored.reset;
            resetActive = restored.resetActive;
            manualEnd = restored.manualEnd;
            longest = restored.longest;
            places = restored.places;
            Winner = restored.Winner;

            return true;
        }

        private bool Replay(Command c)
        {
            if (history.Count >= MaxEvents)
                return false;

            switch (c.Type)
            {
                case StartCommand:
                    if (history.Count >= MaxEvents - 17 ||
                        !ApplyStart(c.Id))
                        return false;
                    break;

                case LeaveCommand:
                    if (!ApplyLeave(c.Id))
                        return false;
                    break;

                case EndCommand:
                    if (c.Id != 0 || !ApplyEnd())
                        return false;
                    break;

                case ReportCommand:
                    if (history.Count >= MaxEvents - 17)
                        return false;

                    CupMatch m = GetMatch(c.Id);

                    if (m == null || m.A < 0 || m.B < 0 ||
                        c.From < 0 || c.From >= names.Length ||
                        c.Side < 0 || c.Side > 1 ||
                        c.Stocks < 1 ||
                        c.Stocks > (c.Side == 0 ? m.StocksA : m.StocksB))
                        return false;

                    int winner = c.Side == 0 ? m.A : m.B;

                    if (ApplyReport(m, c.From, winner, c.Stocks,
                            out bool changed) != "" || !changed)
                        return false;

                    Refresh();
                    break;

                default:
                    return false;
            }

            history.Add(c);
            return true;
        }

        private static string Ordinal(int n)
        {
            int lastTwo = n % 100;

            string suffix = lastTwo >= 11 && lastTwo <= 13
                ? "th"
                : (n % 10) switch
                {
                    1 => "st",
                    2 => "nd",
                    3 => "rd",
                    _ => "th"
                };

            return $"{n}{suffix}";
        }

        private string Describe(Slot slot)
        {
            if (slot.Value >= 0)
                return names[slot.Value];

            CupMatch m = slot.Match;

            string result = slot.Loser ? "loser" : "winner";

            if (m.PlayerA != null && m.PlayerB != null)
                return $"the {result} of {m.PlayerA} and {m.PlayerB}";

            return $"the {result} of {m.Round}";
        }

        public static bool ValidName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl)) return false;
            try { return Utf8.GetByteCount(name) <= 64; }
            catch (EncoderFallbackException) { return false; }
        }

        public bool Eliminated(string name)
        {
            int p = Find(name);
            return p >= 0 && (left[p] || matches.Any(m => m.State == CupMatchState.Done &&
                m.Loser == p && (m.EliminationStage > 0 || Kind == CupKind.Crew)));
        }

        public string Next(string name)
        {
            int p = Find(name);

            if (p < 0)
                return "You are not in this cup.";

            if (Finished && places.TryGetValue(names[p], out int place))
                return place == 1
                    ? "You won!"
                    : $"You are out: {Ordinal(place)}";

            if (left[p])
                return "You have left the cup.";

            foreach (CupMatch m in Matches)
            {
                if (m.State == CupMatchState.Done ||
                    (m.A != p && m.B != p))
                    continue;

                if (m.Disputed)
                    return "Wait for the starter to settle your match.";

                if (m.State == CupMatchState.Playing)
                    return $"You are playing {Name(m.A == p ? m.B : m.A)}.";

                if (m.State == CupMatchState.Ready)
                    return $"You play {Name(m.A == p ? m.B : m.A)} now";

                Fixture f = fixtures.Find(x => x.Match == m);

                if (f != null)
                {
                    Slot opponent = m.A == p ? f.B : f.A;

                    return opponent.Value >= 0
                        ? $"You play {Describe(opponent)} when you are both ready"
                        : $"You play {Describe(opponent)}";
                }
            }

            CupMatch eliminated = matches.Find(m =>
                m.EliminationStage > 0 &&
                m.State == CupMatchState.Done &&
                m.Loser == p);

            if (eliminated != null)
                return $"You are out: {Ordinal(EliminationPlace(eliminated))}";

            if (Kind == CupKind.Crew)
            {
                if (matches.Any(m =>
                    m.State == CupMatchState.Done && m.Loser == p))
                    return "You are out, and your team is still playing.";

                return "Wait for your turn with your team.";
            }

            if (Kind == CupKind.KingOfTheHill)
                return "You are in the queue.";

            return "You are waiting for the results.";
        }

        public string Save()
        {
            var bytes = new List<byte>
            {
                (byte)Kind,
                (byte)BestOf,
                (byte)TargetStreak,
                (byte)starter,
                (byte)names.Length
            };

            foreach (string name in names)
            {
                byte[] text = Utf8.GetBytes(name);
                bytes.Add((byte)text.Length);
                bytes.AddRange(text);
            }

            // Small bracket match IDs need only one command byte.
            // A game report adds one byte for reporter, winner and stocks.
            foreach (Command c in history)
            {
                int shortId = Math.Min(c.Id, 63);

                bytes.Add((byte)((c.Type << 6) | shortId));

                if (shortId == 63)
                {
                    bytes.Add((byte)(c.Id & 255));
                    bytes.Add((byte)(c.Id >> 8));
                }

                if (c.Type == ReportCommand)
                    bytes.Add((byte)(c.From |
                        (c.Side << 4) | (c.Stocks << 5)));
            }

            byte[] payload = bytes.ToArray();
            bytes.AddRange(SHA256.HashData(payload));

            return "1:" + Convert.ToBase64String(bytes.ToArray());
        }

        public static Cup Load(string text)
        {
            if (text == null || text.Length > MaxText ||
                !text.StartsWith("1:", StringComparison.Ordinal))
                return null;

            try
            {
                byte[] bytes = Convert.FromBase64String(text.Substring(2));

                if (bytes.Length < 37)
                    return null;

                int end = bytes.Length - 32;

                byte[] hash = SHA256.HashData(bytes.AsSpan(0, end));

                if (!CryptographicOperations.FixedTimeEquals(
                    hash, bytes.AsSpan(end)))
                    return null;

                int pos = 0;

                int Read()
                {
                    if (pos >= end)
                        throw new FormatException("Truncated cup.");

                    return bytes[pos++];
                }

                CupKind kind = (CupKind)Read();
                int bestOf = Read();
                int target = Read();
                int starter = Read();
                int count = Read();

                if (count < 2 || count > 16)
                    return null;

                var names = new string[count];

                for (int i = 0; i < count; i++)
                {
                    int length = Read();

                    if (length < 1 || length > 64 || length > end - pos)
                        return null;

                    names[i] = Utf8.GetString(bytes, pos, length);
                    pos += length;
                }

                var cup = new Cup(kind, names, bestOf, target, starter);

                while (pos < end)
                {
                    if (cup.history.Count >= MaxEvents)
                        return null;

                    int header = Read();
                    int type = header >> 6;
                    int id = header & 63;

                    if (id == 63)
                    {
                        int low = Read();
                        id = low | (Read() << 8);

                        if (id < 63)
                            return null;
                    }

                    Command c;

                    if (type == ReportCommand)
                    {
                        int report = Read();

                        if ((report & 128) != 0)
                            return null;

                        c = new Command(type, id,
                            report & 15,
                            (report >> 4) & 1,
                            (report >> 5) & 3);
                    }
                    else
                    {
                        c = new Command(type, id);
                    }

                    if (!cup.Replay(c))
                        return null;
                }

                // Reject alternative encodings and impossible histories.
                return cup.Save() == text ? cup : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static IEnumerable<string> Awards(
            IReadOnlyList<CupMatch> done,
            IReadOnlyDictionary<string,
                (int Yells, int Falls, double TalkSeconds)> fun)
        {
            var result = new List<string>();

            var games = done
                .Where(m => m != null && m.State == CupMatchState.Done)
                .SelectMany(m => m.Games
                    .Where(g => !g.Disputed)
                    .Select(g => (
                        Player: g.Winner == m.A ? m.PlayerA : m.PlayerB,
                        g.Stocks)))
                .ToArray();

            if (games.Length != 0)
            {
                var wins = games.GroupBy(g => g.Player)
                    .OrderByDescending(g => g.Count())
                    .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                    .First();

                result.Add($"Win collector: {wins.Key} won {wins.Count()} games");

                var clutch = games.Where(g => g.Stocks == 1)
                    .GroupBy(g => g.Player)
                    .OrderByDescending(g => g.Count())
                    .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();

                if (clutch != null)
                    result.Add($"Clutch: {clutch.Key} won on the last stock " +
                        $"{clutch.Count()} times");

                var fullest = games.OrderByDescending(g => g.Stocks)
                    .ThenBy(g => g.Player, StringComparer.OrdinalIgnoreCase)
                    .First();

                result.Add($"Stock saver: {fullest.Player} won with " +
                    $"{fullest.Stocks} stocks left");
            }

            var marathon = done
                .Where(m => m != null &&
                    m.State == CupMatchState.Done &&
                    m.Games.Any(g => !g.Disputed))
                .OrderByDescending(m => m.Games.Count(g => !g.Disputed))
                .ThenBy(m => m.Id)
                .FirstOrDefault();

            if (marathon != null)
            {
                int count = marathon.Games.Count(g => !g.Disputed);

                result.Add($"Main event: {marathon.PlayerA} and " +
                    $"{marathon.PlayerB} played {count} games");
            }

            if (fun != null)
            {
                var entries = fun.Where(x =>
                    !string.IsNullOrWhiteSpace(x.Key)).ToArray();

                var yells = entries.Where(x => x.Value.Yells > 0)
                    .OrderByDescending(x => x.Value.Yells)
                    .ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();

                var falls = entries.Where(x => x.Value.Falls > 0)
                    .OrderByDescending(x => x.Value.Falls)
                    .ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();

                var talk = entries.Where(x =>
                    double.IsFinite(x.Value.TalkSeconds) &&
                    x.Value.TalkSeconds > 0)
                    .OrderByDescending(x => x.Value.TalkSeconds)
                    .ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();

                var social = new List<string>();

                if (yells.Key != null)
                    social.Add($"Hype announcer: {yells.Key}, " +
                        $"{yells.Value.Yells} yells");

                if (falls.Key != null)
                    social.Add($"Frequent flyer: {falls.Key}, " +
                        $"{falls.Value.Falls} falls");

                if (talk.Key != null)
                {
                    double minutes = talk.Value.TalkSeconds / 60;

                    string duration = minutes >= 1
                        ? minutes.ToString("0.#", CultureInfo.InvariantCulture)
                            + " minutes"
                        : talk.Value.TalkSeconds.ToString(
                            "0.#", CultureInfo.InvariantCulture) + " seconds";

                    social.Add($"Philosopher: {talk.Key} talked {duration}");
                }

                // Include the evening's social awards before filling the
                // remaining spaces with match awards.
                return social.Concat(result).Take(6).ToArray();
            }

            return result.Take(6).ToArray();
        }
    }
}
