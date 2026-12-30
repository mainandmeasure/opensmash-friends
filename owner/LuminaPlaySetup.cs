// SPDX-License-Identifier: GPL-3.0-or-later
// Lumina Play Guided Setup Wizard (LuminaPlaySetup.exe)
// Built with Windows' built-in .NET Framework 4.x compiler so it launches immediately on ANY Windows 10/11 PC
// with zero prerequisites, scans the PC hardware, auto-downloads/installs missing Microsoft runtimes
// (.NET 8 Desktop Runtime/SDK, Edge WebView2 Runtime, Visual C++ 2015-2022 x64), configures per-PC performance,
// installs Lumina Play + bundled cover art, sets up shortcuts & firewall, and syncs installed games to Steam!
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class LuminaPlaySetupProgram
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    [STAThread]
    private static int Main(string[] args)
    {
        try { SetProcessDPIAware(); } catch { }
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)3072;
        if (args.Any(a => string.Equals(a, "--check-scan", StringComparison.OrdinalIgnoreCase)))
        {
            var report = PcScanner.Scan(discoverInstall: false);
            Console.WriteLine("SCAN_OK|" + report.Tier + "|" + report.CpuName + "|" + report.RamGb.ToString("0.0") + "GB|" + report.GpuName + "|DotNet8=" + report.HasDotNet8 + "|WebView2=" + report.HasWebView2 + "|VcRedist=" + report.HasVcRedistX64 + "|Steam=" + report.HasSteam);
            return 0;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var wizard = new SetupWizardForm())
        {
            Application.Run(wizard);
            return wizard.InstallSucceeded ? 0 : 1;
        }
    }
}

internal sealed class PcScanReport
{
    public string OsVersion = "";
    public string Architecture = Environment.Is64BitOperatingSystem ? "X64" : "X86";
    public string CpuName = "";
    public int Cores = Environment.ProcessorCount;
    public double RamGb = 8.0;
    public string GpuName = "Standard Display Adapter";
    public double GpuVramGb = 0;
    public bool DedicatedGpu;
    public int ScreenW = 1920, ScreenH = 1080;
    public double FreeSpaceGb = 0;
    public bool HasDotNet8;
    public bool HasWebView2;
    public bool HasVcRedistX64;
    public bool HasSteam;
    public string SteamPath = "";
    public string DetectedOpenSmash = "";
    public string Tier = "Balanced";
    public int MaxCoverCache = 128;
    public int CoverConcurrency = 2;
    public int PreferredFrameMs = 16;
    public bool EnableHoverTrailers = true;
    public bool EnableRichAnimations = true;
}

internal static class PcScanner
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    public static PcScanReport Scan(bool discoverInstall = true)
    {
        var r = new PcScanReport();
        r.OsVersion = Environment.OSVersion.VersionString;
        r.Cores = Math.Max(1, Environment.ProcessorCount);
        r.RamGb = GetRamGb();
        r.CpuName = GetCpuName();
        GetGpu(out r.GpuName, out r.GpuVramGb, out r.DedicatedGpu);
        try { var b = Screen.PrimaryScreen.Bounds; r.ScreenW = b.Width; r.ScreenH = b.Height; } catch { }
        try
        {
            string sysRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)) ?? "C:\\";
            r.FreeSpaceGb = Math.Round(new DriveInfo(sysRoot).AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1);
        }
        catch { }

        r.HasDotNet8 = CheckDotNet8();
        r.HasWebView2 = CheckWebView2();
        r.HasVcRedistX64 = CheckVcRedistX64();
        r.SteamPath = GetSteamPath();
        r.HasSteam = !string.IsNullOrEmpty(r.SteamPath) && File.Exists(Path.Combine(r.SteamPath, "steam.exe"));
        if (discoverInstall) r.DetectedOpenSmash = FindExistingOpenSmash();

        bool basic = r.GpuName.IndexOf("Basic", StringComparison.OrdinalIgnoreCase) >= 0;
        if (basic || r.RamGb < 6.0 || r.Cores <= 2)
        {
            r.Tier = "Compatibility";
            r.MaxCoverCache = 56;
            r.CoverConcurrency = 1;
            r.PreferredFrameMs = 24;
            r.EnableHoverTrailers = r.RamGb >= 5.0;
            r.EnableRichAnimations = false;
        }
        else if (r.DedicatedGpu && r.RamGb >= 15.0 && r.Cores >= 8)
        {
            r.Tier = "Ultra";
            r.MaxCoverCache = 168;
            r.CoverConcurrency = 3;
            r.PreferredFrameMs = 16;
            r.EnableHoverTrailers = true;
            r.EnableRichAnimations = true;
        }
        else if (r.DedicatedGpu || (r.RamGb >= 15.0 && r.Cores >= 6))
        {
            r.Tier = "High";
            r.MaxCoverCache = 128;
            r.CoverConcurrency = 2;
            r.PreferredFrameMs = 16;
            r.EnableHoverTrailers = true;
            r.EnableRichAnimations = true;
        }
        else
        {
            r.Tier = "Balanced";
            r.MaxCoverCache = 96;
            r.CoverConcurrency = 2;
            r.PreferredFrameMs = 18;
            r.EnableHoverTrailers = true;
            r.EnableRichAnimations = true;
        }
        return r;
    }

    static double GetRamGb()
    {
        try
        {
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
            if (GlobalMemoryStatusEx(ref m) && m.ullTotalPhys > 0)
                return Math.Round(m.ullTotalPhys / (1024.0 * 1024.0 * 1024.0), 1);
        }
        catch { }
        return 8.0;
    }

    static string GetCpuName()
    {
        try
        {
            string s = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "") as string;
            if (!string.IsNullOrWhiteSpace(s)) return string.Join(" ", s.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
        }
        catch { }
        return Environment.ProcessorCount + "-Core Processor";
    }

    static void GetGpu(out string name, out double vramGb, out bool dedicated)
    {
        name = "Standard Display Adapter"; vramGb = 0; dedicated = false;
        int bestScore = -999;
        try
        {
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var root = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
            {
                if (root == null) return;
                foreach (string sub in root.GetSubKeyNames())
                {
                    if (sub.Length != 4 || !sub.All(char.IsDigit)) continue;
                    using (var card = root.OpenSubKey(sub))
                    {
                        string desc = card != null ? card.GetValue("DriverDesc") as string : null;
                        if (string.IsNullOrWhiteSpace(desc)) continue;
                        double v = 0;
                        object qw = card.GetValue("HardwareInformation.qwMemorySize");
                        if (qw is long && (long)qw > 0) v = (long)qw / (1024.0 * 1024.0 * 1024.0);
                        else if (qw is byte[] && ((byte[])qw).Length >= 8) v = BitConverter.ToUInt64((byte[])qw, 0) / (1024.0 * 1024.0 * 1024.0);
                        else { object ms = card.GetValue("HardwareInformation.MemorySize"); if (ms is int && (int)ms > 0) v = (uint)(int)ms / (1024.0 * 1024.0 * 1024.0); }
                        bool ded = (desc.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0 && desc.IndexOf("Virtual", StringComparison.OrdinalIgnoreCase) < 0)
                                || desc.IndexOf("GeForce", StringComparison.OrdinalIgnoreCase) >= 0
                                || desc.IndexOf("Radeon RX", StringComparison.OrdinalIgnoreCase) >= 0
                                || desc.IndexOf("Intel(R) Arc", StringComparison.OrdinalIgnoreCase) >= 0
                                || v >= 3.5;
                        int score = (ded ? 100 : 10) + (int)Math.Min(40, v * 2) - (desc.IndexOf("Basic", StringComparison.OrdinalIgnoreCase) >= 0 ? 50 : 0);
                        if (score > bestScore) { bestScore = score; name = desc.Trim(); vramGb = Math.Round(v, 1); dedicated = ded; }
                    }
                }
            }
        }
        catch { }
    }

    public static bool CheckDotNet8()
    {
        string[] candidates =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "x64", "dotnet.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "dotnet", "dotnet.exe"),
            "dotnet.exe"
        };
        return candidates.Any(IsCompatibleDotNet);
    }

    internal static bool IsCompatibleDotNet(string exe)
    {
        if (exe != "dotnet.exe" && !File.Exists(exe)) return false;
        // SDK and runtime must be usable through the same dotnet host.
        string runtimes = RunCapture(exe, "--list-runtimes");
        if (!System.Text.RegularExpressions.Regex.IsMatch(runtimes, @"^Microsoft\.WindowsDesktop\.App\s+8\.", System.Text.RegularExpressions.RegexOptions.Multiline))
            return false;
        foreach (string line in RunCapture(exe, "--list-sdks").Split('\n'))
        {
            var m = System.Text.RegularExpressions.Regex.Match(line.TrimStart(), @"^(\d+)\.");
            int major;
            if (m.Success && int.TryParse(m.Groups[1].Value, out major) && major >= 8)
                return System.Text.RegularExpressions.Regex.IsMatch(RunCapture(exe, "--info"), @"^[ \t]*Architecture:[ \t]*x64[ \t]*\r?$", System.Text.RegularExpressions.RegexOptions.Multiline);
        }
        return false;
    }

    public static bool CheckWebView2()
    {
        const string guid = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        string[] paths =
        {
            @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\" + guid,
            @"SOFTWARE\Microsoft\EdgeUpdate\Clients\" + guid
        };
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            foreach (string p in paths)
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
                    using (var k = baseKey.OpenSubKey(p))
                    {
                        string pv = k != null ? k.GetValue("pv") as string : null;
                        if (!string.IsNullOrWhiteSpace(pv) && pv != "0.0.0.0") return true;
                    }
                }
                catch { }
        return false;
    }

    public static bool CheckVcRedistX64()
    {
        try
        {
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64"))
                if (k != null) { object val = k.GetValue("Installed"); if (val is int && (int)val == 1) return true; }
        }
        catch { }
        return File.Exists(Path.Combine(Environment.SystemDirectory, "vcruntime140.dll")) &&
               File.Exists(Path.Combine(Environment.SystemDirectory, "msvcp140.dll"));
    }

    static string GetSteamPath()
    {
        try { return (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", "") as string ?? "").Replace('/', '\\'); }
        catch { return ""; }
    }

    static bool IsOpenSmashRoot(string dir)
    {
        return !string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "OpenSmash.exe"))
            && File.Exists(Path.Combine(dir, "tools", "install_opensmash.ps1"));
    }

    static string FindExistingOpenSmash()
    {
        // 1. Check Steam shortcuts.vdf first (instant hit if user already has Smash in Steam)
        try
        {
            string steam = GetSteamPath();
            string ud = string.IsNullOrEmpty(steam) ? "" : Path.Combine(steam, "userdata");
            if (!string.IsNullOrEmpty(ud) && Directory.Exists(ud))
            {
                foreach (string acct in Directory.GetDirectories(ud))
                {
                    string vdf = Path.Combine(acct, "config", "shortcuts.vdf");
                    if (!File.Exists(vdf)) continue;
                    string raw = File.ReadAllText(vdf, Encoding.UTF8);
                    foreach (Match m in Regex.Matches(raw, @"[A-Za-z]:\\[^""\x00-\x1f]{1,220}OpenSmash\.exe", RegexOptions.IgnoreCase))
                    {
                        if (IsOpenSmashRoot(Path.GetDirectoryName(m.Value))) return Path.GetDirectoryName(m.Value);
                    }
                }
            }
        }
        catch { }

        // 2. Scan common user folders and all fixed drives (BFS bounded depth <= 3)
        var searchRoots = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LuminaPlay"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenSmash"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            foreach (string rel in new[] { "Games", Path.Combine("Games", "PC Recompilations"), "PC Recompilations", "Emulators", "Recomp", "OpenSmash", "LuminaPlay", "SteamLibrary" })
                searchRoots.Add(Path.Combine(d.Name, rel));
            try
            {
                foreach (string top in Directory.GetDirectories(d.Name))
                {
                    string tn = Path.GetFileName(top) ?? "";
                    if (Regex.IsMatch(tn, @"opensmash|smash|lumina|recomp|games", RegexOptions.IgnoreCase))
                        searchRoots.Add(top);
                }
            }
            catch { }
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<Tuple<string, int>>();
        foreach (string root in searchRoots)
        {
            if (!string.IsNullOrEmpty(root) && Directory.Exists(root) && seen.Add(root))
                queue.Enqueue(Tuple.Create(root, 0));
        }
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            string dir = cur.Item1;
            int depth = cur.Item2;
            if (IsOpenSmashRoot(dir)) return dir;
            string dl = Path.Combine(dir, "downloads", "OpenSmash");
            if (IsOpenSmashRoot(dl)) return dir;
            if (depth >= 3) continue;
            try
            {
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    string bn = Path.GetFileName(sub) ?? "";
                    if (bn.StartsWith(".") || Regex.IsMatch(bn, @"^(Windows|ProgramData|\$Recycle\.Bin|node_modules|work|backups|AppData|System Volume Information)$", RegexOptions.IgnoreCase))
                        continue;
                    if (seen.Add(sub)) queue.Enqueue(Tuple.Create(sub, depth + 1));
                }
            }
            catch { }
        }
        return "";
    }

    static string RunCapture(string exe, string args)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            using (var p = Process.Start(psi))
            {
                if (p == null) return "";
                var output = p.StandardOutput.ReadToEndAsync();
                var errors = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(5000))
                {
                    try { p.Kill(); } catch { }
                    try { p.WaitForExit(1500); } catch { }
                    return "";
                }
                if (p.ExitCode != 0) return "";
                return Task.WaitAll(new Task[] { output, errors }, 1500) ? output.Result : "";
            }
        }
        catch { return ""; }
    }

    static string Esc(string s) { return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\""); }

    public static void WriteProfileJson(PcScanReport r)
    {
        string folder = SetupWizardForm.DataFolder;
        Directory.CreateDirectory(folder);
        string sig = Environment.MachineName + "|" + r.Cores + "|" + Environment.OSVersion.Version + "|" + r.Architecture;
        var sb = new StringBuilder();
        sb.AppendLine("{");
        sb.AppendLine("  \"MachineSignature\": \"" + Esc(sig) + "\",");
        sb.AppendLine("  \"OsVersion\": \"" + Esc(r.OsVersion) + "\",");
        sb.AppendLine("  \"Architecture\": \"" + Esc(r.Architecture) + "\",");
        sb.AppendLine("  \"CpuName\": \"" + Esc(r.CpuName) + "\",");
        sb.AppendLine("  \"LogicalCores\": " + r.Cores + ",");
        sb.AppendLine("  \"TotalRamGb\": " + r.RamGb.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + ",");
        sb.AppendLine("  \"GpuName\": \"" + Esc(r.GpuName) + "\",");
        sb.AppendLine("  \"GpuVramGb\": " + r.GpuVramGb.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + ",");
        sb.AppendLine("  \"DedicatedGpu\": " + (r.DedicatedGpu ? "true" : "false") + ",");
        sb.AppendLine("  \"HasWebView2\": " + (r.HasWebView2 ? "true" : "false") + ",");
        sb.AppendLine("  \"HasVcRedistX64\": " + (r.HasVcRedistX64 ? "true" : "false") + ",");
        sb.AppendLine("  \"HasSteam\": " + (r.HasSteam ? "true" : "false") + ",");
        sb.AppendLine("  \"PerformanceTier\": \"" + Esc(r.Tier) + "\",");
        sb.AppendLine("  \"MaxCoverCache\": " + r.MaxCoverCache + ",");
        sb.AppendLine("  \"CoverConcurrency\": " + r.CoverConcurrency + ",");
        sb.AppendLine("  \"PreferredFrameMs\": " + r.PreferredFrameMs + ",");
        sb.AppendLine("  \"EnableHoverTrailers\": " + (r.EnableHoverTrailers ? "true" : "false") + ",");
        sb.AppendLine("  \"EnableRichAnimations\": " + (r.EnableRichAnimations ? "true" : "false") + ",");
        sb.AppendLine("  \"ScannedAtUtc\": \"" + DateTime.UtcNow.ToString("O") + "\"");
        sb.AppendLine("}");
        File.WriteAllText(Path.Combine(folder, "pc_profile.json"), sb.ToString(), Encoding.UTF8);
    }
}

internal sealed class SetupWizardForm : Form
{
    internal static string DataFolder
    {
        get
        {
            string dir = Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_DIR");
            return string.IsNullOrEmpty(dir) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenSmashFriends") : dir;
        }
    }

    static bool SteamEnabled()
    {
        try
        {
            string value = File.ReadAllText(Path.Combine(DataFolder, "steam_sync.txt")).Trim();
            return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch { return false; }
    }

    static void SaveSteamChoice(bool enabled)
    {
        Directory.CreateDirectory(DataFolder);
        string file = Path.Combine(DataFolder, "steam_sync.txt");
        string temp = file + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, enabled ? "1" : "0", Encoding.UTF8);
            if (File.Exists(file)) File.Replace(temp, file, null);
            else File.Move(temp, file);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    static readonly Color BgDark = Color.FromArgb(20, 25, 36);
    static readonly Color CardBg = Color.FromArgb(31, 39, 54);
    static readonly Color AccentCyan = Color.FromArgb(0, 206, 240);
    static readonly Color AccentCoral = Color.FromArgb(255, 91, 88);
    static readonly Color GoodGreen = Color.FromArgb(62, 224, 148);
    static readonly Color TextMain = Color.FromArgb(242, 246, 252);
    static readonly Color TextSoft = Color.FromArgb(164, 176, 198);

    int _step = 0;
    int _scanGen = 0;
    PcScanReport _scan;
    readonly List<string> _installNotices = new List<string>();
    string _installError = "";
    readonly Panel _content = new Panel();
    readonly Label _stepTitle = new Label();
    readonly Label _stepSub = new Label();
    readonly Label _stepDots = new Label();
    readonly Button _btnBack = new Button();
    readonly Button _btnNext = new Button();
    readonly Button _btnCancel = new Button();

    // Step 2: Scan list
    ListView _scanList;
    Label _tierBanner;

    // Step 3: Options
    TextBox _installDirBox;
    CheckBox _chkPrereqs, _chkShortcuts, _chkSteam, _chkFirewall;

    // Step 4: Progress
    ProgressBar _progress;
    Label _statusLbl;
    TextBox _logBox;
    bool _installing, _installSucceeded;
    internal bool InstallSucceeded { get { return _installSucceeded; } }
    string _installedLauncherPath = "";

    // Step 5: Finish
    CheckBox _chkLaunchNow;
    Label _finishSummary;

    public SetupWizardForm()
    {
        Text = "Lumina Play Setup";
        Size = new Size(760, 560);
        MinimumSize = new Size(760, 560);
        MaximumSize = new Size(760, 560);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        BackColor = BgDark;
        ForeColor = TextMain;
        Font = new Font("Segoe UI", 10f);
        try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }

        var header = new Panel { Dock = DockStyle.Top, Height = 92, BackColor = Color.FromArgb(25, 31, 45), Padding = new Padding(26, 16, 26, 10) };
        header.Paint += (s, e) =>
        {
            using (var pen = new Pen(Color.FromArgb(55, AccentCyan), 2))
                e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
        };
        var brand = new Label { Text = "Lumina Play", Font = new Font("Segoe UI", 11f, FontStyle.Bold), ForeColor = AccentCoral, AutoSize = true, Location = new Point(26, 12) };
        _stepTitle.Font = new Font("Segoe UI", 18f, FontStyle.Bold);
        _stepTitle.ForeColor = TextMain;
        _stepTitle.AutoSize = true;
        _stepTitle.Location = new Point(24, 34);
        _stepSub.Font = new Font("Segoe UI", 9.5f);
        _stepSub.ForeColor = TextSoft;
        _stepSub.AutoSize = true;
        _stepSub.Location = new Point(26, 66);
        _stepDots.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        _stepDots.ForeColor = AccentCyan;
        _stepDots.AutoSize = true;
        _stepDots.Location = new Point(620, 14);
        header.Controls.AddRange(new Control[] { brand, _stepTitle, _stepSub, _stepDots });

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 68, BackColor = Color.FromArgb(25, 31, 45) };
        footer.Paint += (s, e) =>
        {
            using (var pen = new Pen(Color.FromArgb(45, 255, 255, 255), 1))
                e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };
        StyleBtn(_btnCancel, "Cancel", new Point(26, 16), new Size(108, 36), false);
        StyleBtn(_btnBack, "‹  Back", new Point(488, 16), new Size(108, 36), false);
        StyleBtn(_btnNext, "Next  ›", new Point(608, 16), new Size(124, 36), true);
        _btnCancel.Click += (s, e) => { if (!_installing) Close(); };
        _btnBack.Click += (s, e) => { if (!_installing && _step > 0) ShowStep(_step - 1); };
        _btnNext.Click += (s, e) => OnNext();
        footer.Controls.AddRange(new Control[] { _btnCancel, _btnBack, _btnNext });

        _content.Dock = DockStyle.Fill;
        _content.Padding = new Padding(26, 18, 26, 16);
        Controls.Add(_content);
        Controls.Add(header);
        Controls.Add(footer);

        ShowStep(0);
    }

    static void StyleBtn(Button b, string text, Point loc, Size sz, bool primary)
    {
        b.Text = text; b.Location = loc; b.Size = sz;
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderSize = primary ? 0 : 1;
        b.FlatAppearance.BorderColor = Color.FromArgb(72, 86, 110);
        b.BackColor = primary ? AccentCyan : CardBg;
        b.ForeColor = primary ? Color.FromArgb(14, 20, 30) : TextMain;
        b.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
        b.Cursor = Cursors.Hand;
    }

    void ShowStep(int s)
    {
        _step = s;
        _content.Controls.Clear();
        _stepDots.Text = "Step " + (s + 1) + " of 5";
        _btnBack.Visible = s > 0 && s < 3;
        _btnCancel.Enabled = !_installing;

        if (s == 0)
        {
            _stepTitle.Text = "Welcome to Lumina Play Setup";
            _stepSub.Text = "Fast, guided installation tailored automatically to your PC.";
            _btnNext.Text = "Next  ›"; _btnNext.Enabled = true;

            var card = new Panel { Dock = DockStyle.Fill, BackColor = CardBg, Padding = new Padding(22) };
            var intro = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = TextMain,
                Font = new Font("Segoe UI", 10.5f),
                Text = "This setup wizard will get Lumina Play running smoothly on your PC in just a few clicks:\r\n\r\n"
                     + "  ✓  Scans your CPU, GPU, RAM, display & installed runtimes\r\n"
                     + "  ✓  Automatically downloads any missing Microsoft files (.NET 8, WebView2, VC++)\r\n"
                     + "  ✓  Configures performance settings specifically for your PC build\r\n"
                     + "  ✓  Installs Lumina Play with pre-bundled game artwork & shortcuts\r\n"
                     + "  ✓  Automatically syncs your installed games & artwork to Steam\r\n\r\n"
                     + "Click Next to scan your PC."
            };
            card.Controls.Add(intro);
            _content.Controls.Add(card);
        }
        else if (s == 1)
        {
            _stepTitle.Text = "PC Hardware & Compatibility Scan";
            _stepSub.Text = "Checking your hardware and required Windows components...";
            _btnNext.Text = "Next  ›"; _btnNext.Enabled = false;

            _tierBanner = new Label
            {
                Dock = DockStyle.Top, Height = 38, TextAlign = ContentAlignment.MiddleLeft,
                BackColor = Color.FromArgb(24, 58, 76), ForeColor = AccentCyan,
                Font = new Font("Segoe UI", 10f, FontStyle.Bold), Padding = new Padding(12, 0, 12, 0),
                Text = "Scanning PC hardware and installed runtimes..."
            };
            _scanList = new ListView
            {
                Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable,
                BackColor = CardBg, ForeColor = TextMain, BorderStyle = BorderStyle.None, Font = new Font("Segoe UI", 9.5f)
            };
            _scanList.Columns.Add("Component", 200);
            _scanList.Columns.Add("Detected on This PC", 310);
            _scanList.Columns.Add("Status", 160);
            _content.Controls.Add(_scanList);
            _content.Controls.Add(_tierBanner);

            int scanGen = ++_scanGen;
            Task.Run(() => PcScanner.Scan()).ContinueWith(t =>
            {
                if (IsDisposed) return;
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed || _step != 1 || scanGen != _scanGen) return;
                    if (t.IsFaulted || t.IsCanceled || t.Result == null)
                    {
                        _tierBanner.Text = "PC scan failed. Click Back and Next to retry.";
                        return;
                    }
                    _scan = t.Result;
                    PopulateScanResults(_scan);
                    _btnNext.Enabled = true;
                }));
            });
        }
        else if (s == 2)
        {
            _stepTitle.Text = "Easy Setup Options";
            _stepSub.Text = "Everything is pre-configured for you. Press Install to begin.";
            _btnNext.Text = "Install"; _btnNext.Enabled = true;

            var card = new Panel { Dock = DockStyle.Fill, BackColor = CardBg, Padding = new Padding(20) };
            var lblDir = new Label { Text = "Install Location:", ForeColor = TextSoft, AutoSize = true, Location = new Point(20, 18) };
            string defaultDir = _scan != null && !string.IsNullOrEmpty(_scan.DetectedOpenSmash)
                ? _scan.DetectedOpenSmash
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LuminaPlay");
            _installDirBox = new TextBox { Text = defaultDir, Location = new Point(20, 42), Size = new Size(540, 28), BackColor = BgDark, ForeColor = TextMain, BorderStyle = BorderStyle.FixedSingle };
            var browse = new Button(); StyleBtn(browse, "Browse...", new Point(570, 40), new Size(98, 28), false);
            browse.Click += (sender, args) =>
            {
                using (var dlg = new FolderBrowserDialog { Description = "Choose install folder", SelectedPath = _installDirBox.Text })
                    if (dlg.ShowDialog(this) == DialogResult.OK) _installDirBox.Text = dlg.SelectedPath;
            };

            _chkPrereqs = MakeCheck("Automatically download & install missing Microsoft runtimes (.NET 8, WebView2, VC++ x64)", true, 92);
            _chkShortcuts = MakeCheck("Create Desktop & Start Menu shortcuts for Lumina Play", true, 130);
            _chkSteam = MakeCheck("Automatically add installed games with clean titles & cover art to Steam", SteamEnabled(), 168);
            _chkFirewall = MakeCheck("Allow Friends online play through Windows Firewall (UDP 39420–39421)", true, 206);

            var note = new Label
            {
                Text = "Detected profile: " + (_scan != null ? _scan.Tier : "Balanced") + "  •  Missing components will be installed automatically.",
                ForeColor = AccentCyan, AutoSize = true, Location = new Point(20, 262), Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };
            card.Controls.AddRange(new Control[] { lblDir, _installDirBox, browse, _chkPrereqs, _chkShortcuts, _chkSteam, _chkFirewall, note });
            _content.Controls.Add(card);
        }
        else if (s == 3)
        {
            _stepTitle.Text = "Installing Lumina Play";
            _stepSub.Text = "Please wait while Setup configures your PC and installs files...";
            _btnNext.Text = "Installing..."; _btnNext.Enabled = false;
            _btnCancel.Enabled = false;

            _statusLbl = new Label { Dock = DockStyle.Top, Height = 28, ForeColor = AccentCyan, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Text = "Preparing installation..." };
            _progress = new ProgressBar { Dock = DockStyle.Top, Height = 22, Minimum = 0, Maximum = 100, Value = 5 };
            _logBox = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                BackColor = CardBg, ForeColor = TextSoft, BorderStyle = BorderStyle.None, Font = new Font("Consolas", 9f)
            };
            var spacer = new Panel { Dock = DockStyle.Top, Height = 12 };
            _content.Controls.Add(_logBox);
            _content.Controls.Add(spacer);
            _content.Controls.Add(_progress);
            _content.Controls.Add(_statusLbl);

            RunInstallAsync();
        }
        else if (s == 4)
        {
            _stepTitle.Text = _installSucceeded ? "Lumina Play Is Ready!" : "Setup Needs Attention";
            _stepSub.Text = _installSucceeded ? "Your PC is configured and ready to play." : "Some steps could not finish. Review the details below.";
            _btnNext.Text = "Finish"; _btnNext.Enabled = true;
            _btnCancel.Visible = false;

            var card = new Panel { Dock = DockStyle.Fill, BackColor = CardBg, Padding = new Padding(22) };
            string noticeBlock = _installNotices.Count > 0 ? "\r\n  Notices:\r\n  •  " + string.Join("\r\n  •  ", _installNotices) + "\r\n" : "";
            _finishSummary = new Label
            {
                Location = new Point(22, 22), Size = new Size(640, 220), ForeColor = TextMain, Font = new Font("Segoe UI", 10f),
                Text = _installSucceeded
                    ? "Lumina Play has been installed and tuned for your " + (_scan != null ? _scan.Tier : "PC") + " hardware profile.\r\n\r\n"
                      + "  ✓  Verified launcher binary passed self-check\r\n"
                      + "  ✓  PC Profile saved (pc_profile.json)\r\n"
                      + "  ✓  Bundled cover artwork unpacked for instant loading\r\n"
                      + noticeBlock + "\r\nClick Finish to start playing!"
                    : "Installation could not complete:\r\n\r\n" + (_installError.Length > 0 ? _installError : "Check the log and try again.") + "\r\n\r\nYou can re-run LuminaPlaySetup.exe at any time."
            };
            _chkLaunchNow = MakeCheck("Launch Lumina Play now", _installSucceeded, 250);
            _chkLaunchNow.Visible = _installSucceeded;
            card.Controls.AddRange(new Control[] { _finishSummary, _chkLaunchNow });
            _content.Controls.Add(card);
        }
    }

    CheckBox MakeCheck(string text, bool on, int y)
    {
        return new CheckBox
        {
            Text = text, Checked = on, AutoSize = true, Location = new Point(20, y), ForeColor = TextMain, Font = new Font("Segoe UI", 10f)
        };
    }

    void AddScanRow(string item, string detail, string status, Color col)
    {
        var li = new ListViewItem(item);
        li.SubItems.Add(detail);
        li.SubItems.Add(status);
        li.UseItemStyleForSubItems = false;
        li.SubItems[1].ForeColor = TextSoft;
        li.SubItems[2].ForeColor = col;
        _scanList.Items.Add(li);
    }

    void PopulateScanResults(PcScanReport r)
    {
        _scanList.Items.Clear();
        AddScanRow("Processor & Memory", r.CpuName + " (" + r.Cores + "T) · " + r.RamGb.ToString("0.#") + " GB RAM", "✓ Detected", GoodGreen);
        AddScanRow("Graphics & Display", r.GpuName + " · " + r.ScreenW + "×" + r.ScreenH, "✓ Detected", GoodGreen);
        AddScanRow("Free Disk Space", r.FreeSpaceGb.ToString("0.#") + " GB free", r.FreeSpaceGb >= 2.0 ? "✓ Sufficient" : "⚠ Low space", r.FreeSpaceGb >= 2.0 ? GoodGreen : Color.Orange);
        AddScanRow(".NET 8 Runtime / SDK", r.HasDotNet8 ? "Installed" : "Missing on this PC", r.HasDotNet8 ? "✓ Ready" : "↓ Will auto-install", r.HasDotNet8 ? GoodGreen : AccentCyan);
        AddScanRow("Edge WebView2 Runtime", r.HasWebView2 ? "Installed" : "Missing on this PC", r.HasWebView2 ? "✓ Ready" : "↓ Will auto-install", r.HasWebView2 ? GoodGreen : AccentCyan);
        AddScanRow("VC++ 2015–2022 x64", r.HasVcRedistX64 ? "Installed" : "Missing on this PC", r.HasVcRedistX64 ? "✓ Ready" : "↓ Will auto-install", r.HasVcRedistX64 ? GoodGreen : AccentCyan);
        AddScanRow("Steam Integration", r.HasSteam ? r.SteamPath : "Steam not detected", r.HasSteam ? "✓ Ready to sync" : "Optional", r.HasSteam ? GoodGreen : TextSoft);

        _tierBanner.Text = "Recommended PC Profile: " + r.Tier.ToUpperInvariant() + "  (" + r.MaxCoverCache + " cached covers · " + (r.PreferredFrameMs <= 16 ? "60–120 FPS" : "Compatibility pacing") + ")";
    }

    void OnNext()
    {
        if (_step == 4)
        {
            if (_installSucceeded && _chkLaunchNow != null && _chkLaunchNow.Checked && !string.IsNullOrEmpty(_installedLauncherPath) && File.Exists(_installedLauncherPath))
            {
                try { Process.Start(new ProcessStartInfo(_installedLauncherPath) { WorkingDirectory = Path.GetDirectoryName(_installedLauncherPath), UseShellExecute = true }); } catch { }
            }
            Close();
            return;
        }
        ShowStep(_step + 1);
    }

    void Log(string msg, int? pct = null)
    {
        if (IsDisposed) return;
        BeginInvoke((Action)(() =>
        {
            if (pct.HasValue) _progress.Value = Math.Max(0, Math.Min(100, pct.Value));
            _statusLbl.Text = msg;
            _logBox.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg + "\r\n");
        }));
    }

    void RunInstallAsync()
    {
        _installing = true;
        _installSucceeded = false;
        _installError = "";
        _installNotices.Clear();
        _installedLauncherPath = "";
        string targetDir = _installDirBox.Text.Trim();
        bool doPrereqs = _chkPrereqs.Checked;
        bool doShortcuts = _chkShortcuts.Checked;
        bool doSteam = _chkSteam.Checked;
        bool doFirewall = _chkFirewall.Checked;

        Task.Run(() =>
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "LuminaPlaySetup-" + Guid.NewGuid().ToString("N"));
            try
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(targetDir, @"^[A-Za-z]:\\") || targetDir.IndexOf('"') >= 0)
                    throw new ArgumentException("Choose an absolute local installation folder.");
                targetDir = Path.GetFullPath(targetDir).TrimEnd('\\');
                if (targetDir.Length <= 2) throw new ArgumentException("Choose a folder below the drive root.");
                if (targetDir.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                    (File.Exists(Path.Combine(targetDir, "OpenSmash.exe")) && !File.Exists(Path.Combine(targetDir, "tools", "install_opensmash.ps1"))))
                    throw new ArgumentException("Choose a complete OpenSmash installation or a new folder.");
                Directory.CreateDirectory(tempRoot);
                Directory.CreateDirectory(targetDir);

                if (doPrereqs)
                {
                    if (!_scan.HasVcRedistX64)
                    {
                        Log("Installing Microsoft Visual C++ 2015–2022 x64 Redistributable...", 18);
                        InstallPrerequisite("Microsoft.VCRedist.2015+.x64", "https://aka.ms/vs/17/release/vc_redist.x64.exe", "/install /quiet /norestart", tempRoot, PcScanner.CheckVcRedistX64);
                    }
                    if (!_scan.HasWebView2)
                    {
                        Log("Installing Microsoft Edge WebView2 Runtime...", 28);
                        InstallPrerequisite("Microsoft.EdgeWebView2Runtime", "https://go.microsoft.com/fwlink/p/?LinkId=2124703", "/silent /install", tempRoot, PcScanner.CheckWebView2);
                    }
                    if (!_scan.HasDotNet8)
                    {
                        Log("Installing Microsoft .NET 8 SDK & Desktop Runtime...", 38);
                        InstallPrerequisite("Microsoft.DotNet.SDK.8", "https://aka.ms/dotnet/8.0/dotnet-sdk-win-x64.exe", "/install /quiet /norestart", tempRoot, PcScanner.CheckDotNet8);
                    }
                }

                // Re-scan after prereq installs and update profile
                _scan = PcScanner.Scan(discoverInstall: false);
                if (!_scan.HasDotNet8)
                    throw new InvalidOperationException("Install the x64 .NET 8 SDK from https://dotnet.microsoft.com/download/dotnet/8.0 and run Setup again. Setup could not verify a compatible SDK and Desktop Runtime in the same .NET installation.");

                if (doPrereqs && (!_scan.HasWebView2 || !_scan.HasVcRedistX64))
                    throw new InvalidOperationException("Could not verify installation of" + (!_scan.HasWebView2 ? " WebView2" : "") + (!_scan.HasVcRedistX64 ? " Visual C++ x64" : "") + ". Restart Windows if required and retry setup.");
                if (!_scan.HasWebView2) _installNotices.Add("WebView2 is unavailable. The intro will use its fallback.");
                if (!_scan.HasVcRedistX64) _installNotices.Add("VC++ x64 runtime is missing. Some games may require it.");
                Log("Extracting Lumina Play package...", 62);
                string payloadDir = Path.Combine(tempRoot, "payload");
                ExtractEmbeddedZip("OpenSmash_FriendsAddon.zip", payloadDir);

                string addonSrc = Path.Combine(payloadDir, "friends_addon");
                if (!Directory.Exists(addonSrc))
                    throw new InvalidDataException("Embedded package is missing friends_addon.");

                string targetAddon = Path.Combine(targetDir, "friends_addon");
                string updatePs1 = Path.Combine(addonSrc, "update.ps1");
                if (!File.Exists(updatePs1)) throw new InvalidDataException("Missing update.ps1 in setup package.");
                Log("Building and checking Lumina Play in " + targetAddon + "...", 75);
                int buildExit = RunProcessChecked("powershell.exe",
                    "-NoProfile -ExecutionPolicy Bypass -File \"" + updatePs1 + "\" -To \"" + targetDir + "\" -Quiet -Wizard",
                    addonSrc, hidden: true, timeoutMs: 50 * 60 * 1000);
                if (buildExit == 2)
                    _installNotices.Add("Launcher tab unavailable. The standalone companion passed its self-check.");
                else if (buildExit != 0)
                    throw new InvalidOperationException("Setup failed in " + targetDir + " (exit " + buildExit + "). Close games and OpenSmash before updating.");

                _installedLauncherPath = Path.Combine(targetAddon, "app", "OpenSmash.Friends.exe");
                if (!File.Exists(_installedLauncherPath))
                    throw new FileNotFoundException("Missing verified launcher in " + targetAddon);

                if (doShortcuts)
                {
                    Log("Creating Desktop & Start Menu shortcuts...", 90);
                    CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Lumina Play.lnk"), _installedLauncherPath, "--show");
                    CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Lumina Play.lnk"), _installedLauncherPath, "--show");
                }

                if (doFirewall)
                {
                    Log("Checking router and Windows Firewall...", 93);
                    string status = RunCaptureOutput(_installedLauncherPath, "--network", targetDir, 90000).Trim();
                    Log(status, 94);
                    if (!status.StartsWith("Already configured") && status != "Configured")
                        _installNotices.Add(status);
                }

                PcScanner.WriteProfileJson(_scan);
                ExtractEmbeddedCovers();
                SaveSteamChoice(doSteam);
                _installSucceeded = true;
                if (doSteam && _scan.HasSteam && SteamEnabled())
                {
                    string steamPs1 = Path.Combine(targetAddon, "steam.ps1");
                    if (!File.Exists(steamPs1)) _installNotices.Add("Steam shortcut helper is missing.");
                    else
                    {
                        Log("Configuring Steam library & artwork sync...", 97);
                        try
                        {
                            int stExit = RunProcessChecked("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -File \"" + steamPs1 + "\" -Quiet", targetDir, hidden: true);
                            if (stExit != 0)
                                _installNotices.Add("Steam shortcut sync did not finish (exit " + stExit + ").");
                        }
                        catch (Exception ex) { _installNotices.Add("Steam sync deferred. " + ex.Message); }
                    }
                }

                Log("Installation complete and verified!", 100);
            }
            catch (Exception ex)
            {
                if (ex is TimeoutException) tempRoot = null; // A descendant may still be using the extracted files.
                _installError = ex.Message;
                Log("ERROR: " + ex.Message, 100);
                _installSucceeded = false;
            }
            finally
            {
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
                _installing = false;
                if (!IsDisposed) BeginInvoke((Action)(() => ShowStep(4)));
            }
        });
    }

    void InstallPrerequisite(string wingetId, string fallbackUrl, string silentArgs, string tempDir, Func<bool> isInstalled)
    {
        RunProcess("winget", "install --id " + wingetId + " -e --architecture x64 --silent --accept-package-agreements --accept-source-agreements", tempDir, hidden: true);
        if (isInstalled()) return;
        try
        {
            string file = Path.Combine(tempDir, Path.GetFileName(new Uri(fallbackUrl).AbsolutePath));
            if (!file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) file += ".exe";
            using (var wc = new WebClient()) wc.DownloadFile(fallbackUrl, file);
            // Let Windows apply the installer's elevation manifest when launched by a standard user.
            int exit = RunProcessChecked(file, silentArgs, tempDir, hidden: true, shellExecute: true);
            if (exit != 0) Log("Microsoft installer returned " + exit + " for " + wingetId + ". Setup will verify its installation.");
        }
        catch (TimeoutException) { throw; }
        catch (Exception ex) { Log("Prerequisite notice (" + wingetId + "): " + ex.Message); }
    }

    static void ExtractEmbeddedZip(string resourceName, string destDir)
    {
        Directory.CreateDirectory(destDir);
        string rootPrefix = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName))
        {
            if (s == null) throw new InvalidDataException("Missing embedded package: " + resourceName);
            using (var zip = new ZipArchive(s, ZipArchiveMode.Read))
            {
                foreach (var entry in zip.Entries)
                {
                    string target = Path.GetFullPath(Path.Combine(destDir, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
                    if (!target.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Unsafe archive path.");
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) { Directory.CreateDirectory(target); continue; }
                    string parent = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    using (var input = entry.Open())
                    using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                        input.CopyTo(output);
                }
            }
        }
    }

    static void ExtractEmbeddedCovers()
    {
        using (var images = Assembly.GetExecutingAssembly().GetManifestResourceStream("LuminaCovers.zip"))
        {
            if (images == null) return;
            using (var covers = new ZipArchive(images, ZipArchiveMode.Read))
            {
                string cache = Path.Combine(DataFolder, "covers", "auto");
                Directory.CreateDirectory(cache);
                foreach (var image in covers.Entries)
                {
                    if (image.Length < 64 || image.Length > 4 * 1024 * 1024 || !System.Text.RegularExpressions.Regex.IsMatch(image.FullName, @"\A(?:[a-f0-9]{24}|hero_[a-f0-9]{16})\.(jpg|png)\z")) continue;
                    string dest = Path.Combine(cache, image.FullName);
                    if (File.Exists(dest)) continue;
                    string temp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try { image.ExtractToFile(temp); if (!File.Exists(dest)) File.Move(temp, dest); }
                    catch (IOException) { }
                    finally { if (File.Exists(temp)) try { File.Delete(temp); } catch { } }
                }
            }
        }
    }

    void CreateShortcut(string lnkPath, string targetExe, string args)
    {
        try
        {
            if (File.Exists(lnkPath))
            {
                _installNotices.Add("Kept existing shortcut: " + lnkPath);
                return;
            }
            string ps = "$ws = New-Object -ComObject WScript.Shell; $s = $ws.CreateShortcut('" + lnkPath.Replace("'", "''") + "'); $s.TargetPath = '" + targetExe.Replace("'", "''") + "'; $s.Arguments = '" + args.Replace("'", "''") + "'; $s.WorkingDirectory = '" + Path.GetDirectoryName(targetExe).Replace("'", "''") + "'; $s.IconLocation = '" + targetExe.Replace("'", "''") + ",0'; $s.Save()";
            if (RunProcess("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps.Replace("\"", "\\\"") + "\"", Environment.CurrentDirectory, hidden: true) != 0 || !File.Exists(lnkPath))
                _installNotices.Add("Could not create shortcut: " + lnkPath);
        }
        catch (TimeoutException) { throw; }
        catch (Exception ex) { _installNotices.Add("Shortcut failed: " + ex.Message); }
    }

    static int RunProcess(string exe, string args, string cwd, bool hidden)
    {
        return RunProcessChecked(exe, args, cwd, hidden);
    }

    static int RunProcessChecked(string exe, string args, string cwd, bool hidden, int timeoutMs = 10 * 60 * 1000, bool shellExecute = false)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                WorkingDirectory = cwd,
                UseShellExecute = shellExecute,
                CreateNoWindow = hidden,
                WindowStyle = hidden ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal
            };
            using (var p = Process.Start(psi))
            {
                if (p == null) return -1;
                if (!p.WaitForExit(timeoutMs))
                {
                    try { RunKillTree(p.Id); } catch { }
                    try { p.WaitForExit(5000); } catch { }
                    throw new TimeoutException("Timed out waiting for " + Path.GetFileName(exe) + " to finish.");
                }
                return p.ExitCode;
            }
        }
        catch (TimeoutException) { throw; }
        catch { return -1; }
    }

    static void RunKillTree(int pid)
    {
        try
        {
            var k = Process.Start(new ProcessStartInfo("taskkill.exe", "/T /F /PID " + pid) { UseShellExecute = false, CreateNoWindow = true });
            if (k != null) { k.WaitForExit(5000); k.Dispose(); }
        }
        catch { }
    }

    static string RunCaptureOutput(string exe, string args, string cwd, int timeoutMs = 60000)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                WorkingDirectory = cwd,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using (var p = Process.Start(psi))
            {
                if (p == null) return "";
                var output = p.StandardOutput.ReadToEndAsync();
                var errors = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs))
                {
                    RunKillTree(p.Id);
                    try { p.WaitForExit(3000); } catch { }
                    return "timeout";
                }
                if (p.ExitCode != 0) return "failed";
                return Task.WaitAll(new Task[] { output, errors }, 1500) ? output.Result : "";
            }
        }
        catch { return "failed"; }
    }
}
