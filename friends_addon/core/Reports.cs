// SPDX-License-Identifier: GPL-3.0-or-later
// Reports: how Friends and the game are doing on a friend's PC, for the one who looks after it. Straight from PC to PC, never to
// a server, and only after that friend said yes to this very person. Every part that comes from a log goes through Clean: no names,
// addresses, codes, accounts or folders of the player are in it, and no messages or voice.
//
//   ask  <what is known already, 8 digits, or ->     from who collects; answered yes, wait (asked now) or no
//   rep  <hash>.<part>.<of>.<bytes>                  from who said yes, right after such a question and only when something changed
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public static class Reports
    {
        public const int TextMax = 5000, Part = 552, PartsMax = 12;
        public const string Bad = "! ";   // a line that is a problem begins so

        public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 4));
        public static int Problems(string text) => text.Split('\n').Count(l => l.StartsWith(Bad));

        // A whole path, to the end of it: spaces belong to it, so in doubt the words behind it go too. (report.ps1 has the same.)
        const string Folders = @"(?i)(?:(?<![a-z])[a-z]:[\\/]|\\\\[^\\/\s])(?:[^""<>|*?:\r\n]|:(?=[\\/]))*";

        /// <summary>a line of a log or an error, without anything that says who or where somebody is</summary>
        public static string Clean(string text, IEnumerable<string> names)
        {
            text = Tidy(text).Replace('\n', ' ');
            text = Regex.Replace(text, @"(?i)\b[a-z][a-z0-9+.-]*://\S+", "(link)");
            text = Regex.Replace(text, @"[\w.+-]+@[\w-]+\.[\w.-]+", "(mail)");
            text = Regex.Replace(text, Folders, "(folder)");
            text = Regex.Replace(text, @"\b\d{1,3}(?:\.\d{1,3}){3}(?::\d{1,5})?\b", "(address)");
            text = Regex.Replace(text, @"(?i)(?<![\w:])(?:[0-9a-f]{0,4}:){2,7}[0-9a-f]{0,4}(?![\w:])", m => Regex.IsMatch(m.Value, @"^\d{1,2}:\d{2}:\d{2}:?\z") ? m.Value : "(address)");
            text = Friends.Blank(text);
            text = Regex.Replace(text, @"(?i)(?<![0-9a-z])[0-9a-z]{5}-[0-9a-z]{5}(?![0-9a-z])", "(code)");
            text = Regex.Replace(text, @"(?i)\b(token|ticket|password|pass|secret|key|room|account|user|player|name)(\s*[=:]\s*|\s+['""])\S+", "$1 (hidden)");
            text = Regex.Replace(text, @"[A-Za-z0-9+/_=-]{24,}", m => Regex.IsMatch(m.Value, @"\d") ? "(code)" : m.Value);
            text = Regex.Replace(text, @"\d{9,}", "(number)");
            foreach (string name in names.Where(n => n.Trim().Length > 1).Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(n => n.Length))
                text = Regex.Replace(text, @"(?<!\w)" + Regex.Escape(name) + @"(?!\w)", "(name)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return text.Length > 170 ? text[..170] + "..." : text;
        }

        /// <summary>as it may be shown: lines of text, no other control characters, none that turn the direction</summary>
        public static string Tidy(string text) => string.Concat((text ?? "").Replace("\r", "").Where(c => c == '\n' || !char.IsControl(c) && c is not ((>= '\u200b' and <= '\u200f') or (>= '\u2028' and <= '\u202e') or (>= '\u2066' and <= '\u2069') or '\ufeff')));

        // The game's own words for something that went wrong. Nothing else of its log is looked at.
        static readonly (string Line, string Means)[] Known =
        {
            (@"^\[net\] the relay refused: (.*)", "Smash's online menu: refused: "),
            (@"^\[net\] ldn: cannot join \((.*)\)", "Joining a lobby failed: "),
            (@"^\[net\] lan: cannot listen on UDP port", "The game's network port is in use by another program"),
            (@"^\[rb\] handshake: the peer speaks version", "A match without rollback: the two PCs have different versions of the game"),
            (@"^\[rb\] online: no answer from the other game's rollback", "A match without rollback: the other game did not answer"),
            (@"^\[rb\] online: .*the rollback link could not take", "A match without rollback: no direct link to the other PC"),
            (@"^\[rb\] net mode: DESYNC with player", "The two games ran apart during a match (desync)"),
            (@"^\*\*\* last chance \([^)]*\): (exception \S+ \([^)]*\))", "The game crashed: "),
            (@"^\[gfx\] (cannot (?:create|draw|resize|make) [^:%]*)", "Graphics: "),
            (@"^\[gfx\] (shader compile failed|shader \S+ failed to compile)", "Graphics: "),
            (@"^\[audio\] (WASAPI could not start|could not start buffer notifications)", "Sound: "),
        };

        /// <summary>each problem that a game's log names, once</summary>
        public static List<string> Game(IEnumerable<string> log, IReadOnlyCollection<string> names)
        {
            var found = new List<(string What, int Times)>();
            foreach (string line in log)
            {
                if (line.Length == 0 || line[0] is not ('[' or '*')) continue;
                foreach (var (at, means) in Known)
                {
                    if (Regex.Match(line, at) is not { Success: true } m) continue;
                    string what = means + (m.Groups.Count > 1 ? Clean(m.Groups[1].Value, names) : "");
                    int i = found.FindIndex(f => f.What == what);
                    if (i >= 0) found[i] = (what, found[i].Times + 1); else if (found.Count < 12) found.Add((what, 1));
                    break;
                }
            }
            return found.Select(f => f.What + (f.Times > 1 ? " (" + f.Times + " times)" : "")).ToList();
        }

        /// <summary>what the setup said last, "" when it went well</summary>
        public static string Setup(IEnumerable<string> log, IReadOnlyCollection<string> names)
        {
            string bad = "";
            foreach (string line in log)
            {
                if (Regex.IsMatch(line, @"^\S+ (companion installed|tab installed on )")) bad = "";
                else if (Regex.IsMatch(line, @"^\S+ (FAILED|the companion was not updated|the companion before was put back|another setup did not end)")) bad = line[(line.IndexOf(' ') + 1)..];
            }
            return bad.Length > 0 ? Clean(bad, names) : "";
        }

        public static byte[] Pack(string text, int max = TextMax, int parts = PartsMax)
        {
            for (int most = Math.Min(text.Length, max); ; most = most * 3 / 4)
            {
                if (most > 0 && most < text.Length && char.IsHighSurrogate(text[most - 1])) most--;
                using var to = new MemoryStream();
                using (var z = new DeflateStream(to, CompressionLevel.Optimal, true)) z.Write(Encoding.UTF8.GetBytes(text[..most]));
                if (to.Length <= Part * parts) return to.ToArray();
            }
        }

        /// <summary>null: not one of these, or longer than one can be</summary>
        public static string? Unpack(byte[] bytes, int max = TextMax)
        {
            try
            {
                using var z = new DeflateStream(new MemoryStream(bytes), CompressionMode.Decompress);
                var all = new byte[max * 4 + 1];
                int n = z.ReadAtLeast(all, all.Length, false);
                return n == 0 || n == all.Length ? null : new UTF8Encoding(false, true).GetString(all, 0, n);
            }
            catch (Exception e) when (e is InvalidDataException or ArgumentException) { return null; }
        }

        /// <summary>the end of a log that may be open for writing</summary>
        public static List<string> Tail(string path, int most = 2_000_000)
        {
            var lines = new List<string>();
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (file.Length > most) file.Seek(-most, SeekOrigin.End);
                using var text = new StreamReader(file);
                while (text.ReadLine() is { } line) lines.Add(line);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return lines;
        }

        static string File_(string data, string id) => Path.Combine(data, "reports", id + ".txt");
        public static string Read(string data, string id) { try { return Regex.IsMatch(id, "^[0-9A-F]{16}\\z") ? File.ReadAllText(File_(data, id)) : ""; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; } }
        public static bool Keep(string data, string id, string text)
        {
            try { Directory.CreateDirectory(Path.Combine(data, "reports")); File.WriteAllText(File_(data, id), text); return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
        public static void Drop(string data, IEnumerable<string> used)
        {
            var keep = used.ToHashSet();
            try { if (Directory.Exists(Path.Combine(data, "reports"))) foreach (string f in Directory.GetFiles(Path.Combine(data, "reports"), "*.txt")) if (!keep.Contains(Path.GetFileNameWithoutExtension(f))) File.Delete(f); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public sealed partial class Engine
    {
        sealed class Parts { public string Hash = ""; public byte[]?[] Have = Array.Empty<byte[]?>(); }
        readonly Dictionary<Friend, DateTime> _reportAsked = new();
        readonly Dictionary<Friend, Parts> _reportParts = new();
        readonly HashSet<Friend> _reporting = new();
        string CrashFile => Path.Combine(_dir, "crashes.txt");

        // ---- what this PC says

        /// <summary>something broke: kept for the report, the last few only</summary>
        public void Fault(string what)
        {
            try
            {
                string line = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm") + "|" + Reports.Clean(what, Names());
                var lines = File.Exists(CrashFile) ? File.ReadAllLines(CrashFile).ToList() : new();
                if (lines.Count > 0 && lines[^1].Split('|')[^1] == line.Split('|')[^1]) lines.RemoveAt(lines.Count - 1);   // (the same again: the last time counts)
                lines.Add(line);
                File.WriteAllLines(CrashFile, lines.TakeLast(5));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        // The game's own end says how it went: Windows' error codes are crashes, everything else was asked for.
        // 0xFFFFFFFF is no crash: OpenSmash's launcher ends a game with it that takes more than two seconds to close (Process.Kill).
        internal static bool IsCrash(uint code) => code >= 0xC0000000 && code is not (0xC000013A or 0xFFFFFFFF);
        void HowItEnded(System.Diagnostics.Process game)
        {
            try { uint code = unchecked((uint)game.ExitCode); if (IsCrash(code)) { string what = "The game crashed (0x" + code.ToString("X8") + ")"; Fault(what); _shell.Crashed(what + ", " + DateTime.Now.ToString("yyyy-MM-dd HH:mm")); } }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        }

        List<string> Names() => Data.List.SelectMany(f => new[] { f.Name, f.Plays }).Concat(Data.History.SelectMany(h => new[] { h.Name, h.Plays })).Concat(Data.Blocked).Concat((_steam ?? new()).Select(s => s.Name))
            .Append(MyName()).Append(Plays()).Append(Environment.UserName).Append(Environment.MachineName).Where(n => n.Trim().Length > 1).ToList();

        /// <summary>how it goes on this PC, the problems first. Nothing in it changes by itself from one minute to the next</summary>
        public async Task<string> MakeReport()
        {
            var names = Names();
            var (mic, blocked, notices) = _shell.Health();
            var ports = _ports.State;
            var (tab, net, why, on, line, addon, version, rows) = (NoTab, Net.Result, Net.Why, Data.Online, _presence != null, Addon, MyVersion, Tune.Rows(_root, null, null).Where(r => !r.Graphics && r.Key != "region").ToList());
            string switches = string.Join(", ", new[] { ("online", Data.Online), ("ports", Data.Ports), ("sound", Data.Sound), ("chat in game", Data.GameChat), ("tray", Data.Tray), ("auto update", Data.AutoUpdate), ("mod fighters", Data.Mods) }.Select(x => x.Item1 + (x.Item2 ? " on" : " off")));
            return await Task.Run(() =>
            {
                List<string> bad = new(), fine = new();
                string Of(string s) => Reports.Clean(s, names);
                if (tab.Length > 0) bad.Add("No FRIENDS tab in the launcher: " + Of(tab));
                if (net == "incompatible") bad.Add("This OpenSmash cannot host or join: " + Of(why));
                if (addon.Length > 0 && Reports.Setup(Reports.Tail(Path.Combine(addon, "friends.log"), 100_000), names) is { Length: > 0 } setup)
                {
                    bad.Add("Setup: " + setup);
                    foreach (string e in Reports.Tail(Path.Combine(addon, "build.log"), 200_000).Where(l => Regex.IsMatch(l, @"\berror (CS|NU|MSB|NETSDK)\d+")).Select(l => Of(l[l.IndexOf("error ", StringComparison.Ordinal)..])).Distinct().Take(3)) bad.Add("Setup: " + e);
                }
                if (on && !line) bad.Add("UDP " + _port + " is in use by another program: friends cannot reach this PC");
                if (ports == PortState.Taken) bad.Add("The router gives UDP 39420 or 39421 to another device");
                if (ports == PortState.Shared) bad.Add("The internet provider shares this address with others: friends may not reach this PC");
                if (blocked) bad.Add("Windows' privacy settings keep Friends from the microphone");
                foreach (string l in Crashes(TimeSpan.FromDays(7))) bad.Add(l);

                string log = Path.Combine(_root, "build", "play.log"), last = "no game yet";
                if (File.Exists(log))
                {
                    var lines = Reports.Tail(log);
                    var when = File.GetLastWriteTimeUtc(log);
                    last = when.ToString("yyyy-MM-dd HH:mm") + " UTC";
                    if (DateTime.UtcNow - when < TimeSpan.FromDays(7)) bad.AddRange(Reports.Game(lines, names));
                    if (Friends.MatchSummary(lines) is { Length: > 0 } match) fine.Add(match);
                }
                foreach (var r in rows) if (r.Now != r.Best && !r.Fine) bad.Add("Setting " + r.Label + ": " + r.Shown + ", best is " + (r.Key == "lobby" ? "PUBLIC LOBBY" : r.Best.ToUpperInvariant()));

                string ticket = Path.Combine(_root, "build", "cache", "online_pass.txt");   // (whether it is there, never what is in it)
                fine.Insert(0, "Friends " + (version.Length > 0 ? version : "?") + ", OpenSmash " + Of(Reports.Tail(Path.Combine(_root, "version.txt"), 200).FirstOrDefault() ?? "?") + ", Windows " + Environment.OSVersion.Version);
                fine.Insert(1, "Tab: " + (tab.Length > 0 ? "missing" : "works") + ". Netplay check: " + (net == "ok" ? "good" : Of(net)) + (net == "unverified" && why.Length > 0 ? " (" + Of(why) + ")" : ""));
                fine.Insert(2, "Router: " + ports switch { PortState.Open => "ports open", PortState.ByHand => "ports set by hand", PortState.Taken => "ports taken", PortState.Shared => "shared address", PortState.Off => "not used", _ => "did not answer" });
                fine.Insert(3, "Settings: " + string.Join(", ", rows.Select(r => r.Label.ToLowerInvariant() + " " + r.Shown.ToLowerInvariant())));
                fine.Insert(4, "Signed in for Smash's online menu: " + (File.Exists(ticket) ? "yes, since " + File.GetLastWriteTimeUtc(ticket).ToString("yyyy-MM-dd") : "no"));
                fine.Insert(5, "Microphone: " + mic + ". Notifications: " + (notices ? "work" : "turned off in Windows"));
                fine.Insert(6, "Switches: " + switches);
                fine.Insert(7, "Last game: " + last);
                return string.Join("\n", bad.Take(20).Select(b => Reports.Bad + b).Concat(fine));
            });
        }

        IEnumerable<string> Crashes(TimeSpan since)
        {
            foreach (string l in Reports.Tail(CrashFile, 20_000))
                if (l.Split('|', 2) is [var at, var what] && !what.Contains("(0xFFFFFFFF)") && DateTime.TryParse(at, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var t)
                    && DateTime.UtcNow - t < since) yield return what + ", " + at + " UTC";
        }

        async Task CopyReport(string description)
        {
            string note = description.Length is > 0 and <= 170 ? Reports.Clean(description, Names()).Trim() : "";
            string text = await MakeReport();
            if (note.Length > 0) text = "What happened: " + note + "\n" + text;
            int n = Reports.Problems(text);
            Message = Copy("OpenSmash Friends report, " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm") + " UTC\n" + text) ? "Your report is copied (" + (n == 0 ? "no problems" : n == 1 ? "1 problem" : n + " problems") + "): review before sharing. Nothing was sent."
                : "The clipboard is busy: try again.";
        }

        // ---- who collects

        /// <summary>every few minutes, for each friend who is there: is there something new? Nothing is asked of someone in a match.</summary>
        async void AskReport(Friend f, IPEndPoint to)
        {
            if (!Data.Collect || _presence is not { } line || !line.Online(to.Address) || line.StateOf(to.Address) != "idle") return;
            if (_reportAsked.TryGetValue(f, out var last) && DateTime.UtcNow - last < (f.ReportSays == "wait" ? ReportSoon : ReportEvery)) return;
            _reportAsked[f] = DateTime.UtcNow;
            string code = f.Code, have = Reports.Read(_dir, f.Report) is { Length: > 0 } text ? Reports.Hash(text) : "-";
            string got = await line.TellAsync(to, "ask", have, () => Data.Collect && !Playing() && MayTell(line, f, code), 3);
            if (_disposed || got is not ("yes" or "wait" or "no") || !Data.List.Contains(f) || f.ReportSays == got) return;
            f.ReportSays = got;
            Save();
            Changed();
        }
        static readonly TimeSpan ReportSoon = TimeSpan.FromSeconds(Seconds(60)), ReportEvery = TimeSpan.FromSeconds(Seconds(300));
        static int Seconds(int usual) => int.TryParse(Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_REPORTS"), out int s) ? s : usual;   // (tests)

        /// <summary>"ask" and "rep", from one friend's PC and no other</summary>
        void Reported(Presence.Word w)
        {
            if (_presence is not { } line || Playing()) return;   // (no answer: it comes again after the match)
            var at = Data.List.Where(f => AddressOf(f.Code, _port)?.Address.Equals(w.From.Address) == true && f.By.Length == 0).ToList();
            if (at.Count != 1 || Data.IsBlocked(at[0].Name) || Data.BlockedAddress(at[0].Code)) return;   // (two friends in one home cannot be told apart)
            var f = at[0];
            if (w.Kind == "own") { Asked(f, w); return; }
            if (w.Kind == "ses") { GotSession(f, w); return; }
            if (w.Kind == "bug") { GotBug(f, w); return; }
            if (w.Kind == "ask")
            {
                if (!Regex.IsMatch(w.Text, "^(-|[0-9A-F]{8})\\z")) return;
                line.Answer(w, Gets(f) ? "yes" : f.Sends == "no" ? "no" : "wait");
                if (Gets(f)) SendReport(line, f, w.Text);
                else if (f.Sends.Length == 0)
                {
                    f.Sends = "asked";
                    Save();
                    _shell.AsksReport(f.Name, f.Code);
                    Changed();
                }
                return;
            }
            if (!Data.Collect) { line.Answer(w, "no"); return; }
            var m = Regex.Match(w.Text, "^([0-9A-F]{8})\\.([0-9]{1,2})\\.([0-9]{1,2})\\.([A-Za-z0-9+/=]+)\\z");
            if (!m.Success) return;
            int part = int.Parse(m.Groups[2].Value), of = int.Parse(m.Groups[3].Value);
            byte[] bytes;
            try { bytes = Convert.FromBase64String(m.Groups[4].Value); } catch (FormatException) { return; }
            if (of is 0 or > Reports.PartsMax || part >= of || bytes.Length > Reports.Part) return;
            if (!_reportParts.TryGetValue(f, out var parts) || parts.Hash != m.Groups[1].Value || parts.Have.Length != of) _reportParts[f] = parts = new Parts { Hash = m.Groups[1].Value, Have = new byte[of][] };
            parts.Have[part] = bytes;
            line.Answer(w, "ok");
            if (parts.Have.Any(p => p == null)) return;
            _reportParts.Remove(f);
            if (Reports.Unpack(parts.Have.SelectMany(p => p!).ToArray()) is not { } text || Reports.Hash(text) != parts.Hash) return;
            string id = f.Report.Length > 0 ? f.Report : Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
            if (!Reports.Keep(_dir, id, text)) return;
            (f.Report, f.ReportBad, f.ReportAt, f.ReportSays) = (id, Reports.Problems(text), DateTime.UtcNow, "yes");
            Save();
            Changed();
        }

        async void SendReport(Presence line, Friend f, string known)
        {
            if (AddressOf(f.Code, _port) is not { } to || !_reporting.Add(f)) return;
            string code = f.Code;
            try
            {
                string text = await MakeReport();
                if (text.Length > Reports.TextMax) text = text[..Reports.TextMax];
                var bytes = Reports.Pack(text);
                string hash = Reports.Hash(Reports.Unpack(bytes)!);
                if (hash == known) return;
                int of = (bytes.Length + Reports.Part - 1) / Reports.Part;
                for (int i = 0; i < of; i++)
                    if (await line.TellAsync(to, "rep", $"{hash}.{i}.{of}." + Convert.ToBase64String(bytes, i * Reports.Part, Math.Min(Reports.Part, bytes.Length - i * Reports.Part)), () => Gets(f) && !Playing() && MayTell(line, f, code)) != "ok") return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            finally { _reporting.Remove(f); }
        }

        /// <summary>this player's answer to the question, or a change of mind</summary>
        void Sends(Friend f, bool yes)
        {
            f.Sends = yes ? "yes" : "no";
            _shell.EndReport(f.Name);
            Save();
            Message = yes ? "Reports go to " + f.Name + " when something changes. REPORTS on their row turns it off." : "No reports go to " + f.Name + ".";
        }

        async Task ShowReport(Friend f, IFriendsFront front)
        {
            string text = Reports.Tidy(Reports.Read(_dir, f.Report));
            if (text.Length == 0) { Message = "No report from " + f.Name + " yet."; return; }
            string head = f.Name + ": " + ReportOf(f).ToLowerInvariant() + (f.ReportAt is { } at ? ", " + at.ToLocalTime().ToString("d MMM HH:mm") : "");
            if ((await front.Ask(new FriendsAsk { Text = head + "\n\n" + text.Replace("\n" + Reports.Bad, "\n\u26a0 ").Replace(Reports.Bad, "\u26a0 "), Yes = "Copy", No = "Close" })).Yes)
                Message = Copy(head + "\n" + text) ? "Copied." : "The clipboard is busy: try again.";
        }

        /// <summary>the few words on a friend's row, "" for who does not collect</summary>
        string ReportOf(Friend f) => !Data.Collect && f.Report.Length == 0 ? "" : f.ReportSays == "no" ? "REPORTS OFF" : f.Report.Length > 0 ? f.ReportBad == 0 ? "ALL GOOD" : f.ReportBad == 1 ? "1 PROBLEM" : f.ReportBad + " PROBLEMS"
            : f.ReportSays == "wait" ? "ASKED FOR REPORTS" : "";

        void SwitchCollect()
        {
            Data.Collect = !Data.Collect;
            _reportAsked.Clear(); _reportParts.Clear();
            if (!Data.Collect) foreach (var f in Data.List) (f.Report, f.ReportBad, f.ReportAt, f.ReportSays) = ("", 0, null, "");
            TidyReports();
            Save();
            Message = Data.Collect ? "Friends are asked once whether their PC may send you reports. Whoever says yes shows ALL GOOD or the number of problems: click it." : "No reports are collected, and those that were here are deleted.";
        }
        /// <summary>another address was typed for them: who is there now has no yes, and what came was from the PC before</summary>
        void NoReports(Friend f) { if (f.Sends == "asked") _shell.EndReport(f.Name); (f.Sends, f.Report, f.ReportBad, f.ReportAt, f.ReportSays) = ("", "", 0, null, ""); _reportAsked.Remove(f); _reportParts.Remove(f); TidyReports(); }
        void TidyReports() => Reports.Drop(_dir, Data.List.Select(f => f.Report));
    }
}
