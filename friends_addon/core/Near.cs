// SPDX-License-Identifier: GPL-3.0-or-later
// Proximity voice: how far apart the two fighters of this PC's own game are (route\route.c, near_run, writes it down).
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Net;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenSmash.FriendsCore
{
    public sealed partial class Near : IDisposable
    {
        const uint OSN2 = 0x324e534f, OSN3 = 0x334e534f;   // (2: a game that an earlier Friends started)

        public sealed record Scene(int Local, int Present, int Positioned, int Silent, float[] XY, bool Spatial = true, float[]? Zone = null, byte[]? Stocks = null)
        {
            /// <summary>how close a fighter is to where a stock is lost: 0 anywhere on the stage, 1 at the border</summary>
            public float Rise(int i)
            {
                if (!Has(i) || Muted(i) || (Positioned & (1 << i)) == 0 || XY.Length != 16 || Zone is not { Length: 4 } z) return 0;
                float w = z[1] - z[0], h = z[2] - z[3], x = XY[2 * i], y = XY[2 * i + 1];
                if (!(w > 100) || !(h > 100) || !float.IsFinite(w) || !float.IsFinite(h) || !float.IsFinite(x) || !float.IsFinite(y)) return 0;
                float left = Math.Min(Math.Min(x - z[0], z[1] - x) / w, Math.Min(z[2] - y, y - z[3]) / h);
                float t = Math.Clamp((.18f - left) / .18f, 0, 1);
                return t * t * (3 - 2 * t);
            }
            /// <summary>The places without gaps: in an arena the game gives each fighter the number of their seat, so two who fight can be 1 and 2 while
            /// seat 0 watches. All who fight see the same places, so each of them comes to the same numbers.</summary>
            public Scene Packed()
            {
                if ((Present & (Present + 1)) == 0) return this;
                int n = 0, local = -1, positioned = 0, silent = 0;
                var xy = new float[XY.Length]; var stocks = Stocks == null ? null : Enumerable.Repeat((byte)255, Stocks.Length).ToArray();
                for (int i = 0; i < 8; i++)
                {
                    if ((Present & 1 << i) == 0) continue;
                    if (i == Local) local = n;
                    positioned |= (Positioned >> i & 1) << n; silent |= (Silent >> i & 1) << n;
                    if (XY.Length == 16) (xy[2 * n], xy[2 * n + 1]) = (XY[2 * i], XY[2 * i + 1]);
                    if (stocks is { Length: 8 }) stocks[n] = Stocks![i];
                    n++;
                }
                return this with { Local = local, Present = (1 << n) - 1, Positioned = positioned, Silent = silent, XY = xy, Stocks = stocks };
            }
            /// <summary>-1: not known</summary>
            public int StocksOf(int i) => Has(i) && Stocks is { Length: 8 } s && s[i] != 255 ? s[i] : -1;
            public static readonly Scene None = new(-1, 0, 0, 0, Array.Empty<float>(), false);
            public bool Has(int i) => i is >= 0 and < 8 && (Present & (1 << i)) != 0;
            public bool Muted(int i) => Has(i) && (Silent & (1 << i)) != 0;
            public (float Gain, float Pan) Mix(int peer)
            {
                if (Muted(peer)) return (0, 0);
                if (!Spatial || !Has(Local) || !Has(peer) || peer == Local || (Positioned & (1 << Local)) == 0 ||
                    (Positioned & (1 << peer)) == 0 || Muted(Local) || XY.Length != 16) return (1, 0);
                float x = XY[2 * peer] - XY[2 * Local], y = XY[2 * peer + 1] - XY[2 * Local + 1];
                if (!float.IsFinite(x) || !float.IsFinite(y)) return (1, 0);
                // (at the border the voice is high instead of gone: Rise)
                return (Math.Max((float)VoiceTune.Loudness(Math.Sqrt(x * x + y * y)), .45f * Rise(peer)), Math.Clamp(x / 100f, -1, 1));
            }
        }

        [SupportedOSPlatform("windows")]
        public Scene Capture(int process, int local, int count, bool stocks, bool spatial)
        {
            if (Look(process) is not (OSN2 or OSN3, _, _) seen || _view == null || _view.Capacity < 80) return Scene.None;
            for (int i = 0; i < 3; i++)
            {
                int seq = _view.ReadInt32(4);
                if ((seq & 1) != 0) continue;
                System.Threading.Thread.MemoryBarrier();
                uint at = _view.ReadUInt32(8);
                int mask = _view.ReadByte(12), positions = _view.ReadByte(13), dead = _view.ReadByte(14), outMask = _view.ReadByte(15);
                float[] xy = new float[16];
                _view.ReadArray(16, xy, 0, 16);
                bool more = seen.Item1 == OSN3 && _view.Capacity >= 108;
                var zone = new float[4]; var left = new byte[8];
                if (more) { _view.ReadArray(80, zone, 0, 4); _view.ReadArray(96, left, 0, 8); }
                System.Threading.Thread.MemoryBarrier();
                if (_view.ReadInt32(4) != seq) continue;
                if (Old(0x314e534f, at, (uint)Environment.TickCount64) || mask == 0) return Scene.None;
                if (count is < 2 or > 8 || local < 0 || local >= count || (mask & ~((1 << count) - 1)) != 0) local = -1;
                return new Scene(local, mask, positions, dead | (stocks ? outMask : 0), xy, spatial, more ? zone : null, more && stocks ? left : null).Packed();
            }
            return Scene.None;
        }

        /// <summary>a fight that is over, while its fighters are still there: the stocks they were left with. The last one is lost in the very frame that ends it</summary>
        [SupportedOSPlatform("windows")]
        public Scene Finale(int process)
        {
            if (Look(process) is not (OSN3, _, _) || _view is not { Capacity: >= 128 } v) return Scene.None;
            int seq = v.ReadInt32(4), mask = v.ReadByte(118);
            var left = new byte[8];
            v.ReadArray(120, left, 0, 8);
            uint at = v.ReadUInt32(8);
            System.Threading.Thread.MemoryBarrier();
            if ((seq & 1) != 0 || v.ReadInt32(4) != seq || mask == 0 || Old(0x314e534f, at, (uint)Environment.TickCount64)) return Scene.None;
            return new Scene(-1, mask, 0, 0, new float[16], false, null, left).Packed();
        }

        /// <summary>the Battle Arena that game is in, 0: none, or it does not tell</summary>
        [SupportedOSPlatform("windows")]
        public uint Arena(int process) => Look(process) is (OSN3, _, _) && _view is { Capacity: >= 108 } v && !Old(0x314e534f, v.ReadUInt32(8), (uint)Environment.TickCount64) ? v.ReadUInt32(104) : 0;

        MemoryMappedFile? _file;
        MemoryMappedViewAccessor? _view;
        int _process;

        /// <summary>1 to 0.05; 1 whenever nothing is known: no such game, no fight of two, or it stopped telling</summary>
        [SupportedOSPlatform("windows")]
        public double Loudness(int process)
        {
            if (Look(process) is not (uint mark, uint at, long what)) return 1;
            if (mark is not (OSN2 or OSN3)) return Of(mark, at, what, (uint)Environment.TickCount64);
            var scene = Capture(process, 0, 2, false, true);
            // Without a local slot, either fighter could be the listener watching after a KO.
            return scene.Present == 3 && scene.Silent == 0 ? scene.Mix(1).Gain : 1;
        }

        /// <summary>a fight of two is on; also when the game does not tell</summary>
        [SupportedOSPlatform("windows")]
        public bool Fights(int process)
        {
            if (Look(process) is not (uint mark, uint at, long what)) return true;
            if (mark is not (OSN2 or OSN3)) return Fights(mark, at, what, (uint)Environment.TickCount64);
            return (at & 1) != 0 || Old(0x314e534f, (uint)what, (uint)Environment.TickCount64) ||
                (byte)(what >> 32) != 0 || _view!.ReadUInt32(4) != at;
        }
        public static bool Fights(uint mark, uint at, long what, uint now) => Old(mark, at, now) || (int)(what >> 32) == 1;

        [SupportedOSPlatform("windows")]
        (uint Mark, uint At, long What)? Look(int process)
        {
            if (process != _process) { Dispose(); _process = process; }
            if (process == 0) return null;
            try
            {
                if (_view == null)
                {
                    _file = MemoryMappedFile.OpenExisting("Local\\osf_near_" + process, MemoryMappedFileRights.Read);
                    _view = _file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
                }
                return (_view.ReadUInt32(0), _view.ReadUInt32(4), _view.ReadInt64(8));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        static bool Old(uint mark, uint at, uint now) => mark != 0x314e534f || now - at > 1000 && at - now > 1000;   // "OSN1"
        public static double Of(uint mark, uint at, long what, uint now)
        {
            if (Old(mark, at, now)) return 1;
            return (int)(what >> 32) switch { 1 => VoiceTune.Loudness(BitConverter.Int32BitsToSingle((int)what)), _ => 1 };
        }

        public void Dispose() { _view?.Dispose(); _file?.Dispose(); _view = null; _file = null; _process = 0; }
    }

    /// <summary>Open Port: 0 not known, 1 open, 2 shut</summary>
    public static class PortMark
    {
        /// <summary>open only when both are; shut as soon as one is known to be</summary>
        public static int Of(string mine, string theirs) => mine == "shut" || theirs == "shut" ? 2 : mine == "open" && theirs == "open" ? 1 : 0;
    }

    /// <summary>who comes and leaves, by the log of the running game: read on from where it was, once a second</summary>
    public sealed class LobbyLog
    {
        int _game, _in;
        public int Local { get; private set; } = -1;
        public int Players { get; private set; }
        public bool Stocks { get; private set; }
        /// <summary>An arena with more than two people: the game's own netcode plays its fights, Local is the seat, and only the game's memory
        /// tells how many fight</summary>
        public bool Seats { get; private set; }
        int _ping;
        long _until;
        public int Ping => Environment.TickCount64 < _until ? _ping : -1;
        bool _netMode;
        void ResetFight() { _until = 0; Local = -1; Players = 0; Stocks = _netMode = Seats = false; }
        long _to, _next;
        bool _read;   // the last look at the log worked
        internal (int Port, string Name)? Match;
        /// <summary>how often somebody came or left</summary>
        public int Changes { get; private set; }
        /// <summary>as far as the log says, there are two in it (who joined a lobby knows only how many were there then)</summary>
        public bool Two => _in == 2;

        public bool Read(string file, int game, bool now = false, bool arena = false)
        {
            if (game != _game) { ResetFight(); (_game, _in, _to, _next, Changes) = (game, 0, 0, 0, 0); }
            if (!now && Environment.TickCount64 < _next) return _read;
            _next = Environment.TickCount64 + 1000;
            Match = null;
            _read = true;
            try
            {
                using var log = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (log.Length < _to) { ResetFight(); (_in, _to) = (0, 0); }
                log.Seek(_to, SeekOrigin.Begin);
                var bytes = new byte[Math.Min(log.Length - _to, 64 << 20)];
                int n = log.ReadAtLeast(bytes, bytes.Length, false), end = Array.LastIndexOf(bytes, (byte)'\n', Math.Max(0, n - 1)) + 1;   // (whole lines)
                if (n == 0 || end == 0) return true;
                _to += end;
                foreach (var line in Encoding.UTF8.GetString(bytes, 0, end).Split('\n'))
                {
                    if (line.StartsWith("[rb] net mode: ", StringComparison.Ordinal) &&
                        Regex.Match(line, @"^\[rb\] net mode: ([2-8]) players, this game player ([1-8]);") is { Success: true } slot)
                    {
                        // The game can announce stocks just before the final slot, even across two reads.
                        if (_netMode) Stocks = false;
                        _netMode = true;
                        Players = slot.Groups[1].Value[0] - '0';
                        Local = slot.Groups[2].Value[0] - '1';
                        if (Local >= Players) Local = -1;
                    }
                    if (line.StartsWith("[rb] results: ", StringComparison.Ordinal) ||
                        line.StartsWith("[rb] net mode (player ", StringComparison.Ordinal)) ResetFight();   // the next fight may be watched only
                    if (arena && Regex.Match(line, @"^\[rb\] online: .+: this game is player ([12]);") is { Success: true } me)
                    {
                        ResetFight();
                        Players = 2;
                        Local = me.Groups[1].Value[0] - '1';
                    }
                    if (arena && Regex.IsMatch(line, @"^\[rb\] online: a Battle Arena match with [2-7] other players' games: left to the game's own netcode")) { ResetFight(); Seats = true; }
                    if (Seats && Regex.Match(line, @"^\[net\] online step: state [0-4], .*, station ([0-7]),") is { Success: true } seat) (Local, Players) = (seat.Groups[1].Value[0] - '0', 8);
                    if (line.StartsWith("[net] online step: the game's own netcode's match ended", StringComparison.Ordinal)) ResetFight();
                    if (line.StartsWith("[rb] mastery: a match's first fight:", StringComparison.Ordinal))
                        Stocks = Regex.IsMatch(line, @", [1-9][0-9]? stocks each,");
                    if (!line.StartsWith("[net] ", StringComparison.Ordinal)) continue;
                    if (line.StartsWith("[net] ping overlay:", StringComparison.Ordinal) &&
                        Regex.Match(line, @"pings P\d (\d+)\b") is { Success: true } ping &&
                        int.TryParse(ping.Groups[1].Value, out int ms) && ms < 10000)
                    { _ping = ms; _until = Environment.TickCount64 + 5000; }
                    if (Regex.IsMatch(line, @"^\[net\] relay: .+ joined room \S+ as ")) { _in++; Changes++; }
                    else if (Regex.IsMatch(line, @"^\[net\] relay: .+ left room \S+\s*$")) { _in--; Changes++; }
                    else if (Regex.Match(line, @"^\[net\] joined room .+ \((\d+) players\)") is { Success: true } m) { ResetFight(); _in = int.Parse(m.Groups[1].Value); Changes++; }
                    else if (line.StartsWith("[net] ldn: disconnected", StringComparison.Ordinal)) { ResetFight(); _in = 0; Changes++; }
                }
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return _read = false; }
        }
    }

    public sealed partial class Engine
    {
        // Who came last into the lobby of this PC's running game, or whose lobby it went into: their address, and what the
        // game's log said until then. As soon as anybody else comes or leaves it is not certain who fights whom, and nobody fades.
        string _beside = "";
        GameId? _besideIn;
        int _besideAt;
        readonly LobbyLog _lobbyLog = new();

        [SupportedOSPlatform("windows")]
        (int Slot, int Players) Fighters => _lobbyLog.Seats && Group is { } g ? (g.Scene.Local, System.Numerics.BitOperations.PopCount((uint)g.Scene.Present)) : (_lobbyLog.Local, _lobbyLog.Players);

        [SupportedOSPlatform("windows")]
        public Near.Scene SoundScene(Near near, bool spatial)
        {
            if (_inArena)
            {
                if (_game is not { HasExited: false } public_) return Near.Scene.None;
                _lobbyLog.Read(Path.Combine(_root, "build", "play.log"), public_.Id, arena: true);
                return near.Capture(public_.Id, _lobbyLog.Local, _lobbyLog.Players, _lobbyLog.Stocks, spatial);
            }
            if (!_private || _ours is not { } game ||
                !_lobbyLog.Read(Path.Combine(_root, "build", "play.log"), game.Pid, arena: Friends.Arena(_voiceRoom))) return Near.Scene.None;
            var scene = near.Capture(game.Pid, _lobbyLog.Local, _lobbyLog.Players, _lobbyLog.Stocks, spatial);
            if (Group != null) return scene;
            if (PlaysWith(Talk.With) == 0) return Near.Scene.None;
            if (scene.Local >= 0 && _lobbyLog.Players == 2) return scene;
            // A two-person lobby without an assigned rollback slot can still use the original distance-only fade.
            return Near.Scene.None;
        }

        void Beside(string code)
        {
            if (_ours is not { } game || AddressOf(code, _port) is not { } at) return;
            (_besideIn, _beside) = (game, at.Address.ToString());
            _lobbyLog.Read(Path.Combine(_root, "build", "play.log"), game.Pid, true);
            _besideAt = _lobbyLog.Changes;
        }

        DateTime _cameIn;   // when somebody from outside was last in a lobby of this PC: its port is open, whatever the router says
        string PortSays() => DateTime.UtcNow - _cameIn < TimeSpan.FromHours(12) ? "open" : !Data.Ports ? "-"
            : _ports.State switch { PortState.Open => "open", PortState.Taken or PortState.Shared => "shut", _ => "-" };

        /// <summary>the running game with one other player in this PC's or their lobby, whether both ports are open (PortMark); game 0: none</summary>
        public (int Game, int Mark) OpenPort()
        {
            if (_ours is not { } game || _besideIn != game || !IPAddress.TryParse(_beside, out var ip) || !_lobbyLog.Read(Path.Combine(_root, "build", "play.log"), game.Pid) || !_lobbyLog.Two || _lobbyLog.Changes != _besideAt) return (0, 0);
            bool mine = Hosts(out _), outside = PrivatePlay.Reachable(_beside);   // (who is inside a lobby came through its host's port: better than any router's word. Not so in one home)
            if (mine && outside) _cameIn = DateTime.UtcNow;
            return (game.Pid, PortMark.Of(PortSays(), !mine && outside ? "open" : _presence?.PortOf(ip) ?? "-"));
        }

        public (int Ping, int Port, string Name) MatchInfo(int game)
        {
            if (_game is not { HasExited: false } current || current.Id != game ||
                !_lobbyLog.Read(Path.Combine(_root, "build", "play.log"), game, arena: _room != 0 || _inArena || Friends.Arena(_voiceRoom)))
                return (-1, 0, "");
            if (_lobbyLog.Match == null)
            {
                var port = OpenPort();
                _lobbyLog.Match = port.Game == game ? (port.Mark, Opponent(Data.List, _beside)) : (0, "");
            }
            var match = _lobbyLog.Match.Value;
            return (_lobbyLog.Ping, match.Port, match.Name);
        }

        static string Opponent(IEnumerable<Friend> friends, string address)
        {
            Friend? peer = null;
            foreach (var f in friends)
            {
                if (f.By.Length != 0 || !PrivatePlay.ReadRoomCode(f.Code, out var ip, out _) || ip.ToString() != address) continue;
                if (peer != null) return "";
                peer = f;
            }
            return peer?.Name ?? "";
        }

        /// <summary>the game in which that friend plays with this PC, 0: none that is known of</summary>
        public int PlaysWith(string friend) => _ours is { } game && _besideIn == game && Data.Find(friend) is { Code.Length: > 0 } f && AddressOf(f.Code, _port) is { } at && _beside == at.Address.ToString()
            && _lobbyLog.Read(Path.Combine(_root, "build", "play.log"), game.Pid) && _lobbyLog.Two && _lobbyLog.Changes == _besideAt ? game.Pid : 0;
    }
}
