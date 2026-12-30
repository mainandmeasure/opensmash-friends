// SPDX-License-Identifier: GPL-3.0-or-later
// Lightweight per-game Steam launch shim for LUMINA Play (compiled on-demand via Windows csc.exe).
// Path 1 behavior: when Steam launches a LUMINA-synced non-Steam game, this shim:
//   1. Wakes LUMINA Play in the system tray (--out) detached via WMI so it stays outside Steam's job tree.
//   2. Launches the target game/emulator promptly inside Steam's tree so Steam tracks activity/playtime/overlay.
//   3. Follows child processes spawned in the same folder if the target is a short-lived launcher, then exits cleanly.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class LuminaLaunch
{
    static string Quote(string s)
    {
        if (string.IsNullOrEmpty(s)) return "\"\"";
        return "\"" + s.Replace("\"", "\\\"") + "\"";
    }

    static bool IsRunningByPath(string exePath)
    {
        string name = Path.GetFileNameWithoutExtension(exePath);
        foreach (var p in Process.GetProcessesByName(name))
        {
            using (p)
            {
                try
                {
                    if (!p.HasExited && string.Equals(p.MainModule.FileName, exePath, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch { }
            }
        }
        return false;
    }

    static void WakeLuminaTrayDetached(string luminaExe)
    {
        if (string.IsNullOrWhiteSpace(luminaExe) || !File.Exists(luminaExe)) return;
        if (IsRunningByPath(luminaExe)) return;
        try
        {
            // Spawn outside Steam's job/process tree via WMI Win32_Process.Create so LUMINA Play
            // stays in the system tray without trapping Steam's "Playing" state after the game exits.
            string dir = Path.GetDirectoryName(luminaExe) ?? "";
            string addonDir = Path.GetDirectoryName(dir) ?? dir;
            string cmd = Quote(luminaExe) + " --addon " + Quote(addonDir) + " --out";
            dynamic wmi = Marshal.BindToMoniker(@"winmgmts:root\cimv2:Win32_Process");
            wmi.Create(cmd, dir, null, 0);
        }
        catch { }
    }

    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(IntPtr process, int what, [Out] IntPtr[] about, int size, out int needed);

    static List<Process> FindSameFolderProcesses(string folder, int parentPid, DateTime started, DateTime ended)
    {
        var list = new List<Process>();
        if (string.IsNullOrWhiteSpace(folder)) return list;
        int selfPid = Process.GetCurrentProcess().Id;
        string norm = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == parentPid || p.Id == selfPid || p.HasExited) { p.Dispose(); continue; }
                string path = p.MainModule.FileName;
                if (!string.IsNullOrEmpty(path) && path.StartsWith(norm, StringComparison.OrdinalIgnoreCase))
                {
                    int selfSize;
                    var info = new IntPtr[6];
                    if (p.StartTime >= started && p.StartTime <= ended &&
                        NtQueryInformationProcess(p.Handle, 0, info, info.Length * IntPtr.Size, out selfSize) == 0 &&
                        info[5].ToInt32() == parentPid)
                        list.Add(p);
                    else p.Dispose();
                    continue;
                }
            }
            catch { }
            p.Dispose();
        }
        return list;
    }

    [STAThread]
    static int Main(string[] args)
    {
        string luminaExe = "";
        string targetExe = "";
        string workDir = "";
        var gameArgs = new List<string>();
        bool passThrough = false;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (passThrough) { gameArgs.Add(a); continue; }
            if (a == "--") { passThrough = true; continue; }
            if (a == "--lumina" && i + 1 < args.Length) { luminaExe = args[++i]; continue; }
            if (a == "--target" && i + 1 < args.Length) { targetExe = args[++i]; continue; }
            if (a == "--dir" && i + 1 < args.Length) { workDir = args[++i]; continue; }
            gameArgs.Add(a);
        }

        if (string.IsNullOrWhiteSpace(targetExe) || !File.Exists(targetExe))
            return 2;

        if (string.IsNullOrWhiteSpace(workDir) || !Directory.Exists(workDir))
            workDir = Path.GetDirectoryName(targetExe) ?? Environment.CurrentDirectory;

        // 1. Start or keep LUMINA Play in the system tray (detached from Steam)
        WakeLuminaTrayDetached(luminaExe);

        // 2. Launch the actual target game/emulator promptly inside Steam's tree
        var psi = new ProcessStartInfo
        {
            FileName = targetExe,
            Arguments = string.Join(" ", gameArgs.Select(a => a.IndexOfAny(new[] { ' ', '\t', '"' }) >= 0 ? Quote(a) : a)),
            WorkingDirectory = workDir,
            UseShellExecute = false
        };

        var sw = Stopwatch.StartNew();
        int exitCode = 0;
        int launchedPid = 0;
        DateTime started, ended;
        using (var proc = Process.Start(psi))
        {
            if (proc == null) return 3;
            launchedPid = proc.Id;
            started = proc.StartTime;
            proc.WaitForExit();
            ended = proc.ExitTime;
            exitCode = proc.ExitCode;
        }

        // 3. If the target was a quick launcher (< 5s), follow any child game process it spawned in the same folder.
        if (sw.ElapsedMilliseconds < 5000)
        {
            Thread.Sleep(750);
            var children = FindSameFolderProcesses(workDir, launchedPid, started, ended);
            if (children.Count > 0)
            {
                try
                {
                    foreach (var c in children)
                    {
                        try { if (!c.HasExited) c.WaitForExit(); } catch { }
                    }
                }
                finally
                {
                    foreach (var c in children) c.Dispose();
                }
            }
        }

        return exitCode;
    }
}
