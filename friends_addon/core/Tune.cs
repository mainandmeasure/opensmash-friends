// SPDX-License-Identifier: GPL-3.0-or-later
// The page's BEST SETUP tab: the game's own online and graphics settings, set to what plays best, and each of them by hand.
//
// Only settings that OpenSmash has itself are written, in its own files and its own words (docs\MULTIPLAYER.md, docs\PLAYING.md):
// the netcode is not touched. Once, after the setup, what plays badly online is put right (rollback off, a fixed delay, a lobby
// setting that only looks on the home network), and the graphics are set if they are still as the game made them. Graphics that a
// player has changed are only given advice. After that nothing is changed without a press. What was there before is kept in
// settings_before.txt: Restore.cmd puts it back where it is still ours.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    /// <summary>what the graphics depend on. Gb: the card's own memory; Width 0: not known; Threads: how many the processor runs at once</summary>
    public sealed record PcParts(string Card, double Gb, bool BuiltIn, int Width, int Height, int Hz, int Threads = 16)
    {
        public override string ToString() => string.Join("  ·  ", new[] { Card.Length > 0 ? Card : "graphics card not known", Gb >= 1 && !BuiltIn ? Math.Round(Gb).ToString(CultureInfo.InvariantCulture) + " GB" : "",
            Width > 0 ? $"{Width} x {Height}, {Hz} Hz" : "", $"{Threads} threads" }.Where(x => x.Length > 0));
    }

    public static class Tune
    {
        public const string Rollback = "online_rollback.txt", Lobby = "online_server.txt", Region = "server_region.txt", Delay = "online_delay.txt", Display = "display.ini";
        static readonly Encoding Bytes = Encoding.Latin1;   // (every byte as it was, whatever the file is written in)
        static readonly string[] Lobbies = { "auto", "lan", "off" }, Regions = { "auto", "eu", "na-east", "sa" }, Delays = { "auto", "2", "3", "4", "5", "6", "8", "10" };
        static readonly string[] Scales = { "1", "auto", "1.5", "2" }, Works = { "1", "2", "3" }, Windows = { "windowed", "borderless", "fullscreen" };

        // ---- the files

        /// <summary>online_server.txt alone is still read beside config\ when it is not in it (Program.cs, GameFolder.ConfigFile)</summary>
        public static string FileOf(string root, string name)
        {
            string f = GameStart.ConfigFile(root, name);
            return name == Lobby && !File.Exists(f) ? Path.Combine(root, name) : f;
        }

        /// <summary>the file's text, a character for each byte. IOException: written in a way that the game does not read either (hle_settings.c: bytes, lines that end with LF)</summary>
        static string Read(string f)
        {
            var bytes = File.ReadAllBytes(f);
            if (bytes.Length > 1_000_000 || Array.IndexOf(bytes, (byte)0) >= 0 || bytes is [0xff, 0xfe, ..] or [0xfe, 0xff, ..]) throw new IOException(Path.GetFileName(f) + " is not a plain text file: open it in Notepad and save it as UTF-8.");
            string text = Bytes.GetString(bytes);
            for (int i = text.IndexOf('\r'); i >= 0; i = text.IndexOf('\r', i + 1)) if (i + 1 == text.Length || text[i + 1] != '\n') throw new IOException(Path.GetFileName(f) + " has line ends that the game does not read.");
            return text;
        }

        /// <summary>every setting in the text as the game finds them: where its value is, without the comment behind it. key "": the first line that is no comment ('#' only: a ';' is none there)</summary>
        static IEnumerable<(string Key, int At, int Length, int From, int To)> Values(string text, bool ini)
        {
            static bool Blank(char c) => c is ' ' or '\t';
            for (int from = text.StartsWith("\u00ef\u00bb\u00bf", StringComparison.Ordinal) ? 3 : 0, to; from < text.Length; from = to)
            {
                int lf = text.IndexOf('\n', from), end = lf < 0 ? text.Length : lf;
                to = lf < 0 ? text.Length : lf + 1;
                if (end > from && text[end - 1] == '\r') end--;
                int at = from;
                while (at < end && Blank(text[at])) at++;
                if (at == end || text[at] == '#' || ini && text[at] is ';' or '[') continue;
                string key = "";
                if (ini)
                {
                    int eq = text.IndexOf('=', at, end - at);
                    if (eq < 0 || (key = text[at..eq].TrimEnd(' ', '\t')).Length == 0) continue;
                    for (at = eq + 1; at < end && Blank(text[at]); at++) { }
                    for (int i = at + 1; i < end; i++) if (text[i] is ';' or '#' && Blank(text[i - 1])) end = i;
                }
                while (end > at && Blank(text[end - 1])) end--;
                yield return (key, at, end - at, from, to);
                if (!ini) yield break;
            }
        }

        /// <summary>the first line that is no comment; "": none</summary>
        public static string Line(string root, string name)
        {
            try { string f = FileOf(root, name); if (!File.Exists(f)) return ""; string text = Read(f); foreach (var v in Values(text, false)) return text.Substring(v.At, v.Length); return ""; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
        }

        /// <summary>display.ini's settings; one that stands twice counts as the last says, like at the game's start. null: no such file yet (the game writes it at its first start), or it cannot be read</summary>
        public static Dictionary<string, string>? Ini(string root)
        {
            try
            {
                string f = FileOf(root, Display);
                if (!File.Exists(f)) return null;
                string text = Read(f);
                var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var v in Values(text, true)) all[v.Key] = text.Substring(v.At, v.Length);
                return all;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        static (string Text, (string Key, int At, int Length, int From, int To)? Value) Find(string f, string key)
        {
            string text = Read(f);
            var all = Values(text, key.Length > 0).Where(v => v.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (all.Count > 1) throw new IOException($"{key} stands {all.Count} times in {Path.GetFileName(f)}: take out all but one.");
            return (text, all.Count == 1 ? all[0] : null);
        }

        /// <summary>how it is now: "-" no file, "+" not in the file, "=" and the value</summary>
        public static string State(string root, string name, string key)
        {
            string f = FileOf(root, name);
            return !File.Exists(f) ? "-" : Find(f, key) is { Value: { } v } found ? "=" + found.Text.Substring(v.At, v.Length) : "+";
        }

        /// <summary>one setting: only its value changes, every other byte of the file stays. key "": the file's one line</summary>
        public static void Write(string root, string name, string key, string value, string? was = null)
        {   // (was: only while it is still that, as State says it)
            string f = FileOf(root, name), line = key.Length > 0 ? key + " = " + value : value;
            if (was != null && State(root, name, key) != was) throw new IOException("it was changed elsewhere just now.");
            if (!File.Exists(f)) { Put(f, line + "\r\n"); return; }
            var (text, found) = Find(f, key);
            if (found is { } v) { Put(f, text[..v.At] + value + text[(v.At + v.Length)..]); return; }
            string nl = text.IndexOf('\n') is var lf && lf >= 0 && (lf == 0 || text[lf - 1] != '\r') ? "\n" : "\r\n";
            int at = text.Length;   // (before the first [section], if there is one)
            if (key.Length > 0 && Regex.Match(text, @"^[ \t]*\[", RegexOptions.Multiline) is { Success: true } section) at = section.Index;
            Put(f, text[..at] + (at > 0 && text[at - 1] != '\n' && text != "\u00ef\u00bb\u00bf" ? nl : "") + line + nl + text[at..]);
        }

        /// <summary>the whole new file or the old one, never a half: written beside it under a name of its own, then put in its place</summary>
        public static void Put(string f, string text)
        {
            string part = f + "." + Guid.NewGuid().ToString("N")[..8] + ".friends";
            try
            {
                using (var s = new FileStream(part, FileMode.CreateNew, FileAccess.Write)) { s.Write(Bytes.GetBytes(text)); s.Flush(true); }
                File.Move(part, f, true);
            }
            catch { try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } throw; }
        }

        // ---- the PC

        static readonly Regex Inside = new(@"\b(UHD|HD|Iris)\b.*Graphics|Intel\(R\) Graphics|Radeon(\(TM\))?( RX)?( Vega)?( \d+)? Graphics|Radeon(\(TM\))? \d{3}M\b|Vega (3|[5-9]|1[01])\b", RegexOptions.IgnoreCase);
        /// <summary>a part of the processor, not a card</summary>
        public static bool IsInside(string card) => Regex.IsMatch(card, @"\bArc\b", RegexOptions.IgnoreCase)
            ? !Regex.IsMatch(card, @"\b(A3[1-8]0|A[57]\d0|B5\d0)[A-Z]?\b|\bPro [AB]\d0", RegexOptions.IgnoreCase) : Inside.IsMatch(card);   // (Arc is the name of both: of the cards by their numbers, and of the part in newer processors)

        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(in Guid id, out nint factory);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string? device, int mode, byte[] into);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int EnumAdapters1(nint self, uint i, out nint adapter);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetDesc1(nint self, byte[] into);
        static T Method<T>(nint of, int i) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(of), i * nint.Size));

        /// <summary>asks Windows which cards and which main screen there are. Nothing of it leaves the PC</summary>
        public static PcParts Scan(string wanted = "auto")
        {
            var cards = new List<(string Name, double Gb)>();
            try
            {
                if (CreateDXGIFactory1(new Guid("770aae78-f26f-4dba-a829-253c83d1b387"), out nint factory) == 0)
                    try
                    {
                        for (uint i = 0; i < 16 && Method<EnumAdapters1>(factory, 12)(factory, i, out nint a) == 0; i++)
                            try
                            {
                                var d = new byte[312];   // DXGI_ADAPTER_DESC1: name[128], 4 numbers, 3 sizes, id, flags (2: made by software)
                                if (Method<GetDesc1>(a, 10)(a, d) == 0 && (BitConverter.ToUInt32(d, 304) & 2) == 0) cards.Add((Encoding.Unicode.GetString(d, 0, 256).Split('\0')[0].Trim(), BitConverter.ToUInt64(d, 272) / 1073741824.0));
                            }
                            finally { Marshal.Release(a); }
                    }
                    finally { Marshal.Release(factory); }
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
            var best = cards.OrderBy(c => wanted.Length > 0 && !wanted.Equals("auto", StringComparison.OrdinalIgnoreCase) && c.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase) ? 0 : 1)   // (display.ini's gpu names the one it draws with)
                .ThenBy(c => IsInside(c.Name)).ThenByDescending(c => c.Gb).FirstOrDefault();   // (the game's "auto" takes the card, not the processor's own part)
            var mode = new byte[220]; mode[68] = 220;   // DEVMODEW: size at 68; width, height at 172; refresh rate at 184
            bool screen = false; try { screen = EnumDisplaySettingsW(null, -1, mode); } catch (DllNotFoundException) { }
            return new PcParts(best.Name ?? "", best.Gb, best.Name is { } n && IsInside(n), screen ? BitConverter.ToInt32(mode, 172) : 0, screen ? BitConverter.ToInt32(mode, 176) : 0, screen ? BitConverter.ToInt32(mode, 184) : 0, Environment.ProcessorCount);
        }

        /// <summary>the last game's own report (reports\perf_session.json), when it is about the graphics as they are now: the time
        /// that 19 of 20 frames kept to, in ms. null: none, too short, or older than the settings</summary>
        public static double? Measured(string root)
        {
            try
            {
                var f = new FileInfo(Path.Combine(root, "reports", "perf_session.json"));
                if (!f.Exists || f.Length > 100_000 || f.LastWriteTimeUtc < File.GetLastWriteTimeUtc(FileOf(root, Display))) return null;
                using var d = JsonDocument.Parse(File.ReadAllText(f.FullName));
                return d.RootElement.GetProperty("frames").GetDouble() >= 3600 && d.RootElement.GetProperty("ft_p95").GetDouble() is > 0 and < 10000 and var ms ? ms : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
        }

        const double Late = 20;   // (a frame has 16.7 ms)

        static double Size(string scale, PcParts pc) => double.TryParse(scale, NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ? x : pc.Height > 1080 ? pc.Height / 1080.0 : 1;

        /// <summary>the graphics for this PC. A rule of thumb by the card's memory, put right by what the last game measured</summary>
        public static Dictionary<string, string> Advice(PcParts pc, Dictionary<string, string> now, double? ms)
        {
            string Now(string key, string or) => now.TryGetValue(key, out var v) && v.Length > 0 ? v : or;
            bool weak = pc.BuiltIn || pc.Card.Length == 0 || pc.Gb < 3.5;
            string scale = weak || pc.Gb < 5.5 ? "1" : pc.Gb < 9.5 ? Size("auto", pc) > 1.5 ? "1.5" : "auto" : "2", had = Now("render_scale", "1");
            if (ms > Late && Size(scale, pc) >= Size(had, pc)) scale = Scales.LastOrDefault(s => Size(s, pc) < Size(had, pc) - 0.01) ?? had;   // (too much as it is: a step down, never up)
            return new()
            {
                ["render_scale"] = scale,
                ["latency"] = weak || pc.Threads <= 4 ? "3" : pc.Gb < 9.5 || ms > Late ? "2" : "1",
                ["pacing"] = Now("pacing", "clock") == "vrr" ? "vrr" : "clock",   // (whether a screen has G-Sync or FreeSync, only the player can say)
                ["window"] = Now("window", "windowed") == "windowed" ? "borderless" : Now("window", ""),
            };
        }

        /// <summary>nobody has changed these: they are as the game writes them</summary>
        public static bool Untouched(Dictionary<string, string> now) => new[] { ("render_scale", "1"), ("latency", "3"), ("low_latency", "1"), ("pacing", "clock"), ("window", "windowed") }.All(k => now.TryGetValue(k.Item1, out var v) && v == k.Item2);

        /// <summary>the game has written all of it</summary>
        public static bool Whole(Dictionary<string, string> now) => new[] { "render_scale", "latency", "low_latency", "pacing", "window" }.All(k => now.TryGetValue(k, out var v) && v.Length > 0);

        /// <summary>a setting stands twice: somebody was at it by hand, and which one counts is not ours to say</summary>
        public static bool Twice(string root)
        {
            try { string text = Read(FileOf(root, Display)); return Values(text, true).GroupBy(v => v.Key, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
        }

        /// <summary>what USE BEST would do: goes with the press, and is done only when it is still that</summary>
        public static string Plan(IEnumerable<TuneRow> rows, bool graphics) => string.Join(",", rows.Where(r => r.Graphics == graphics && !r.Fine && r.Now != r.Best).Select(r => r.Key + "=" + r.Now + ">" + r.Best));

        // ---- the page's rows

        static string Next(string[] of, string now) => of[(Array.IndexOf(of, now) + 1) % of.Length];

        public static List<TuneRow> Rows(string root, PcParts? pc, double? ms)
        {
            var all = new List<TuneRow>();
            string lobby = Line(root, Lobby).ToLowerInvariant(), first = lobby.Split(' ')[0], region = Line(root, Region).ToLowerInvariant(), delay = Line(root, Delay).ToLowerInvariant();
            bool off = Line(root, Rollback).StartsWith("off", StringComparison.OrdinalIgnoreCase);
            bool open = lobby is "auto" or "", mine = !open && lobby is not ("lan" or "off");
            if (region.Length == 0) region = "auto";
            delay = Regex.Match(delay, @"^\d{1,3}(?!\d)") is { Success: true } d ? d.Value : "auto";   // (whatever else is on that line is shown and reported nowhere)
            all.Add(new() { Key = "rollback", Label = "ROLLBACK", Shown = off ? "OFF" : "ON", Now = off ? "off" : "on", Next = off ? "on" : "off", Best = "on", Why = "1v1 matches answer your presses at once, private and public. Both players need it." });
            all.Add(new() { Key = "lobby", Label = "SMASH'S ONLINE MENU", Now = open ? "auto" : lobby, Next = mine ? "" : Next(Lobbies, open ? "auto" : lobby), Best = "auto",
                Shown = open ? "PUBLIC LOBBY" : lobby == "lan" ? "HOME NETWORK ONLY" : lobby == "off" ? "OFFLINE" : "YOUR OWN LOBBY", Fine = mine || lobby == "off",
                Why = mine ? "Set by you in Settings > Online: change it there." : "Private lobbies from FRIENDS are direct whatever this says." });
            all.Add(new() { Key = "region", Label = "SERVER REGION", Now = region, Shown = region == "auto" ? "AUTO (NEAREST)" : region.Replace('-', ' ').ToUpperInvariant(), Next = Next(Regions, region), Best = "auto", Fine = true, Why = "You meet the players of one region only." });
            all.Add(new() { Key = "delay", Label = "DELAY WITH 3-4 PLAYERS", Now = delay, Shown = delay == "auto" ? "AUTO" : delay + " FRAMES", Next = Next(Delays, delay), Best = "auto", Why = "These matches have no rollback. Rollback sets its own delay." });
            if (Ini(root) is not { } now) return all;
            var best = pc == null ? now : Advice(pc, now, ms);
            void Draw(string key, string label, string or, string[] of, Func<string, string> shown, string why)
            {
                string v = now.TryGetValue(key, out var x) && x.Length > 0 ? x : or, b = best.TryGetValue(key, out var y) && y.Length > 0 ? y : or;
                all.Add(new() { Key = key, Graphics = true, Label = label, Now = v, Shown = shown(v), Next = Next(of, v), Best = b, BestShown = v == b ? "" : shown(b), Why = why });
            }
            Draw("render_scale", "SHARPNESS", "1", Scales, v => v == "auto" ? "AS THE SCREEN" : v == "1" ? "NORMAL (1080P)" : v + "X", ms is { } m ? $"The last game took {m.ToString("0.0", CultureInfo.InvariantCulture)} ms for a frame; 16.7 is on time." : "Higher is sharper and more work for the graphics card.");
            Draw("latency", "FRAMES IN ADVANCE", "3", Works, v => v, "Fewer: your presses show sooner. More: smoother on a slow PC.");
            Draw("pacing", "G-SYNC / FREESYNC SCREEN", "clock", new[] { "clock", "vrr" }, v => v == "vrr" ? "YES" : v == "clock" ? "NO" : "FOLLOWS THE SCREEN", "YES only if the screen has it and it is on.");
            Draw("window", "WINDOW", "windowed", Windows, v => v.ToUpperInvariant(), "F11 changes it in the game too.");
            return all;
        }

        public static (string File, string Key) Where(string key) => key switch { "rollback" => (Rollback, ""), "lobby" => (Lobby, ""), "region" => (Region, ""), "delay" => (Delay, ""), _ => (Display, key) };
    }

    public sealed partial class Engine
    {
        PcParts? _pc;
        string _pcFor = "";   // (what display.ini's gpu said when _pc was looked up)
        readonly HashSet<string> _byHand = new();   // settings that a press on the page changed: the first setup leaves them
        double? _ms;
        bool _scanning;
        List<TuneRow> _tune = new();

        string Gpu() => Tune.Ini(_root)?.GetValueOrDefault("gpu") ?? "auto";

        void ReadTune()
        {
            if (_pc != null && Gpu() != _pcFor) _pc = null;   // (another card was chosen: look again before anything is suggested)
            if (_pc != null) _ms = Tune.Measured(_root);   // (a report from before a change says nothing about what is set now)
            _tune = Tune.Rows(_root, _pc, _ms);
        }

        async Task Scan()
        {
            if (_scanning) return;
            _scanning = true;
            string gpu = Gpu();
            try { var pc = await Task.Run(() => Tune.Scan(gpu)); _pcFor = gpu; _pc = pc; } finally { _scanning = false; }
            ReadTune();
        }

        /// <summary>settings_before.txt: file, setting, before, now, with a tab between; the last two in base 64, before as Tune.State says it</summary>
        static string B64(string s) => Convert.ToBase64String(Encoding.Latin1.GetBytes(s));

        // One setting, with what it was before: Restore.cmd puts that back when it is still what was written here.
        void SetTune(string key, string value)
        {
            var (file, name) = Tune.Where(key);
            string was = Tune.State(_root, file, name);
            if (was == "=" + value) return;
            string kept = Path.Combine(_dir, "settings_before.txt"), mark = Tune.FileOf(_root, file) + "\t" + name + "\t";
            var lines = File.Exists(kept) ? File.ReadAllLines(kept).ToList() : new List<string>();
            var mine = lines.Where(l => l.StartsWith(mark, StringComparison.OrdinalIgnoreCase)).ToList();
            string first = mine.Select(l => l.Split('\t')).FirstOrDefault(p => p.Length == 4 && was[0] == '=' && p[3] == B64(was[1..]))?[2] ?? B64(was);   // (the player's own, not the one written here last)
            var after = lines.Except(mine).ToList();
            if (first != B64("=" + value)) after.Add(mark + first + "\t" + B64(value));
            void Keep(IEnumerable<string> all) => Tune.Put(kept, Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(string.Concat(all.Select(l => l + "\r\n")))));
            Keep(lines.Union(after));   // (both until the setting is written: whatever stops this, the record that fits is there)
            try { Tune.Write(_root, file, name, value, was); }
            catch { Keep(lines); throw; }
            Keep(after);
            Note("setting " + key + ": " + value);
        }

        /// <summary>nobody else is at the settings: no game, no launcher that starts, updates or has not said yet what it does</summary>
        bool TuneFree() => !_disposed && !Playing() && !_starting && !LauncherBusy() && !LauncherUnknown() && !File.Exists(Path.Combine(_root, "config", "update-game-build.pending"));

        /// <summary>once for each OpenSmash folder, after the setup: what plays badly online is put right, and graphics that nobody has set.
        /// The mark that it was done comes first: whatever fails then is said, and never tried again over a choice of the player</summary>
        async Task FirstTune()
        {
            string here = Path.GetFullPath(_root).TrimEnd('\\', '/').ToUpperInvariant();
            int done = Data.TunedIn.GetValueOrDefault(here);
            if (done >= 2 || _scanning || !TuneFree()) return;
            bool Whole() => Tune.Ini(_root) is { } i && Tune.Whole(i);   // (the game writes its graphics file at its first start: after that)
            if (done == 1 && !Whole()) return;
            var seen = Tune.Rows(_root, null, null).ToDictionary(r => r.Key, r => r.Now);
            if (Whole()) await Scan(); else ReadTune();
            if (!TuneFree()) return;
            ReadTune();
            var now = Whole() ? Tune.Ini(_root) : null;
            var todo = new List<TuneRow>();
            if (done == 0) todo.AddRange(_tune.Where(r => !r.Graphics && !r.Fine && r.Now != r.Best));
            if (now != null && Tune.Untouched(now) && !Tune.Twice(_root) && _pc is { Card.Length: > 0 }) todo.AddRange(_tune.Where(r => r.Graphics && r.Now != r.Best));
            todo.RemoveAll(r => _byHand.Contains(r.Key) || seen.TryGetValue(r.Key, out var then) && then != r.Now);   // (the player chose while the PC was looked at)
            Data.TunedIn[here] = now == null ? 1 : 2;
            if (!Save()) { Data.TunedIn[here] = done; return; }
            var (did, not) = SetAll(todo);
            var said = did.Where(r => !r.Graphics).Select(r => r.Key switch { "rollback" => "rollback is on", "lobby" => "Smash's Online menu uses the public lobby", _ => "the input delay is automatic" }).ToList();
            if (did.Any(r => r.Graphics)) said.Add("the graphics fit your " + _pc!.Card);
            if (said.Count > 0) Message = "Set up for you: " + string.Join(", ", said) + "." + (not.Length > 0 ? " Not all: " + not : " BEST SETUP shows and changes it.");
            else if (not.Length > 0) Message = "BEST SETUP could not set everything: " + not;
            if (said.Count > 0 || not.Length > 0) Changed();
        }

        /// <summary>each by itself: what was set, and why the rest was not</summary>
        (List<TuneRow> Did, string Not) SetAll(List<TuneRow> rows)
        {
            var did = new List<TuneRow>(); string not = "";
            foreach (var r in rows)
            {
                if (!TuneFree()) { not = "the game or the launcher began in the middle. Press USE BEST after it."; break; }
                if (r.Graphics && Gpu() != _pcFor) { not = "another graphics card was chosen just now. Press SCAN MY PC again."; break; }
                if (Tune.Rows(_root, _pc, _ms).FirstOrDefault(n => n.Key == r.Key) is not { } still || still.Now != r.Now || still.Fine != r.Fine) { not = r.Label + " was changed elsewhere just now."; continue; }
                try { SetTune(r.Key, r.Best); did.Add(r); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { not = e.Message; Note("settings: " + e.Message); }
            }
            ReadTune();
            return (did, not);
        }

        async Task DoTune(FriendsCommand c)
        {
            if (c.Op == "tunescan") { await Scan(); Message = _pc is { Card.Length: > 0 } ? _tune.Any(r => r.Graphics && r.Now != r.Best) ? "Found " + _pc.Card + ". USE BEST sets what is suggested." : _tune.Any(r => r.Graphics) ? "Found " + _pc.Card + ". Your graphics are right for it." : "Found " + _pc.Card + ". Start the game once: it makes its graphics settings then." : "Windows did not say which graphics card this is."; return; }
            string? No() => Playing() || _starting ? "Close the game first: it reads these settings when it starts." : !TuneFree() ? "The launcher is busy: try again in a moment." : null;
            if (No() is { } no) { Message = no; return; }
            ReadTune();
            try
            {
                if (c.Op == "tune" && _tune.FirstOrDefault(r => r.Key == c.Name) is { Next.Length: > 0 } one) { if (one.Now != c.Note) Message = "That was changed elsewhere just now: look again."; else { _byHand.Add(one.Key); SetTune(one.Key, one.Next); Message = "Counts from the game's next start."; } }
                else if (c.Op == "tunebest")
                {
                    bool graphics = c.Name == "graphics";
                    if (graphics && _pc == null) await Scan();
                    if (No() is { } late) { Message = late; return; }
                    ReadTune();   // (the game or the player can have changed them while the page was looked at)
                    if (!_tune.Any(r => r.Graphics == graphics)) { Message = "The game's graphics settings are not there, or cannot be read: start the game once."; return; }
                    if (Tune.Plan(_tune, graphics) != c.Note) { Message = "That was changed elsewhere just now: look again."; return; }
                    var (did, not) = SetAll(_tune.Where(r => r.Graphics == graphics && !r.Fine && r.Now != r.Best).ToList());
                    Message = not.Length > 0 ? "Not all is set: " + not : did.Count == 0 ? "The best settings were in already." : "The best settings are in. They count from the game's next start.";
                    if (!graphics && Data.Ports && not.Length == 0) await TestNetwork();
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Message = "Not saved: " + e.Message; }
            ReadTune();
        }
    }
}
