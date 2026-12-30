// The program behind the Steam entry "Super Smash Bros Ultimate". It opens OpenSmash with its FRIENDS tab (friends.ps1) and
// runs until the launcher and the game are closed: Steam shows the player as playing that long. When Friends asked for it
// (steam.asked) OpenSmash is open already: then it opens nothing and brings nothing to the front. steam.ps1 builds it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
static class Program
{
    static readonly string Here = AppDomain.CurrentDomain.BaseDirectory;
    static readonly string Addon = Path.GetFullPath(Path.Combine(Here, ".."));
    static string _root;
    static Process _starter;

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h, int n);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int n);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int a, int b, int c, int d);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr r, bool b);
    delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
    static int _hidingBg;

    static void HideSteamStreamingBackdrop()
    {
        if (Interlocked.CompareExchange(ref _hidingBg, 1, 0) != 0) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                EnumWindows((h, l) =>
                {
                    if (IsWindowVisible(h))
                    {
                        var sb = new System.Text.StringBuilder(64);
                        if (GetClassName(h, sb, 64) > 0 && sb.ToString() == "StreamingBackgroundWindow")
                        {
                            SetWindowRgn(h, CreateRectRgn(0, 0, 0, 0), false);
                            SetWindowPos(h, IntPtr.Zero, -32000, -32000, 0, 0, 0x0094);
                            ShowWindow(h, 0);
                        }
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            finally { Interlocked.Exchange(ref _hidingBg, 0); }
        });
    }

    static void Log(string s)
    {
        try
        {
            string f = Path.Combine(Here, "steam.log");
            if (File.Exists(f) && new FileInfo(f).Length > 100000) File.Delete(f);
            File.AppendAllText(f, DateTime.Now.ToString("s") + " " + s + Environment.NewLine);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // the processes of this OpenSmash folder's own programs, no others of the same name
    static List<int> Find(string name, params string[] files)
    {
        var ids = new List<int>();
        foreach (var p in Process.GetProcessesByName(name))
            using (p)
                try { string at = p.MainModule.FileName; foreach (var f in files) if (string.Equals(at, Path.Combine(_root, f), StringComparison.OrdinalIgnoreCase)) { ids.Add(p.Id); break; } }
                catch (Exception e) { if (!(e is InvalidOperationException || e is System.ComponentModel.Win32Exception)) throw; }
        return ids;
    }
    // Whether Friends asked for this start, within the last three minutes: Steam can take its time. Each question counts once.
    // Steam does not say who asked, so in doubt it was Friends: then nothing opens or comes to the front, and PLAY works the next time.
    static bool Asked()
    {
        string data = Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_DIR");
        if (string.IsNullOrEmpty(data)) data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenSmashFriends");
        string f = Path.Combine(data, "steam.asked");
        bool asked = false;   // (what was read counts, also when the file cannot be taken away)
        try
        {
            if (!File.Exists(f)) return false;
            asked = true;
            asked = DateTime.UtcNow - File.GetLastWriteTimeUtc(f) < TimeSpan.FromMinutes(3);
            File.Delete(f);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return asked;
    }

    static List<int> Game() { return Find("ssbu", @"build\ssbu.exe"); }
    static List<int> Launcher() { return Find("OpenSmash", "OpenSmash.exe", @"OpenSmash.Launcher\bin\Release\OpenSmash.exe"); }
    static bool Starting() { return _starter != null && !_starter.HasExited; }

    static void Open()
    {
        string friends = Path.Combine(Addon, "friends.ps1");
        var psi = File.Exists(friends) && !File.Exists(Path.Combine(Addon, "restored.txt"))   // (after Restore.cmd: the official launcher)
            ? new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -File \"" + friends + "\"") { CreateNoWindow = true }
            : new ProcessStartInfo(Path.Combine(_root, "OpenSmash.exe"));
        psi.UseShellExecute = false;
        psi.WorkingDirectory = _root;
        if (_starter != null) _starter.Dispose();
        _starter = Process.Start(psi);
    }

    static void Show(List<int> ids)
    {
        foreach (int id in ids)
            try
            {
                using (var p = Process.GetProcessById(id))
                {
                    var h = p.MainWindowHandle;
                    if (h == IntPtr.Zero) continue;
                    if (IsIconic(h)) ShowWindowAsync(h, 9);
                    SetForegroundWindow(h);
                    return;
                }
            }
            catch (Exception e) { if (!(e is ArgumentException || e is InvalidOperationException)) throw; }
    }

    static int Main()
    {
        _root = Path.GetFullPath(Path.Combine(Addon, ".."));
        if (!File.Exists(Path.Combine(_root, @"tools\install_opensmash.ps1"))) _root = Path.Combine(_root, @"downloads\OpenSmash");
        bool first, asked = Asked();
        using (var again = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\OpenSmashFriendsSteamAgain"))
        using (var one = new Mutex(true, @"Local\OpenSmashFriendsSteam", out first))
        {
            if (!first) { if (!asked) again.Set(); return 0; }
            try
            {
                if (!File.Exists(Path.Combine(_root, "OpenSmash.exe"))) { Log("OpenSmash.exe is not in " + _root); return 2; }
                List<int> game = Game(), launcher = Launcher();
                if (!asked) { if (game.Count + launcher.Count == 0) Open(); else Show(game.Count > 0 ? game : launcher); }
                var clock = Stopwatch.StartNew();
                long alive = 0;
                int patience = asked ? 3000 : 20000;   // (until its window is there; then 10 s after a game, which may be started again at once)
                while (true)
                {
                    game = Game();
                    launcher = Launcher();
                    if (game.Count == 0 && launcher.Count > 0) HideSteamStreamingBackdrop();
                    if (game.Count > 0) patience = 10000; else if (launcher.Count > 0 && patience != 10000) patience = 2000;
                    if (game.Count + launcher.Count > 0 || Starting()) alive = clock.ElapsedMilliseconds;   // (after an update the tab is built first)
                    else if (clock.ElapsedMilliseconds - alive > patience) return 0;
                    if (!again.WaitOne(500)) continue;
                    if (game.Count + launcher.Count > 0) Show(game.Count > 0 ? game : launcher);
                    else if (!Starting()) { Open(); alive = clock.ElapsedMilliseconds; patience = 20000; }
                }
            }
            catch (Exception e) { Log(e.ToString()); return 1; }
        }
    }
}
