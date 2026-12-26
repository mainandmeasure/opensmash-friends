// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    /// <summary>OpenSmash's own launcher, opened by something that shortcuts.ps1 and steam.ps1 do not reach (a double click in its
    /// folder, a Steam entry that waits for Steam to close): it goes as it comes up, and the one with Friends opens in its place.
    /// It is let be when it is needed: while it finishes an update of its own, or when the one with Friends is not there.</summary>
    static class OldLauncher
    {
        const int Fresh = 20;   // seconds: one that is open longer may be at work

        // Judge freshness when first seen, even if the game lasts longer than Fresh.
        static (int Id, DateTime First) _waiting;
        public static bool WaitForGame(int process)
        {
            if (!OurGames.Others()) return false;
            if (_waiting.Id != process) _waiting = (process, DateTime.UtcNow);
            return true;
        }
        internal static bool FreshAt(int process, DateTime start, DateTime now) =>
            (_waiting.Id == process && start <= _waiting.First ? _waiting.First : now) - start <= TimeSpan.FromSeconds(Fresh);

        /// <summary>Friends is set up here, and its start script puts the launcher with Friends in place</summary>
        public static bool Ours(string addon) => File.Exists(Path.Combine(addon, "friends.ps1")) && !File.Exists(Path.Combine(addon, "restored.txt"));

        // OpenSmash's updater writes its own launcher over ours: a file that friends.ps1 did not make (kept\*.sha256) is the old one there too
        static (DateTime At, long Size, bool Old) _seen;
        static bool IsOld(string file, string root, string addon)
        {
            if (string.Equals(file, Path.Combine(root, "OpenSmash.exe"), StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.Equals(file, Path.Combine(root, "OpenSmash.Launcher", "bin", "Release", "OpenSmash.exe"), StringComparison.OrdinalIgnoreCase)) return false;
            try
            {
                var f = new FileInfo(file);
                if (_seen.At == f.LastWriteTimeUtc && _seen.Size == f.Length) return _seen.Old;
                string kept = Path.Combine(addon, "kept");
                if (!Directory.Exists(kept)) return false;
                using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s));
                bool old = !Directory.GetFiles(kept, "*.sha256").Any(k => File.ReadAllText(k).Contains(hash, StringComparison.OrdinalIgnoreCase));
                _seen = (f.LastWriteTimeUtc, f.Length, old);
                return old;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
        static string Version(string file) => (FileVersionInfo.GetVersionInfo(file).ProductVersion ?? "").Split('+')[0];

        /// <summary>OpenSmash has no update of its own under way (friends.ps1 asks the same)</summary>
        public static bool Finished(string root, string addon)
        {
            try
            {
                if (File.Exists(Path.Combine(root, "config", "update-game-build.pending"))) return false;
                string state = Path.Combine(addon, "state.json"), source = Path.Combine(root, "tools", "source_version.txt");
                if (!File.Exists(state)) return true;
                using var s = JsonDocument.Parse(File.ReadAllText(state).TrimStart('\ufeff'));
                string Read(string name) => s.RootElement.TryGetProperty(name, out var v) ? v.ToString() : "";
                string now = File.Exists(source) ? (File.ReadLines(source).FirstOrDefault() ?? "").Split(' ')[0] : "";
                return Read("version").Length == 0 || Read("version") == Version(Path.Combine(root, "OpenSmash.exe")) || Read("source") != now;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; }
        }

        /// <summary>the process of that window, when it is this folder's old launcher; else 0</summary>
        public static int Of(nint window, string root, string addon)
        {
            GetWindowThreadProcessId(window, out int id);
            return id != 0 && At(id) is { Length: > 0 } at && IsOld(at, root, addon) ? id : 0;
        }

        static string At(int process)
        {
            nint h = OpenProcess(0x1000, false, process);
            if (h == 0) return "";
            try { var name = new StringBuilder(1024); int n = name.Capacity; return QueryFullProcessImageName(h, 0, name, ref n) ? name.ToString() : ""; }
            finally { CloseHandle(h); }
        }

        /// <summary>It is closed as its own X would do it. False: it is at work, or it did not go, and it is there again</summary>
        public static async Task<bool> Close(int process, bool atWork = false)
        {
            try
            {
                using var p = Process.GetProcessById(process);
                if (!atWork && !FreshAt(process, p.StartTime.ToUniversalTime(), DateTime.UtcNow)) return false;
                _waiting = default;
                var hidden = new HashSet<nint>();
                for (int i = 0; i < 40 && !p.HasExited;)
                {   // (its window may still be on its way: each one that comes is taken. A game that begins meanwhile is not disturbed: it goes on after it)
                    if (OurGames.Any()) { await Task.Delay(1000); continue; }
                    i++;
                    foreach (var w in Windows(process))
                    {
                        if (OurGames.Any()) break;
                        if (hidden.Add(w)) ShowWindow(w, 0);
                        PostMessage(w, 0x10, 0, 0);
                    }
                    await Task.Delay(200);
                }
                if (p.HasExited) return true;
                while (OurGames.Any() && !p.HasExited) await Task.Delay(1000);
                if (p.HasExited) return true;
                foreach (var w in hidden) if (GetWindowThreadProcessId(w, out int owner) != 0 && owner == process) ShowWindow(w, OurGames.Any() ? 7 : 5);
                return false;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return true; }   // (gone)
        }

        /// <summary>out of the way (or back, when it may need an answer)</summary>
        public static void Away(int process, bool on) { foreach (var w in Windows(process)) ShowWindow(w, on ? 7 : 9); }

        public static List<int> Running(string root, string addon)
        {
            var ids = new List<int>();
            foreach (var p in Process.GetProcessesByName("OpenSmash"))
                using (p) if (IsOld(At(p.Id), root, addon)) ids.Add(p.Id);
            return ids;
        }

        static List<nint> Windows(int process)
        {
            var all = new List<nint>();
            EnumWindows((w, _) => { GetWindowThreadProcessId(w, out int id); if (id == process && (IsWindowVisible(w) || all.Count == 0 && Title(w))) all.Add(w); return true; }, 0);
            return all;
        }
        static bool Title(nint w) => GetWindowTextLength(w) > 0;   // (hidden by us already: it still has to hear that it closes)

        delegate bool Each(nint window, nint extra);
        [DllImport("user32.dll")] static extern bool EnumWindows(Each each, nint extra);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
        [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW")] static extern int GetWindowTextLength(nint window);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out int process);
        [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int how);
        [DllImport("user32.dll", EntryPoint = "PostMessageW")] static extern bool PostMessage(nint window, uint what, nint w, nint l);
        [DllImport("kernel32.dll")] static extern nint OpenProcess(uint access, bool inherit, int process);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
        [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(nint process, uint how, StringBuilder name, ref int size);
    }
}
