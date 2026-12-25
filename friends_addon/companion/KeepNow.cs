// SPDX-License-Identifier: GPL-3.0-or-later
// The two sides of core\Keep.cs for OpenSmash: the errand of friends.ps1 before the launcher opens (nothing of OpenSmash runs then,
// so files can be put back), and the running companion, which asks for the list, keeps the version that works, and says how it stands.
#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    sealed class KeepNow
    {
        const string Lock = "Local\\OpenSmashFriendsKeep";
        static T Alone<T>(int wait, T busy, Func<T> what)
        {
            using var one = new Mutex(false, Lock);
            bool mine;
            try { mine = one.WaitOne(wait); } catch (AbandonedMutexException) { mine = true; }
            if (!mine) return busy;
            try { return what(); } finally { one.ReleaseMutex(); }
        }
        static KeepRules Rules(string root) { var r = Keeps.Smash(root); r.Try = () => Keeps.TryStart(root); return r; }

        /// <summary>--keep start: one line for friends.ps1. "go 0.6.4": OpenSmash may install that version now; "own": it finishes what it began by itself;
        /// "hold": it stays as it is; "back ...", "good ..." and "stuck ...": the same, with something to tell. --keep failed "why": this version does not work with Friends</summary>
        public static int Errand(string root, string addon, string what, string why)
        {
            string line;
            try { line = Alone(120000, "hold", () => what == "failed" ? Failed(root, why) : Start(root, addon)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { line = "stuck " + e.Message; }
            Console.Out.WriteLine(line.Replace('\n', ' ').Replace('\r', ' '));
            Console.Out.Flush();
            return 0;
        }
        static string Failed(string root, string why)
        {
            var k = new Keeper(Rules(root));
            return k.To(Rules(root).Is().Version) == null ? "hold" : k.Fail(why) is var word && word == "back" ? "back " + k.M.Said : word;
        }
        static string Start(string root, string addon)
        {
            var rules = Rules(root);
            var k = new Keeper(rules);
            if (k.M.To.Length == 0 && k.M.Back.Length == 0 && rules.Unfinished()) return "own";
            var list = TriedList.Here(addon, FriendsPlace.Folder);
            string word = k.Settle(list), said = k.M.Said;
            if (word.Length > 0 && word != "again") return word is "back" or "good" ? word + " " + said : word;
            string to = word == "again" ? k.M.To : k.Ask(list, Ota.Installed(addon).ToString()) == "go" ? Keeps.Plain(k.M.Latest) : "";
            if (to.Length == 0) return "hold";
            k.Begin(to);
            return "go " + to;
        }

        // ---- in the companion

        readonly string _root, _addon;
        long _next = Environment.TickCount64 + 60000, _done;
        bool _busy;
        string _told = "";
        volatile string[] _view = { "", "", "" };
        /// <summary>under OpenSmash's name on the Updates screen, at the end of that line, and the version GO BACK leads to; "" each</summary>
        public string Why => _view[0];
        public string Says => _view[1];
        public string Back => _view[2];

        public KeepNow(string root, string addon) { _root = root; _addon = addon; }

        /// <summary>every few seconds while nothing is played: once an hour what is new, and right after OpenSmash's update what came of it. What to tell: "" nothing, "ready 0.6.4", "held 0.6.4", "again" the launcher has to open again</summary>
        public async Task<string> Tend(bool launcherBusy)
        {
            if (_busy || _addon.Length == 0) return "";
            _busy = true;
            try
            {
                var rules = Rules(_root);
                var now = new Keeper(rules).M;
                if (now.To.Length > 0)
                {   // (its own updater ends with the maker's launcher, without Friends' home: that opens again once it is quiet)
                    if (launcherBusy || rules.Is().Version != now.To || rules.Unfinished()) { _done = 0; return ""; }
                    if (_done == 0) { _done = Environment.TickCount64; return ""; }
                    if (Environment.TickCount64 - _done < 15000) return "";
                    _done = long.MaxValue / 2;   // (once)
                    return "again";
                }
                if (Environment.TickCount64 < _next) return "";
                _next = Environment.TickCount64 + 3600000;
                await TriedList.Load(_addon, FriendsPlace.Folder, CancellationToken.None);
                string tag = await Updates.ForSmash(_root);
                return await Task.Run(() => Alone(0, "", () => Look(tag, launcherBusy)));
            }
            finally { _busy = false; }
        }

        string Look(string tag, bool busy)
        {
            var k = new Keeper(Rules(_root));
            var list = TriedList.Here(_addon, FriendsPlace.Folder);
            string mine = Ota.Installed(_addon).ToString();
            if (tag.Length > 0 && Keeps.Plain(tag) != Keeps.Plain(k.M.Latest) && Keeps.Newer(tag, "0.0")) { k.M.Latest = tag; k.Write(); }
            if (!busy && k.Ask(list, mine) == "wait" && k.Save() is { Length: > 0 } no) { k.M.Said = "The version you have could not be kept: " + no; k.Write(); }
            k.Tidy(list, mine, DateTime.UtcNow);
            Show(k, list, mine);
            string to = Keeps.Plain(k.M.Latest), word = k.Ask(list, mine) switch { "go" => "ready " + to, "hold" => "held " + to, _ => "" };
            if (word.Length == 0 || word == _told || word == k.M.Told) return "";
            _told = word;
            k.M.Told = word; k.Write();
            return word;
        }
        void Show(Keeper k, TriedList? list, string mine)
        {
            var (why, says) = k.Words(list, mine);
            _view = new[] { why, says, k.To(Keeps.Smash(_root).Is().Version)?.Version ?? "" };
        }
        /// <summary>only what the files here say: at the start, and when somebody looks at the screen</summary>
        public void Read() { try { var k = new Keeper(Rules(_root)); Show(k, TriedList.Here(_addon, FriendsPlace.Folder), Ota.Installed(_addon).ToString()); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

        public bool GoBack() => Alone(0, false, () => new Keeper(Rules(_root)).GoBack());

        delegate bool Each(nint window, nint more);
        [DllImport("user32.dll")] static extern bool EnumWindows(Each each, nint more);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint process);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
        [DllImport("user32.dll", EntryPoint = "PostMessageW")] static extern bool PostMessage(nint window, uint message, nint a, nint b);
        static void CloseWindows(uint process) => EnumWindows((w, _) => { if (GetWindowThreadProcessId(w, out uint of) != 0 && of == process && IsWindowVisible(w)) PostMessage(w, 0x10, 0, 0); return true; }, 0);

        /// <summary>closes the launcher as its own X does and opens it again through friends.ps1, which looks after the rest. false: it did not close</summary>
        public async Task<bool> Reopen()
        {
            foreach (var p in Process.GetProcessesByName("OpenSmash"))
                using (p)
                    try
                    {
                        if (p.MainModule?.FileName is not { } file || !file.StartsWith(_root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                        for (int i = 0; i < 120 && !p.HasExited; i++)
                        {   // (each of its windows, now and then again: a question of its own that is open swallows the first)
                            if (i % 30 == 0)
                            {
                                while (OurGames.Any() && !p.HasExited) await Task.Delay(1000);
                                if (!p.HasExited) CloseWindows((uint)p.Id);
                            }
                            await Task.Delay(100);
                        }
                        if (!p.HasExited) return false;
                    }
                    catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _root };
            foreach (string a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", Path.Combine(_addon, "friends.ps1") }) psi.ArgumentList.Add(a);
            psi.Environment["OSF_REOPEN"] = "1";
            foreach (string v in new[] { "SSBU_MODS", "OSF_ROUTE" }) psi.Environment.Remove(v);
            while (OurGames.Any()) await Task.Delay(1000);
            try { Process.Start(psi)?.Dispose(); return true; } catch (Win32Exception) { return false; }
        }
    }
}
