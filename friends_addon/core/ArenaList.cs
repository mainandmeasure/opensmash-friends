// SPDX-License-Identifier: GPL-3.0-or-later
// The game's own friends list and Friends' Arenas: the companion's half of route\friends.c.
//
// Every confirmed friend is told the number of the Battle Arena that this player is in ("room"), while they may come in without
// an invite (Open Door). A number means something only on the lobby server and lobby code it was made on, so both go along as a
// hash. The game shows a friend's arena only when its server lists it as open, and joining is the game's own.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenSmash.FriendsCore
{
    public static class SmashList
    {
        public const int Room = 65516, At = 20;

        /// <summary>the companion's own number for a friend, never 0: it says nothing about them and is no account</summary>
        public static ulong IdOf(string name) => Math.Max(1, BitConverter.ToUInt64(SHA256.HashData(Encoding.UTF8.GetBytes("friend\n" + name.ToLowerInvariant())), 0));

        public static string Hash(string where) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(where)), 0, 8);

        /// <summary>"joined the lobby on a.b.c:5 as 10.13.0.7 (lobby code smash)": the last one of these lines; "" when there is none</summary>
        public static string LobbyOf(string log)
        {
            var m = Regex.Matches(log, @"^\[net\] joined the lobby on (\S+) as \S+ \(lobby code ([^\r\n]*?)\)", RegexOptions.Multiline);
            return m.Count == 0 ? "" : Hash(m[^1].Groups[1].Value.ToLowerInvariant() + "\n" + m[^1].Groups[2].Value);
        }

        public static string Text(IEnumerable<(string Name, int Status, uint Arena)> friends)
        {
            var s = new StringBuilder();
            foreach (var (name, status, arena) in friends.Take(299))
            {
                string id = IdOf(name).ToString("x16");
                s.Append("f ").Append(id).Append(' ').Append(status).Append(' ').Append(new string(name.Select(c => char.IsControl(c) ? ' ' : c).ToArray())).Append('\n');
                if (arena != 0) s.Append("a ").Append(id).Append(' ').Append(arena.ToString(CultureInfo.InvariantCulture)).Append('\n');
            }
            return s.ToString();
        }

        public static (uint Arena, string Lobby)? Read(string word)
        {
            var m = Regex.Match(word, @"^([0-9]{1,10})\|([0-9A-F]{16})\z");
            return m.Success && uint.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint a) && a != 0 ? (a, m.Groups[2].Value) : null;
        }

        /// <summary>into that game's shared memory; false: it has none</summary>
        public static bool Write(int game, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            if (bytes.Length > Room || !OperatingSystem.IsWindows()) return false;
            try
            {
                using var file = MemoryMappedFile.OpenExisting("Local\\osf_list_" + game, MemoryMappedFileRights.ReadWrite);
                using var view = file.CreateViewAccessor(0, At + Room);
                if (view.ReadInt32(0) != 0x314C534F) return false;   // "OSL1"
                int turn = view.ReadInt32(4) & ~1;
                view.Write(4, turn + 1);
                System.Threading.Thread.MemoryBarrier();
                view.Write(8, (uint)Environment.TickCount64);
                view.Write(12, bytes.Length);
                view.WriteArray(At, bytes, 0, bytes.Length);
                System.Threading.Thread.MemoryBarrier();
                view.Write(4, turn + 2);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    public sealed partial class Engine
    {
        static readonly TimeSpan ArenaFor = TimeSpan.FromSeconds(150), ArenaAgain = TimeSpan.FromSeconds(50);
        readonly Dictionary<string, (uint Arena, string Lobby, DateTime At)> _rooms = new();   // by code: the arenas that friends are in
        readonly Dictionary<string, (string What, DateTime At)> _roomTold = new();             // by code: what they were told
        uint _room;
        string _lobby = "";
        long _lobbyRead;
        int _lobbyGame;
        long _roomsNext;

        /// <summary>the Battle Arena this PC's game is in and the lobby server it is on; ("", 0) when either is not known</summary>
        (string Lobby, uint Arena) Here => _room != 0 && _lobby.Length > 0 ? (_lobby, _room) : ("", 0);
        (string Lobby, uint Arena) There(string code) => _rooms.TryGetValue(code, out var a) && DateTime.UtcNow - a.At < ArenaFor ? (a.Lobby, a.Arena) : ("", 0);

        /// <summary>that friend's arena is known, and it is not this one: numbers alone are the same on two servers</summary>
        bool Elsewhere(IPEndPoint to) => Here is { Arena: not 0 } here && Data.List.Any(f => f.By.Length == 0 && f.Code.Length > 0 && to.Equals(AddressOf(f.Code, _port)) && There(f.Code) is { Arena: not 0 } a && a != here);

        /// <summary>that friend is in a Battle Arena of the game's own Online menu</summary>
        public bool InArena(string code) => There(code).Arena != 0;
        /// <summary>... and on the very lobby server that this PC's game is on: the game lists it under Friends' Arenas</summary>
        public bool ArenaListed(string code) => There(code) is { Arena: not 0 } a && a.Lobby == _lobby;

        // Every second or so while a game runs, and once when it ended
        void WatchRooms()
        {
            int game = _game is { HasExited: false } g ? g.Id : 0;
            if (game != _lobbyGame) { _lobbyGame = game; _lobby = ""; _lobbyRead = 0; _room = 0; _errorRead = -21; _errorAt = -1000000; }
            if (game != 0)
            {
                ReadLobby();
                LookToArena();
                WalkOn();
                _room = _outOf == game ? 0 : ArenaOf?.Invoke(game) ?? (OperatingSystem.IsWindows() ? _doorway.Arena(game) : 0);
            }
            RefreshArena(game);
            KeepArena(game);
            RefreshPlan(game);
            foreach (string old in _rooms.Where(a => DateTime.UtcNow - a.Value.At > ArenaFor || !Data.List.Any(f => f.Code == a.Key)).Select(a => a.Key).ToList()) _rooms.Remove(old);
            if (game != 0)
                SmashList.Write(game, SmashList.Text(Data.Sorted().Where(f => !Data.IsBlocked(f.Name) && !Data.BlockedAddress(f.Code)).Select(f =>
                    (f.Name, !Data.Online || f.Code.Length == 0 || !IsOnline(f.Code) && !IsHosting(f.Code) ? 0 : IsHosting(f.Code) || InArena(f.Code) ? 2 : 1,
                     Data.Online && f.By.Length == 0 && ArenaListed(f.Code) && Shows(f.Code) ? There(f.Code).Arena : 0u))));
            if (_presence is { } line && Data.Online)
                foreach (var f in Data.List.Where(f => f.By.Length == 0 && f.Seen != null && f.Code.Length > 0 && !Data.IsBlocked(f.Name) && !Data.BlockedAddress(f.Code)))
                    if (AddressOf(f.Code, _port) is { } to && line.Online(to.Address)) TellRoom(line, f, to);
        }

        long _errorRead = -21, _errorAt = -1000000;   // the last error that the game showed: where in its log, and when it was seen
        void ReadLobby()
        {
            // (a private lobby is a server of its own: who is in it has its secret, and nobody else can tell which it is)
            if (_private) _lobby = _voiceRoom.Length > 0 ? SmashList.Hash("private\n" + _voiceRoom) : "";
            try
            {
                using var log = new FileStream(Path.Combine(_root, "build", "play.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (log.Length < _lobbyRead) { _lobbyRead = 0; _errorRead = -21; if (!_private) _lobby = ""; }   // (a new game's)
                long from = Math.Max(0, _lobbyRead - 400);   // (a line that was not whole the last time)
                if (log.Length == _lobbyRead) return;
                log.Seek(from, SeekOrigin.Begin);
                var bytes = new byte[Math.Min(log.Length - from, 64 << 20)];
                int n = log.ReadAtLeast(bytes, bytes.Length, false);
                string text = Encoding.UTF8.GetString(bytes, 0, n);
                if (!_private && SmashList.LobbyOf(text) is { Length: > 0 } found) _lobby = found;
                int error = text.LastIndexOf("[game] error shown", StringComparison.Ordinal);
                if (error >= 0 && from + Encoding.UTF8.GetByteCount(text.AsSpan(0, error)) is var at && at > _errorRead + 20) (_errorRead, _errorAt) = (at, Environment.TickCount64);
                _lobbyRead = from + n;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        async void TellRoom(Presence line, Friend f, IPEndPoint to)
        {
            string code = f.Code, what = (Data.OpenLobby || _private || Welcome(code)) && Here is { Arena: not 0 } at ? at.Arena.ToString(CultureInfo.InvariantCulture) + "|" + at.Lobby : "-";
            bool known = _roomTold.TryGetValue(code, out var told);
            if (!known && what == "-" || known && told.What == what && (what == "-" || DateTime.UtcNow - told.At < ArenaAgain)) return;
            _roomTold[code] = (what, DateTime.UtcNow);
            string got = await line.TellAsync(to, "room", what, () => !_disposed && _presence == line && Data.List.Contains(f) && f.Code == code && f.By.Length == 0 && !Data.IsBlocked(f.Name) && !Data.BlockedAddress(code), 3);
            if (got.Length == 0 && _roomTold.TryGetValue(code, out var now) && now.What == what) _roomTold[code] = (what == "-" ? "?" : what, DateTime.UtcNow - ArenaAgain + TimeSpan.FromSeconds(15));
        }

        // a friend's PC says which arena it is in
        void Room(Presence.Word w)
        {
            var at = Data.List.Where(f => f.By.Length == 0 && f.Code.Length > 0 && !Data.IsBlocked(f.Name) && !Data.BlockedAddress(f.Code) && w.From.Address.Equals(AddressOf(f.Code, _port)?.Address)).ToList();
            var said = SmashList.Read(w.Text);
            if (at.Count == 0 || said == null && w.Text != "-") return;
            _presence?.Answer(w, "ok");
            bool news = false;
            foreach (var f in at)
            {
                news |= There(f.Code) != (said is { } s ? (s.Lobby, s.Arena) : ("", 0u));
                if (said is { } a) _rooms[f.Code] = (a.Arena, a.Lobby, DateTime.UtcNow); else _rooms.Remove(f.Code);
            }
            if (news) { VoicePulse(true); Changed(); }
        }
    }
}
