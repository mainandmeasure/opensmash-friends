// SPDX-License-Identifier: GPL-3.0-or-later
// Who waits, who plays beside it, and the tournament of the friends in one arena. The arena's host keeps all of it; the others
// tell what they do and hear what is on. Names are each player's own for their friends, so only the words that are read are sent.
//   to the host    F a fight of mine began; E<slot><players><W L ?><stocks> it ended; T keep my place; B I am here again;
//                  S<name> a side match with that one, please; D it is over
//   from the host  K your place is kept; W another two play; N you are next; G your side match may begin; X not now;
//                  U<lines> what is on; C<bracket>
//   between two    ? a side match?; Y yes; X no; O it begins; R I come
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenSmash.FriendsCore
{
    /// <summary>how a fight ended, as one of its fighters saw it. Result: W, L, or ? when it cannot be told</summary>
    public readonly record struct FightEnd(int Slot, int Players, char Result, int Stocks)
    {
        public string Text => $"E{Slot}{Players}{Result}{Stocks}";
        /// <summary>the same fight, now that it is clear who won it, and with how many stocks</summary>
        public FightEnd Won(int slot, int stocks) => this with { Result = slot == Slot ? 'W' : 'L', Stocks = System.Math.Clamp(stocks, 0, 9) };
        public static FightEnd? Read(string s) => s.Length == 5 && s[0] == 'E' && s[1] is >= '0' and <= '7' && s[2] is >= '2' and <= '8' && s[1] < s[2]
            && s[3] is 'W' or 'L' or '?' && s[4] is >= '0' and <= '9' ? new(s[1] - '0', s[2] - '0', s[3], s[4] - '0') : null;
    }

    // Runs on the companion's thread.
    public sealed class ArenaPlan
    {
        const int AskMs = 20000, AnswerMs = 6000, SideMs = 20 * 60000, AwayMs = 60 * 60000, SidesMax = 3;
        public const string Me = "";   // (in the line: the host's own place)
        readonly Action<string, string> _send;
        readonly Func<long> _clock;
        readonly string _me;
        public bool Host { get; }
        public IReadOnlyList<string> People { get; private set; } = Array.Empty<string>();
        public string Leader { get; private set; } = "";
        /// <summary>something on the page is another</summary>
        public event Action? Changed;
        /// <summary>out of the arena now: to Training, or to a side match with that friend</summary>
        public event Action<TripKind, string>? Off;
        public string Said { get; private set; } = "";
        /// <summary>what is on, a line each: for everybody</summary>
        public IReadOnlyList<string> Board { get; private set; } = Array.Empty<string>();
        /// <summary>this player fought last, as far as is known: the ring is still theirs</summary>
        public bool InRing { get; private set; }

        public ArenaPlan(bool host, string me, Action<string, string> send, Func<long>? clock = null)
        {
            (Host, _send, _clock) = (host, send, clock ?? (() => Environment.TickCount64));
            _me = Short(me) is { Length: > 0 } name ? name : "Host";
            if (host) _line.Add(Me);
        }

        internal static string Short(string s)
        {
            s = new string(s.Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (s.Length > 16) s = s[..(char.IsHighSurrogate(s[15]) ? 15 : 16)].TrimEnd();
            return s;
        }
        string Named(string name) => name == Me ? _me : Short(name);
        void Say(string what) { Said = what; Changed?.Invoke(); }

        // ---- the line (the host's): who waited longest is first

        readonly List<string> _line = new();
        readonly HashSet<string> _fighting = new();
        readonly Dictionary<string, (long Since, bool Left, bool Called)> _away = new();
        readonly Dictionary<string, FightEnd> _ends = new();
        long _began, _over;
        public IReadOnlyList<string> Line => _line;
        public bool IsAway(string name) => _away.ContainsKey(name);

        public void Members(IReadOnlyList<string> names, string leader)
        {
            if (!Host && leader != Leader) { Leader = leader; Board = Array.Empty<string>(); CupBoard = null; Changed?.Invoke(); }
            if (People.SequenceEqual(names)) return;
            var came = names.Except(People).ToArray();
            People = names.ToArray();
            if (!Host) return;
            foreach (string name in _away.Keys.ToArray())
                if (!People.Contains(name)) _away[name] = _away[name] with { Left = true };
                else if (_away[name].Left) Stays(name);
            foreach (string gone in _line.Where(n => n != Me && !People.Contains(n) && !_away.ContainsKey(n)).ToArray()) Gone(gone);
            foreach (string name in came)
            {
                if (!_line.Contains(name)) _line.Add(name);
                if (Board.Count > 0) _send(name, "U" + string.Join('\n', Board));
                if (_cupText.Length > 0) _send(name, _cupText);
            }
            Tell();
        }
        void Stays(string name) { _away.Remove(name); _sides.RemoveAll(s => s.Owner == name && s.On); }
        void Gone(string name) { _line.Remove(name); _away.Remove(name); _fighting.Remove(name); _ends.Remove(name); _sides.RemoveAll(s => s.Owner == name); }

        void Began(string name)
        {
            if (_fighting.Count == 0) { _began = _clock(); _ends.Clear(); }
            _over = 0;
            _fighting.Add(name);
        }

        void Ended(string name, FightEnd end)
        {
            if (!_fighting.Remove(name)) return;
            _ends[name] = end;
            _over = _clock();
        }

        // Both have told it (or one is late): the result counts, the fighters go to the end of the line, and the next one is called
        void Settle()
        {
            _over = _began = 0;
            _fighting.Clear();
            Result();
            foreach (string name in _ends.Keys) if (_line.Remove(name)) _line.Add(name);
            _ends.Clear();
            var next = Now is { } m ? new[] { m.PlayerA, m.PlayerB }.Select(p => _names.FirstOrDefault(n => n.Value == p).Key) : _line.Take(1);
            foreach (string? name in next.ToArray())
                if (name != null && _away.TryGetValue(name, out var a) && !a.Called && !_sides.Any(s => s.On && (s.Owner == name || s.Other == name)))
                { _away[name] = a with { Called = true }; _send(name, "N"); }
            Tell();
        }

        // ---- what everybody sees

        sealed class Side { public string Owner = "", Other = ""; public long At; public bool On; }
        readonly List<Side> _sides = new();
        string Pair(Side s) => Named(s.Owner) + " vs " + s.Other;

        void Tell()
        {
            if (!Host) return;
            if (!_sides.Any(s => s.On) && _sides.FirstOrDefault() is { } first) { (first.On, first.At) = (true, _clock()); _send(first.Owner, "G"); }
            var lines = _sides.Take(2).Select(s => (s.On ? "Undercard: " : "Up next: ") + Pair(s)).ToList();
            foreach (string name in _away.Keys.Where(n => !_sides.Any(s => s.On && (s.Owner == n || s.Other == Short(n)))).Take(2)) lines.Add(Named(name) + " trains. Place kept");
            if (lines.SequenceEqual(Board)) return;
            Board = lines;
            foreach (string name in People) _send(name, "U" + string.Join('\n', lines));
            Changed?.Invoke();
        }

        // ---- this player

        string _asked = "", _partner = "";
        long _askedAt, _partnerAt, _keep;
        bool _granted;
        /// <summary>who asks this player for a side match; "": nobody</summary>
        public string SideFrom { get; private set; } = "";
        long _sideAt;
        public bool Busy => _asked.Length > 0 || _partner.Length > 0 || _keep != 0;
        /// <summary>may leave the arena for a while: it is somebody else's, and the ring is not this player's</summary>
        public bool Free => !Host && Leader.Length > 0 && !InRing && !Busy;

        public void Train() { if (!Free) return; _keep = _clock(); _send(Leader, "T"); Say("Keeping your place"); }

        public void AskSide(string name)
        {
            if (!Free || name == Leader || !People.Contains(name)) return;
            (_asked, _askedAt, _granted) = (name, _clock(), false);
            _send(name, "?");
            Say("Asking " + Short(name));
        }

        public void AnswerSide(bool yes)
        {
            if (SideFrom.Length == 0) return;
            string to = SideFrom;
            SideFrom = "";
            if (yes && Free) { (_partner, _partnerAt) = (to, _clock()); _send(to, "Y"); Say("Your side match comes next"); }
            else { _send(to, "X"); Changed?.Invoke(); }
        }

        void NoSide(string why) { bool told = _granted || _wanted; (_asked, _granted, _wanted) = ("", false, false); if (told) _send(Leader, "D"); Say(why); }
        bool _wanted;   // (the host has the wish)

        /// <summary>a fight of this player's began, or ended</summary>
        public void Fight() { InRing = true; if (Host) Began(Me); else if (Leader.Length > 0) _send(Leader, "F"); }
        public void Fight(FightEnd end) { if (Host) Ended(Me, end); else if (Leader.Length > 0) _send(Leader, end.Text); }

        public void Tick()
        {
            long now = _clock();
            if (SideFrom.Length > 0 && now - _sideAt >= AskMs) AnswerSide(false);
            if (_asked.Length > 0 && !_wanted && now - _askedAt >= AskMs + 2000) NoSide("No answer");
            else if (_granted && now - _askedAt >= AnswerMs) NoSide(Short(_asked) + " is busy");
            if (_partner.Length > 0 && (now - _partnerAt >= SideMs || !People.Contains(_partner))) _partner = "";
            if (_asked.Length > 0 && !People.Contains(_asked)) NoSide(Short(_asked) + " left");
            if (_keep != 0 && now - _keep >= AnswerMs) { _keep = 0; Say("The arena's host needs the newest Friends"); }
            if (!Host) return;
            if (_began != 0 && now - _began >= 3000) { _began = 0; if (InRing && !_fighting.Contains(Me)) InRing = false; foreach (string n in People) if (!_fighting.Contains(n)) _send(n, "W"); }
            if (_over != 0 && now - _over >= (_fighting.Count == 0 ? 1500 : 10000)) Settle();
            foreach (string name in _away.Where(a => now - a.Value.Since >= AwayMs).Select(a => a.Key).ToArray()) { _away.Remove(name); if (!People.Contains(name)) Gone(name); }
            _sides.RemoveAll(s => s.On && now - s.At >= SideMs);
            Tell();
        }

        public void Hear(string from, string word)
        {
            if (word.Length is 0 or > 780) return;
            bool here = People.Contains(from);
            if (Host && (here || _away.ContainsKey(from))) HostHears(from, word, here);
            if (!here || Host) return;
            if (from == Leader) switch (word[0])
            {
                case 'K' when _keep != 0: _keep = 0; Say(""); Off?.Invoke(TripKind.Training, ""); return;
                case 'W' when word.Length == 1: InRing = false; Changed?.Invoke(); return;
                case 'G' when _wanted && _asked.Length > 0 && !_granted: (_granted, _askedAt) = (true, _clock()); _send(_asked, "O"); return;
                case 'X' when _wanted: NoSide("Not now"); return;
                case 'U': Board = word[1..].Split('\n').Select(l => Clean(l, 60)).Where(l => l.Length > 0).Take(4).ToArray(); Changed?.Invoke(); return;
                case 'C': CupBoard = CupView.Read(word); Changed?.Invoke(); return;
            }
            switch (word)
            {
                case "?": if (Free && SideFrom.Length == 0) { (SideFrom, _sideAt) = (from, _clock()); Changed?.Invoke(); } else if (SideFrom != from) _send(from, "Z"); return;   // (not this player's no: they stand in the ring, or have a plan already)
                case "Y" when from == _asked && !_wanted: _wanted = true; _send(Leader, "S" + Short(from)); Say("Your side match comes next"); return;
                case "X" when from == _asked: NoSide(Short(from) + " said no"); return;
                case "Z" when from == _asked: NoSide(Short(from) + " is busy right now"); return;
                case "O" when from == _partner:
                    _partner = "";
                    if (InRing) { _send(from, "Z"); return; }
                    _send(from, "R"); _send(Leader, "T");
                    Off?.Invoke(TripKind.SideGuest, from);
                    return;
                case "R" when from == _asked && _granted:
                    (_asked, _granted, _wanted) = ("", false, false);
                    _send(Leader, "T");
                    Off?.Invoke(TripKind.SideHost, from);
                    return;
            }
        }
        static string Clean(string s, int most) { s = new string(s.Where(c => !char.IsControl(c)).ToArray()).Trim(); return s.Length > most ? s[..most] : s; }

        void HostHears(string from, string word, bool here)
        {
            if (word == "F" && here) { if (_fighting.Count < 8) Began(from); }
            else if (FightEnd.Read(word) is { } end) Ended(from, end);
            else if (word == "T" && here) { _away[from] = (_clock(), false, false); _send(from, "K"); Tell(); }
            else if (word == "B" && here) { Stays(from); Tell(); }
            else if (word == "D") { _sides.RemoveAll(s => s.Owner == from); Tell(); }
            else if (word[0] == 'S' && here)
            {
                string other = Short(word[1..]);
                if (other.Length == 0 || _sides.Count >= SidesMax || _fighting.Contains(from) || _sides.Any(s => s.Owner == from)) { _send(from, "X"); return; }
                _sides.Add(new Side { Owner = from, Other = other });
                Tell();
            }
        }

        // ---- the tournament (the host's; Cup.cs has the rules)

        Cup? _cup;
        string _cupText = "";
        readonly Dictionary<string, string> _names = new();   // of the line: the name in the bracket
        public CupView? CupBoard { get; private set; }
        /// <summary>the match that is to be played now</summary>
        public CupMatch? Now => _cup is { Finished: false } c ? c.Now.FirstOrDefault(m => m.State is CupMatchState.Ready or CupMatchState.Playing && m.PlayerA != null && m.PlayerB != null) : null;

        public bool StartCup()
        {
            if (!Host || People.Count is < 1 or > 7) return false;
            _names.Clear();
            foreach (string name in People.Prepend(Me))
            {
                string shown = Named(name), one = shown;
                for (int n = 2; _names.Values.Contains(one, StringComparer.OrdinalIgnoreCase); n++) one = shown[..Math.Min(shown.Length, 14)] + " " + n;
                if (!Cup.ValidName(one)) return false;
                _names[name] = one;
            }
            _cup = new Cup(CupKind.Single, _names.Values, 1, new Random());
            Draw();
            return true;
        }
        public void EndCup() { if (_cup == null) return; _cup = null; _names.Clear(); Draw(); }
        public void UndoCup() { if (_cup?.Undo() == true) Draw(); }
        /// <summary>the host says who won, when the game did not</summary>
        public void Won(int match, bool a) { if (Now is { } m && m.Id == match) Report(m, a, 1); }

        void Report(CupMatch m, bool a, int stocks)
        {
            string who = a ? m.PlayerA : m.PlayerB;
            if (_cup!.Report(who, m.Id, who, Math.Clamp(stocks, 1, a ? m.StocksA : m.StocksB)) == "") Draw();
        }

        // Only when the two of this match, and nobody else, told of one fight, and both told the same
        void Result()
        {
            if (Now is not { } m || _ends.Count != 2) return;
            string? a = _names.FirstOrDefault(n => n.Value == m.PlayerA).Key, b = _names.FirstOrDefault(n => n.Value == m.PlayerB).Key;
            if (a == null || b == null || !_ends.TryGetValue(a, out var one) || !_ends.TryGetValue(b, out var two)) return;
            if (one.Players != 2 || two.Players != 2 || one.Slot == two.Slot) return;
            if (one.Result == 'W' && two.Result == 'L') Report(m, true, one.Stocks);
            else if (one.Result == 'L' && two.Result == 'W') Report(m, false, two.Stocks);
        }

        void Draw()
        {
            _cupText = CupView.Write(_cup);
            CupBoard = CupView.Read(_cupText);
            foreach (string name in People) _send(name, _cupText);
            Changed?.Invoke();
        }
    }

    /// <summary>a bracket as it is sent and drawn. State: 0 waits, 1 now, 2 done; A, B: "" when not known yet</summary>
    public sealed record CupView(IReadOnlyList<(string Round, string A, string B, int Winner, int State)> Matches, string Winner)
    {
        internal static string Write(Cup? cup)
        {
            if (cup == null) return "C";
            var names = cup.Players.ToList();
            int At(string? n) => n == null ? -1 : names.IndexOf(n);
            var first = cup.Now.FirstOrDefault(m => m.State is CupMatchState.Ready or CupMatchState.Playing);
            return "C" + At(cup.Winner) + "\x1f" + string.Join('\x1f', names) + "\x1e" + string.Join('\x1e', cup.Matches.Select(m =>
                string.Join('\x1f', ArenaPlan.Short(m.Round ?? ""), At(m.PlayerA), At(m.PlayerB), m.Winner == null ? 0 : m.Winner == m.PlayerA ? 1 : 2, m.State == CupMatchState.Done ? 2 : m == first ? 1 : 0)));
        }

        /// <summary>null: none is on, or it is not understood</summary>
        public static CupView? Read(string text)
        {
            var parts = text.Split('\x1e');
            if (text.Length > 780 || !text.StartsWith('C') || parts.Length is < 2 or > 17) return null;
            var head = parts[0][1..].Split('\x1f');
            if (head.Length is < 3 or > 9 || head.Skip(1).Any(n => n.Length is 0 or > 18 || n.Any(char.IsControl))) return null;
            bool Index(string s, out string name) { name = ""; if (!int.TryParse(s, out int i) || i < -1 || i >= head.Length - 1) return false; if (i >= 0) name = head[i + 1]; return true; }
            if (!Index(head[0], out string winner)) return null;
            var all = new List<(string, string, string, int, int)>();
            foreach (string part in parts.Skip(1))
            {
                var p = part.Split('\x1f');
                if (p.Length != 5 || p[0].Length > 16 || p[0].Any(char.IsControl) || !Index(p[1], out string a) || !Index(p[2], out string b) || p[3] is not ("0" or "1" or "2") || p[4] is not ("0" or "1" or "2")) return null;
                all.Add((p[0], a, b, p[3][0] - '0', p[4][0] - '0'));
            }
            return new CupView(all, winner);
        }
    }
}
