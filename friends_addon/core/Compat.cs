// SPDX-License-Identifier: GPL-3.0-or-later
// After an update: does the game's private netplay still work the way GameStart starts it? Read from the official scripts and
// the runtime's sources, then tried against the real relay code on 127.0.0.1. No game is started and nothing is public.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public sealed class NetCheck
    {
        public string Result { get; set; } = "unverified";   // ok, unverified, incompatible
        public string Why { get; set; } = "";
        public string Fingerprint { get; set; } = "";
        public string Launcher { get; set; } = "";
        public string Game { get; set; } = "";   // ssbu.exe's SHA-256
        public DateTime When { get; set; }
    }

    public static class Compat
    {
        // releases already checked: the netplay files as NetSources gives them, and the commit the game program was built from (0.6.3)
        static readonly (string Sources, string Commit)[] Known = { ( "A85EC81002D0D73F06E51E33A4DC7A460BF74A7FFBB4D25DC53C7162646D849F", "8bf99afdf689aabbf8f2edef0643b0676fd99ae7") };
        static readonly string[] Files =
        { "launchers/Host SSBU Netplay.bat", "launchers/Join SSBU Netplay.bat", "runtime/net.h", "runtime/net_relay.c", "runtime/room_code.h" };

        static string Text(string root, string file)
        {
            try { string p = Path.Combine(root, file); return File.Exists(p) ? File.ReadAllText(p).Replace("\r\n", "\n") : ""; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
        }

        static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
        public static string NetSources(string root) => Sha(Encoding.UTF8.GetBytes(string.Join("\n--\n", Files.Select(f => Text(root, f)))));

        /// <summary>what makes hosting or joining impossible, and what only leaves it unproven</summary>
        public static (List<string> Broken, List<string> Doubts) Read(string root)
        {
            var broken = new List<string>();
            var doubts = new List<string>();
            static SortedSet<string> Vars(string bat) => new(Regex.Matches(bat, "SSBU_[A-Z_]+").Select(m => m.Value));
            string host = Text(root, Files[0]), join = Text(root, Files[1]);
            if (host.Length == 0 || join.Length == 0) doubts.Add("the official Host / Join files are missing");
            else
            {
                string Started(string bat) => Regex.Match(bat, @"cmd /c ""(build\\ssbu\.exe.*?) >").Groups[1].Value;
                if (Started(host) != GameStart.Command || Started(join) != GameStart.Command) broken.Add("the Host / Join files start the game differently");
                string[] both = { "SSBU_NET_BACKEND", "SSBU_DATA_ROOT", "SSBU_INPUT", "SSBU_NET_HOST", "SSBU_NET_RELAY", "SSBU_NET_BIND", "SSBU_NET_NAME", "SSBU_NET_ROOM" };
                if (!Vars(host).IsSupersetOf(both) || !Vars(host).Contains("SSBU_NET_PORT") || !Vars(join).IsSupersetOf(both)) broken.Add("the Host / Join files no longer use the same variables");
                else if (Vars(host).Count != both.Length + 1 || Vars(join).Count != both.Length) doubts.Add("the Host / Join files use new variables");
            }
            string net = Text(root, "runtime/net.h"), relay = Text(root, "runtime/net_relay.c"), room = Text(root, "runtime/room_code.h");
            if (net.Length == 0 || relay.Length == 0) doubts.Add("the netplay sources are missing");
            else
            {
                var port = Regex.Match(net, @"#define\s+NET_DEFAULT_PORT\s+(\d+)");
                if (!port.Success) doubts.Add("the default port was not found");
                else if (port.Groups[1].Value != PrivatePlay.Port.ToString()) broken.Add("the default port is now " + port.Groups[1].Value);
                foreach (var v in new[] { "SSBU_NET_HOST", "SSBU_NET_RELAY", "SSBU_NET_ROOM", "SSBU_NET_LAN" })
                    if (!relay.Contains('"' + v + '"')) broken.Add("the game no longer reads " + v);
                if (!relay.Contains("netplay_address.txt")) doubts.Add("the game may write its room code elsewhere");
                if (room.Length == 0) doubts.Add("the room code format was not found");
            }
            string rollback = Text(root, "runtime/hle_rb_core.c");
            if (!rollback.Contains("online_rollback.txt") || !rollback.Contains("agreed after")) doubts.Add("how rollback is switched on may have changed");
            // (the format this add-on writes and reads, on known pairs)
            if (Friends.RoomCode(IPAddress.Parse("127.0.0.1"), 39420) is var code && (!PrivatePlay.ReadRoomCode(code, out var ip, out int p) || ip.ToString() != "127.0.0.1" || p != 39420)) broken.Add("room codes do not round-trip");
            return (broken, doubts);
        }

        /// <summary>the saved answer when nothing changed since, else a new check (a second or two, off the window's thread)</summary>
        public static NetCheck Run(string root, string dir, string addon)
        {
            string saved = Path.Combine(dir, "compat.json"), exe = Path.Combine(root, "build", "ssbu.exe");
            string game = "", commit = "";
            try { if (File.Exists(exe)) { var bytes = File.ReadAllBytes(exe); game = Sha(bytes); commit = BuiltFrom(bytes); } } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            string sources = NetSources(root), print = Sha(Encoding.UTF8.GetBytes(sources + Text(root, "runtime/hle_rb_core.c") + game + "2"));
            bool agreed = Proven(dir).Contains(print);
            try
            {
                if (File.Exists(saved) && JsonSerializer.Deserialize<NetCheck>(File.ReadAllText(saved)) is { } old && old.Fingerprint == print && (old.Result != "unverified" || !agreed)) return old;
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
            var (broken, doubts) = Read(root);
            var now = new NetCheck { Fingerprint = print, Game = game, When = DateTime.UtcNow };
            try { now.Launcher = FileVersionInfo.GetVersionInfo(Path.Combine(root, "OpenSmash.exe")).ProductVersion ?? ""; } catch (FileNotFoundException) { }
            bool? relay = broken.Count > 0 ? null : TryRelay(root, addon);
            if (relay == false) broken.Add("the private lobby test on this PC failed");
            now.Result = broken.Count > 0 ? "incompatible" : doubts.Count == 0 && game.Length > 0 && (agreed || Known.Contains((sources, commit))) ? "ok" : "unverified";
            now.Why = string.Join("; ", broken.Concat(doubts));
            if (now.Result == "unverified" && now.Why.Length == 0) now.Why = (relay == true ? "its private lobby code passed the test here, but this" : "this") + " copy of the game has not played a private match with rollback yet";
            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(saved, JsonSerializer.Serialize(now, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return now;
        }

        // the commit tools/build_commit.py stamps into the program, "" when there is none
        static string BuiltFrom(byte[] exe)
        {
            var mark = Encoding.ASCII.GetBytes("SSBU-BUILD-COMMIT:");
            int at = exe.AsSpan().IndexOf(mark);
            string commit = at >= 0 && at + mark.Length + 40 <= exe.Length ? Encoding.ASCII.GetString(exe, at + mark.Length, 40) : "";
            return Regex.IsMatch(commit, "^[0-9a-f]{40}$") ? commit : "";
        }

        // The combinations of game program and netplay files that played a private match with rollback on this PC.
        static string[] Proven(string dir)
        {
            try { string f = Path.Combine(dir, "proven.txt"); return File.Exists(f) ? File.ReadAllLines(f) : Array.Empty<string>(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
        }

        /// <summary>the last check's combination agreed on rollback in a real match</summary>
        public static void Prove(string dir, NetCheck check)
        {
            if (check.Fingerprint.Length == 0 || Proven(dir).Contains(check.Fingerprint)) return;
            try { File.AppendAllText(Path.Combine(dir, "proven.txt"), check.Fingerprint + "\n"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        /// <summary>test_private_lobby.py on the updated relay code; null where this PC has no tools to build it</summary>
        static bool? TryRelay(string root, string addon)
        {
            string python = Path.Combine(root, "deps", "venv", "Scripts", "python.exe"), test = Path.Combine(addon, "test_private_lobby.py");
            if (!File.Exists(python) || !File.Exists(test)) return null;
            try
            {
                var psi = new ProcessStartInfo(python) { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                psi.ArgumentList.Add(test);
                psi.ArgumentList.Add(root);
                using var p = Process.Start(psi)!;
                var output = p.StandardOutput.ReadToEndAsync();
                var errors = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(90000)) { p.Kill(true); return null; }
                Task.WaitAll(output, errors);
                if (output.Result.Contains("FAIL ")) return false;
                return p.ExitCode == 0 && output.Result.Contains("ok ") ? true : null;   // (it could not be built or run: not proven)
            }
            catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { return null; }
        }
    }
}
