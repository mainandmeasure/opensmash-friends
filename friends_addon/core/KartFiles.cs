// SPDX-License-Identifier: GPL-3.0-or-later
// Where Mario Kart World's own files are: the line "romfs = ..." in the mkw.ini beside its program. A game's folder that came from
// another PC still names the old place. The same rules as the friends mod's own repair (its romfsfix.c): a path that works is never
// touched, one folder that fits is taken, of several the player chooses. One value changes, after a copy of the file; no file of
// the game is opened, moved or changed.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OpenSmash.FriendsCore
{
    public static class KartFiles
    {
        static readonly string[] Want = { "staffghost", "rsdb", "system", "gamedata", "model", "layout", "sound" };

        /// <summary>folders that no other game has together, and not only empty ones</summary>
        public static bool IsGame(string folder)
        {
            try
            {
                var all = Directory.GetDirectories(folder).ToDictionary(d => Path.GetFileName(d).ToLowerInvariant(), d => d);
                return Want.All(all.ContainsKey) && Directory.EnumerateFileSystemEntries(all["rsdb"]).Any();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
        }

        /// <summary>false: the game does not find its files. fits: the folders beside it and in it that are right</summary>
        public static bool Works(string exe, out List<string> fits)
        {
            fits = new();
            string game = Path.GetDirectoryName(exe) ?? "";
            if (game.Length == 0 || !File.Exists(Path.Combine(game, "exefs", "main.npdm")) || Text(game) is not { } text) return true;   // (not set up yet: its own first start asks)
            string old = Value(text, out int at, out int length) ? Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(text.Substring(at, length))) : "";
            if (old.Length > 1 && old[0] == '"' && old[^1] == '"') old = old[1..^1];
            bool there = false;
            if (old.Length > 0)
                try
                {
                    string full = Path.Combine(game, old);
                    there = Directory.Exists(full);
                    if (there ? IsGame(full) : File.Exists(full)) return true;   // (a folder, or a package file)
                }
                catch (ArgumentException) { }
            if (Path.GetDirectoryName(game) is { } up && Path.Combine(up, "romfs") is var beside && IsGame(beside)) fits.Add(beside);
            if (Path.Combine(game, "romfs") is var inside && IsGame(inside)) { if (old.Length == 0) return true; fits.Add(inside); }   // (no line: the game takes that one by itself)
            return fits.Count == 0 && (old.Length == 0 || there);   // (a folder that is there is the player's own business)
        }

        /// <summary>false: mkw.ini is as it was</summary>
        public static bool Set(string exe, string folder)
        {
            string game = Path.GetDirectoryName(exe) ?? "", ini = Path.Combine(game, "mkw.ini");
            if (Text(game) is not { } text) return false;
            string value = Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(folder)), now;
            if (Value(text, out int at, out int length)) now = text[..at] + value + text[(at + length)..];   // (every other byte as it was)
            else
            {
                int start = text.StartsWith("\u00ef\u00bb\u00bf", StringComparison.Ordinal) ? 3 : 0;
                now = text[..start] + "romfs = " + value + (text.Contains("\r\n") || !text.Contains('\n') ? "\r\n" : "\n") + text[start..];
            }
            try
            {
                string kept = "";
                for (int i = 0; kept.Length == 0 || File.Exists(kept); i++) kept = ini + ".before-path-fix-" + DateTimeOffset.UtcNow.ToUnixTimeSeconds() + "-" + i + ".bak";
                File.Copy(ini, kept);
                bool mine = false;
                string made = ini + "." + Guid.NewGuid().ToString("N") + ".new";   // (never over a file that is there)
                try
                {
                    using (var to = new FileStream(made, FileMode.CreateNew, FileAccess.Write))
                    {
                        mine = true;
                        to.Write(Encoding.Latin1.GetBytes(now));
                    }
                    File.Move(made, ini, true);
                }
                finally { if (mine) File.Delete(made); }
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }

        // (as bytes, one to a letter: nothing of it is changed by reading and writing it)
        static string? Text(string game)
        {
            try { var f = new FileInfo(Path.Combine(game, "mkw.ini")); return f.Exists && f.Length < 1 << 20 && Encoding.Latin1.GetString(File.ReadAllBytes(f.FullName)) is var t && !t.Contains('\0') ? t : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        // The last line that sets something counts, as in the game.
        static bool Value(string text, out int at, out int length)
        {
            (at, length) = (0, 0);
            bool found = false;
            for (int p = text.StartsWith("\u00ef\u00bb\u00bf", StringComparison.Ordinal) ? 3 : 0, next; p < text.Length; p = next)
            {
                int end = text.IndexOf('\n', p);
                next = end < 0 ? text.Length : end + 1;
                if (end < 0) end = text.Length;
                int eq = text.IndexOf('=', p, end - p);
                if (eq < 0 || text[p..eq].Trim(' ', '\t', '\r').ToLowerInvariant() is not ("romfs" or "mkw_romfs")) continue;
                int from = eq + 1, to = end;
                while (from < to && text[from] is ' ' or '\t' or '\r') from++;
                while (to > from && text[to - 1] is ' ' or '\t' or '\r') to--;
                if (from == to || text[from..to] == "\"\"") continue;
                (at, length, found) = (from, to - from, true);
            }
            return found;
        }
    }
}
