// SPDX-License-Identifier: GPL-3.0-or-later
// Automatic PC hardware & prerequisite scanner that configures Lumina Play optimally for any Windows 10/11 PC build
// (from low-RAM integrated-GPU laptops up to 4K RTX desktops).
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace OpenSmash.FriendsCore;

public sealed class PcHardwareProfile
{
    public string MachineSignature { get; set; } = "";
    public string OsVersion { get; set; } = "";
    public string Architecture { get; set; } = "";
    public string CpuName { get; set; } = "";
    public int LogicalCores { get; set; }
    public double TotalRamGb { get; set; }
    public string GpuName { get; set; } = "";
    public double GpuVramGb { get; set; }
    public bool DedicatedGpu { get; set; }
    public bool HasWebView2 { get; set; }
    public bool HasVcRedistX64 { get; set; }
    public bool HasSteam { get; set; }
    public string PerformanceTier { get; set; } = "Balanced"; // Ultra | High | Balanced | Compatibility
    public int MaxCoverCache { get; set; } = 128;
    public int CoverConcurrency { get; set; } = 2;
    public int PreferredFrameMs { get; set; } = 16;
    public bool EnableHoverTrailers { get; set; } = true;
    public bool EnableRichAnimations { get; set; } = true;
    public DateTime ScannedAtUtc { get; set; }

    public string Summary =>
        $"{PerformanceTier} profile  •  {CpuName} ({LogicalCores}T)  •  {TotalRamGb:0.#} GB RAM  •  {GpuName}";
}

public static class PcProfile
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    struct MemoryStatusEx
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
    static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    static PcHardwareProfile? _cached;
    static readonly object Gate = new();

    public static string ProfilePath(string dataFolder) => Path.Combine(dataFolder, "pc_profile.json");

    public static PcHardwareProfile Current(string dataFolder, bool forceRescan = false)
    {
        lock (Gate)
        {
            if (_cached != null && !forceRescan) return _cached;
            string path = ProfilePath(dataFolder);
            string sig = ComputeSignature();
            if (!forceRescan && File.Exists(path))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<PcHardwareProfile>(File.ReadAllText(path));
                    if (loaded != null && string.Equals(loaded.MachineSignature, sig, StringComparison.OrdinalIgnoreCase) &&
                        loaded.MaxCoverCache >= 32)
                    {
                        return _cached = loaded;
                    }
                }
                catch { }
            }
            var scanned = Scan(sig);
            Save(path, scanned);
            return _cached = scanned;
        }
    }

    static void Save(string path, PcHardwareProfile profile)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    static string ComputeSignature() =>
        $"{Environment.MachineName}|{Environment.ProcessorCount}|{Environment.OSVersion.Version}|{RuntimeInformation.ProcessArchitecture}";

    public static PcHardwareProfile Scan(string? signature = null)
    {
        int cores = Math.Max(1, Environment.ProcessorCount);
        double ramGb = QueryRamGb();
        string cpu = QueryCpuName();
        var (gpuName, vramGb, dedicated) = QueryPrimaryGpu();
        bool hasWebView2 = CheckWebView2Installed();
        bool hasVcRedist = CheckVcRedistX64Installed();
        bool hasSteam = !string.IsNullOrEmpty(GameIndex.Steam) && File.Exists(Path.Combine(GameIndex.Steam, "steam.exe"));

        bool basicDisplay = gpuName.Contains("Basic Display", StringComparison.OrdinalIgnoreCase) ||
                            gpuName.Contains("Basic Render", StringComparison.OrdinalIgnoreCase) ||
                            gpuName.Length == 0;

        string tier;
        int maxCovers, concurrency, frameMs;
        bool trailers, richAnim;

        if (basicDisplay || ramGb < 6.0 || cores <= 2)
        {
            tier = "Compatibility";
            maxCovers = 56;
            concurrency = 1;
            frameMs = 24;
            trailers = hasWebView2 && ramGb >= 5.0;
            richAnim = false;
        }
        else if (dedicated && ramGb >= 15.0 && cores >= 8)
        {
            tier = "Ultra";
            maxCovers = 168;
            concurrency = 3;
            frameMs = 16;
            trailers = hasWebView2;
            richAnim = true;
        }
        else if (dedicated || (ramGb >= 15.0 && cores >= 6))
        {
            tier = "High";
            maxCovers = 128;
            concurrency = 2;
            frameMs = 16;
            trailers = hasWebView2;
            richAnim = true;
        }
        else
        {
            tier = "Balanced";
            maxCovers = 96;
            concurrency = 2;
            frameMs = 18;
            trailers = hasWebView2;
            richAnim = true;
        }

        return new PcHardwareProfile
        {
            MachineSignature = signature ?? ComputeSignature(),
            OsVersion = Environment.OSVersion.VersionString,
            Architecture = RuntimeInformation.OSArchitecture.ToString(),
            CpuName = cpu,
            LogicalCores = cores,
            TotalRamGb = Math.Round(ramGb, 1),
            GpuName = gpuName.Length > 0 ? gpuName : "Standard Display Adapter",
            GpuVramGb = Math.Round(vramGb, 1),
            DedicatedGpu = dedicated,
            HasWebView2 = hasWebView2,
            HasVcRedistX64 = hasVcRedist,
            HasSteam = hasSteam,
            PerformanceTier = tier,
            MaxCoverCache = maxCovers,
            CoverConcurrency = concurrency,
            PreferredFrameMs = frameMs,
            EnableHoverTrailers = trailers,
            EnableRichAnimations = richAnim,
            ScannedAtUtc = DateTime.UtcNow
        };
    }

    static double QueryRamGb()
    {
        if (!OperatingSystem.IsWindows()) return 8.0;
        try
        {
            var mem = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
                return mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
        }
        catch { }
        return 8.0;
    }

    static string QueryCpuName()
    {
        if (!OperatingSystem.IsWindows()) return "CPU";
        try
        {
            string? name = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "") as string;
            if (!string.IsNullOrWhiteSpace(name))
                return string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }
        catch { }
        return $"{Environment.ProcessorCount}-Core Processor";
    }

    static (string Name, double VramGb, bool Dedicated) QueryPrimaryGpu()
    {
        if (!OperatingSystem.IsWindows()) return ("Display Adapter", 0, false);
        var found = new List<(string Name, double VramGb, bool Dedicated, int Score)>();
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (root != null)
            {
                foreach (string sub in root.GetSubKeyNames())
                {
                    if (sub.Length != 4 || !sub.All(char.IsDigit)) continue;
                    using var card = root.OpenSubKey(sub);
                    string desc = card?.GetValue("DriverDesc") as string ?? "";
                    if (string.IsNullOrWhiteSpace(desc)) continue;
                    double vram = 0;
                    object? qw = card?.GetValue("HardwareInformation.qwMemorySize");
                    if (qw is long l && l > 0) vram = l / (1024.0 * 1024.0 * 1024.0);
                    else if (qw is byte[] b && b.Length >= 8) vram = BitConverter.ToUInt64(b, 0) / (1024.0 * 1024.0 * 1024.0);
                    else if (card?.GetValue("HardwareInformation.MemorySize") is int i && i > 0) vram = (uint)i / (1024.0 * 1024.0 * 1024.0);

                    bool dedicated = (desc.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) && !desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase)) ||
                                     desc.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase) ||
                                     desc.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ||
                                     desc.Contains("Quadro", StringComparison.OrdinalIgnoreCase) ||
                                     desc.Contains("Intel(R) Arc", StringComparison.OrdinalIgnoreCase) ||
                                     vram >= 3.5;
                    int score = (dedicated ? 100 : 10) + (int)Math.Min(40, vram * 2) - (desc.Contains("Basic", StringComparison.OrdinalIgnoreCase) ? 50 : 0);
                    found.Add((desc.Trim(), vram, dedicated, score));
                }
            }
        }
        catch { }
        var best = found.OrderByDescending(x => x.Score).FirstOrDefault();
        return best.Name != null ? (best.Name, best.VramGb, best.Dedicated) : ("Standard Display Adapter", 0, false);
    }

    public static bool CheckWebView2Installed()
    {
        if (!OperatingSystem.IsWindows()) return false;
        const string clientGuid = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        string[] paths =
        {
            @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\" + clientGuid,
            @"SOFTWARE\Microsoft\EdgeUpdate\Clients\" + clientGuid
        };
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (string p in paths)
            {
                try
                {
                    using var key = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64).OpenSubKey(p);
                    string? pv = key?.GetValue("pv") as string;
                    if (!string.IsNullOrWhiteSpace(pv) && pv != "0.0.0.0") return true;
                }
                catch { }
            }
        }
        return false;
    }

    public static bool CheckVcRedistX64Installed()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64");
            if (key?.GetValue("Installed") is int inst && inst == 1) return true;
        }
        catch { }
        return File.Exists(Path.Combine(Environment.SystemDirectory, "vcruntime140.dll")) &&
               File.Exists(Path.Combine(Environment.SystemDirectory, "msvcp140.dll"));
    }
}
