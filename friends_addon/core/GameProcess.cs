// SPDX-License-Identifier: GPL-3.0-or-later
// Which running ssbu.exe is the one started here: the child of this start's own cmd.exe, known from then on by its process
// id, its start time and its file. A process with the name alone is somebody else's game.
#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace OpenSmash.FriendsCore
{
    /// <summary>one process of the game, told apart from every other also when Windows gives its id to a new one</summary>
    public sealed record GameId(int Pid, DateTime Started, string File)
    {
        public static readonly string ProcessName = Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_GAME") is { Length: > 0 } test ? test : "ssbu";   // (a test game under another name is not seen by the Friends in use)

        /// <summary>null: it ended, or Windows does not say; also in its first moments, when its file is not known yet</summary>
        public static GameId? Of(Process p)
        {
            try { return p.HasExited || p.MainModule?.FileName is not { Length: > 0 } file ? null : new GameId(p.Id, p.StartTime.ToUniversalTime(), file); }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException) { return null; }
        }

        /// <summary>the game of this OpenSmash folder</summary>
        public bool In(string root) => File.Length > 0 && FriendsPlace.SameRoot(Path.GetDirectoryName(File) ?? "", Path.Combine(root, "build"))
            && Path.GetFileName(File).Equals(ProcessName + ".exe", StringComparison.OrdinalIgnoreCase);

        /// <summary>this very process, looked up again; null when it is gone. The caller disposes it.</summary>
        public Process? Find()
        {
            Process p;
            try { p = Process.GetProcessById(Pid); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; }
            if (Of(p) == this) return p;
            p.Dispose();
            return null;
        }

        /// <summary>every game that runs, the newest first. The caller disposes them.</summary>
        public static List<Process> Running()
        {
            static DateTime At(Process p) { try { return p.StartTime; } catch (Exception e) when (e is InvalidOperationException or Win32Exception) { return default; } }
            return Process.GetProcessesByName(ProcessName).OrderByDescending(At).ToList();
        }

        /// <summary>the process that started this one, 0 when Windows does not say. (Its id may be another's by now.)</summary>
        public static int ParentOf(Process p)
        {
            if (!OperatingSystem.IsWindows()) return 0;
            try
            {
                var about = new IntPtr[6];
                return NtQueryInformationProcess(p.Handle, 0, about, about.Length * IntPtr.Size, out _) == 0 ? (int)about[5] : 0;
            }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception) { return 0; }
        }

        /// <summary>a process's own windows on the screen, those with a title. (Process.MainWindowHandle is the first visible one,
        /// which can be an overlay or input window that Windows put into the process.)</summary>
        public static List<IntPtr> Windows(int process)
        {
            var found = new List<IntPtr>();
            if (OperatingSystem.IsWindows())
                EnumWindows((window, _) =>
                {
                    GetWindowThreadProcessId(window, out int pid);
                    if (pid == process && IsWindowVisible(window) && GetWindow(window, 4) == IntPtr.Zero && GetWindowTextLengthW(window) > 0) found.Add(window);   // (4: its owner)
                    return true;
                }, IntPtr.Zero);
            return found;
        }

        /// <summary>asks this game's windows to close, as their X does</summary>
        public void AskToClose() { foreach (var window in Windows(Pid)) PostMessageW(window, 0x10, IntPtr.Zero, IntPtr.Zero); }   // (WM_CLOSE)

        delegate bool EachWindow(IntPtr window, IntPtr more);
        [DllImport("user32.dll")] static extern bool EnumWindows(EachWindow each, IntPtr more);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr window, out int process);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, int which);
        [DllImport("user32.dll")] static extern int GetWindowTextLengthW(IntPtr window);
        [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr window, int message, IntPtr w, IntPtr l);
        [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr process, int what, [Out] IntPtr[] about, int size, out int needed);
    }
}
