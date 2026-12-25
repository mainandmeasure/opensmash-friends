// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Runtime.Versioning;

namespace OpenSmash.FriendsCore
{
    // Runs on the companion's thread. A question echoes the guest's fresh end-of-match
    // token; an answer echoes the host's. Neither can carry over to another fight.
    public sealed partial class ArenaRoom
    {
        readonly Action<string,string> _send;
        readonly Func<long> _clock;
        readonly Dictionary<string,int> _votes = new();
        readonly Dictionary<string,string> _ready = new();
        string _round = "", _question = "", _leader = "";
        int _slot = -1, _players, _run;
        bool _conflict;
        IReadOnlyDictionary<string, int>? _slots;
        int Needed => _players - (_slot >= 0 ? 1 : 0);
        long _until;
        bool _mine, _fought;
        internal bool PendingFight => _fought;
        public bool Host { get; }
        public bool Enabled { get; private set; }
        public int Limit { get; private set; } = 3; // zero = no limit
        public bool Asking => _round != "" && !_mine && (Host || _question != "") && _clock() < _until;
        public int Seconds => (int)Math.Clamp((_until - _clock() + 999) / 1000, 0, 10);
        public event Action? Go;
        public IReadOnlyList<string> People { get; private set; } = Array.Empty<string>();
        public ArenaRoom(bool host, Action<string,string> send, Func<long>? clock = null)
        {
            Host = host;
            _send = send;
            _clock = clock ?? (() => Environment.TickCount64);
        }

        string Rules => $"S{(Enabled ? 1 : 0)}{Limit}";
        public void Members(string[] names)
        {
            if (names.Length > 7 || names.Distinct().Count() != names.Length) names = Array.Empty<string>();
            if (People.SequenceEqual(names)) return;
            if (People.Except(names).Any()) { Cancel(); _conflict = false; }
            else if (_round != "" && names.Length != People.Count) Cancel();
            if (!names.Contains(_leader)) { _leader = ""; if (!Host) Enabled = false; }
            var added = names.Except(People).ToArray();
            People = names;
            foreach (var name in added) _send(name, Host ? Rules : "GET");
        }

        public void Configure(bool enabled, int limit)
        {
            if (!Host || limit is not (0 or 1 or 3 or 5) || _fought || _round != "") return;
            (Enabled, Limit) = (enabled, limit);
            if (!enabled) _run = 0;
            foreach (var name in People) _send(name, Rules);
        }

        public void Fight(int slot, int players)
        {
            if (!_fought) { if (_round != "") Cancel(); _slot = -1; _players = 0; _slots = null; _fought = true; }
            if (slot == -1 && _slot == -1 && players is >= 2 and <= 8) _players = players;
            if (players is >= 2 and <= 8 && slot >= 0 && slot < players) (_slot, _players) = (slot, players);
        }

        public void Returned(IReadOnlyDictionary<string, int>? slots = null)
        {
            if (!_fought) return;
            _fought = false;
            // With spectators, require one independently observed peer per remote fighter.
            _slots = slots;
            if (!Enabled || _players < 2 || People.Count == 0 || !Host && (_slot < 0 || _leader == "" || _conflict) ||
                Host && (People.Count < Needed || Limit > 0 && _run >= Limit || People.Count > Needed && slots == null))
            { Cancel(); return; }
            _round = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
            _until = _clock() + 10000;
            _mine = Host && _slot < 0;
            if (Host) { foreach (var name in People) Ask(name); }
            else _send(_leader, $"R{_round}{_slot}{_players}");
        }

        void Ask(string name)
        {
            if (!_ready.TryGetValue(name, out var token)) return;
            int slot = token[16] - '0';
            if (!Eligible(name, slot)) { _ready.Remove(name); return; }
            _send(name, "Q" + token + _round);
        }

        bool Eligible(string name, int slot)
        {
            if (slot == _slot || slot >= _players) return false;
            if (_slots == null || !_slots.TryGetValue(name, out int seen)) return People.Count == Needed;
            return seen == slot && _slots.Values.Count(n => n == slot) == 1;
        }

        public void Tick() { if (_round != "" && _clock() >= _until) Cancel(); }
        void Cancel() { _run = 0; Finish(); }
        void Finish()
        {
            if (Host && _round != "") foreach (var name in _ready.Keys) _send(name, "E" + _round);
            _ready.Clear(); _votes.Clear(); _round = _question = "";
        }

        public void Vote(bool yes)
        {
            if (!Asking) return;
            _mine = true;
            if (!Host) { _send(_leader, (yes ? "Y" : "N") + _question + _round + _slot + _players); return; }
            if (!yes) Cancel(); else Check();
        }

        void Check()
        {
            if (!_mine || _votes.Count != Needed || _clock() >= _until) return;
            _run++;
            Finish();
            Go?.Invoke();
        }

        static bool Token(string s) => s.Length == 16 && s.All(char.IsAsciiHexDigitUpper);
        public void Receive(string from, string word)
        {
            Tick();
            if (!People.Contains(from) || word.Length is < 3 or > 35) return;
            if (Host)
            {
                if (word == "GET") { _send(from, Rules); return; }
                if (Enabled && word is ['R', ..] && word.Length == 19 && Token(word[1..17]) &&
                    (_fought || _round != "") && word[18] - '0' == _players && word[17] >= '0' &&
                    word[17] - '0' < _players && word[17] - '0' != _slot && _ready.TryAdd(from, word[1..]))
                {
                    if (_round != "") Ask(from);
                }
                else if (_round != "" && word.Length == 35 && word[0] is 'Y' or 'N' &&
                    word[1..17] == _round && _ready.TryGetValue(from, out var ready) && word[17..] == ready && !_votes.ContainsKey(from))
                {
                    int slot = ready[16] - '0';
                    if (word[0] == 'N' || !Eligible(from, slot) || _votes.ContainsValue(slot)) { Cancel(); return; }
                    _votes[from] = slot;
                    Check();
                }
                return;
            }
            if (_conflict) return;
            if (word is ['S', '0' or '1', '0' or '1' or '3' or '5'])
            {
                if (_leader != "" && _leader != from) { Cancel(); _conflict = true; _leader = ""; Enabled = false; return; }
                _leader = from; Enabled = word[1] == '1'; Limit = word[2] - '0';
                if (!Enabled) Cancel();
            }
            else if (_leader != from) return;
            else if (Enabled && _round != "" && word.Length == 35 && word[0] == 'Q' && word[1..19] == $"{_round}{_slot}{_players}" &&
                Token(word[19..]) && _question == "")
            { _leader = from; _question = word[19..]; }
            else if (_question != "" && word == "E" + _question) Finish();
        }
    }

    public sealed partial class Near
    {
        [SupportedOSPlatform("windows")]
        internal bool Opened(uint room) => room != 0 && _view is { Capacity: >= 112 } v &&
            v.ReadUInt32(104) == room && v.ReadUInt32(108) == room;
    }

    public sealed partial class Engine
    {
        public ArenaRoom? ArenaState { get; private set; }
        public event Action? RematchGo;
        (int Game, string Lobby, uint Room, bool Host) _seat;
        readonly Dictionary<string,IPEndPoint> _seats = new();
        readonly Dictionary<string,(long At, int N)> _words = new();
        string _scope = "";

        bool Seated(Friend f, IPEndPoint to) => _presence is { } line && Data.Online && f.By.Length == 0 &&
            Here.Arena != 0 && _seat.Lobby == Here.Lobby && _seat.Room == Here.Arena &&
            f.Seen != null && f.Code.Length > 0 && !Data.IsBlocked(f.Name) && !Data.BlockedAddress(f.Code) &&
            to.Equals(AddressOf(f.Code, _port)) && PlaysToo(line, f, to) &&
            (There(f.Code) == Here || _inArena && !Racing && Together(to, new()));

        void RefreshArena(int game)
        {
            if (game == 0 || Here.Arena == 0 || _presence == null || !Data.Online)
            { ArenaState = null; _seats.Clear(); return; }
            bool host = OperatingSystem.IsWindows() && _doorway.Opened(_room);
            if (ArenaState == null || _seat != (game, _lobby, _room, host))
            {
                _seat = (game, _lobby, _room, host);
                _scope = SmashList.Hash(_lobby + "|" + _room);
                _boardMark = Convert.ToUInt64(_scope, 16);
                _finish = null;
                ArenaState = new ArenaRoom(host, SendVote);
                var room = ArenaState;
                room.Go += () =>
                {
                    if (!_disposed && room == ArenaState && _game is { HasExited: false } current && current.Id == _seat.Game &&
                        room.People.All(n => _seats.TryGetValue(n, out var to) && Data.Find(n) is { } f && Seated(f, to)))
                        { RematchGo?.Invoke(); Wish("press:plus"); }   // (route\press.h: the arena's own + button, once)
                };
                _words.Clear();
            }
            _seats.Clear();
            foreach (var f in Data.List)
                if (f.Code.Length > 0 && AddressOf(f.Code, _port) is { } to && Seated(f, to))
                {
                    if (_seats.ContainsValue(to) || _seats.Count == 7) { _seats.Clear(); break; }
                    _seats.TryAdd(f.Name, to);
                }
            foreach (var old in _words.Keys.Except(_seats.Keys).ToArray()) _words.Remove(old);
            ArenaState.Members(_seats.Keys.ToArray());
            ArenaState.Tick();
        }

        void SendVote(string name, string text)
        {
            var room = ArenaState;
            if (_presence is not { } line || !_seats.TryGetValue(name, out var to)) return;
            _ = line.TellAsync(to, "vote1", _scope + text, () => !_disposed && room == ArenaState && line == _presence &&
                Data.Find(name) is { } f && Seated(f, to), 3, 300);
        }

        void HearVote(Presence.Word w)
        {
            if (Unconfirmed(w.From.Address) || ArenaState is not { } room || w.Text.Length is < 19 or > 51 || !w.Text.StartsWith(_scope, StringComparison.Ordinal)) return;
            string? name = _seats.FirstOrDefault(p => p.Value.Equals(w.From)).Key;
            if (name == null || Data.Find(name) is not { } f || !Seated(f, w.From)) return;
            var (at, n) = _words.GetValueOrDefault(name);
            long now = Environment.TickCount64;
            if (now - at >= 1000) (at, n) = (now, 0);
            if (n >= 12) return;
            _words[name] = (at, n + 1);
            if (w.Text[16..] == "ID?") { CodeAsked(w, room, f); return; }
            _presence?.Answer(w, "ok");
            room.Receive(name, w.Text[16..]);
        }

        public void ArenaFrame(int game, int phase, bool back)
        {
            if (ArenaState is not { } room || _seat.Game != game) return;
            ArenaAudio(phase, back, room);
            if (phase == 2)
            {
                int players = _lobbyLog.Players;
                if (players == 0 && Group is { } group) players = System.Numerics.BitOperations.PopCount((uint)group.Scene.Present);
                room.Fight(_lobbyLog.Local, players);
            }
            else if (phase == 0 && back && room.PendingFight) room.Returned(Group?.Seats());
            room.Tick();
        }
    }
}
