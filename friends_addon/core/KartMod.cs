// SPDX-License-Identifier: GPL-3.0-or-later
// The friends mod of Mario Kart World: which version is here, which one is out, and the way back to the one before.
// The mod installs its versions by itself, each checked against the signature of its release; this file installs nothing.
#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    /// <summary>Here, Out, Back: versions as the player reads them, "" for none. Left: the player went back from Out, so it does not come again by itself</summary>
    public sealed record KartMod(string Exe, string Here, string Out, string Back, bool Newer, bool Left)
    {
        public const string Repo = "mainandmeasure/mkw-friends";
        static readonly TimeSpan Fresh = TimeSpan.FromHours(1), Again = TimeSpan.FromMinutes(10);
        static (string Tag, DateTime When) _said;
        static string Folder(string exe) => Path.Combine(Path.GetDirectoryName(exe)!, "mods", "mkwmp");
        static string Kept(string exe, string file) => Path.Combine(Path.GetDirectoryName(exe)!, ".mkwmp-update", "backup", file);

        /// <summary>"2.0.21+friends.4", or its tag "friends-v2.0.21.4": 2.0.21.4. Another maker's build is none of ours</summary>
        static Version? Of(string s) => Regex.Match(s, @"\A(?:friends-v(\d+\.\d+\.\d+)\.|(\d+\.\d+\.\d+)\+friends\.)(\d{1,6})\z") is { Success: true } m
            && Version.TryParse(m.Groups[1].Value + m.Groups[2].Value + "." + m.Groups[3].Value, out var v) ? v : null;
        static string Read(string file)
        {
            try { return new FileInfo(file) is { Exists: true, Length: < 4 << 20 } ? File.ReadAllText(file) : ""; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
        }
        static string Line(string text, string key) => Regex.Match(text, "^" + key + @" (\S{1,60})\r?$", RegexOptions.Multiline).Groups[1].Value;

        /// <summary>null: no Mario Kart with the friends mod is here</summary>
        public static async Task<KartMod?> Look(IEnumerable<GameEntry> games)
        {
            foreach (var g in games.Where(g => Path.GetFileName(g.File).Equals("mkw.exe", StringComparison.OrdinalIgnoreCase)))
            {
                if (Of(Regex.Match(Read(Path.Combine(Folder(g.File), "mod.json")), "\"version\"\\s*:\\s*\"([^\"]{1,60})\"").Groups[1].Value) is not { } here) continue;
                if (DateTime.UtcNow - _said.When > (_said.Tag is { Length: > 0 } ? Fresh : Again)) _said = (await Updates.Ask(Repo).ConfigureAwait(false), DateTime.UtcNow);
                var there = Of(_said.Tag);
                string kept = Read(Kept(g.File, "manifest.txt"));
                var before = Of(Line(kept, "from"));
                bool back = before != null && Of(Line(kept, "to")) == here && Regex.IsMatch(kept, @"^done\r?$", RegexOptions.Multiline) && File.Exists(Path.Combine(Folder(g.File), "mkwmp-updater.exe"));
                return new(g.File, here.ToString(), there?.ToString() ?? "", back ? before!.ToString() : "", there > here, there != null && Of(Line(Read(Kept(g.File, "manifest.txt.undone")), "to")) == there);
            }
            return null;
        }
        public static void Forget() => _said = default;

        public (string Why, string Says) Words() =>
            Out.Length == 0 ? ("You have " + Here + ". No answer from the internet. It looks again soon", "Can't check")
            : Newer && Left ? ("You went back to " + Here + ". The next new version goes in by itself", Out + " is out")
            : Newer ? (Out + " is out. It goes in by itself when you play", "New")
            : ("Version " + Here + ". It updates itself", "Up to date");

        static bool Runs(string exe)
        {
            foreach (var p in Process.GetProcessesByName("mkw"))
                using (p)
                    try { if (string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) return true; }
                    catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return !p.HasExited; }   // (it cannot be told: it may be this one)
            return false;
        }

        /// <summary>the version before this one again, by the mod's own updater. "" when that went well, else what to tell the player</summary>
        public string GoBack()
        {
            if (Back.Length == 0) return "There is no version to go back to";
            if (Runs(Exe)) return "Close Mario Kart first";
            string at = Path.Combine(Path.GetTempPath(), "friends-kart-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(at);
                string tool = Path.Combine(at, "mkwmp-updater.exe");   // (a copy: a program that runs cannot be put back itself)
                File.Copy(Path.Combine(Folder(Exe), "mkwmp-updater.exe"), tool);
                var how = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = at };
                foreach (string a in new[] { "--rollback", "--quiet", "--wait-seconds", "5", "--mod-dir", Folder(Exe) }) how.ArgumentList.Add(a);
                using var run = Process.Start(how);
                if (run == null || !run.WaitForExit(60000)) return "It takes longer than it should. Look again in a minute";
                return run.ExitCode switch { 0 => "", 3 => "Close Mario Kart first", 5 => "The version before could not be put back completely. Get the newest one from its page", _ => "The version before could not be put back. Nothing was changed" };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception) { return "The version before could not be put back. Nothing was changed"; }
            finally { try { Directory.Delete(at, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        }
    }
}
