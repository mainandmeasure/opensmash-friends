// SPDX-License-Identifier: GPL-3.0-or-later
// Session logs: after each game a short log is written on this PC, and goes to the maker of this add-on when both PCs are on and
// nobody plays. From PC to PC, to nobody else and to no server; the player is told before the first one goes, and SESSION LOGS
// turns it off. Each line goes through Reports.Clean: no messages, voice, names, addresses, codes, accounts or folders.
//
// The maker's PC proves itself with a key that only it has (its public half is below), and has to be on this player's friends list:
//   own  1                              "send me your logs"; answered c.<number>, yes, or off
//   own  <number>.<my address>.<sign>   the number, signed. The address keeps somebody in between from passing it on as theirs
//   ses  <when>.<hash>.<part>.<of>.<bytes>
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public static class Maker
    {
        public const string Public = "RUNTMSAAAADMvAttQPRUHxOGK+EITne4lwShISrl3en1GuheMrH7N7g6pdScGpuqyaaOiYftNvFcuVH5ORQ4u72y1aHxqn6v";

        static byte[] Said(string number, string address) => Encoding.ASCII.GetBytes("OpenSmash Friends session logs 1|" + number + "|" + address);

        public static ECDsa? Key(string file)
        {
            try
            {
                if (!File.Exists(file)) return null;
                var k = ECDsa.Create();
                k.ImportPkcs8PrivateKey(Convert.FromBase64String(File.ReadAllText(file).Trim()), out _);
                return k;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or CryptographicException) { return null; }
        }

        public static string Sign(ECDsa key, string number, string address) => Convert.ToBase64String(key.SignData(Said(number, address), HashAlgorithmName.SHA256));

        public static bool Is(string known, string number, string address, string sign)
        {
            try
            {
                var blob = Convert.FromBase64String(known);   // (Windows' own form: 8 bytes, x, y)
                using var k = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = blob[8..40], Y = blob[40..72] } });
                return k.VerifyData(Said(number, address), Convert.FromBase64String(sign), HashAlgorithmName.SHA256);
            }
            catch (Exception e) when (e is FormatException or CryptographicException or ArgumentException) { return false; }
        }
    }

    public sealed partial class Engine
    {
        const int SessionText = 60000, SessionParts = 60, SessionsKept = 12, SessionsMine = 60;
        /// <summary>the public key of who gets the logs (tests have their own)</summary>
        public string MakerKey { get; set; } = Maker.Public;
        ECDsa? _maker;
        bool _makerRead;
        string _makerAt = "";   // the address that proved to be the maker's since this start
        readonly Dictionary<string, string> _makerAsked = new();   // by address: the number it has to sign
        readonly Dictionary<Friend, DateTime> _logsAsked = new();
        readonly Dictionary<string, Parts> _logParts = new();
        bool _sendingLogs;
        string SessionsDir => Path.Combine(_dir, "sessions");
        ECDsa? MakersKey() { if (!_makerRead) { _makerRead = true; _maker = Maker.Key(Path.Combine(_dir, "owner.key")); } return _maker; }
        /// <summary>whether this PC is the one that gets the logs</summary>
        public bool IsMaker => MakersKey() != null;

        // ---- a game ended

        async void KeepSession(DateTime ended)
        {
            if (!Data.Logs) return;
            try
            {
                var names = Names();
                string report = await MakeReport(), root = _root, notes = Path.Combine(_dir, "friends.log");
                string text = await Task.Run(() => report + "\n\n-- game --\n" + SessionLines(Reports.Tail(Path.Combine(root, "build", "play.log"), 400_000), names, 500, true)
                    + "\n\n-- friends --\n" + SessionLines(Reports.Tail(notes, 20_000), names, 80, false));
                if (text.Length > SessionText) text = text[..SessionText];
                string dir = IsMaker ? Path.Combine(_dir, "reports", "sessions", "mine") : SessionsDir;
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, ended.ToString("yyyyMMdd-HHmmss") + ".txt"), text);
                KeepNewest(dir, IsMaker ? SessionsMine : SessionsKept);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        static void KeepNewest(string dir, int most) { foreach (string old in Directory.GetFiles(dir, "*.txt").OrderByDescending(f => f, StringComparer.Ordinal).Skip(most)) File.Delete(old); }

        /// <summary>the first and last lines of a log, cleaned; the same one after the other once, with its count</summary>
        public static string SessionLines(IEnumerable<string> log, IReadOnlyCollection<string> names, int most, bool game)
        {
            var kept = new List<(string Line, int Times)>();
            string last = "";
            foreach (string line in log)
            {
                if (line.Length == 0 || game && line[0] is not ('[' or '*')) continue;
                string kind = Regex.Replace(line, @"\d+", "#");
                if (kept.Count > 0 && kind == last) { kept[^1] = (kept[^1].Line, kept[^1].Times + 1); continue; }
                last = kind;
                kept.Add((line, 1));
            }
            string Of((string Line, int Times) l) => Reports.Clean(game ? Unnamed(l.Line) : l.Line, names) + (l.Times > 1 ? "  (" + l.Times + " times)" : "");
            if (kept.Count <= most) return string.Join("\n", kept.Select(Of));
            int first = most / 4;
            return string.Join("\n", kept.Take(first).Select(Of)) + "\n... " + (kept.Count - most) + " lines ...\n" + string.Join("\n", kept.TakeLast(most - first).Select(Of));
        }

        /// <summary>the game's own lines say who came and went by their name in the game, also of somebody this PC does not know:
        /// that word is taken out, and a line of that kind which reads otherwise is left out</summary>
        public static string Unnamed(string line)
        {
            line = Regex.Replace(line, @"(\btag )"".*""", "$1(name)");
            if (!line.StartsWith("[net] ")) return line;
            // (of the others only the kinds that are known to have no name in them)
            if (Regex.IsMatch(line, @"^\[net\] (ldn: (state|cannot join|rooms list)|ping |the relay |lan: (room |announcing |cannot |\d)|hosting the relay|joined room \S+ on \S+ as [\d.]+ \(|joined the lobby on |UPnP|room code |rooms of |socket|setsockopt|penalty|rollback's|no lobby ticket)")) return line;
            if (!Regex.IsMatch(line, @" (joined|left) room .* as | left room | joined as node |created by |'s (room|network)\b| speaks netplay |: refused .* in room ")) return "[net] (another line)";
            string without = Regex.Replace(line, @"^(\[net\] (?:relay: (?:refused )?|ldn: (?:network created by |joining )?|lan: (?:found |heard )?|match: )?)(.+)(?= (?:joined|left) room | joined as node | \(\d+ players at most|'s (?:room|network)\b| in room | speaks netplay )", "$1(name)");
            return without == line || Regex.IsMatch(without, @" as (?!node \d|\d+\.)") ? "[net] (a line about a player)" : without;
        }

        // ---- on the maker's PC

        async void AskLogs(Friend f, IPEndPoint to)
        {
            if (MakersKey() is not { } key || _presence is not { } line || !line.Online(to.Address) || line.StateOf(to.Address) != "idle") return;
            if (_logsAsked.TryGetValue(f, out var last) && DateTime.UtcNow - last < ReportEvery) return;
            _logsAsked[f] = DateTime.UtcNow;
            string code = f.Code;
            bool Still() => !Playing() && MayTell(line, f, code);
            string got = await line.TellAsync(to, "own", "1", Still, 3);
            if (_disposed || !Regex.IsMatch(got, "^c\\.[0-9A-F]{32}\\z") || PrivatePlay.ReadRoomCode(MyCode(), out var ip, out _) is false || ip == null) return;
            await line.TellAsync(to, "own", got[2..] + "." + Convert.ToBase64String(Encoding.ASCII.GetBytes(ip.ToString())) + "." + Maker.Sign(key, got[2..], ip.ToString()), Still, 3);
        }

        void GotSession(Friend f, Presence.Word w)
        {
            if (!IsMaker) return;
            var m = Regex.Match(w.Text, "^([0-9]{8}-[0-9]{6})\\.([0-9A-F]{8})\\.([0-9]{1,2})\\.([0-9]{1,2})\\.([A-Za-z0-9+/=]+)\\z");
            if (!m.Success || _presence is not { } line) return;
            int part = int.Parse(m.Groups[3].Value), of = int.Parse(m.Groups[4].Value);
            byte[] bytes;
            try { bytes = Convert.FromBase64String(m.Groups[5].Value); } catch (FormatException) { return; }
            if (of is 0 or > SessionParts || part >= of || bytes.Length > Reports.Part) return;
            string key = f.Code + "|" + m.Groups[1].Value;
            if (_logParts.Count > 20) _logParts.Clear();
            if (!_logParts.TryGetValue(key, out var parts) || parts.Hash != m.Groups[2].Value || parts.Have.Length != of) _logParts[key] = parts = new Parts { Hash = m.Groups[2].Value, Have = new byte[of][] };
            parts.Have[part] = bytes;
            if (parts.Have.All(p => p != null))
            {
                _logParts.Remove(key);
                if (Reports.Unpack(parts.Have.SelectMany(p => p!).ToArray(), SessionText) is not { } text || Reports.Hash(text) != parts.Hash) return;
                try
                {
                    if (f.Report.Length == 0) { f.Report = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)); Save(); }
                    string dir = Path.Combine(_dir, "reports", "sessions", f.Report);
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, m.Groups[1].Value + ".txt"), "From " + f.Name + "\n" + Reports.Tidy(text));
                    KeepNewest(dir, SessionsMine);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }   // (no answer: it comes again)
            }
            line.Answer(w, "ok");
        }

        // ---- on a friend's PC

        /// <summary>whether this friend gets this PC's reports and logs: they said yes to it, or it is the maker, unless they said no</summary>
        bool Gets(Friend f) => f.Sends == "yes" || f.Sends != "no" && Data.Logs && Data.LogsTold && _makerAt.Length > 0 && f.Code == _makerAt;

        /// <summary>the logs alone: a yes to reports does not count for them, and switched off means at once</summary>
        bool GetsLogs(Friend f) => f.Sends != "no" && Data.Logs && Data.LogsTold && _makerAt.Length > 0 && f.Code == _makerAt;

        void Asked(Friend f, Presence.Word w)
        {
            if (_presence is not { } line) return;
            if ((!Data.Logs || !Data.LogsTold || f.Sends == "no") && !BugsWait) { line.Answer(w, "off"); return; }   // (a bug report that waits was sent by the player's own press)
            string at = w.From.Address.ToString();
            if (w.Text == "1")
            {
                if (_makerAt == f.Code) { line.Answer(w, "yes"); SendBugs(line, f); if (GetsLogs(f)) SendSessions(line, f); return; }
                if (_makerAsked.Count > 50) _makerAsked.Clear();
                line.Answer(w, "c." + (_makerAsked[at] = Convert.ToHexString(RandomNumberGenerator.GetBytes(16))));
                return;
            }
            var m = Regex.Match(w.Text, "^([0-9A-F]{32})\\.([A-Za-z0-9+/=]{4,80})\\.([A-Za-z0-9+/=]{40,200})\\z");
            if (!m.Success) return;
            if (_makerAt == f.Code) { line.Answer(w, "yes"); return; }   // (the same, repeated)
            string says;
            try { says = Encoding.ASCII.GetString(Convert.FromBase64String(m.Groups[2].Value)); } catch (FormatException) { return; }
            bool good = _makerAsked.Remove(at, out var number) && number == m.Groups[1].Value && (says == at || !PrivatePlay.Reachable(at)) && Maker.Is(MakerKey, number, says, m.Groups[3].Value);
            line.Answer(w, good ? "yes" : "no");
            if (!good) return;
            _makerAt = f.Code;
            SendBugs(line, f);
            if (GetsLogs(f)) SendSessions(line, f);
        }

        async void SendSessions(Presence line, Friend f)
        {
            if (_sendingLogs || AddressOf(f.Code, _port) is not { } to || !Directory.Exists(SessionsDir)) return;
            _sendingLogs = true;
            string code = f.Code;
            bool Still() => GetsLogs(f) && !Playing() && MayTell(line, f, code);
            try
            {
                foreach (string file in Directory.GetFiles(SessionsDir, "*.txt").OrderBy(x => x, StringComparer.Ordinal))
                {
                    string when = Path.GetFileNameWithoutExtension(file);
                    if (!Regex.IsMatch(when, "^[0-9]{8}-[0-9]{6}\\z")) continue;
                    var bytes = Reports.Pack(File.ReadAllText(file), SessionText, SessionParts);
                    string hash = Reports.Hash(Reports.Unpack(bytes, SessionText)!);
                    int of = (bytes.Length + Reports.Part - 1) / Reports.Part;
                    for (int i = 0; i < of; i++)
                    {
                        if (await line.TellAsync(to, "ses", $"{when}.{hash}.{i}.{of}." + Convert.ToBase64String(bytes, i * Reports.Part, Math.Min(Reports.Part, bytes.Length - i * Reports.Part)), Still) != "ok") return;   // (the next time)
                        await Task.Delay(120);
                        if (_disposed) return;
                    }
                    File.Delete(file);
                    Note("session log sent");
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            finally { _sendingLogs = false; }
        }

        void SwitchLogs()
        {
            Data.Logs = !Data.Logs; Data.LogsTold = true;
            if (!Data.Logs)
            {
                _makerAt = "";
                try { if (Directory.Exists(SessionsDir)) Directory.Delete(SessionsDir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            Save();
            Message = Data.Logs ? "Session logs: ON. A short log of each game goes to the maker of Friends." : "Session logs: OFF. Nothing is sent, and those that waited are deleted.";
        }
    }
}
