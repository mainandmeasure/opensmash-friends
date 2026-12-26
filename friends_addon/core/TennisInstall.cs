// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore;

// The 1.1.0 x64 runtime loads mtf-game.dll beside the executable and every
// DLL in each enabled mod's plugin folder. Pin this build as a unit. Changes
// require another review, including when rebuilding the Friends plugin.
public sealed class TennisInstall : IDisposable
{
    static readonly Dictionary<string,string> Libraries = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mtf-game.dll"] = "1193F53FED0CE7EA8B9D93F40D7AC6F9ECF31E27A2174F64A18EED9FF2D1F14D",
        ["libc++.dll"] = "A0F7544C848FD671657423163220DE50C2CD3ADE55344A30846679759A795D0E",
        ["libcharset-1.dll"] = "CD078E8FF8690FCC89E7666111BF81AFCBD1D065724F8197B56CF1B338683C63",
        ["libiconv-2.dll"] = "9824E9F78E76AD513E5BA0D697C60DE2FB24A21C20922BC2F918C86998A08CAB",
        ["libopus-0.dll"] = "E747EDAD6BF02CF5CDCCE417B95BE3B7BA108F93DF1B024778BE5D73FA6DAE39",
        ["libunwind.dll"] = "609C7EEC28FB7E53C49B6D9AFFD5C0332C2997824A1EB8BA064DBAF2013140C4",
        ["libvpx-1.dll"] = "759BB95B0CD6C75BFCE910F003B26A2D95ED3C94EF1A20DCFD4C89A0569F2016",
        ["libwinpthread-1.dll"] = "81D1BD9BFFA48B5647D2BC47FEBECFDC18A4788DA78C2047E3B581865CB87172",
        ["libzstd.dll"] = "48368AB0CA622D0EC12F41CE85D91F22866BF5DA92C77A69A06483564C93816C",
        ["nvngx_dlss.dll"] = "D00B5B0AB29C3CA101B70C3A5ECB3A01B7EF33766A3383A28A18623083E6123E",
        ["SDL3.dll"] = "FCF8A99A019C8D2ED947219E7E768AAE1F9CEF7219AD93C0AB0007B63DB1A6F1",
        ["vulkan-1.dll"] = "31862137C4179DCDBBA782760F3E401F9FB526477947079D7F63987864F9B0EB"
    };
    const string Plugin = "371ECBE480027D417838014CC641EFD479F120EBED1CA8BC10AC63781E2EFA47";
    const string Updater = "81A961F92136EFDF71259749EBAF79800B97F808B176F9FE32FFAE92B2D48F0C";
    const string PortUpdater = "C36E236ADC69F8F5DCC77F9E41580D6F5161A449BC3A5BFF3118146BCF6A8A0B";
    readonly List<FileStream> files = new();
    readonly string executable, mod;
    TennisInstall(string exe, string folder) { executable = exe; mod = folder; }
    public void Dispose()
    {
        foreach (var file in files) file.Dispose();
        files.Clear();
    }

    static bool Plain(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
    static bool Local(string path)
    {
        // game_host_load uses GetModuleFileNameA and a MAX_PATH buffer.
        if (path.Length >= 260 || path.Any(c => c > 127) || Path.GetFullPath(path) != path ||
            new DriveInfo(path[..3]).DriveType != DriveType.Fixed) return false;
        for (var dir = Directory.GetParent(path); dir != null; dir = dir.Parent)
            if (!Plain(dir.FullName)) return false;
        return Plain(path);
    }

    FileStream Read(string path)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        files.Add(file);
        return file;
    }
    bool Matches(string path, string hash)
    {
        if (!Plain(path)) return false;
        var file = Read(path);
        // Bound the work even if a previously observed file has been replaced.
        return file.Length <= 108727808 && Convert.ToHexString(SHA256.HashData(file)) == hash;
    }

    // cfg.c accepts aliases, quoted values and CR-only line breaks. Reject
    // duplicate or redirected selections. Other game settings remain editable.
    static bool OnlyTennis(FileStream ini)
    {
        if (ini.Length > 65536) return false;
        using var reader = new StreamReader(ini, new UTF8Encoding(false, true), false, 1024, true);
        bool enabled = false;
        int keys = 0;
        while (reader.ReadLine() is { } line)
        {
            if (line.Contains('\0')) return false;
            line = line.Trim();
            if (line.Length == 0 || line[0] is '#' or ';' or '[') continue;
            int eq = line.IndexOf('=');
            if (eq < 1 || ++keys > 256) return false;
            string key = line[..eq].Trim().ToUpperInvariant();
            if (key.StartsWith("MTF_", StringComparison.Ordinal)) key = key[4..];
            if (key is "MODS_DIR" or "NO_MODS") return false;
            if (key != "MODS") continue;
            if (enabled || line[(eq + 1)..].Trim() is not ("mtfmp" or "\"mtfmp\"")) return false;
            enabled = true;
        }
        return enabled;
    }

    public static TennisInstall Open(string exe)
    {
        if (!Tennis.Executable(exe)) return null;
        string root = Path.GetDirectoryName(exe);
        return Inspect(exe, Path.Combine(root, "mtf-game.dll"), Path.Combine(root, "mtf.ini"), Path.Combine(root, "mods", "mtfmp"));
    }

    // Separate paths let host tests pair the read-only runtime with the staged
    // plugin and substitute one invalid component without copying the game.
    static TennisInstall Inspect(string exe, string game, string ini, string mod)
    {
        var install = new TennisInstall(exe, mod);
        bool ok = false;
        try
        {
            if (!Local(exe) || Tennis.VerifiedImage(exe) is not { } image) return null;
            install.files.Add(image);
            string root = Path.GetDirectoryName(exe), plugins = Path.Combine(mod, "plugin");
            if (!install.Matches(game, Libraries["mtf-game.dll"]) || !Plain(ini) || !OnlyTennis(install.Read(ini)) ||
                !Local(Path.Combine(plugins, "mtfmp.dll")) ||
                !install.Matches(Path.Combine(plugins, "mtfmp.dll"), Plugin) ||
                !install.Matches(Path.Combine(mod, "mtfmp-updater.exe"), Updater) ||
                !install.Matches(Path.Combine(root, "mtf-updater.exe"), PortUpdater)) return null;
            foreach (var (name, hash) in Libraries)
                if (name != "mtf-game.dll" && !install.Matches(Path.Combine(root, name), hash)) return null;
            if (!install.SafeLayout()) return null;
            ok = true;
            return install;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
        finally { if (!ok) install.Dispose(); }
    }

    // FileShare.Read protects existing files, but does not stop additions to
    // a directory. Check the loader's search locations last, and again at start.
    bool SafeLayout()
    {
        if (files.Count == 0 || !Local(executable) || !Local(Path.Combine(mod, "plugin", "mtfmp.dll"))) return false;
        foreach (string path in Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(executable)))
        {
            string name = Path.GetFileName(path);
            if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !Libraries.ContainsKey(name) ||
                name.Equals("mtf-recomp.exe.local", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("mtf-recomp.exe.manifest", StringComparison.OrdinalIgnoreCase)) return false;
        }
        return !Directory.EnumerateFileSystemEntries(mod).Any(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) &&
            !Directory.EnumerateFileSystemEntries(Path.Combine(mod, "plugin")).Any(p => Path.GetFileName(p) is not ("mtfmp.dll" or "libmtfmp.so"));
    }

    public static bool InUse() => Running("mtf-recomp");
    static bool Running(string processName)
    {
        try
        {
            var games = Process.GetProcessesByName(processName);
            foreach (var game in games) game.Dispose();
            return games.Length != 0;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { return true; }
    }

    // Override inherited config and mod paths in the child only. Never import
    // command lines or environment variables from a library manifest.
    public ProcessStartInfo StartInfo()
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(executable) };
        start.Environment.Remove("MTF_CONFIG");
        start.Environment.Remove("MTF_INSTANCE");
        start.Environment["MTF_MODS_DIR"] = Path.Combine(start.WorkingDirectory, "mods");
        start.Environment["MTF_MODS"] = "mtfmp";
        start.Environment["MTF_NO_MODS"] = "0";
        return start;
    }

    public Process? Start()
    {
        var start = StartInfo();
        try
        {
            if (InUse() || !SafeLayout()) return null;
            var game = Process.Start(start);
            if (game != null)
            {
                var dlls = files.Where(f => f.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).ToArray();
                foreach (var dll in dlls) files.Remove(dll);
                _ = HoldLibraries(game.Id, dlls);
            }
            return game;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException) { return null; }
    }

    // Process.Start returns before game_host_load and plugins_load. Keep the
    // DLLs read-only for this process's lifetime, without locking settings or
    // borrowing the caller's handle (the friend page disposes it immediately).
    static async Task HoldLibraries(int pid, FileStream[] dlls)
    {
        try
        {
            using var child = Process.GetProcessById(pid);
            await child.WaitForExitAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally { foreach (var dll in dlls) dll.Dispose(); }
    }
}
