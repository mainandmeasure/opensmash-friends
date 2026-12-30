// SPDX-License-Identifier: GPL-3.0-or-later
// Automatic, verified OTA runtime patching for OpenSmash (e.g. 0.6.3 Direct P2P build\ssbu.exe).
// Manifest lives inside friends_addon\core\config\runtime_patch.json (covered by files.txt + ECDSA P-256 update.sig).
// Never runs during gameplay, never clobbers unknown/newer runtimes, always backs up first, and verifies exact size + SHA-256.
#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public static class RuntimePatch
    {
        public sealed record Spec(string Id, string RelativeTarget, string BaselineSha256, string PatchedSha256, long Size, string Url);

        public static Spec? LoadSpec(string addon)
        {
            if (string.IsNullOrWhiteSpace(addon)) return null;
            string path = Path.Combine(addon, "core", "config", "runtime_patch.json");
            if (!File.Exists(path)) return null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var r = doc.RootElement;
                string id = r.GetProperty("id").GetString() ?? "";
                string rel = r.GetProperty("relativeTarget").GetString() ?? "";
                string baseSha = (r.GetProperty("baselineSha256").GetString() ?? "").ToUpperInvariant();
                string patchSha = (r.GetProperty("patchedSha256").GetString() ?? "").ToUpperInvariant();
                long size = r.GetProperty("size").GetInt64();
                string url = r.GetProperty("url").GetString() ?? "";
                if (id.Length == 0 || rel.Length == 0 || baseSha.Length != 64 || patchSha.Length != 64 || size <= 0 || size > 64L << 20 || !url.StartsWith("https://github.com/", StringComparison.Ordinal))
                    return null;
                return new Spec(id, rel, baseSha, patchSha, size, url);
            }
            catch { return null; }
        }

        public static string Sha256File(string file)
        {
            using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Convert.ToHexString(SHA256.HashData(s));
        }

        static bool IsTargetRunning(string targetExe)
        {
            string name = Path.GetFileNameWithoutExtension(targetExe);
            foreach (var p in Process.GetProcessesByName(name))
            {
                using (p)
                {
                    try { if (!p.HasExited) return true; } catch { }
                }
            }
            return false;
        }

        /// <summary>
        /// Checks and applies the verified runtime patch if the live binary matches baselineSha256.
        /// Returns: "patched", "already", "skip-mismatch", "skip-running", "skip-missing", or error string.
        /// </summary>
        public static async Task<string> ApplyIfNeededAsync(string openSmashRoot, string addon, CancellationToken stop)
        {
            var spec = LoadSpec(addon);
            if (spec == null || string.IsNullOrWhiteSpace(openSmashRoot)) return "skip-missing";
            string target = Path.GetFullPath(Path.Combine(openSmashRoot, spec.RelativeTarget));
            string rootFull = Path.GetFullPath(openSmashRoot).TrimEnd('\\') + "\\";
            if (!target.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(target))
                return "skip-missing";

            string currentSha = Sha256File(target);
            if (string.Equals(currentSha, spec.PatchedSha256, StringComparison.OrdinalIgnoreCase))
                return "already";
            if (!string.Equals(currentSha, spec.BaselineSha256, StringComparison.OrdinalIgnoreCase))
                return "skip-mismatch";
            if (IsTargetRunning(target))
                return "skip-running";

            string stageDir = Path.Combine(openSmashRoot, "backups", "stage-" + spec.Id);
            string part = Path.Combine(stageDir, "ssbu.exe.part");
            Directory.CreateDirectory(stageDir);

            using (var http = Ota.Http())
            using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await Ota.Get(http, spec.Url, spec.Size, fs, null, stop).ConfigureAwait(false);
            }

            if (new FileInfo(part).Length != spec.Size || !string.Equals(Sha256File(part), spec.PatchedSha256, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(part); } catch { }
                return "error:downloaded-hash-mismatch";
            }

            if (IsTargetRunning(target))
            {
                try { File.Delete(part); } catch { }
                return "skip-running";
            }

            string backupDir = Path.Combine(openSmashRoot, "backups", "pre-" + spec.Id);
            Directory.CreateDirectory(backupDir);
            string backupFile = Path.Combine(backupDir, Path.GetFileName(target));
            if (!File.Exists(backupFile))
                File.Copy(target, backupFile, overwrite: false);

            File.Replace(part, target, null, ignoreMetadataErrors: true);
            try { Directory.Delete(stageDir, true); } catch { }
            return "patched";
        }
    }

    public sealed partial class Engine
    {
        bool _runtimePatchDone;
        bool _runtimePatchRunning;
        DateTime _runtimePatchAt = DateTime.UtcNow + TimeSpan.FromSeconds(5);

        void TickRuntimePatch()
        {
            if (_runtimePatchDone || _runtimePatchRunning || Addon.Length == 0 || _root.Length == 0) return;
            if (Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_UPDATE") == "off") { _runtimePatchDone = true; return; }
            if (DateTime.UtcNow < _runtimePatchAt || OpenSmashRuns()) return;
            _runtimePatchRunning = true;
            _runtimePatchAt = DateTime.UtcNow + TimeSpan.FromMinutes(5);
            string root = _root, addon = Addon;
            _ = Task.Run(async () =>
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                    string res = await RuntimePatch.ApplyIfNeededAsync(root, addon, cts.Token).ConfigureAwait(false);
                    if (res is "patched" or "already" or "skip-mismatch") _runtimePatchDone = true;
                    if (res == "patched") Note("OpenSmash 0.6.3 Direct P2P patch installed automatically.");
                }
                catch (Exception e) { Note("runtime patch deferred: " + e.Message); }
                finally { _runtimePatchRunning = false; }
            });
        }
    }
}
