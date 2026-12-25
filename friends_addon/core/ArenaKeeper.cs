// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace OpenSmash.FriendsCore;

// All deadlines are local monotonic milliseconds. No clock or address comes from a peer.
public sealed class ArenaKeeper
{
    public readonly record struct Peer(string Room, bool Open, bool Share);
    public readonly record struct Letter(string To, string Text);
    public readonly record struct Walk(bool Host, string Friend);
    public static string Ticket() => Convert.ToHexString(RandomNumberGenerator.GetBytes(8));

    const long Hold = 60000, Wait = 600000, Fresh = 16000, Gone = 12000;
    readonly int _places;
    public ArenaKeeper(int capacity = 8) => _places = Math.Clamp(capacity, 2, 8) - 1;

    sealed class Place(string who)
    {
        public readonly string Who = who;
        public long Until;
    }
    sealed class Request(string who, string ticket, long now)
    {
        public readonly string Who = who, Ticket = ticket;
        public readonly long Until = now + Wait;
        public long Seen = now, Offered;
    }
    readonly List<Place> _placesTaken = new();
    readonly List<Request> _line = new();
    readonly Dictionary<string, (string Token, long Until)> _members = new();
    readonly Dictionary<string, (string Room, long Until)> _full = new();
    readonly Dictionary<string, (string Room, long Until)> _hosts = new();
    readonly Dictionary<string, long> _quit = new();
    readonly Dictionary<(string Who, string Ticket), long> _retired = new();
    readonly Dictionary<string, long> _seen = new();
    readonly ArenaMessages _rate = new();
    readonly List<Letter> _out = new();
    string _room = "", _target = "", _mine = "", _next = "", _ticket = "";
    long _announceUntil;
    long _until, _pulse, _lost = -1, _leaderUntil, _expectedUntil, _offer;
    bool _hosting, _expectedHost, _left, _sent, _moving, _wasFull, _orphan, _broke = true;
    string _expected = "";
    public bool Active => _room.Length != 0 || _hosts.Count != 0 || _seen.Count != 0;
    public bool Waiting => _ticket.Length > 0;
    public bool Returning => !_hosting && _lost >= 0 && !_sent && (_broke || _moving);
    public bool Pending => Waiting || Returning;
    public bool Guest => !_hosting && !_left && _target.Length > 0 && _lost < 0 && !Waiting;
    public string HostFor(string friend, string room, long now)
    {
        if (room.Length == 0 || _hosts.TryGetValue(friend, out var own) && own.Room == room && own.Until > now) return friend;
        var hosts = _hosts.Where(x => x.Value.Room == room && x.Value.Until > now).Take(2).ToArray();
        return hosts.Length == 1 ? hosts[0].Key : friend;
    }

    public bool Full(string who, string room, long now) =>
        _full.TryGetValue(who, out var f) && f.Room == room && now < f.Until;
    public Letter[] Drain() { var letters = _out.ToArray(); _out.Clear(); return letters; }

    void Send(string who, string kind, string value)
    {
        if (_out.Count < 640) _out.Add(new(who, "1|" + _room + "|" + kind + "|" + value));
    }

    public void Expect(bool host, string friend, long now)
    {
        Cancel();
        _expectedHost = host;
        _expected = friend;
        _expectedUntil = now + 300000;
    }

    public bool Queue(string who, string room, long now)
    {
        if (!Full(who, room, now) || _room.Length != 0 || room.Length == 0) return false;
        _room = room;
        _target = who;
        _ticket = Ticket();
        _until = now + Wait;
        _expectedUntil = _pulse = 0;
        return true;
    }

    public void Cancel()
    {
        if (Waiting) Send(_target, "cancel", _ticket);
        else if (Guest || Returning) Send(_target, "leave", _mine);
        _expectedUntil = 0;
        if (Waiting || _lost >= 0) Clear();
        else _left = true;
    }

    void Clear()
    {
        _room = _target = _mine = _next = _ticket = "";
        _lost = -1;
        _pulse = _leaderUntil = _offer = 0;
        _hosting = _left = _sent = _moving = _wasFull = _orphan = false;
        _placesTaken.Clear();
        _line.Clear();
        _members.Clear();
        _quit.Clear();
        _retired.Clear();
    }

    // OSF3 retries carry the same envelope. A replay must not renew a lease.
    public bool Hear(string who, string id, string text, long now, IReadOnlyDictionary<string, Peer> peers)
    {
        if (!peers.TryGetValue(who, out var peer) || text.Length > 64 || id.Length != 16) return false;
        var p = text.Split('|');
        if (p.Length != 5 || p[0] != "1" || SmashList.Read(p[1] + "|" + p[2]) == null ||
            p[4].Length != 16 || !p[4].All(char.IsAsciiHexDigitUpper)) return false;
        string room = p[1] + "|" + p[2], token = p[4], key = who + "|" + id;
        if (_seen.ContainsKey(key)) return true;
        if (_seen.Count >= 4096 || !_rate.Allow(who, now)) return false;
        _seen[key] = now + 30000;
        switch (p[3])
        {
            case "full" or "open" when peer.Room == room:
                _hosts[who] = (room, now + Fresh);
                if (p[3] == "full") _full[who] = (room, now + Fresh);
                else _full.Remove(who);
                break;
            case "member" when room == _room && peer.Room == room && !_moving:
                if (!_quit.ContainsKey(who) && _lost < 0 && !Waiting) _members[who] = (token, now + Fresh);
                break;
            case "next" when room == _room && peer.Room == room && who == _target && !Waiting && !_moving:
                _next = token;
                _leaderUntil = now + Fresh;
                break;
            case "leave" when _hosting && room == _room && _members.TryGetValue(who, out var member) && member.Token == token:
                _members.Remove(who);
                _quit[who] = now + Hold;
                break;
            case "wait" when _hosting && _lost < 0 && room == _room && peer.Share && peer.Room.Length == 0:
                if (_retired.ContainsKey((who, token))) return false;
                var request = _line.Find(x => x.Who == who);
                if (request == null && _line.Count < 64) _line.Add(new(who, token, now));
                else if (request?.Ticket == token) request.Seen = now;
                break;
            case "cancel" when _hosting && room == _room:
                if (_retired.Count < 1024) _retired[(who, token)] = now + Wait;
                _line.RemoveAll(x => x.Who == who && x.Ticket == token);
                break;
            case "go" when Waiting && room == _room && peer.Room == room && who == _target && token == _ticket:
                if (_offer == 0) _offer = now + Hold;
                break;
            default: return false;
        }
        return true;
    }

    public void Step(long now, string here, IReadOnlyDictionary<string, Peer> peers, bool open, Func<Walk, bool> walk, bool own = false, bool broke = true, bool away = false)
    {
        _broke = broke;
        foreach (var k in _seen.Where(x => now >= x.Value).Select(x => x.Key).ToArray()) _seen.Remove(k);
        foreach (var k in _full.Where(x => now >= x.Value.Until || !peers.ContainsKey(x.Key)).Select(x => x.Key).ToArray()) _full.Remove(k);
        foreach (var k in _hosts.Where(x => now >= x.Value.Until || !peers.ContainsKey(x.Key)).Select(x => x.Key).ToArray()) _hosts.Remove(k);
        foreach (var k in _members.Keys.Where(k => !peers.ContainsKey(k)).ToArray()) _members.Remove(k);
        if (Waiting)
        {
            if (here.Length != 0 || now >= _until || !peers.TryGetValue(_target, out var host) || host.Room != _room ||
                _offer != 0 && now >= _offer) Cancel();
            else
            {
                if (now >= _pulse) { Send(_target, "wait", _ticket); _pulse = now + 5000; }
                if (_offer != 0 && walk(new(false, _target)))
                {
                    string friend = _target;
                    Clear();
                    Expect(false, friend, now);
                }
                return;
            }
        }
        if (here.Length != 0)
        {
            if (here != _room)
            {
                Clear();
                _room = here;
                _mine = Ticket();
                _hosting = now < _expectedUntil && _expectedHost;
                _announceUntil = now + Hold;
                if (!_hosting && now < _expectedUntil && peers.TryGetValue(_expected, out var friend) && friend.Room == here)
                    _target = _expected;
                _expectedUntil = 0;
            }
            _lost = -1;
            _sent = _moving = false;
            if (_left) return;
            if (own && !_hosting) { _hosting = true; _target = ""; _announceUntil = now + Hold; }   // (opened by hand, in the game's own menu)
            if (_hosting) Host(now, peers);
            else
            {
                // The host is gone, and the game still shows its error: what was agreed holds, however long that is read.
                if (peers.TryGetValue(_target, out var chief) && _next.Length > 0)
                    _orphan = chief.Room != here || now >= _leaderUntil;
                if (_leaderUntil == 0 && HostFor(_target, here, now) is { Length: > 0 } chosen &&
                    peers.TryGetValue(chosen, out var host) && host.Room == here) _target = chosen;
                if (now >= _pulse)
                {
                    foreach (var (who, peer) in peers)
                        if (peer.Room == here && peer.Share) Send(who, "member", _mine);
                    _pulse = now + 5000;
                }
            }
            return;
        }
        if (_room.Length == 0) return;
        if (_hosting && !_left)
        {
            // A single stale shared-memory sample is not a new arena.
            if (_lost < 0) _lost = now;
            if (now - _lost >= 3000) Clear();
            return;
        }
        if (_left || !peers.TryGetValue(_target, out var old)) { Clear(); return; }
        if (_lost < 0) { _lost = now; _until = now + Hold; }
        if (now >= _until) { Clear(); return; }
        if (_sent || now - _lost < 3000) return; // Ignore a missing sample and give B a chance.
        // (The next host is only told to who is in the arena: outside, the host's own sign of life counts.)
        bool alive = _hosts.TryGetValue(_target, out var sign) && sign.Room == _room;
        if (old.Room != _room || broke && !alive && _leaderUntil != 0 && now >= _leaderUntil) _moving = true;
        if (!_moving)
        {
            // Room advertisements outlive a crashed host. Wait for a live pulse before using one.
            if (_leaderUntil != 0 && (!_hosts.TryGetValue(_target, out var live) || live.Until - Fresh < _lost)) return;
            // No error from the game, and the host still there: they left themselves, and nobody brings them back.
            // (away: on their way to Training or a side match, which come back by themselves)
            if (!broke)
            {
                if (!away && now - _lost >= Gone) { Send(_target, "leave", _mine); Clear(); }
                return;
            }
            _sent = walk(new(false, _target));
            return;
        }
        if (_leaderUntil < _lost && !_orphan || _next.Length == 0) return;
        if (_next == _mine)
        {
            if (open && walk(new(true, ""))) { Clear(); Expect(true, "", now); }
            return;
        }
        if (_members.Values.Count(x => x.Token == _next) != 1) return;
        foreach (var (who, member) in _members)
            if (member.Token == _next && (member.Until >= _lost || _orphan) && peers.TryGetValue(who, out var peer) && peer.Open &&
                peer.Room.Length > 0 && peer.Room != _room && _hosts.TryGetValue(who, out var fresh) && fresh.Room == peer.Room)
            {
                if (walk(new(false, who))) { Clear(); Expect(false, who, now); }
                return;
            }
    }

    void Host(long now, IReadOnlyDictionary<string, Peer> peers)
    {
        foreach (var k in _retired.Where(x => now >= x.Value).Select(x => x.Key).ToArray()) _retired.Remove(k);
        foreach (var k in _quit.Where(x => now >= x.Value || !peers.ContainsKey(x.Key)).Select(x => x.Key).ToArray()) _quit.Remove(k);
        bool Present(string who, Peer p) => p.Room == _room &&
            (!_members.TryGetValue(who, out var m) || now < m.Until);
        foreach (var seat in _placesTaken.ToArray())
        {
            if (!peers.TryGetValue(seat.Who, out var peer) || !peer.Share) { _placesTaken.Remove(seat); continue; }
            if (_quit.ContainsKey(seat.Who) && peer.Room != _room)
            {
                _placesTaken.Remove(seat);
                _quit.Remove(seat.Who);
            }
            else if (Present(seat.Who, peer)) seat.Until = 0;
            else if (seat.Until == 0) seat.Until = now + Hold;
            else if (now >= seat.Until) _placesTaken.Remove(seat);
        }
        foreach (var (who, peer) in peers)
            if (Present(who, peer) && peer.Share && !_quit.ContainsKey(who) && !_placesTaken.Any(x => x.Who == who))
                _placesTaken.Add(new(who));
        foreach (var r in _line.ToArray())
        {
            if (now < r.Until && now - r.Seen < Fresh && (r.Offered == 0 || now < r.Offered) &&
                peers.TryGetValue(r.Who, out var p) && p.Share && p.Room.Length == 0 && !_placesTaken.Any(s => s.Who == r.Who)) continue;
            _line.Remove(r);
            if (_retired.Count < 1024) _retired[(r.Who, r.Ticket)] = now + Wait;
        }
        int free = _places - _placesTaken.Count - _line.Count(x => x.Offered != 0);
        foreach (var r in _line)
        {
            if (r.Offered != 0 || free <= 0) continue;
            free--;
            r.Offered = now + Hold;
            Send(r.Who, "go", r.Ticket);
        }
        bool full = free <= 0;
        if (now < _pulse && full == _wasFull && !_placesTaken.Any(x => x.Until == now + Hold)) return;
        _pulse = now + 5000;
        bool announce = full || _wasFull || now < _announceUntil;
        _wasFull = full;
        // Only the host orders arrivals. Peers never vote using their own clocks.
        var next = _placesTaken.FirstOrDefault(s => s.Until == 0 && peers[s.Who].Open &&
            _members.TryGetValue(s.Who, out var m) && m.Until > now);
        foreach (var (who, peer) in peers)
        {
            if (!peer.Share) continue;
            if (announce || peer.Room == _room || _placesTaken.Any(x => x.Who == who)) Send(who, full ? "full" : "open", _mine);
            if (peer.Room == _room) Send(who, "next", next == null ? _mine : _members[next.Who].Token);
        }
        foreach (var r in _line.Where(x => x.Offered > 0 && x.Offered != now + Hold)) Send(r.Who, "go", r.Ticket);
    }
}
