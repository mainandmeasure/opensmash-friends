// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;

namespace OpenSmash.FriendsCore;

public sealed partial class Engine
{
    public ArenaKeeper Keeper { get; private set; } = new();
    public Action<string>? ArenaCard { get; set; }
    readonly Dictionary<string, ArenaKeeper.Peer> _nearby = new();
    readonly Dictionary<IPAddress, string> _keepers = new();
    int _keeping;

    static string WhereArena((string Lobby, uint Arena) a) =>
        a.Arena == 0 ? "" : a.Arena.ToString(CultureInfo.InvariantCulture) + "|" + a.Lobby;

    string ArenaHostFor(string code) => Keeper.HostFor(code, WhereArena(There(code)), Environment.TickCount64);

    public bool ArenaFull(string code)
    {
        string host = ArenaHostFor(code);
        return Keeper.Full(host, WhereArena(There(code)), Environment.TickCount64) && Mine(host) && There(host) == There(code);
    }

    public bool WaitForPlace(string code)
    {
        if (_room != 0 || _way != null || !Mine(code) || !ArenaListed(code) || !ArenaFull(code) ||
            !Keeper.Queue(ArenaHostFor(code), WhereArena(There(code)), Environment.TickCount64)) return false;
        ArenaCard?.Invoke("Waiting for a place");
        Changed();
        return true;
    }

    public void LeavePlace()
    {
        Keeper.Cancel();
        SendKeeper();
        Changed();
    }

    // Use the same visibility as TellRoom. Ambiguous addresses cannot make decisions.
    void KeepArena(int game)
    {
        if (_private || !Data.Online || _presence is not { } line || game == 0)
        {
            if (_keeping != 0) { Keeper = new(); _keeping = 0; _nearby.Clear(); _keepers.Clear(); }
            return;
        }
        if (_keeping != 0 && game != _keeping) Keeper = new();
        _keeping = game;
        _nearby.Clear();
        _keepers.Clear();
        if (_room == 0 && _rooms.Count == 0 && !Keeper.Active) return;
        foreach (var f in Data.List)
        {
            if (f.By.Length != 0 || f.Seen == null || f.Code.Length == 0 || Data.IsBlocked(f.Name) ||
                Data.BlockedAddress(f.Code) || AddressOf(f.Code, _port) is not { } to) continue;
            if (!_keepers.TryAdd(to.Address, f.Code))
            {
                _nearby.Remove(_keepers[to.Address]);
                _keepers[to.Address] = "";
                continue;
            }
            _nearby[f.Code] = new(WhereArena(There(f.Code)), line.PortOf(to.Address) == "open",
                line.Online(to.Address) && (Data.OpenLobby || Welcome(f.Code)));
        }
        bool was = Keeper.Pending;
        Keeper.Step(Environment.TickCount64, WhereArena(Here), _nearby, PortSays() == "open", move =>
        {
            if (_way != null || _room != 0 || _lobby.Length == 0 || !move.Host && (!Mine(move.Friend) || !ArenaListed(move.Friend))) return false;
            if (!_shell.Walk(move.Host, move.Host ? "Opening your arena" : "Joining your friend")) return false;
            Only(move.Friend);
            return true;
        }, OperatingSystem.IsWindows() && _room != 0 && _doorway.Opened(_room), Environment.TickCount64 - _errorAt < 90000, Trip != null);
        SendKeeper();
        if (!was && Keeper.Returning) ArenaCard?.Invoke("Going back to the arena");
        if (was != Keeper.Pending) Changed();
    }

    void HearKeeper(Presence.Word word)
    {
        if (_keeping == 0 || word.Text.Length > 64 || !Data.Online || _private || _presence is not { } line ||
            !_keepers.TryGetValue(word.From.Address, out var code) || code.Length == 0 || !Mine(code) ||
            !_nearby.TryGetValue(code, out var peer)) return;
        _nearby[code] = peer with { Room = WhereArena(There(code)), Share = Data.OpenLobby || Welcome(code) };
        bool full = ArenaFull(code);
        if (Keeper.Hear(code, word.Id, word.Text, Environment.TickCount64, _nearby)) line.Answer(word, "ok");
        if (full != ArenaFull(code)) Changed();
    }

    void SendKeeper()
    {
        foreach (var letter in Keeper.Drain())
        {
            if (!Data.Online || _presence is not { } line || AddressOf(letter.To, _port) is not { } to ||
                !_keepers.TryGetValue(to.Address, out var code) || code != letter.To || !Mine(code)) continue;
            // Each pulse replaces the last. Never retry an obsolete offer or send after a block.
            _ = line.TellAsync(to, "keep", letter.Text, () => !_disposed && _presence == line, 1);
        }
    }
}

// Talk checks the OSF3 envelope for retries before charging a message.
public sealed class ArenaMessages
{
    readonly Dictionary<string, Queue<long>> _recent = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _muted = new(StringComparer.OrdinalIgnoreCase);
    public bool Muted(string friend) => _muted.Contains(friend);
    public void Toggle(string friend) { if (!_muted.Remove(friend)) _muted.Add(friend); }
    public bool Allow(string friend, long now)
    {
        if (Muted(friend)) return false;
        if (!_recent.TryGetValue(friend, out var times))
        {
            if (_recent.Count >= 512)
            {
                foreach (var k in _recent.Where(x => now - x.Value.Last() >= 10000).Select(x => x.Key).ToArray()) _recent.Remove(k);
                if (_recent.Count >= 512) return false;
            }
            _recent[friend] = times = new();
        }
        while (times.Count > 0 && now - times.Peek() >= 10000) times.Dequeue();
        if (times.Count >= 5) return false;
        times.Enqueue(now);
        return true;
    }
    public void Forget(string friend) { _muted.Remove(friend); _recent.Remove(friend); }
    public void Rename(string before, string after)
    {
        if (_muted.Remove(before)) _muted.Add(after);
        if (_recent.Remove(before, out var times)) _recent[after] = times;
    }
}
