#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    /// <summary>Looks after Smash's entry in the player's Steam library: at every start of the launcher and once an hour. While Steam is
    /// closed steam.ps1 puts it right without a word; while Steam is open that needs a restart of Steam, which only the player's press does.</summary>
    sealed class SteamFix
    {
        readonly string _addon;
        readonly Action _changed;
        DateTime _last;
        public bool Busy { get; private set; }
        /// <summary>"" not looked at yet or no Steam here, ready, restart (Steam has to close and open once), trouble</summary>
        public string State { get; private set; } = "";
        public string Trouble { get; private set; } = "";
        public Func<string, Task<(int Code, string Said)>> Runs;   // (tests put their own here)

        public SteamFix(string addon, Action changed) { _addon = addon; _changed = changed; Runs = Script; }

        static bool Here()
        {
            if (Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_STEAM") is { Length: > 0 }) return false;   // (tests: never the real Steam)
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            return k?.GetValue("SteamPath") is string at && File.Exists(Path.Combine(at, "steam.exe"));
        }

        /// <summary>true: Steam has to be restarted for it, and that was not known before</summary>
        public async Task<bool> Look(bool now = false)
        {
            if (Busy || !now && DateTime.UtcNow - _last < TimeSpan.FromHours(1) || !File.Exists(Path.Combine(_addon, "steam.ps1")) || File.Exists(Path.Combine(_addon, "restored.txt")) || Runs == Script && (!SteamLibrary.IsAutoSyncEnabled() || !Here())) return false;
            string before = State;
            await Go("-Quiet");
            return State == "restart" && before != "restart";
        }

        /// <summary>FIX STEAM: Steam closes and opens again if it has to. Never while a game runs (steam.ps1 looks, and says 12: it still has to be done)</summary>
        public Task Fix() => Busy ? Task.CompletedTask : Go("");

        async Task Go(string how)
        {
            Busy = true; _last = DateTime.UtcNow; _changed();
            var (code, said) = await Runs(how);
            Busy = false;
            State = code switch { 0 => "ready", 11 or 12 => "restart", _ => "trouble" };
            Trouble = code is 0 or 11 or 12 ? "" : said.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("Steam: ")) is { } why ? char.ToUpperInvariant(why[7]) + why[8..] : "It did not work this time.";
            _changed();
        }

        async Task<(int, string)> Script(string how)
        {
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, WorkingDirectory = _addon };
                foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(_addon, "steam.ps1") }) psi.ArgumentList.Add(a);
                if (how.Length > 0) psi.ArgumentList.Add(how);
                using var p = Process.Start(psi)!;
                string said = await p.StandardOutput.ReadToEndAsync();
                await p.WaitForExitAsync();
                return (p.ExitCode, said);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { return (1, "Steam: " + e.Message); }
        }
    }
}
