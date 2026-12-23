#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    /// <summary>Shows the player's own Steam entry of OpenSmash as running, however OpenSmash was started. Only when steam.txt is
    /// in the friends' folder: the entry's game id, a space, and the name of the program behind it (it ends when OpenSmash and
    /// the game are closed). Asked when the launcher or a game starts (a second try comes 20 seconds after the first), never later in a match.</summary>
    static class SteamShow
    {
        static DateTime _asked;
        static bool _later;
        // (tells the program behind the entry that nobody pressed Play: it then only shows the status, and opens nothing)
        static string Hint => Path.Combine(FriendsPlace.Folder, "steam.asked");

        /// <param name="open">whether the launcher is still open: asked before a second try, which a running game is reason enough for too</param>
        public static async void Begin(IFriendsShell shell, Func<bool> open)
        {
            try
            {
                string file = Path.Combine(FriendsPlace.Folder, "steam.txt");
                if (!File.Exists(file)) return;
                var wait = _asked.AddSeconds(20) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero)
                {   // (closed and opened again at once: the program behind the entry may just be ending)
                    if (_later) return;
                    _later = true;
                    await System.Threading.Tasks.Task.Delay(wait + TimeSpan.FromSeconds(1));
                    _later = false;
                    if (!open() && !GameStart.Running()) return;
                }
                string user = unchecked((uint)Number(@"Software\Valve\Steam\ActiveProcess", "ActiveUser")).ToString();   // (as it is now: the wait may have seen another sign in)
                var line = File.ReadAllLines(file).Select(l => l.Trim().Split(' ')).FirstOrDefault(l => l.Length == 2 || l.Length == 3 && l[2] == user);   // (without an account: written by hand)
                if (line == null || !ulong.TryParse(line[0], out ulong id)) return;
                // (running already; or no Steam, nobody signed in, or another Steam game: left as it is)
                if (Runs(line[1]) || !Runs("steam") || user == "0" || Number(@"Software\Valve\Steam", "RunningAppID") != 0) return;
                if (!SteamEntry.Starts(id, line[1], user)) return;   // (the player can have made another program's entry of it)
                _asked = DateTime.UtcNow;
                File.WriteAllText(Hint, "");
                shell.Open("steam://rungameid/" + id);   // (the program behind the entry takes the hint away, and counts none that is older than three minutes)
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Security.SecurityException) { }
        }

        static bool Runs(string name) { var p = Process.GetProcessesByName(name); foreach (var x in p) x.Dispose(); return p.Length > 0; }
        static int Number(string key, string name) { using var k = Registry.CurrentUser.OpenSubKey(key); return k?.GetValue(name) as int? ?? 0; }

        /// <summary>Steam counts every program started below its entry as the game: Friends stays in the notification area, so it
        /// starts itself again outside of it. False: it goes on where it is.</summary>
        public static bool StepOut(string[] args)
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SteamGameId")) || args.Contains("--out") || Environment.ProcessPath is not { } exe
                || !Path.GetFileName(exe).StartsWith("OpenSmash", StringComparison.OrdinalIgnoreCase) || args.Any(a => a.Contains('"'))) return false;
            try
            {
                dynamic windows = Marshal.BindToMoniker(@"winmgmts:root\cimv2:Win32_Process");
                string line = string.Join(" ", args.Append("--out").Prepend(exe).Select(a => "\"" + a.TrimEnd('\\') + "\""));
                return Convert.ToInt32(windows.Create(line, Path.GetDirectoryName(exe), null, 0)) == 0;
            }
            catch (Exception e) when (e is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or UnauthorizedAccessException) { return false; }
        }
    }
}
