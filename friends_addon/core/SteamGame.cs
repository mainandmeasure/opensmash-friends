// SPDX-License-Identifier: GPL-3.0-or-later
// The game that Steam runs on this PC now, for the friends' lists ("PLAYING ..."). Only its name, read from what the Steam
// client keeps on this PC: the number of the running game in this user's registry, its name in the game's manifest or in
// the shortcuts. Smash itself is not told here: Friends knows more about it (HOSTING, IN A GAME).
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenSmash.FriendsCore
{
    public static class SteamGame
    {
        public const int Longest = 48;
        static (uint App, uint User, string Name, DateTime At) _last;

        /// <summary>its name, "" when Steam runs none (or only Smash)</summary>
        public static string Now()
        {
            if (!OperatingSystem.IsWindows()) return "";
            uint app = SteamPlace.Running();
            if (app == 0) return "";
            string steam = SteamPlace.Folder(out uint user);
            if (steam.Length == 0) return "";
            // (a name that was not found is looked for again now and then: Steam writes a new shortcut a little later)
            if (_last.App != app || _last.User != user || _last.Name.Length == 0 && DateTime.UtcNow - _last.At > TimeSpan.FromMinutes(1))
            {
                try { _last = (app, user, NameOf(steam, user, app), DateTime.UtcNow); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { _last = (app, user, "", DateTime.UtcNow); }
            }
            return _last.Name;
        }

        internal static string NameOf(string steam, uint user, uint app)
        {
            string shortcuts = Path.Combine(steam, "userdata", user.ToString(), "config", "shortcuts.vdf");
            if (app >= 0x80000000)   // (not of Steam's shop: the player's own entry)
            {
                if (!File.Exists(shortcuts) || new FileInfo(shortcuts).Length > 8 << 20) return "";
                var (name, exe) = Shortcut(Shared(shortcuts), app);
                return exe.Contains("OpenSmash", StringComparison.OrdinalIgnoreCase) ? "" : Tidy(name);
            }
            var folders = new List<string> { steam };
            string libraries = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(libraries)) folders.AddRange(Regex.Matches(Encoding.UTF8.GetString(Shared(libraries)), "\"path\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"").Select(m => m.Groups[1].Value.Replace("\\\\", "\\")));
            foreach (var folder in folders.Take(20))
            {
                string manifest = Path.Combine(folder, "steamapps", "appmanifest_" + app + ".acf");
                if (!File.Exists(manifest) || new FileInfo(manifest).Length > 1 << 20) continue;
                if (Regex.Match(Encoding.UTF8.GetString(Shared(manifest)), "\"name\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"") is { Success: true } m) return Tidy(Regex.Replace(m.Groups[1].Value, "\\\\(.)", "$1"));
            }
            return "";
        }

        // Steam's binary list: 0x02 "appid" and four bytes, then 0x01 "AppName" and 0x01 "Exe", each ended by a zero
        internal static (string Name, string Exe) Shortcut(byte[] all, uint app)
        {
            byte[] mark = Encoding.ASCII.GetBytes("\u0002appid\0");
            for (int i = 0; i + mark.Length + 4 < all.Length; i++)
            {
                if (all[i] != 2 || !Same(all, i, mark) || BitConverter.ToUInt32(all, i + mark.Length) != app) continue;
                int from = i + mark.Length + 4, to = Find(all, from, mark);
                return (Text(all, from, to, "AppName"), Text(all, from, to, "Exe"));
            }
            return ("", "");
        }

        static bool Same(byte[] all, int at, byte[] what)
        {
            if (at + what.Length > all.Length) return false;
            for (int i = 0; i < what.Length; i++) if ((all[at + i] | (what[i] >= 'a' ? 0x20 : 0)) != what[i]) return false;   // (Steam writes some keys now with, now without a capital)
            return true;
        }
        static int Find(byte[] all, int from, byte[] what) { for (int i = from; i + what.Length <= all.Length; i++) if (Same(all, i, what)) return i; return all.Length; }
        static string Text(byte[] all, int from, int to, string key)
        {
            byte[] what = Encoding.ASCII.GetBytes("\u0001" + key.ToLowerInvariant() + "\0");
            int at = Find(all, from, what);
            if (at >= to) return "";
            int start = at + what.Length, end = Array.IndexOf(all, (byte)0, start);
            return end < 0 || end - start > 1024 ? "" : Encoding.UTF8.GetString(all, start, end - start);
        }

        static byte[] Shared(string file)
        {
            using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var all = new MemoryStream();
            s.CopyTo(all);
            return all.ToArray();
        }

        /// <summary>one short line without signs that change how a line is shown; also what a friend's PC sends goes through this</summary>
        public static string Tidy(string name)
        {
            name = Regex.Replace(Talk.Clean(name ?? "").Replace("™", "").Replace("®", ""), "\\s+", " ").Trim();
            if (name.Length <= Longest) return name;
            int cut = char.IsHighSurrogate(name[Longest - 2]) ? Longest - 2 : Longest - 1;
            return name[..cut].TrimEnd() + "…";
        }

        /// <summary>as it goes to a friend: without spaces, "-" for none</summary>
        public static string Packed(string name) => name.Length == 0 ? "-" : Convert.ToBase64String(Encoding.UTF8.GetBytes(name));
        public static string Unpacked(string word)
        {
            if (word == "-" || word.Length > 4 * Longest * 2) return "";
            try { return Tidy(new UTF8Encoding(false, true).GetString(Convert.FromBase64String(word))); }
            catch (Exception e) when (e is FormatException or ArgumentException) { return ""; }
        }
    }
}
