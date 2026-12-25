// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public sealed partial class ArenaRoom
    {
        internal string Leader => _leader;

        // The gathering is a number. Request 55 assigns a separate, random display code.
        public static bool ValidCode(string code) => code.Length == 5 &&
            code.All(c => "0123456789ABCDEFGHJKLMNPQRSTUVWXY".Contains(c));

        public static string FromLog(string log, uint gathering)
        {
            if (gathering == 0) return "";
            string prefix = "[friends lobby] arena ID of gathering " + gathering.ToString(CultureInfo.InvariantCulture) + ": ";
            int start = log.LastIndexOf("\n" + prefix, StringComparison.Ordinal);
            if (start >= 0) start++;
            else if (log.StartsWith(prefix, StringComparison.Ordinal)) start = 0;
            else return "";
            start += prefix.Length;
            int end = log.IndexOf('\n', start);
            if (end < start + 5 || end > start + 6) return "";
            string code = log[start..end].TrimEnd('\r');
            return ValidCode(code) ? code : "";
        }
    }

    public sealed partial class Near
    {
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        internal string DisplayCode(uint room)
        {
            if (_view is not { Capacity: >= 120 } view) return "";
            int seq = view.ReadInt32(4);
            if ((seq & 1) != 0 || !Opened(room) || view.ReadByte(117) != 0) return "";
            var bytes = new byte[5];
            view.ReadArray(112, bytes, 0, 5);
            System.Threading.Thread.MemoryBarrier();
            string code = Encoding.ASCII.GetString(bytes);
            return view.ReadInt32(4) == seq && ArenaRoom.ValidCode(code) ? code : "";
        }
    }

    public sealed partial class Engine
    {
        Task<string>? _readingCode;
        ArenaRoom? _readFor;
        long _readAgain;

        Task<string> LocalCode(ArenaRoom room)
        {
            if (OperatingSystem.IsWindows() && _doorway.DisplayCode(_room) is { Length: 5 } shown)
                return Task.FromResult(shown);
            if (_readFor == room && _readingCode != null &&
                (!_readingCode.IsCompleted || Environment.TickCount64 < _readAgain || _readingCode.Result.Length > 0))
                return _readingCode;
            if (!_private || _ours == null || _ours.Pid != _seat.Game || !Data.LastHost) return Task.FromResult("");
            _readFor = room;
            _readAgain = Environment.TickCount64 + 5000;
            uint gathering = _room;
            var started = _ours.Started;
            string path = Path.Combine(_root, "build", "play.log");
            return _readingCode = ArenaSounds.Quiet(() =>
            {
                try
                {
                    using var log = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (File.GetLastWriteTimeUtc(log.SafeFileHandle) < started) return "";
                    var bytes = new byte[Math.Min(log.Length, 2 << 20)];
                    bool cut = log.Length > bytes.Length;
                    log.Seek(-bytes.Length, SeekOrigin.End);
                    log.ReadExactly(bytes);
                    return ArenaRoom.FromLog((cut ? " " : "") + Encoding.UTF8.GetString(bytes), gathering);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
            });
        }

        async void CodeAsked(Presence.Word w, ArenaRoom room, Friend f)
        {
            if (_presence is not { } line || !room.Host) return;
            string code = await LocalCode(room);
            if (!_disposed && _presence == line && ArenaState == room && Data.List.Contains(f) && Seated(f, w.From))
                line.Answer(w, code.Length == 5 ? "id-" + code : "-");
        }

        public async Task<string> RoomCode(ArenaRoom room)
        {
            if (ArenaState != room || _presence is not { } line) return "";
            string code = await LocalCode(room);
            if (room == ArenaState && code == "" && !room.Host && _seats.TryGetValue(room.Leader, out var to))
            {
                bool Still() => !_disposed && line == _presence && room == ArenaState &&
                    Data.Find(room.Leader) is { } f && Seated(f, to);
                string reply = await line.TellAsync(to, "vote1", _scope + "ID?", Still, 3, 400);
                if (Still() && reply.StartsWith("id-", StringComparison.Ordinal)) code = reply[3..];
            }
            return room == ArenaState && ArenaRoom.ValidCode(code) ? code : "";
        }

        public bool CopyCode(ArenaRoom room, string code) => ArenaState == room && ArenaRoom.ValidCode(code) && Copy(code);
    }
}
