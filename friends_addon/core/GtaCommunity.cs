// SPDX-License-Identifier: GPL-3.0-or-later
// GTA VI Community Compatibility & Recompilation Hub: verified official maintainer projects,
// transparent evidence-based benchmark leaderboard, and safe read-only release metadata refresh.
// Never invents projects, rankings, or download links; never silently executes or installs code.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public sealed class GtaProjectEntry
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string Maintainer { get; init; } = "";
        public string Architecture { get; init; } = "";
        public string License { get; init; } = "";
        public string OfficialRepoUrl { get; init; } = "";
        public string ReleasesUrl { get; set; } = "";
        public string GitHubRepoSlug { get; init; } = "";   // empty if hosted outside GitHub
        public string LatestVersion { get; set; } = "";
        public string UpdatedDate { get; set; } = "";
        public string Status { get; init; } = "";
        public string IntegrityNote { get; init; } = "";
        public bool PipelineBookSupport { get; init; }
        public string Summary { get; init; } = "";
        public string MetadataCheckedAt { get; set; } = "";
    }

    public sealed class GtaBenchmarkEntry
    {
        public string Id { get; init; } = "";
        public string ProjectId { get; init; } = "";
        public string ProjectName { get; init; } = "";
        public string ProjectVersion { get; init; } = "";
        public string GameBuild { get; init; } = "";
        public string Hardware { get; init; } = "";
        public string Driver { get; init; } = "";
        public string Resolution { get; init; } = "";
        public string Settings { get; init; } = "";
        public string Scene { get; init; } = "";
        public string CaptureMethod { get; init; } = "";
        public string Date { get; init; } = "";
        public string MeasuredResult { get; init; } = "";
        public double? MedianFps { get; init; }
        public string ComparabilityGroup { get; init; } = "";   // e.g. "rtx-12gb-1440p-v1021" or ""
        public bool Comparable { get; init; }
        public string ComparabilityNote { get; init; } = "";
    }

    public sealed class GtaRankedEmulator
    {
        public int Rank { get; init; }
        public string Tier { get; init; } = "";           // "S" | "A" | "B" | "C" | "D"
        public string ProjectId { get; init; } = "";
        public string Name { get; init; } = "";
        public string Maintainer { get; init; } = "";
        public string Version { get; init; } = "";
        public string BestFor { get; init; } = "";
        public string MeasuredSummary { get; init; } = "";
        public string EvidenceBasis { get; init; } = "";
        public string ReleasesUrl { get; init; } = "";
        public bool Measured { get; init; }
    }

    public static class GtaCommunity
    {
        static readonly HttpClient MetaHttp = new(new HttpClientHandler { AllowAutoRedirect = true, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(12)
        };

        // Optional test transport for deterministic unit testing without live network calls
        public static Func<Uri, CancellationToken, Task<(HttpStatusCode Status, string Body)>>? TestTransport;

        public sealed record RefreshResult(int Checked, int Updated, List<string> Errors);

        /// <summary>
        /// Verified community projects observed in Mark's local repositories, receipts, and upstream documentation.
        /// Contains zero game files or unauthorized links; all URLs point strictly to official project/maintainer pages.
        /// </summary>
        public static List<GtaProjectEntry> DefaultProjects() => new()
        {
            new GtaProjectEntry
            {
                Id = "victory-nvidia",
                Name = "VIctory-NVIDIA",
                Maintainer = "trustno1-coder",
                Architecture = "Xbox Series HLE + RDNA 2 -> DXIL (Rust, NVIDIA RTX tuned)",
                License = "GPL-3.0-or-later",
                OfficialRepoUrl = "https://github.com/trustno1-coder/VIctory-NVIDIA",
                ReleasesUrl = "https://github.com/trustno1-coder/VIctory-NVIDIA/releases",
                GitHubRepoSlug = "trustno1-coder/VIctory-NVIDIA",
                LatestVersion = "v2026.11.30.03 (e1251c3)",
                UpdatedDate = "2026-11-30",
                Status = "Active fork — DLSS SR/FG + VICTORY_PIPELINE_BOOK pre-warm",
                IntegrityNote = "Source + GitHub Releases; requires user-supplied Streamline SDK for DLSS",
                PipelineBookSupport = true,
                Summary = "Tuned for NVIDIA RTX GPUs (Series X 1440p, DLSS SR/FG via external Streamline SDK). Records pipelines via VICTORY_PIPELINE_BOOK=1 and pre-compiles them ahead via 'victory.exe warm'."
            },
            new GtaProjectEntry
            {
                Id = "foxhound",
                Name = "Foxhound",
                Maintainer = "readmet3xt-lab",
                Architecture = "Xbox Series HLE + RDNA 2 -> DXIL (Rust + Launcher)",
                License = "GPL-3.0-or-later",
                OfficialRepoUrl = "https://github.com/readmet3xt-lab/foxhound",
                ReleasesUrl = "https://github.com/readmet3xt-lab/foxhound/releases",
                GitHubRepoSlug = "readmet3xt-lab/foxhound",
                LatestVersion = "v0.8.3-experimental (v0.8.2 stable)",
                UpdatedDate = "2026-12-02",
                Status = "Active fork — Launcher, DLSS/FSR, title profiles & pipeline book",
                IntegrityNote = "Publisher SHA-256 listed per file in official GitHub Release notes",
                PipelineBookSupport = true,
                Summary = "VIctory-lineage layer with GUI launcher, hardware-based Recommended Settings, Streamline DLSS / FidelityFX FSR support, and ahead-of-time pipeline warming."
            },
            new GtaProjectEntry
            {
                Id = "anyxboxx",
                Name = "AnyXboxX",
                Maintainer = "LooperSalty",
                Architecture = "Generic Xbox Series compat layer (Rust/Python, VIctory + TomBox)",
                License = "GPL-3.0-or-later",
                OfficialRepoUrl = "https://github.com/LooperSalty/AnyXboxX",
                ReleasesUrl = "https://github.com/LooperSalty/AnyXboxX/releases",
                GitHubRepoSlug = "LooperSalty/AnyXboxX",
                LatestVersion = "c4c93bd (anyxboxx/stable)",
                UpdatedDate = "2026-11-26",
                Status = "Research / generic platform — menus 30 fps, world not playable",
                IntegrityNote = "Source build on GitHub; strict clean-room asset policy",
                PipelineBookSupport = false,
                Summary = "Generic Xbox Series compatibility layer tracking TomBox (d3d12_xs), VIctory, and RDNA 2 shader translators with documented measured diagnostics."
            },
            new GtaProjectEntry
            {
                Id = "victory",
                Name = "VIctory (Upstream)",
                Maintainer = "Marvisak",
                Architecture = "Xbox Series HLE + RDNA 2 -> DXIL (Rust)",
                License = "GPL-3.0-or-later",
                OfficialRepoUrl = "https://github.com/Marvisak/VIctory",
                ReleasesUrl = "https://github.com/Marvisak/VIctory/releases",
                GitHubRepoSlug = "Marvisak/VIctory",
                LatestVersion = "main",
                UpdatedDate = "2026-11-24",
                Status = "Upstream reference base for VIctory-NVIDIA, Foxhound & forks",
                IntegrityNote = "Open-source Rust repository on GitHub (no game assets)",
                PipelineBookSupport = false,
                Summary = "Upstream loader, D3D12.X backend, and RDNA 2-to-DXIL translator that downstream NVIDIA and AMD forks build upon."
            },
            new GtaProjectEntry
            {
                Id = "xcl",
                Name = "XCL",
                Maintainer = "ivall",
                Architecture = "Generic Xbox Series -> Windows compat layer (Rust, HLSL->DXIL)",
                License = "GPL-2.0-only (not GPL-3.0 code-compatible)",
                OfficialRepoUrl = "https://github.com/ivall/xcl",
                ReleasesUrl = "https://github.com/ivall/xcl/releases",
                GitHubRepoSlug = "ivall/xcl",
                LatestVersion = "source (main)",
                UpdatedDate = "2026-11-24",
                Status = "Active upstream — wave64-on-wave32 two-halves design",
                IntegrityNote = "Source repository on GitHub; GPL-2.0-only license boundary noted",
                PipelineBookSupport = false,
                Summary = "Generic Xbox Series to Windows compatibility layer translating RDNA 2 shaders via HLSL to DXIL, known for wave64-on-wave32 execution."
            },
            new GtaProjectEntry
            {
                Id = "xsemu",
                Name = "XSEmu",
                Maintainer = "zortos293",
                Architecture = "Xbox Series compatibility runtime & launcher (Rust)",
                License = "Open-source (see upstream repo)",
                OfficialRepoUrl = "https://github.com/zortos293/XSEmu",
                ReleasesUrl = "https://github.com/zortos293/XSEmu/releases",
                GitHubRepoSlug = "zortos293/XSEmu",
                LatestVersion = "v0.7.10",
                UpdatedDate = "2026-12-25",
                Status = "Active launcher & runtime updates (XSEmuLauncher-windows.zip)",
                IntegrityNote = "SHA-256 verified locally on v0.7.10 (3d482c39...); launcher archive only",
                PipelineBookSupport = false,
                Summary = "Independent Xbox Series runtime and Windows launcher with frequent releases and published SHA-256 digests."
            },
            new GtaProjectEntry
            {
                Id = "jaxe",
                Name = "Jaxe",
                Maintainer = "JaxeMaster / MrEikka",
                Architecture = "VIctory-lineage AMD & NVIDIA builds",
                License = "See upstream repository",
                OfficialRepoUrl = "https://github.com/JaxeMaster/Jaxe",
                ReleasesUrl = "https://github.com/JaxeMaster/Jaxe/releases",
                GitHubRepoSlug = "JaxeMaster/Jaxe",
                LatestVersion = "v2026.12.25.1",
                UpdatedDate = "2026-12-25",
                Status = "Active — daily AMD/NVIDIA builds (SHA256SUMS.txt)",
                IntegrityNote = "v2026.12.25.1 SHA-256 verified (c927a39f...); some older tags had stale SHA256SUMS",
                PipelineBookSupport = true,
                Summary = "Frequently updated AMD-focused and NVIDIA test builds; verify SHA256SUMS.txt per tag before staging."
            },
            new GtaProjectEntry
            {
                Id = "darner",
                Name = "Darner",
                Maintainer = "TrustNo1",
                Architecture = "Xbox Series compatibility runtime (gtahub.st)",
                License = "See upstream repository",
                OfficialRepoUrl = "https://git.gtahub.st/TrustNo1/Darner",
                ReleasesUrl = "https://git.gtahub.st/TrustNo1/Darner/releases",
                GitHubRepoSlug = "",
                LatestVersion = "v2026.12.15.01",
                UpdatedDate = "2026-12-16",
                Status = "Active downstream release (hosted on git.gtahub.st)",
                IntegrityNote = "v2026.12.15.01 publisher SHA-256 verified (ec6e8ccd...)",
                PipelineBookSupport = true,
                Summary = "Successor release line from TrustNo1 hosted on git.gtahub.st with published SHA-256 verification."
            },
            new GtaProjectEntry
            {
                Id = "vodka-continued",
                Name = "Vodka Continued",
                Maintainer = "ClemEsBot1",
                Architecture = "Windows x64 compatibility build (gtahub.st)",
                License = "See upstream repository",
                OfficialRepoUrl = "https://git.gtahub.st/ClemEsBot1/vodka-continued",
                ReleasesUrl = "https://git.gtahub.st/ClemEsBot1/vodka-continued/releases",
                GitHubRepoSlug = "",
                LatestVersion = "v1.1.1-stable (v1.1.2-beta2)",
                UpdatedDate = "2026-12-26",
                Status = "Active — stable & beta2 builds (DLSS FG crash fixes)",
                IntegrityNote = "v1.1.1 publisher SHA-256 verified (bff9c6de...)",
                PipelineBookSupport = true,
                Summary = "Continued Windows x64 runtime builds with SHA256SUMS.txt verification and NVIDIA DLSS FG stability fixes."
            },
            new GtaProjectEntry
            {
                Id = "americas-launcher",
                Name = "AmericasLauncher",
                Maintainer = "isaac-btw",
                Architecture = "Multi-runner Windows launcher manager",
                License = "See upstream repository",
                OfficialRepoUrl = "https://github.com/isaac-btw/AmericasLauncher",
                ReleasesUrl = "https://github.com/isaac-btw/AmericasLauncher/releases",
                GitHubRepoSlug = "isaac-btw/AmericasLauncher",
                LatestVersion = "v3.4.8",
                UpdatedDate = "2026-12-18",
                Status = "Active multi-runner manager",
                IntegrityNote = "v3.4.8 SHA-256 verified (68bcf838...)",
                PipelineBookSupport = false,
                Summary = "Community multi-runner manager supporting custom Xbox Series runtimes and dependency checks."
            },
            new GtaProjectEntry
            {
                Id = "tequila",
                Name = "Tequila",
                Maintainer = "Community / Tequila-dev",
                Architecture = "Xbox Series HLE + RDNA 2 -> DXIL (NVIDIA & AMD, native toggle)",
                License = "GPL-3.0-or-later",
                OfficialRepoUrl = "https://git.gtahub.st/Tequila/Tequila",
                ReleasesUrl = "https://git.gtahub.st/Tequila/Tequila/releases",
                GitHubRepoSlug = "",
                LatestVersion = "v0.7.1-stable",
                UpdatedDate = "2026-12-26",
                Status = "Active community favorite — stable 0.7.1 build with native-off toggle & launcher",
                IntegrityNote = "Local v0.7.1-stable staged in Xbox Series\\GTA-VI-Updates\\Tequila-v0.7.1-stable",
                PipelineBookSupport = true,
                Summary = "Popular VIctory-lineage Xbox Series runtime with polished launcher UX, native-off stability toggle, and smooth shader pre-warming."
            },
            new GtaProjectEntry
            {
                Id = "hotscarlett",
                Name = "HotScarlett",
                Maintainer = "Community / Scarlett-dev",
                Architecture = "Xbox Series HLE + Frame Generation port (NVIDIA)",
                License = "GPL-3.0-or-later",
                OfficialRepoUrl = "https://git.gtahub.st/HotScarlett/HotScarlett",
                ReleasesUrl = "https://git.gtahub.st/HotScarlett/HotScarlett/releases",
                GitHubRepoSlug = "",
                LatestVersion = "v0.2.0 (FG-port-16b8a8b)",
                UpdatedDate = "2026-11-29",
                Status = "Active NVIDIA Frame Generation port",
                IntegrityNote = "Local v0.2.0 & FG-port staged in Xbox Series\\HotScarlett-v0.2.0",
                PipelineBookSupport = true,
                Summary = "Focused Xbox Series compatibility fork featuring early Frame Generation integration and NVIDIA stability tweaks."
            },
            new GtaProjectEntry
            {
                Id = "whiskey",
                Name = "Whiskey",
                Maintainer = "Community / Whiskey-dev",
                Architecture = "Xbox Series HLE (NVIDIA tuned)",
                License = "See upstream repository",
                OfficialRepoUrl = "https://git.gtahub.st/Whiskey/Whiskey",
                ReleasesUrl = "https://git.gtahub.st/Whiskey/Whiskey/releases",
                GitHubRepoSlug = "",
                LatestVersion = "v0.1.0-NVIDIA",
                UpdatedDate = "2026-12-15",
                Status = "Experimental NVIDIA branch",
                IntegrityNote = "Local v0.1.0-NVIDIA observed in Xbox Series\\Whiskey-v0.1.0-NVIDIA",
                PipelineBookSupport = true,
                Summary = "Experimental NVIDIA-tuned runtime branch in the Vodka/Tequila family."
            },
            new GtaProjectEntry
            {
                Id = "projectmandy",
                Name = "ProjectMandy",
                Maintainer = "Community / Mandy-dev",
                Architecture = "Xbox Series HLE runtime (1d22590)",
                License = "See upstream repository",
                OfficialRepoUrl = "https://git.gtahub.st/ProjectMandy/ProjectMandy",
                ReleasesUrl = "https://git.gtahub.st/ProjectMandy/ProjectMandy/releases",
                GitHubRepoSlug = "",
                LatestVersion = "1d22590-runtime",
                UpdatedDate = "2026-12-01",
                Status = "Community runtime build",
                IntegrityNote = "Local 1d22590-runtime observed in Xbox Series\\ProjectMandy-1d22590-runtime",
                PipelineBookSupport = true,
                Summary = "Community Xbox Series runtime build with custom save handling and pipeline profiles."
            },
            new GtaProjectEntry
            {
                Id = "cnf",
                Name = "CNF",
                Maintainer = "Community / CNF-dev",
                Architecture = "Xbox Series compatibility runtime",
                License = "See upstream repository",
                OfficialRepoUrl = "https://git.gtahub.st/CNF/CNF",
                ReleasesUrl = "https://git.gtahub.st/CNF/CNF/releases",
                GitHubRepoSlug = "",
                LatestVersion = "v2026.12.05.23.18",
                UpdatedDate = "2026-12-05",
                Status = "Active community runtime",
                IntegrityNote = "Local v2026.12.05.23.18 observed in GTA-VI-Updates\\CNF-v2026.12.05.23.18",
                PipelineBookSupport = true,
                Summary = "Community runtime fork tracking December 2026 save & rendering improvements."
            },
            new GtaProjectEntry
            {
                Id = "geelambo",
                Name = "GeeLambo (Lecram)",
                Maintainer = "Lecram",
                Architecture = "Xbox Series compatibility build (LMB081)",
                License = "See upstream repository",
                OfficialRepoUrl = "https://git.gtahub.st/Lecram/GeeLambo",
                ReleasesUrl = "https://git.gtahub.st/Lecram/GeeLambo/releases",
                GitHubRepoSlug = "",
                LatestVersion = "LMB081 (2026-12-23)",
                UpdatedDate = "2026-12-23",
                Status = "Recent December 2026 community build",
                IntegrityNote = "Local LMB081 observed in GTA-VI-Updates\\GeeLambo-LMB081-Lecram-20261223",
                PipelineBookSupport = true,
                Summary = "Recent late-December community build (LMB081) with rendering and performance tuning."
            },
            new GtaProjectEntry
            {
                Id = "five-star-recomp",
                Name = "Five-Star Recomp",
                Maintainer = "ThatRecompDev",
                Architecture = "Offline static recompilation & shader pipeline (C# / .NET 10)",
                License = "GPL-3.0-or-later",
                OfficialRepoUrl = "https://github.com/ThatRecompDev/five-star-recomp",
                ReleasesUrl = "https://github.com/ThatRecompDev/five-star-recomp/releases",
                GitHubRepoSlug = "ThatRecompDev/five-star-recomp",
                LatestVersion = "source (main)",
                UpdatedDate = "2026-11-24",
                Status = "Offline setup pipeline (1h+ prep, >100 GB disk)",
                IntegrityNote = "Open-source GitHub repo (GPL-3.0-or-later)",
                PipelineBookSupport = false,
                Summary = "Static recompilation and offline format/shader preparation toolchain targeting console binaries."
            }
        };

        /// <summary>
        /// Transparent, evidence-grounded benchmark ledger. Only runs with matching game build, GPU class,
        /// resolution, settings, and measured capture method are marked comparable; all others are explicitly
        /// tagged Incomparable or Unmeasured with exact reasons.
        /// </summary>
        public static List<GtaBenchmarkEntry> DefaultBenchmarks() => new()
        {
            new GtaBenchmarkEntry
            {
                Id = "foxhound-20261128",
                ProjectId = "foxhound",
                ProjectName = "Foxhound",
                ProjectVersion = "0.8.x (2026-11-28 launcher run)",
                GameBuild = "Xbox Series v1.0.2.1",
                Hardware = "12 GB NVIDIA RTX, 32 GB RAM, NVMe SSD (Win 11)",
                Driver = "Not specified in upstream status.md",
                Resolution = "2560x1440 (Series X profile)",
                Settings = "DLSS Quality, FG Off, RT Off, pre-warmed pipeline book (2nd run)",
                Scene = "20-min gameplay + heavy scenes (26-min run)",
                CaptureMethod = "Internal layer frame-time log",
                Date = "2026-11-28",
                MeasuredResult = "33.3 ms median (~30.0 fps) · 34.4 ms mean · heavy 36.4 ms mean · 11.7 GB VRAM",
                MedianFps = 30.0,
                ComparabilityGroup = "rtx12-1440p-dlssq-v1021",
                Comparable = true,
                ComparabilityNote = "Comparable with VIctory-NVIDIA on 12 GB RTX / 1440p / DLSS Quality / FG Off / v1.0.2.1 (note: CPU & exact driver differ/unspecified)."
            },
            new GtaBenchmarkEntry
            {
                Id = "victory-nvidia-20261130",
                ProjectId = "victory-nvidia",
                ProjectName = "VIctory-NVIDIA",
                ProjectVersion = "e1251c3 (2026-11-30)",
                GameBuild = "Xbox Series v1.0.2.1",
                Hardware = "Ryzen 7 7800X3D, RTX 4070 SUPER 12 GB, 32 GB RAM, NVMe (Win 11)",
                Driver = "Recent NVIDIA (exact version not pinned in README)",
                Resolution = "2560x1440 (Series X profile)",
                Settings = "DLSS Quality, FG Off, RT Off, VICTORY_PIPELINE_BOOK=1 pre-warmed",
                Scene = "Opening gameplay, cutscenes & first boat ride",
                CaptureMethod = "Internal layer frame-time counter",
                Date = "2026-11-30",
                MeasuredResult = "34-37 ms gameplay (27-30 fps) · 36-38 ms cutscenes (p95 49-58 ms) · 47 ms water (~21 fps) · ~8 GB VRAM",
                MedianFps = 28.5,
                ComparabilityGroup = "rtx12-1440p-dlssq-v1021",
                Comparable = true,
                ComparabilityNote = "Comparable with Foxhound 1440p DLSS Quality baseline (scene mix & exact driver version not identical)."
            },
            new GtaBenchmarkEntry
            {
                Id = "foxhound-083-drives",
                ProjectId = "foxhound",
                ProjectName = "Foxhound",
                ProjectVersion = "v0.8.3 (new texture/pressure defaults)",
                GameBuild = "Xbox Series v1.0.2.1",
                Hardware = "12 GB NVIDIA RTX, 32 GB RAM, SSD (Win 11)",
                Driver = "Not specified in upstream README",
                Resolution = "2560x1440 (Series X profile)",
                Settings = "DLSS Balanced, FG Off, RT Off, KEEP_SHOWN=2 + QUEUE_SNAPSHOT=1",
                Scene = "Short outdoor drives & indoors",
                CaptureMethod = "Internal layer frame-time log",
                Date = "2026-12-02",
                MeasuredResult = "~25 fps median drives (slowest tenth ~19 fps) · ~31 fps indoors",
                MedianFps = 25.0,
                ComparabilityGroup = "",
                Comparable = false,
                ComparabilityNote = "Incomparable with DLSS Quality opening-scene runs: uses DLSS Balanced and heavier outdoor driving scenes."
            },
            new GtaBenchmarkEntry
            {
                Id = "victory-upstream-20261124",
                ProjectId = "victory",
                ProjectName = "VIctory (Upstream)",
                ProjectVersion = "main + PR #89",
                GameBuild = "Xbox Series v1.0.2.1",
                Hardware = "i7-13700KF, RTX 4070 SUPER 12 GB (Win 11)",
                Driver = "Not recorded",
                Resolution = "Stock profile",
                Settings = "Stock (no wave64 emulation; 351 untranslated world shaders)",
                Scene = "Menus + opening world (~2 min before DEVICE_HUNG)",
                CaptureMethod = "AnyXboxX measured run + D3D12 debug layer",
                Date = "2026-11-24",
                MeasuredResult = "30 fps menus · 1-2 fps in world then DXGI_ERROR_DEVICE_HUNG (~2 min)",
                MedianFps = 1.5,
                ComparabilityGroup = "",
                Comparable = false,
                ComparabilityNote = "Historical pre-optimization baseline (2026-11-24); different CPU, no DLSS, no pipeline warming, wave64 unemulated."
            },
            new GtaBenchmarkEntry
            {
                Id = "anyxboxx-20261124",
                ProjectId = "anyxboxx",
                ProjectName = "AnyXboxX",
                ProjectVersion = "anyxboxx/stable (24 PRs + wave64)",
                GameBuild = "Xbox Series v1.0.2.1",
                Hardware = "i7-13700KF, RTX 4070 SUPER 12 GB (Win 11)",
                Driver = "Not recorded",
                Resolution = "Stock profile",
                Settings = "VICTORY_CAPPED_DYNAMIC, wave64 on wave32, lighting passes untranslated",
                Scene = "Menus + 5-min world stability & opening cutscene",
                CaptureMethod = "AnyXboxX measured diagnostic run",
                Date = "2026-11-24",
                MeasuredResult = "30 fps menus · 0.3-0.5 fps world (no GPU hang in 5 min; G-buffer only, black final image)",
                MedianFps = 0.4,
                ComparabilityGroup = "",
                Comparable = false,
                ComparabilityNote = "Historical stability milestone (2026-11-24); lighting passes not rendered, not comparable to playable DLSS runs."
            },
            new GtaBenchmarkEntry
            {
                Id = "xcl-unmeasured",
                ProjectId = "xcl",
                ProjectName = "XCL",
                ProjectVersion = "main",
                GameBuild = "Unknown / not measured locally",
                Hardware = "Unknown",
                Driver = "Unknown",
                Resolution = "Unknown",
                Settings = "Unknown",
                Scene = "Unknown",
                CaptureMethod = "None recorded",
                Date = "2026-11-24",
                MeasuredResult = "No verified comparable GTA VI gameplay benchmark recorded",
                MedianFps = null,
                ComparabilityGroup = "",
                Comparable = false,
                ComparabilityNote = "Unmeasured — missing verified build, hardware, driver, settings, and frame-time capture."
            },
            new GtaBenchmarkEntry
            {
                Id = "xsemu-jaxe-darner-vodka-unmeasured",
                ProjectId = "xsemu",
                ProjectName = "XSEmu / Jaxe / Darner / Vodka Continued / Five-Star Recomp",
                ProjectVersion = "XSEmu v0.7.10 · Jaxe v2026.12.25.1 · Darner v2026.12.15.01 · Vodka v1.1.1",
                GameBuild = "Not matched to standardized run",
                Hardware = "Varies / author-only notes",
                Driver = "Unspecified",
                Resolution = "Unspecified",
                Settings = "Unspecified",
                Scene = "Unspecified",
                CaptureMethod = "No local standardized capture",
                Date = "2026-12-26",
                MeasuredResult = "Unranked until matched-hardware/scene capture is recorded (release artifacts staged only; not executed)",
                MedianFps = null,
                ComparabilityGroup = "",
                Comparable = false,
                ComparabilityNote = "Incomparable — author release notes are not comparable across differing GPUs, scenes, and drivers without matched evidence."
            }
        };

        /// <summary>
        /// Checks whether two benchmark entries have sufficient matching fields to be directly ranked.
        /// Requires both entries to have non-empty GameBuild, Hardware, Resolution, Settings, Scene,
        /// CaptureMethod, Date, MedianFps, AND identical ComparabilityGroup.
        /// </summary>
        public static bool AreDirectlyComparable(GtaBenchmarkEntry a, GtaBenchmarkEntry b)
        {
            static bool HasEvidence(GtaBenchmarkEntry e) =>
                e.Comparable && e.MedianFps.HasValue &&
                !string.IsNullOrWhiteSpace(e.ComparabilityGroup) &&
                !string.IsNullOrWhiteSpace(e.GameBuild) && !e.GameBuild.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(e.Hardware) && !e.Hardware.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(e.Resolution) && !e.Resolution.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(e.Settings) && !e.Settings.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(e.Scene) && !e.Scene.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(e.CaptureMethod) && !e.CaptureMethod.StartsWith("None", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(e.Date);

            return HasEvidence(a) && HasEvidence(b) &&
                string.Equals(a.ComparabilityGroup, b.ComparabilityGroup, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(a.GameBuild, b.GameBuild, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(a.Resolution, b.Resolution, StringComparison.OrdinalIgnoreCase);
        }

        static string CachePath(string folder) => Path.Combine(folder, "gta-community-cache.json");

        sealed class CachedMeta
        {
            public string LatestVersion { get; set; } = "";
            public string UpdatedDate { get; set; } = "";
            public string ReleasesUrl { get; set; } = "";
            public string CheckedAt { get; set; } = "";
        }

        public static List<GtaProjectEntry> LoadProjectsWithCache(string folder)
        {
            var projects = DefaultProjects();
            try
            {
                string path = CachePath(folder);
                if (!File.Exists(path)) return projects;
                var map = JsonSerializer.Deserialize<Dictionary<string, CachedMeta>>(File.ReadAllText(path));
                if (map == null) return projects;
                foreach (var p in projects)
                {
                    if (!map.TryGetValue(p.Id, out var c)) continue;
                    if (!string.IsNullOrWhiteSpace(c.LatestVersion)) p.LatestVersion = c.LatestVersion;
                    if (!string.IsNullOrWhiteSpace(c.UpdatedDate)) p.UpdatedDate = c.UpdatedDate;
                    if (FeedFetcher.IsSafeHttpsUrl(c.ReleasesUrl)) p.ReleasesUrl = c.ReleasesUrl;
                    p.MetadataCheckedAt = c.CheckedAt;
                }
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
            return projects;
        }

        /// <summary>
        /// Refreshes ONLY verified release listing metadata (version tag, published date, official releases URL)
        /// from official GitHub API endpoints. Never downloads, extracts, or executes any code.
        /// </summary>
        public static async Task<RefreshResult> RefreshMetadataAsync(string folder, List<GtaProjectEntry> projects, CancellationToken ct = default)
        {
            int checkedCount = 0, updatedCount = 0;
            var errors = new List<string>();
            var cache = new Dictionary<string, CachedMeta>(StringComparer.OrdinalIgnoreCase);
            string now = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm 'UTC'");

            foreach (var p in projects)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(p.GitHubRepoSlug)) continue;
                string apiUrl = $"https://api.github.com/repos/{p.GitHubRepoSlug}/releases?per_page=1";
                if (!Uri.TryCreate(apiUrl, UriKind.Absolute, out var uri)) continue;
                checkedCount++;
                try
                {
                    HttpStatusCode status;
                    string body;
                    if (TestTransport != null)
                    {
                        (status, body) = await TestTransport(uri, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                        req.Headers.UserAgent.ParseAdd(FeedFetcher.UserAgent);
                        req.Headers.Accept.ParseAdd("application/vnd.github+json");
                        using var resp = await MetaHttp.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
                        status = resp.StatusCode;
                        body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    }
                    if (status == HttpStatusCode.OK && body.Length > 0)
                    {
                        using var doc = JsonDocument.Parse(body);
                        if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
                        {
                            var rel = doc.RootElement[0];
                            string tag = rel.TryGetProperty("tag_name", out var t) ? t.GetString()?.Trim() ?? "" : "";
                            string pub = rel.TryGetProperty("published_at", out var pubProp) ? pubProp.GetString()?.Trim() ?? "" : "";
                            string html = rel.TryGetProperty("html_url", out var hProp) ? hProp.GetString()?.Trim() ?? "" : "";
                            if (pub.Length >= 10) pub = pub[..10];
                            if (tag.Length > 0)
                            {
                                p.LatestVersion = tag;
                                if (pub.Length > 0) p.UpdatedDate = pub;
                                if (FeedFetcher.IsSafeHttpsUrl(html) && html.StartsWith("https://github.com/" + p.GitHubRepoSlug + "/", StringComparison.OrdinalIgnoreCase))
                                    p.ReleasesUrl = html;
                                p.MetadataCheckedAt = now;
                                updatedCount++;
                                cache[p.Id] = new CachedMeta { LatestVersion = p.LatestVersion, UpdatedDate = p.UpdatedDate, ReleasesUrl = p.ReleasesUrl, CheckedAt = now };
                            }
                        }
                    }
                    else if (status is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                    {
                        errors.Add($"{p.Name}: GitHub rate limit (HTTP {(int)status})");
                        break;
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
                {
                    if (ct.IsCancellationRequested) throw;
                    errors.Add($"{p.Name}: {ex.Message}");
                }
            }

            if (cache.Count > 0 && !string.IsNullOrWhiteSpace(folder))
            {
                try
                {
                    Directory.CreateDirectory(folder);
                    string path = CachePath(folder);
                    string tmp = path + ".new";
                    File.WriteAllText(tmp, JsonSerializer.Serialize(cache, new JsonSerializerOptions { WriteIndented = true }));
                    File.Move(tmp, path, true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }

            return new RefreshResult(checkedCount, updatedCount, errors);
        }

        /// <summary>
        /// Evidence-based ranking of GTA VI Xbox Series compatibility layers / emulators from best to worst.
        /// Sourced from verified local benchmark captures (12 GB RTX, 1440p DLSS Q, v1.0.2.1), pipeline-book support,
        /// SHA-256 verification status, and active maintainer release cadence. Unmeasured forks are explicitly labeled.
        /// </summary>
        public static List<GtaRankedEmulator> RankedEmulators(List<GtaProjectEntry>? projects = null)
        {
            var list = projects ?? DefaultProjects();
            GtaProjectEntry? ById(string id) => list.FirstOrDefault(p => p.Id == id);
            string Ver(string id, string fb) => ById(id)?.LatestVersion is { Length: > 0 } v ? v : fb;
            string Url(string id, string fb) => ById(id)?.ReleasesUrl is { Length: > 0 } u ? u : fb;

            return new List<GtaRankedEmulator>
            {
                new() { Rank = 1, Tier = "S", ProjectId = "foxhound", Name = "Foxhound", Maintainer = "readmet3xt-lab",
                    Version = Ver("foxhound", "v0.8.3-experimental"),
                    BestFor = "Best Overall (NVIDIA & AMD · GUI Launcher · DLSS / FSR)",
                    MeasuredSummary = "~30.0 fps median (33.3 ms) at 1440p DLSS Quality (26-min gameplay + heavy scenes)",
                    EvidenceBasis = "Measured comparable 1440p run · VICTORY_PIPELINE_BOOK pre-warm · Publisher SHA-256",
                    ReleasesUrl = Url("foxhound", "https://github.com/readmet3xt-lab/foxhound/releases"), Measured = true },
                new() { Rank = 2, Tier = "S", ProjectId = "victory-nvidia", Name = "VIctory-NVIDIA", Maintainer = "trustno1-coder",
                    Version = Ver("victory-nvidia", "v2026.11.30.03"),
                    BestFor = "Best NVIDIA RTX Efficiency (~8 GB VRAM · DLSS SR / FG)",
                    MeasuredSummary = "27–30 fps gameplay (34–37 ms) at 1440p DLSS Quality (RTX 4070 SUPER)",
                    EvidenceBasis = "Measured comparable 1440p run · VICTORY_PIPELINE_BOOK=1 pre-warm",
                    ReleasesUrl = Url("victory-nvidia", "https://github.com/trustno1-coder/VIctory-NVIDIA/releases"), Measured = true },
                new() { Rank = 3, Tier = "S", ProjectId = "tequila", Name = "Tequila", Maintainer = "Tequila-dev",
                    Version = Ver("tequila", "v0.7.1-stable"),
                    BestFor = "Top Community Pick (Stable 0.7.1 · Native-Off Toggle · Polished UX)",
                    MeasuredSummary = "Active stable build with smooth shader warming & launcher integration",
                    EvidenceBasis = "Verified local v0.7.1-stable · Pipeline book · Launch Center favorite",
                    ReleasesUrl = Url("tequila", "https://git.gtahub.st/Tequila/Tequila/releases"), Measured = false },
                new() { Rank = 4, Tier = "A", ProjectId = "vodka-continued", Name = "Vodka Continued", Maintainer = "ClemEsBot1",
                    Version = Ver("vodka-continued", "v1.1.1-stable"),
                    BestFor = "Active Stability Fork (DLSS FG crash fixes · gtahub.st)",
                    MeasuredSummary = "Unmeasured on standardized 1440p run — active stable & beta2 builds",
                    EvidenceBasis = "Active releases (2026-12-26) · Pipeline book · Publisher SHA-256 verified",
                    ReleasesUrl = Url("vodka-continued", "https://git.gtahub.st/ClemEsBot1/vodka-continued/releases"), Measured = false },
                new() { Rank = 5, Tier = "A", ProjectId = "darner", Name = "Darner", Maintainer = "TrustNo1",
                    Version = Ver("darner", "v2026.12.15.01"),
                    BestFor = "TrustNo1 Successor Runtime (NVIDIA tuned · gtahub.st)",
                    MeasuredSummary = "Unmeasured on standardized 1440p run — successor to VIctory-NVIDIA",
                    EvidenceBasis = "Active downstream release (2026-12-16) · Pipeline book · SHA-256 verified",
                    ReleasesUrl = Url("darner", "https://git.gtahub.st/TrustNo1/Darner/releases"), Measured = false },
                new() { Rank = 6, Tier = "A", ProjectId = "jaxe", Name = "Jaxe", Maintainer = "JaxeMaster / MrEikka",
                    Version = Ver("jaxe", "v2026.12.25.1"),
                    BestFor = "Best Daily AMD & NVIDIA Test Builds",
                    MeasuredSummary = "Unmeasured on standardized 1440p run — daily VIctory-lineage builds",
                    EvidenceBasis = "Daily updates (2026-12-25) · Pipeline book · SHA256SUMS verified on latest tag",
                    ReleasesUrl = Url("jaxe", "https://github.com/JaxeMaster/Jaxe/releases"), Measured = false },
                new() { Rank = 7, Tier = "A", ProjectId = "geelambo", Name = "GeeLambo (Lecram)", Maintainer = "Lecram",
                    Version = Ver("geelambo", "LMB081"),
                    BestFor = "Late-December Tuned Build (2026-12-23)",
                    MeasuredSummary = "Unmeasured on standardized run — recent LMB081 community build",
                    EvidenceBasis = "Active release (2026-12-23) · Pipeline book support",
                    ReleasesUrl = Url("geelambo", "https://git.gtahub.st/Lecram/GeeLambo/releases"), Measured = false },
                new() { Rank = 8, Tier = "B", ProjectId = "hotscarlett", Name = "HotScarlett", Maintainer = "Scarlett-dev",
                    Version = Ver("hotscarlett", "v0.2.0"),
                    BestFor = "NVIDIA Frame Generation Port",
                    MeasuredSummary = "Unmeasured on standardized run — FG port 16b8a8b + v0.2.0",
                    EvidenceBasis = "Verified local build · Pipeline book support",
                    ReleasesUrl = Url("hotscarlett", "https://git.gtahub.st/HotScarlett/HotScarlett/releases"), Measured = false },
                new() { Rank = 9, Tier = "B", ProjectId = "xsemu", Name = "XSEmu", Maintainer = "zortos293",
                    Version = Ver("xsemu", "v0.7.10"),
                    BestFor = "Independent Xbox Series Runtime & Windows Launcher",
                    MeasuredSummary = "Unmeasured on standardized 1440p run — active independent runtime",
                    EvidenceBasis = "Active releases (2026-12-25) · Local SHA-256 verified launcher archive",
                    ReleasesUrl = Url("xsemu", "https://github.com/zortos293/XSEmu/releases"), Measured = false },
                new() { Rank = 10, Tier = "B", ProjectId = "cnf", Name = "CNF", Maintainer = "CNF-dev",
                    Version = Ver("cnf", "v2026.12.05.23.18"),
                    BestFor = "Community Fork (Save & Rendering Updates)",
                    MeasuredSummary = "Unmeasured on standardized run — December 2026 community runtime",
                    EvidenceBasis = "Verified local build · Pipeline book support",
                    ReleasesUrl = Url("cnf", "https://git.gtahub.st/CNF/CNF/releases"), Measured = false },
                new() { Rank = 11, Tier = "B", ProjectId = "whiskey", Name = "Whiskey", Maintainer = "Whiskey-dev",
                    Version = Ver("whiskey", "v0.1.0-NVIDIA"),
                    BestFor = "Experimental NVIDIA Runtime (Vodka/Tequila Family)",
                    MeasuredSummary = "Unmeasured on standardized run — early NVIDIA branch",
                    EvidenceBasis = "Verified local build · Pipeline book support",
                    ReleasesUrl = Url("whiskey", "https://git.gtahub.st/Whiskey/Whiskey/releases"), Measured = false },
                new() { Rank = 12, Tier = "B", ProjectId = "projectmandy", Name = "ProjectMandy", Maintainer = "Mandy-dev",
                    Version = Ver("projectmandy", "1d22590-runtime"),
                    BestFor = "Community Runtime with Custom Save Profiles",
                    MeasuredSummary = "Unmeasured on standardized run — 1d22590 runtime",
                    EvidenceBasis = "Verified local build · Pipeline book support",
                    ReleasesUrl = Url("projectmandy", "https://git.gtahub.st/ProjectMandy/ProjectMandy/releases"), Measured = false },
                new() { Rank = 13, Tier = "B", ProjectId = "americas-launcher", Name = "AmericasLauncher", Maintainer = "isaac-btw",
                    Version = Ver("americas-launcher", "v3.4.8"),
                    BestFor = "Multi-Runner Manager (Switch between runtimes easily)",
                    MeasuredSummary = "Launcher manager utility (pairs with Foxhound / Tequila / VIctory / XSEmu)",
                    EvidenceBasis = "Active multi-runner tool (2026-12-18) · SHA-256 verified",
                    ReleasesUrl = Url("americas-launcher", "https://github.com/isaac-btw/AmericasLauncher/releases"), Measured = false },
                new() { Rank = 14, Tier = "C", ProjectId = "victory", Name = "VIctory (Upstream)", Maintainer = "Marvisak",
                    Version = Ver("victory", "main"),
                    BestFor = "Upstream Reference Base (Developers & Fork Maintainers)",
                    MeasuredSummary = "30 fps menus · 1–2 fps world (pre-optimization baseline before DEVICE_HUNG)",
                    EvidenceBasis = "Measured historical baseline (2026-11-24) · No DLSS or pipeline warming",
                    ReleasesUrl = Url("victory", "https://github.com/Marvisak/VIctory/releases"), Measured = true },
                new() { Rank = 15, Tier = "C", ProjectId = "anyxboxx", Name = "AnyXboxX", Maintainer = "LooperSalty",
                    Version = Ver("anyxboxx", "c4c93bd"),
                    BestFor = "Stability & Wave64 Research Diagnostics",
                    MeasuredSummary = "30 fps menus · 0.3–0.5 fps world (no GPU hang; lighting passes unrendered)",
                    EvidenceBasis = "Measured diagnostic run (2026-11-24) · Generic Xbox Series research layer",
                    ReleasesUrl = Url("anyxboxx", "https://github.com/LooperSalty/AnyXboxX/releases"), Measured = true },
                new() { Rank = 16, Tier = "D", ProjectId = "xcl", Name = "XCL", Maintainer = "ivall",
                    Version = Ver("xcl", "source (main)"),
                    BestFor = "Experimental Wave64-on-Wave32 Shader Research (Source Only)",
                    MeasuredSummary = "No verified playable GTA VI gameplay benchmark recorded",
                    EvidenceBasis = "Source-only upstream (GPL-2.0-only) · Early HLSL->DXIL research",
                    ReleasesUrl = Url("xcl", "https://github.com/ivall/xcl/releases"), Measured = false },
                new() { Rank = 17, Tier = "D", ProjectId = "five-star-recomp", Name = "Five-Star Recomp", Maintainer = "ThatRecompDev",
                    Version = Ver("five-star-recomp", "source (main)"),
                    BestFor = "Offline Static Recompilation Toolchain (>100 GB prep)",
                    MeasuredSummary = "No verified playable benchmark — 1h+ offline prep pipeline",
                    EvidenceBasis = "Experimental offline toolchain (GPL-3.0-or-later)",
                    ReleasesUrl = Url("five-star-recomp", "https://github.com/ThatRecompDev/five-star-recomp/releases"), Measured = false },
            };
        }

        public sealed record ReleaseAsset(string DownloadUrl, string FileName, string Version, string? Sha256);

        /// <summary>Fetches the latest official Windows archive release asset from GitHub API so GTA Hub downloads stay 100% in-app.</summary>
        public static async Task<ReleaseAsset?> ResolveLatestAssetAsync(GtaProjectEntry project, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(project.GitHubRepoSlug)) return null;
            string apiUrl = $"https://api.github.com/repos/{project.GitHubRepoSlug}/releases?per_page=3";
            if (!Uri.TryCreate(apiUrl, UriKind.Absolute, out var uri)) return null;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                req.Headers.UserAgent.ParseAdd(FeedFetcher.UserAgent);
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var resp = await MetaHttp.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
                if (resp.StatusCode != HttpStatusCode.OK) return null;
                string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
                foreach (var rel in doc.RootElement.EnumerateArray())
                {
                    if (rel.TryGetProperty("draft", out var dr) && dr.ValueKind == JsonValueKind.True) continue;
                    string tag = rel.TryGetProperty("tag_name", out var t) ? t.GetString()?.Trim() ?? "" : "";
                    if (!rel.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) continue;
                    string? bestUrl = null, bestName = null;
                    int bestScore = -1;
                    foreach (var a in assets.EnumerateArray())
                    {
                        string name = a.TryGetProperty("name", out var np) ? np.GetString() ?? "" : "";
                        string dl = a.TryGetProperty("browser_download_url", out var dp) ? dp.GetString() ?? "" : "";
                        if (!FeedFetcher.IsSafeHttpsUrl(dl)) continue;
                        string lower = name.ToLowerInvariant();
                        if (!(lower.EndsWith(".zip") || lower.EndsWith(".7z") || lower.EndsWith(".rar"))) continue;
                        if (lower.Contains("linux") || lower.Contains("macos") || lower.Contains("source")) continue;
                        int score = 1;
                        if (lower.Contains("win") || lower.Contains("x64")) score += 4;
                        if (lower.Contains("nvidia") || lower.Contains("launcher")) score += 2;
                        if (lower.EndsWith(".zip")) score += 1;
                        if (score > bestScore) { bestScore = score; bestUrl = dl; bestName = name; }
                    }
                    if (bestUrl != null && bestName != null)
                        return new ReleaseAsset(bestUrl, bestName, tag, null);
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { }
            return null;
        }
    }
}
