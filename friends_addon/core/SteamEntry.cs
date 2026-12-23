#nullable enable
using System;
using System.IO;
using System.Text;

namespace OpenSmash.FriendsCore
{
    /// <summary>reads Steam's own list of the programs that were added by hand (shortcuts.vdf). Nothing is written here</summary>
    public static class SteamEntry
    {
        /// <summary>the account's entry with this game id still starts a program of this name, and that is there</summary>
        public static bool Starts(ulong game, string name, string account)
        {
            var list = new FileInfo(Path.Combine(SteamPlace.Folder(out _), "userdata", account, "config", "shortcuts.vdf"));
            if (!list.Exists || list.Length > 20_000_000) return false;
            string exe = Program(File.ReadAllBytes(list.FullName), (uint)(game >> 32));
            return Path.GetFileName(exe).Equals(name + ".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(exe);
        }

        /// <summary>the program that the entry with this number starts; "" when it is not there, stands there twice, or the list cannot be read</summary>
        public static string Program(byte[] list, uint id)
        {
            // (a kind: 0 a group, 1 a text, 2 a number of 4 bytes, 8 the group's end; then the name, ending with a zero, and the value)
            int at = 0, depth = 0;
            string exe = "", found = "";
            bool mine = false; int hits = 0;
            string? Text()
            {
                int end = Array.IndexOf(list, (byte)0, at);
                if (end < 0) return null;
                string s = Encoding.UTF8.GetString(list, at, end - at);
                at = end + 1;
                return s;
            }
            while (at < list.Length)
            {
                byte kind = list[at++];
                if (kind == 8)
                {
                    if (depth == 2 && mine) { hits++; found = exe; }
                    if (--depth < 0) break;
                    continue;
                }
                if (Text() is not { } name) return "";
                if (kind == 0) { if (++depth == 2) { exe = ""; mine = false; } }
                else if (kind == 1) { if (Text() is not { } text) return ""; if (depth == 2 && name.Equals("Exe", StringComparison.OrdinalIgnoreCase)) exe = text; }
                else if (kind == 2) { if (at + 4 > list.Length) return ""; if (depth == 2 && name.Equals("appid", StringComparison.OrdinalIgnoreCase)) mine = BitConverter.ToUInt32(list, at) == id; at += 4; }
                else return "";
            }
            if (depth > 0 || hits != 1) return "";
            found = found.Trim();
            if (!found.StartsWith('"')) return found;
            int close = found.IndexOf('"', 1);
            return close == found.Length - 1 ? found[1..close] : "";   // (more behind the program: not what was put there)
        }
    }
}
