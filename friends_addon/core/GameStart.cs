// SPDX-License-Identifier: GPL-3.0-or-later
// Starts the game exactly as launchers\Host SSBU Netplay.bat and Join SSBU Netplay.bat do. The game then talks to the
// other player by itself: nothing of this add-on is in the path of its packets.
#nullable enable
using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace OpenSmash.FriendsCore
{
    public static class GameStart
    {
        public const string Command = "build\\ssbu.exe dump\\modules --status 30";

        // The .bat files clear the first six. The rest would change a private match if this PC had them set.
        public static readonly string[] Cleared =
        {
            "SSBU_NET_BACKEND", "SSBU_DATA_ROOT", "SSBU_INPUT", "SSBU_NET_HOST", "SSBU_NET_RELAY", "SSBU_NET_BIND",
            "SSBU_PRIVATE_PLAY", "SSBU_NET_PORT", "SSBU_NET_LAN", "SSBU_NET_DIRECT", "SSBU_RB", "SSBU_RB_NET", "OSF_ROUTE", "OSF_LOBBY", "OSF_MAPPED_ADDRESS", "OSF_ARENA_MENU", "OSF_TITLE",
        };

        // How far the add-in (route\route.c) goes through the game's own menus: to an open room of one's own; into the one room
        // of the lobby invited to; or to Local Wireless only, where the player picks the room.
        public const string HostRoute = "host", JoinRoute = "join", MenusRoute = "menus";
        public const string RouteFile = "osf_route.dll";

        public static bool Running() { var p = Process.GetProcessesByName(GameId.ProcessName); foreach (var x in p) x.Dispose(); return p.Length > 0; }

        /// <summary>config\name, or name in the folder itself (a copy from before config\)</summary>
        public static string ConfigFile(string root, string name)
        {
            string inFolder = Path.Combine(root, "config", name);
            return File.Exists(Path.Combine(root, "config", "version.ini")) ? inFolder : Path.Combine(root, name);
        }

        public static string Setting(string root, string name)
        {
            try { string f = ConfigFile(root, name); return File.Exists(f) ? File.ReadAllText(f).Trim() : ""; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
        }

        public static string Ini(string root, string key)
        {
            var m = Regex.Match(Setting(root, "launcher.ini"), @"^\s*" + Regex.Escape(key) + @"\s*=[ \t]*(.*?)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : "";
        }

        public static string PlayerName(string root) { string n = Setting(root, "online_name.txt"); return n.Length > 0 ? n : Environment.UserName; }

        /// <summary>The game takes a "Join" pressed in Discord from this file at its next start and goes to the official lobby
        /// with it, also when a private lobby was asked for (runtime/net_relay.c, discord_join_at_start). How long that still
        /// holds; null: no such join waits. Read the way the game reads it, and left as it is.</summary>
        public static TimeSpan? DiscordJoin(string root, DateTime now)
        {
            try
            {
                string file = Path.Combine(root, "config", "discord_join.txt");
                if (!File.Exists(file)) return null;
                string text;
                using (var s = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))) text = s.ReadToEnd();
                var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length < 5 || words[0] is not ("r" or "a") || Regex.Match(words[4], @"^[+-]?\d{1,18}") is not { Success: true } at) return null;
                long age = new DateTimeOffset(now).ToUnixTimeSeconds() - long.Parse(at.Value);   // (whole seconds, and the 900th still counts: as the game reckons)
                // (one from the future is not taken; a clock put right a moment ago is given a minute)
                return age is <= 900 and > -60 ? TimeSpan.FromSeconds(901 - age) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return TimeSpan.FromMinutes(15); }   // (there is one, and it cannot be read: not risked)
        }

        /// <summary>the start of one private game (public ones are the official launcher's own start). route: the folder of
        /// the add-in that walks the menus, "" for none; way: how far it goes</summary>
        public static ProcessStartInfo Prepare(string root, bool host, string relay, string room, string route = "", string way = "", string mappedAddress = "")
        {
            // (tests: a PC on which the game comes up only after some seconds)
            string late = int.TryParse(Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_LATE"), out int s) && s is > 0 and < 60 ? "ping -n " + (s + 1) + " 127.0.0.1 >nul & " : "";
            var psi = new ProcessStartInfo("cmd.exe", "/c \"" + late + Command + " > build\\play.log 2>&1\"")
            { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true };
            foreach (var key in Cleared) psi.Environment.Remove(key);
            psi.Environment.Remove("SSBU_NET_LOG");
            foreach (var key in psi.Environment.Keys.Where(k => k.StartsWith("OPENSMASH_FRIENDS_")).ToList()) psi.Environment.Remove(key);
            psi.Environment["SSBU_DISCORD"] = "0";   // (the game's own card would name the private room to all of Discord: DiscordPlay.cs shows one instead)
            psi.Environment["SSBU_NET_NAME"] = PlayerName(root);
            psi.Environment["SSBU_NET_ROOM"] = room;
            if (host)
            {
                psi.Environment["SSBU_NET_PORT"] = PrivatePlay.Port.ToString();
                psi.Environment["SSBU_NET_HOST"] = "1";
                psi.Environment["SSBU_NET_LOG"] = "1";   // (the log then names who joins, for recent players: a few lines, none for each packet)
                psi.Environment["SSBU_NET_LAN"] = "0";   // (the LAN announcement would name the private room)
            }
            else psi.Environment["SSBU_NET_RELAY"] = relay;
            if (Friends.Arena(room))
            {
                if (!SupportsArena(route)) throw new InvalidOperationException("Battle Arenas need the Friends add-in. Use a Classic Lobby instead.");
                string target;
                if (host)
                {
                    psi.Environment.Remove("SSBU_NET_HOST");
                    target = System.Net.IPAddress.Loopback + ":" + PrivatePlay.Port;
                    if (PrivatePlay.Reachable(mappedAddress)) psi.Environment["OSF_MAPPED_ADDRESS"] = mappedAddress;
                }
                else if (PrivatePlay.ReadRoomCode(relay, out var address, out var port)) target = address + ":" + port;
                else throw new ArgumentException("Invalid Battle Arena address.", nameof(relay));
                psi.Environment.Remove("SSBU_NEX_LOCAL");
                psi.Environment.Remove("SSBU_ONLINE_SERVER");
                psi.Environment["SSBU_RESULTS_LOBBY"] = "off";
                psi.Environment["SSBU_NET_RELAY"] = target;
                psi.Environment["SSBU_MODS"] = route;
                psi.Environment["OSF_ROUTE"] = "near";
                psi.Environment["OSF_LOBBY"] = host ? "host" : "join";
                psi.Environment["OSF_ARENA_MENU"] = host ? "host" : "join";   // (menu.lua: the arena is created, or the friend's joined, by itself)
                psi.Environment["OSF_TITLE"] = "1";
                psi.Environment["SSBU_RB_STEP_END"] = "1";   // (the game ends an arena's match its own way: with rollback's "over" both players were put out of the arena after it)
            }
            else if (Walks(route))
            {
                psi.Environment["SSBU_MODS"] = route;
                psi.Environment["OSF_ROUTE"] = way.Length > 0 ? way : host ? HostRoute : MenusRoute;
            }
            return psi;
        }

        /// <summary>whether a game started now would walk its menus by itself (a player's own native mods folder is left alone)</summary>
        public static bool SupportsArena(string route) => Walks(route)
            && new[] { "osf_lobby.dll", "osf_menu.dll", "menu.lua" }.All(f => File.Exists(Path.Combine(route, f)));

        public static bool Walks(string route) => RouteWhole(route)
            && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SSBU_MODS")) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SSBU_CHARACTERS"));

        /// <summary>The game loads every .dll of that folder: it is used only when the setup's own are alone in it, unchanged
        /// since it was built (app\built.txt, friends.ps1). Else the menus are the player's.</summary>
        public static bool RouteWhole(string route)
        {
            try
            {
                if (route.Length == 0 || !Directory.Exists(route)) return false;
                string list = Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(route)) ?? "", "built.txt");
                var there = Directory.GetFileSystemEntries(route);
                if (!there.Any(f => Path.GetFileName(f).Equals(RouteFile, StringComparison.OrdinalIgnoreCase)) || !File.Exists(list)) return false;
                var known = new HashSet<string>(File.ReadLines(list), StringComparer.OrdinalIgnoreCase);
                string folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(route));
                return there.All(f => File.Exists(f) && known.Contains(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))) + " " + folder + "\\" + Path.GetFileName(f)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }

        /// <summary>the cmd.exe that holds the game: it ends when the game does. The caller disposes it.</summary>
        public static Process Start(string root, ProcessStartInfo psi, bool host)
        {
            if (host) File.Delete(Path.Combine(root, "netplay_address.txt"));   // (the next one is this lobby's)
            string log = Path.Combine(root, "build", "play.log");
            if (File.Exists(log)) File.Copy(log, Path.Combine(root, "build", "play.prev.log"), true);
            return Process.Start(psi) ?? throw new IOException("cmd.exe did not start");
        }
    }
}
