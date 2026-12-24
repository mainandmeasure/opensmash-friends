// SPDX-License-Identifier: GPL-3.0-or-later
// Which sound a notification has. They are Smash's (and Navi's), read by sounds.py from the player's own games on this PC
// into the friends' folder: none of them comes with Friends. The player's own files go first.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public static class Sounds
    {
        /// <summary>what there are sounds for</summary>
        public const string Invite = "invite", Online = "online", Message = "message", Call = "call", Request = "request", Info = "info", Select = "select", Back = "back";
        const string Made = "2", KartMade = "1", OfKart = "kart-";   // (sounds.py's and kartsounds.py's MADE)
        /// <summary>the same notice in Mario Kart World's own sounds; Smash's when they are not there</summary>
        public static string Kart(string what) => OfKart + what;
        public const string Opened = "opened";
        public static bool IsKart(string what) => what.StartsWith(OfKart, StringComparison.Ordinal);

        /// <summary>the file to play, "" for the one inside Friends: the player's own for this (invite.wav, invite.mp3), the player's
        /// own for everything (notify.wav, notify.mp3), then the games'</summary>
        public static string Find(string folder, string what)
        {
            if (IsKart(what))
            {
                string plain = what[OfKart.Length..], race = Path.Combine(folder, "kart", "sounds", plain + ".wav");
                foreach (var kind in new[] { ".wav", ".mp3" })
                    if (Path.Combine(folder, what + kind) is var mine && File.Exists(mine)) return mine;
                return File.Exists(race) ? race : Find(folder, plain == Opened ? Online : plain);
            }
            foreach (var name in what is Select or Back ? new[] { what } : new[] { what, "notify" })
                foreach (var kind in new[] { ".wav", ".mp3" })
                    if (Path.Combine(folder, name + kind) is var own && File.Exists(own)) return own;
            foreach (var name in what == Message ? new[] { "navi", what } : new[] { what })
                if (Path.Combine(folder, "sounds", name + ".wav") is var game && File.Exists(game)) return game;
            return "";
        }

        /// <summary>where Ocarina of Time's voices are on this PC ("" when it is not there): in the folder HeyListen's builder put the game into</summary>
        public static string Zelda(string? settings = null)
        {
            settings ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HeyListenBuilder", "builder-settings.json");
            try
            {
                if (!File.Exists(settings)) return "";
                using var j = JsonDocument.Parse(File.ReadAllText(settings));
                if (j.RootElement.ValueKind != JsonValueKind.Object || !j.RootElement.TryGetProperty("Out", out var o) || o.ValueKind != JsonValueKind.String) return "";
                string voices = Path.Combine(o.GetString()!, "romfs", "Sound", "Resource", "Stream");
                return new[] { "00", "01" }.All(n => File.Exists(Path.Combine(voices, "NV_USen_Custom_Navi_Attention" + n + ".bwav"))) ? voices : "";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return ""; }
        }

        /// <summary>the folder of Mario Kart World's files: mkw.ini beside the game names it ("" when it does not)</summary>
        public static string KartFiles(string exe)
        {
            try
            {
                string folder = Path.GetDirectoryName(exe) ?? "", ini = Path.Combine(folder, "mkw.ini");
                if (exe.Length == 0 || !File.Exists(ini) || new FileInfo(ini).Length > 1 << 20) return "";
                foreach (var line in File.ReadLines(ini))
                    if (line.IndexOf('=') is > 0 and var eq && line[..eq].Trim() == "romfs")
                    {
                        string romfs = Path.Combine(folder, line[(eq + 1)..].Trim().Trim('"'));
                        return Directory.Exists(Path.Combine(romfs, "Sound", "Resource")) ? romfs : "";
                    }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            return "";
        }

        /// <summary>Mario Kart World's sounds for its notices, once: under a second, not on the window's thread</summary>
        public static bool MakeKart(string root, string addon, string folder, string exe)
        {
            string to = Path.Combine(folder, "kart", "sounds"), made = Path.Combine(to, "made.txt"), tool = Path.Combine(addon, "kartsounds.py");
            try
            {
                if (File.Exists(made) && File.ReadAllText(made).Trim() == KartMade) return true;
                string python = Mods.Python(root), romfs = KartFiles(exe);
                if (python.Length == 0 || romfs.Length == 0 || !File.Exists(tool)) return false;
                var psi = new ProcessStartInfo(python) { WorkingDirectory = addon, UseShellExecute = false, CreateNoWindow = true };
                foreach (var a in new[] { "-B", tool, romfs, to }) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi)!;
                try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                if (!p.WaitForExit(60000)) { p.Kill(true); return false; }
                return p.ExitCode == 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return false; }
        }

        /// <summary>makes what is missing (stop: asked four times a second whether it must end now); false when that did not work (the sound inside Friends plays then). A few seconds: not on the window's thread.</summary>
        public static bool Make(string root, string addon, string folder, string zelda, Func<bool>? stop = null)
        {
            string to = Path.Combine(folder, "sounds"), made = Path.Combine(to, "made.txt"), tool = Path.Combine(addon, "sounds.py");
            try
            {
                if (File.Exists(Path.Combine(to, "navi.wav"))) zelda = "";
                if (zelda.Length == 0 && File.Exists(made) && File.ReadAllText(made).Trim() == Made) return true;
                string python = Mods.Python(root);
                if (python.Length == 0 || !File.Exists(tool) || !File.Exists(Path.Combine(root, "dump", "modules", "romfs.cfg"))) return false;   // (the game is not set up yet)
                var psi = new ProcessStartInfo(python) { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var a in new[] { "-B", tool, root, to, zelda }) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi)!;
                try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                var output = p.StandardOutput.ReadToEndAsync();
                var errors = p.StandardError.ReadToEndAsync();
                for (int i = 0; !p.WaitForExit(250); i++) if (i > 360 || stop?.Invoke() == true) { p.Kill(true); p.WaitForExit(5000); return false; }   // (each file is whole or not there: sounds.py)
                Task.WaitAll(output, errors);
                return p.ExitCode == 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return false; }
        }
    }

    /// <summary>Who has just come online: only someone who was seen offline for some minutes. So nobody is announced when Friends
    /// starts, nor after a short break of the line.</summary>
    public sealed class Arrivals
    {
        public static TimeSpan Away = TimeSpan.FromMinutes(3);   // (shorter in tests)
        readonly Dictionary<string, DateTime> _off = new();   // by address: since when they are offline

        public bool Came(string code, bool up, DateTime now)
        {
            if (!up) { _off.TryAdd(code, now); return false; }
            return _off.Remove(code, out var since) && now - since >= Away;
        }
        public void Clear() => _off.Clear();
    }
}
