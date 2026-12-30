// SPDX-License-Identifier: GPL-3.0-or-later
// Background custom-feed sync worker and safe staged game updater:
//   - Sync worker reads enabled SQLite sources, fetches outside locks, commits changes, and emits CatalogUpdated ONLY if changedCount > 0.
//   - Staged game updater downloads to a temp directory, verifies SHA-256 before extraction when provided, backs up user saves
//     to <gameDir>\.backups\<timestamp>\, extracts safely (blocking zip-slip), and publishes throttled DownloadProgress snapshots.
#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public sealed record CatalogSyncSummary(int SourcesChecked, int ChangedCount, List<string> Errors);

    public sealed class DownloadProgressInfo
    {
        public string GameId { get; init; } = "";
        public string Title { get; init; } = "";
        public string CoverPath { get; init; } = "";
        public double Percent { get; set; }
        public long BytesReceived { get; set; }
        public long TotalBytes { get; set; }
        public string Speed { get; set; } = "";
        public string Eta { get; set; } = "";
        public string Stage { get; set; } = "";
        public bool HashVerified { get; set; }
        public bool SafeUpdate { get; set; }
        public bool Paused { get; set; }
        public bool Done { get; set; }
        public string Error { get; set; } = "";
        internal CancellationTokenSource? Cts;
        internal TaskCompletionSource<bool>? Pending;
        public bool NeedsConfirmation => Pending != null;
        public void Confirm() => Pending?.TrySetResult(true);
    }

    public static class CatalogSync
    {
        static readonly HttpClient DownloadHttp = new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            MaxConnectionsPerServer = 16,
            EnableMultipleHttp2Connections = true,
            ConnectTimeout = TimeSpan.FromSeconds(15)
        })
        {
            Timeout = TimeSpan.FromMinutes(15)
        };

        public static event Action<int>? CatalogUpdated;
        public static event Action<DownloadProgressInfo>? DownloadProgress;

        static readonly ConcurrentDictionary<string, DownloadProgressInfo> ActiveTasks = new(StringComparer.OrdinalIgnoreCase);
        static readonly ConcurrentDictionary<string, DownloadProgressInfo> ActiveByDir = new(StringComparer.OrdinalIgnoreCase);

        public static IReadOnlyList<DownloadProgressInfo> SnapshotDownloads() =>
            ActiveTasks.Values.Where(d => !d.Done && d.Error.Length == 0).OrderBy(d => d.Title).ToList();

        public static DownloadProgressInfo? ProgressOf(string gameIdOrTitleKey) =>
            ActiveTasks.TryGetValue(gameIdOrTitleKey, out var d) && !d.Done && d.Error.Length == 0 ? d : null;

        public static void SetPaused(string gameId, bool paused)
        {
            if (ActiveTasks.TryGetValue(gameId, out var d))
            {
                d.Paused = paused;
                DownloadProgress?.Invoke(d);
            }
        }

        public static void SetAllPaused(bool paused)
        {
            foreach (var d in ActiveTasks.Values)
            {
                if (!d.Done && d.Error.Length == 0)
                {
                    d.Paused = paused;
                    DownloadProgress?.Invoke(d);
                }
            }
        }

        public static void CancelDownload(string gameId)
        {
            // Keep ActiveTasks and ActiveByDir reservations until the owning worker finishes cleanup in finally
            if (ActiveTasks.TryGetValue(gameId, out var d))
            {
                try { d.Cts?.Cancel(); } catch (ObjectDisposedException) { }
                d.Stage = "Canceling...";
                DownloadProgress?.Invoke(d);
            }
        }

        public static void RegisterSimulatedProgress(DownloadProgressInfo info)
        {
            ActiveTasks[info.GameId] = info;
            DownloadProgress?.Invoke(info);
        }

        /// <summary>
        /// Syncs all enabled sources in CatalogDb. Never holds DB locks across await.
        /// Fires CatalogUpdated(changedCount) ONLY when changedCount > 0.
        /// </summary>
        public static async Task<CatalogSyncSummary> SyncAllAsync(CatalogDb db, CancellationToken ct = default, bool onlyDue = false,
            Func<CustomSourceRow, CancellationToken, Task<FeedFetchOutcome>?>? browserFeed = null)
        {
            var enabled = await Task.Run(() => db.ListSources().Where(s => s.Enabled &&
                (!onlyDue || !DateTimeOffset.TryParse(s.LastOkAt, out var last) || last <= DateTimeOffset.UtcNow.AddMinutes(-30))).ToList(), ct).ConfigureAwait(false);
            int totalChanged = 0;
            var errors = new List<string>();

            foreach (var src in enabled)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var outcome = await (browserFeed?.Invoke(src, ct) ??
                        FeedFetcher.FetchSourceAsync(src.Url, src.Kind, src.Etag, ct, src.Cursor)).ConfigureAwait(false);
                    if (outcome.NotModified)
                    {
                        await Task.Run(() => db.RecordSyncOk(src.Id, outcome.Etag, null, src.Url, src.Kind), ct).ConfigureAwait(false);
                    }
                    else
                    {
                        int changed = await Task.Run(() => db.CommitFeedSync(src.Id, outcome.Items, outcome.Etag, outcome.Cursor, src.Url, src.Kind), ct).ConfigureAwait(false);
                        totalChanged += changed;
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException or FormatException or System.Text.Json.JsonException or System.Xml.XmlException)
                {
                    if (ct.IsCancellationRequested) throw;
                    string msg = ex.Message;
                    await Task.Run(() => db.RecordSyncError(src.Id, msg, src.Url, src.Kind), CancellationToken.None).ConfigureAwait(false);
                    errors.Add($"{src.Name}: {msg}");
                }
            }

            if (totalChanged > 0) CatalogUpdated?.Invoke(totalChanged);
            return new CatalogSyncSummary(enabled.Count, totalChanged, errors);
        }

        /// <summary>Verifies file SHA-256 against expectedHex (case-insensitive).</summary>
        public static bool VerifySha256(string filePath, string expectedHex, out string actualHex)
        {
            using var fs = File.OpenRead(filePath);
            actualHex = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
            return string.Equals(actualHex, expectedHex.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        static readonly HashSet<string> SaveDirs = new(StringComparer.OrdinalIgnoreCase) { "saves", "save", "userdata", "profiles" };
        static readonly HashSet<string> SaveExts = new(StringComparer.OrdinalIgnoreCase) { ".sav", ".srm", ".eep", ".fla", ".dat" };

        static bool IsReparsePoint(string path) =>
            (File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

        static bool HasReparsePointUnder(string rootDir, string targetPath)
        {
            string fullRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (IsReparsePoint(fullRoot)) return true;
            string? cur = Path.GetFullPath(targetPath);
            while (!string.IsNullOrEmpty(cur) && cur.Length >= fullRoot.Length)
            {
                if (IsReparsePoint(cur)) return true;
                if (string.Equals(cur, fullRoot, StringComparison.OrdinalIgnoreCase)) break;
                cur = Path.GetDirectoryName(cur);
            }
            return false;
        }

        static bool IsProtectedUserPath(string relPath)
        {
            string[] segs = relPath.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length == 0) return false;
            if (segs[0].Equals(".backups", StringComparison.OrdinalIgnoreCase) || SaveDirs.Contains(segs[0])) return true;
            return SaveExts.Contains(Path.GetExtension(segs[^1]));
        }

        /// <summary>Backs up existing user saves from gameDir into &lt;gameDir&gt;\.backups\&lt;unique-stamp&gt;\ before extraction. Skips reparse points.</summary>
        public static string? BackupUserSaves(string gameDir)
        {
            if (!Directory.Exists(gameDir) || IsReparsePoint(gameDir)) return null;
            var targets = new List<string>();
            foreach (string d in Directory.EnumerateDirectories(gameDir))
            {
                if (IsReparsePoint(d)) continue;
                string name = Path.GetFileName(d);
                if (name.Equals(".backups", StringComparison.OrdinalIgnoreCase)) continue;
                if (SaveDirs.Contains(name)) targets.Add(d);
            }
            foreach (string f in Directory.EnumerateFiles(gameDir))
            {
                if (IsReparsePoint(f)) continue;
                if (SaveExts.Contains(Path.GetExtension(f))) targets.Add(f);
            }
            if (targets.Count == 0) return null;

            string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..6];
            string backupsRoot = Path.Combine(gameDir, ".backups");
            string backupDir = Path.Combine(backupsRoot, stamp);
            if (HasReparsePointUnder(gameDir, backupDir))
                throw new InvalidDataException("Refused reparse-point backup destination: " + backupsRoot);
            if (Directory.Exists(backupDir)) throw new IOException("Backup directory already exists: " + backupDir);
            Directory.CreateDirectory(backupDir);
            foreach (string src in targets)
            {
                string dest = Path.Combine(backupDir, Path.GetFileName(src));
                CopyRecursive(src, dest);
            }
            return backupDir;
        }

        static void CopyRecursive(string src, string dest)
        {
            if (IsReparsePoint(src)) return;   // never traverse symlinks or directory junctions
            if (Directory.Exists(src))
            {
                Directory.CreateDirectory(dest);
                foreach (string d in Directory.EnumerateDirectories(src)) CopyRecursive(d, Path.Combine(dest, Path.GetFileName(d)));
                foreach (string f in Directory.EnumerateFiles(src))
                {
                    if (IsReparsePoint(f)) continue;
                    File.Copy(f, Path.Combine(dest, Path.GetFileName(f)), overwrite: false);
                }
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(src, dest, overwrite: false);
            }
        }

        /// <summary>
        /// Validates that a setup destination is either non-existent/empty OR already owned by expectedSlug via
        /// a valid JSON top-level string "slug" property in osf-setup.json. Fails closed on malformed/unreadable JSON
        /// and rejects drive roots.
        /// </summary>
        public static bool IsDestinationOwnedOrEmpty(string destDir, string expectedSlug)
        {
            if (string.IsNullOrWhiteSpace(destDir) || string.IsNullOrWhiteSpace(expectedSlug)) return false;
            try
            {
                string full = Path.GetFullPath(destDir);
                string? root = Path.GetPathRoot(full);
                if (!string.IsNullOrEmpty(root) && string.Equals(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                    return false;
                if (IsReparsePoint(full)) return false;
                if (!Directory.Exists(full)) return true;
                if (!Directory.EnumerateFileSystemEntries(full).Any()) return true;
                string cfgPath = Path.Combine(full, "osf-setup.json");
                if (!File.Exists(cfgPath) || IsReparsePoint(cfgPath)) return false;
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(cfgPath));
                if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return false;
                return doc.RootElement.TryGetProperty("slug", out var slugProp)
                    && slugProp.ValueKind == System.Text.Json.JsonValueKind.String
                    && string.Equals(slugProp.GetString(), expectedSlug, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
            {
                return false;
            }
        }

        static string NormalizeDirKey(string path)
        {
            string full = Path.GetFullPath(path);
            string? root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                return full;
            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        static void EnsureDirectoryTracked(string dir, List<string> createdDirs, HashSet<string> createdDirSet)
        {
            string full = NormalizeDirKey(dir);
            if (Directory.Exists(full)) return;
            var missing = new Stack<string>();
            string? cur = full;
            while (!string.IsNullOrEmpty(cur) && !Directory.Exists(cur))
            {
                missing.Push(cur);
                string? parent = Path.GetDirectoryName(cur);
                if (string.IsNullOrEmpty(parent)) break;
                string normParent = NormalizeDirKey(parent);
                if (string.Equals(normParent, cur, StringComparison.OrdinalIgnoreCase)) break;
                cur = normParent;
            }
            while (missing.Count > 0)
            {
                string toCreate = missing.Pop();
                if (!Directory.Exists(toCreate))
                {
                    Directory.CreateDirectory(toCreate);
                    if (createdDirSet.Add(toCreate))
                        createdDirs.Add(toCreate);
                }
            }
        }

        /// <summary>
        /// Two-phase safe ZIP extraction: validates and extracts the ENTIRE archive into an isolated staging dir first,
        /// blocks zip-slip traversal, symlinks, reparse points in targetDir, and overwrites of user save/backup paths,
        /// then publishes into targetDir (optionally including osf-setup.json atomically) with rollback on error or cancellation.
        /// </summary>
        public static void ExtractZipSafe(string archivePath, string targetDir, CancellationToken ct = default, string? setupConfigJson = null, Action<string>? onBeforePublish = null)
        {
            if (Directory.Exists(targetDir) && IsReparsePoint(targetDir))
                throw new InvalidDataException("Refused reparse-point destination directory: " + targetDir);

            string stageExtract = Path.Combine(Path.GetTempPath(), "osf-extract-" + Guid.NewGuid().ToString("N")[..10]);
            string stageRollback = Path.Combine(Path.GetTempPath(), "osf-rollback-" + Guid.NewGuid().ToString("N")[..10]);
            var stagedFiles = new List<(string CanonRel, string StagedFile)>();
            var seenCanon = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var replacedBackups = new List<(string DestFile, string BackupFile)>();
            var createdFiles = new List<string>();
            var createdDirs = new List<string>();
            var createdDirSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool rollbackFailed = false;

            try
            {
                Directory.CreateDirectory(stageExtract);
                string stageRoot = Path.GetFullPath(stageExtract).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string targetRoot = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

                // Phase 1: Validate & extract every entry into isolated stageExtract (zero writes to targetDir yet)
                using (var zip = ZipFile.OpenRead(archivePath))
                {
                    foreach (var entry in zip.Entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (entry.FullName.Length == 0) continue;
                        if ((entry.ExternalAttributes >> 16 & 0xF000) == 0xA000)
                            throw new InvalidDataException("Refused symlink entry in archive: " + entry.FullName);

                        string rel = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                        string stagedPath = Path.GetFullPath(Path.Combine(stageRoot, rel));
                        if (!stagedPath.StartsWith(stageRoot, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Refused path traversal entry in archive: " + entry.FullName);

                        string targetPath = Path.GetFullPath(Path.Combine(targetRoot, rel));
                        if (!targetPath.StartsWith(targetRoot, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Refused path traversal entry in archive: " + entry.FullName);

                        // Evaluate protected user paths on the CANONICAL relative path (blocking ./saves/..., a/../saves/...)
                        string canonRel = Path.GetRelativePath(targetRoot, targetPath);
                        if (canonRel == "." || canonRel.StartsWith(".."))
                            throw new InvalidDataException("Refused path traversal entry in archive: " + entry.FullName);
                        if (IsProtectedUserPath(canonRel)) continue;

                        if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\"))
                        {
                            Directory.CreateDirectory(stagedPath);
                        }
                        else
                        {
                            if (!seenCanon.Add(canonRel))
                                throw new InvalidDataException("Refused duplicate archive destination: " + canonRel);
                            Directory.CreateDirectory(Path.GetDirectoryName(stagedPath)!);
                            entry.ExtractToFile(stagedPath, overwrite: true);
                            stagedFiles.Add((canonRel, stagedPath));
                        }
                    }
                }

                if (!string.IsNullOrEmpty(setupConfigJson))
                {
                    ct.ThrowIfCancellationRequested();
                    const string cfgRel = "osf-setup.json";
                    string cfgStage = Path.Combine(stageRoot, cfgRel);
                    File.WriteAllText(cfgStage, setupConfigJson);
                    // Replace any archive-supplied osf-setup.json so our setup config is published inside the same rollback boundary
                    stagedFiles.RemoveAll(f => f.CanonRel.Equals(cfgRel, StringComparison.OrdinalIgnoreCase));
                    stagedFiles.Add((cfgRel, cfgStage));
                }

                // Pre-flight reparse-point check across all destination paths before mutating targetDir
                foreach (var (canonRel, _) in stagedFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    string destPath = Path.GetFullPath(Path.Combine(targetRoot, canonRel));
                    if (HasReparsePointUnder(targetDir, destPath))
                        throw new InvalidDataException("Refused reparse-point target path: " + canonRel);
                }

                // Phase 2: Publish staged files (and setupConfigJson if present) into targetDir with rollback tracking
                Directory.CreateDirectory(stageRollback);
                EnsureDirectoryTracked(targetDir, createdDirs, createdDirSet);
                int idx = 0;
                foreach (var (canonRel, stagedFile) in stagedFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    onBeforePublish?.Invoke(canonRel);
                    ct.ThrowIfCancellationRequested();
                    string destPath = Path.GetFullPath(Path.Combine(targetRoot, canonRel));
                    EnsureDirectoryTracked(Path.GetDirectoryName(destPath)!, createdDirs, createdDirSet);
                    if (File.Exists(destPath))
                    {
                        string rbFile = Path.Combine(stageRollback, $"{idx++}.bak");
                        File.Copy(destPath, rbFile, overwrite: true);
                        replacedBackups.Add((destPath, rbFile));
                    }
                    else
                    {
                        createdFiles.Add(destPath);
                    }
                    File.Copy(stagedFile, destPath, overwrite: true);
                }
                ct.ThrowIfCancellationRequested();
            }
            catch
            {
                // Roll back partial publication so targetDir is left clean; preserve stageRollback if any restore fails
                foreach (string created in createdFiles)
                {
                    try { if (File.Exists(created)) File.Delete(created); } catch { rollbackFailed = true; }
                }
                for (int i = replacedBackups.Count - 1; i >= 0; i--)
                {
                    var (destFile, backupFile) = replacedBackups[i];
                    try { if (File.Exists(backupFile)) File.Copy(backupFile, destFile, overwrite: true); } catch { rollbackFailed = true; }
                }
                foreach (string createdDir in createdDirs.OrderByDescending(d => d.Length))
                {
                    try
                    {
                        if (Directory.Exists(createdDir) && !IsReparsePoint(createdDir) && !Directory.EnumerateFileSystemEntries(createdDir).Any())
                            Directory.Delete(createdDir, recursive: false);
                    }
                    catch { rollbackFailed = true; }
                }
                throw;
            }
            finally
            {
                try { if (Directory.Exists(stageExtract)) Directory.Delete(stageExtract, true); } catch { }
                if (!rollbackFailed)
                {
                    try { if (Directory.Exists(stageRollback)) Directory.Delete(stageRollback, true); } catch { }
                }
            }
        }

        static string FormatSpeed(double bps) =>
            bps >= 1_048_576 ? $"{bps / 1_048_576:0.0} MB/s" : bps >= 1024 ? $"{bps / 1024:0} KB/s" : $"{bps:0} B/s";

        static string FormatEta(long secs) =>
            secs >= 60 ? $"{secs / 60}m {secs % 60}s remaining" : $"{Math.Max(0, secs)}s remaining";

        // Discovered files are saved only. Never run them or feed them to the installer.
        public static string SaveDownloadedFile(string staged, string folder, string url)
        {
            if (!FeedFetcher.IsArchiveLink(url)) throw new InvalidDataException("Unsupported file type.");
            var name = Path.GetFileName(Uri.UnescapeDataString(new Uri(url).AbsolutePath));
            if (string.IsNullOrWhiteSpace(name) || ArchivePart.ReservedName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !Path.GetExtension(name).Equals(Path.GetExtension(new Uri(url).AbsolutePath), StringComparison.OrdinalIgnoreCase) ||
                name.Length > 210 || name.Any(ch => char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format))
                throw new InvalidDataException("Invalid download name.");
            var extension = Path.GetExtension(name).ToLowerInvariant();
            Span<byte> header = stackalloc byte[512];
            using (var input = File.OpenRead(staged))
            {
                int count = input.ReadAtLeast(header, header.Length, false);
                var bytes = header[..count];
                bool valid = extension switch
                {
                    ".zip" => bytes.StartsWith("PK\u0003\u0004"u8) || bytes.StartsWith("PK\u0005\u0006"u8),
                    ".rar" => bytes.StartsWith("Rar!\u001a\u0007"u8),
                    ".7z" => bytes.StartsWith(new byte[] { 55, 122, 188, 175, 39, 28 }),
                    ".nsp" or ".nsz" => bytes.StartsWith("PFS0"u8),
                    ".xci" or ".xcz" => count >= 260 && bytes[256..].StartsWith("HEAD"u8),
                    _ => false
                };
                if (!valid) throw new InvalidDataException("No direct file returned. This mirror may require confirmation.");
            }
            if (IsReparsePoint(folder)) throw new IOException("Select a regular downloads folder.");
            string target = Path.Combine(folder, name);
            if (OperatingSystem.IsWindows())
                File.WriteAllText(staged + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            File.Move(staged, target, false);
            return target;
        }

        static async Task ReceiveAsync(string downloadUrl, string stagedArchive, DownloadProgressInfo state,
            CancellationToken ct, int index = 0, int count = 0)
        {
            var (resp, resolvedUrl) = await SendValidatedDownloadWithUrlAsync(downloadUrl, ct).ConfigureAwait(false);
            using (resp)
            {
                if (count > 0 && string.Equals(resp.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase))
                    throw new HostPageException();
                if (resp.StatusCode != System.Net.HttpStatusCode.OK ||
                    resp.Content.Headers.ContentType?.MediaType?.StartsWith("text/", StringComparison.OrdinalIgnoreCase) == true)
                    throw new InvalidDataException("This host returned a page instead of a direct file.");
                long total = resp.Content.Headers.ContentLength ?? 0;

                // Reuse the initial GET as segment zero for large direct files (>= 8 MiB) when the CDN advertises byte ranges.
                // If any mirror throttles concurrent ranges or returns an inconsistent range, fall back cleanly to single-stream download.
                bool parallelFailed = false;
                if (total >= 8 * 1024 * 1024 && resp.Headers.AcceptRanges.Contains("bytes"))
                {
                    try
                    {
                        if (await TryReceiveParallelRangesAsync(resp, resolvedUrl, total, stagedArchive, state, ct, index, count).ConfigureAwait(false))
                        {
                            DownloadProgress?.Invoke(state);
                            return;
                        }
                    }
                    catch (Exception) when (!ct.IsCancellationRequested)
                    {
                        parallelFailed = true;
                        try { if (File.Exists(stagedArchive)) File.Delete(stagedArchive); } catch { }
                    }
                }

                HttpResponseMessage streamResp = resp;
                HttpResponseMessage? retryResp = null;
                if (parallelFailed)
                {
                    (retryResp, _) = await SendValidatedDownloadWithUrlAsync(downloadUrl, ct).ConfigureAwait(false);
                    streamResp = retryResp;
                    if (count > 0 && string.Equals(streamResp.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase))
                    {
                        retryResp.Dispose();
                        throw new HostPageException();
                    }
                    if (streamResp.StatusCode != System.Net.HttpStatusCode.OK ||
                        streamResp.Content.Headers.ContentType?.MediaType?.StartsWith("text/", StringComparison.OrdinalIgnoreCase) == true)
                    {
                        retryResp.Dispose();
                        throw new InvalidDataException("This host returned a page instead of a direct file.");
                    }
                    total = streamResp.Content.Headers.ContentLength ?? total;
                }

                using (retryResp)
                {
                    long downloaded = 0;
                    state.BytesReceived = 0;
                    state.TotalBytes = total;
                    var sw = Stopwatch.StartNew();
                    long lastEmitMs = -1000;
                    const int bufSize = 524288;

                    await using (var from = await streamResp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                        await using (var to = new FileStream(stagedArchive, FileMode.Create, FileAccess.Write, FileShare.None, bufSize, true))
                    {
                        var buf = new byte[bufSize];
                        int n;
                        while ((n = await from.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                        {
                            while (state.Paused) await Task.Delay(150, ct).ConfigureAwait(false);
                            await to.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                            downloaded += n;
                            state.BytesReceived = downloaded;
                            if (sw.ElapsedMilliseconds - lastEmitMs >= 120)
                            {
                                double bps = downloaded / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                                state.Percent = (index + (total > 0 ? Math.Min(1d, (double)downloaded / total) : .4)) * (count > 0 ? 96d / count : .75 * 100);
                                state.Speed = FormatSpeed(bps);
                                state.Eta = total > downloaded && bps > 0 ? FormatEta((long)((total - downloaded) / bps)) : "Downloading...";
                                DownloadProgress?.Invoke(state);
                                lastEmitMs = sw.ElapsedMilliseconds;
                            }
                        }
                    }

                    if (downloaded == 0 || total > 0 && downloaded != total)
                        throw new InvalidDataException("Empty or incomplete file.");
                }
            }
        }

        static async Task<bool> TryReceiveParallelRangesAsync(HttpResponseMessage original, string resolvedUrl, long total, string stagedArchive,
            DownloadProgressInfo state, CancellationToken ct, int index, int count)
        {
            // Cap parallel connections at 4 (2 for smaller files) so file hosts do not throttle segments with 429/inconsistent ranges.
            int segments = total >= 64L * 1024 * 1024 ? 4 : 2;
            var tag = original.Headers.ETag;
            var modified = original.Content.Headers.LastModified;
            if (original.Content.Headers.ContentEncoding.Count != 0) return false;
            void SetRange(HttpRequestMessage request, long start, long end)
            {
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(start, end);
                if (tag is { IsWeak: false }) request.Headers.IfRange = new(tag);
                else if (modified.HasValue) request.Headers.IfRange = new(modified.Value);
            }
            bool Matches(HttpResponseMessage response, long start, long end)
            {
                var h = response.Content.Headers;
                var range = h.ContentRange;
                return response.StatusCode == System.Net.HttpStatusCode.PartialContent &&
                    range != null && range.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) &&
                    range.From == start && range.To == end && range.Length == total &&
                    (h.ContentLength == null || h.ContentLength == end - start + 1) &&
                    h.ContentEncoding.Count == 0 &&
                    (tag == null || response.Headers.ETag == null || response.Headers.ETag.Equals(tag)) &&
                    (modified == null || h.LastModified == null || modified == h.LastModified);
            }
            const int bufSize = 524288;
            long segSize = (total + segments - 1) / segments;

            // Probe segment 1 first to prove the host actually honors Range with 206 PartialContent before committing
            long probeStart = segSize;
            long probeEnd = Math.Min(total - 1, probeStart + segSize - 1);
            if (probeStart >= total) return false;

            HttpResponseMessage? probeResp = null;
            try
            {
                using var probeReq = new HttpRequestMessage(HttpMethod.Get, resolvedUrl);
                probeReq.Headers.UserAgent.ParseAdd(FeedFetcher.UserAgent);
                SetRange(probeReq, probeStart, probeEnd);
                probeResp = await DownloadHttp.SendAsync(probeReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!Matches(probeResp, probeStart, probeEnd))
                {
                    probeResp.Dispose();
                    return false;
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                probeResp?.Dispose();
                return false;
            }

            using var probeLease = probeResp;
            using var siblings = CancellationTokenSource.CreateLinkedTokenSource(ct);
            long downloaded = 0;
            var sw = Stopwatch.StartNew();
            long lastEmitMs = -1000;
            using var handle = File.OpenHandle(stagedArchive, FileMode.Create, FileAccess.Write, FileShare.None, FileOptions.Asynchronous);
            RandomAccess.SetLength(handle, total);

            async Task PumpSegmentAsync(int seg, HttpResponseMessage? preOpened)
            {
                var segmentToken = siblings.Token;
                long start = seg * segSize;
                long end = Math.Min(total - 1, start + segSize - 1);
                if (start > end) { preOpened?.Dispose(); return; }
                HttpResponseMessage? segResp = preOpened;
                try
                {
                    if (segResp == null)
                    {
                        for (int attempt = 0; attempt < 3; attempt++)
                        {
                            using var req = new HttpRequestMessage(HttpMethod.Get, resolvedUrl);
                            req.Headers.UserAgent.ParseAdd(FeedFetcher.UserAgent);
                            SetRange(req, start, end);
                            var candidate = await DownloadHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, segmentToken).ConfigureAwait(false);
                            if (Matches(candidate, start, end)) { segResp = candidate; break; }
                            candidate.Dispose();
                            if (attempt < 2) await Task.Delay(350 * (attempt + 1), segmentToken).ConfigureAwait(false);
                        }
                        if (segResp == null)
                            throw new InvalidDataException($"Host returned an inconsistent file range for segment {seg}.");
                    }
                    long pos = start;
                    long expected = end - start + 1;
                    long got = 0;
                    var buf = new byte[bufSize];
                    await using var stream = await segResp.Content.ReadAsStreamAsync(segmentToken).ConfigureAwait(false);
                    int n;
                    while (got < expected && (n = await stream.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, expected - got)), segmentToken).ConfigureAwait(false)) > 0)
                    {
                        while (state.Paused) await Task.Delay(150, segmentToken).ConfigureAwait(false);
                        await RandomAccess.WriteAsync(handle, buf.AsMemory(0, n), pos, segmentToken).ConfigureAwait(false);
                        pos += n;
                        got += n;
                        long cur = Interlocked.Add(ref downloaded, n);
                        long nowMs = sw.ElapsedMilliseconds;
                        long prevMs = Interlocked.Read(ref lastEmitMs);
                        if (nowMs - prevMs >= 120 && Interlocked.CompareExchange(ref lastEmitMs, nowMs, prevMs) == prevMs)
                        {
                            double bps = cur / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                            state.Percent = (index + Math.Min(1d, (double)cur / total)) * (count > 0 ? 96d / count : .75 * 100);
                            state.BytesReceived = cur;
                            state.TotalBytes = total;
                            state.Speed = FormatSpeed(bps);
                            state.Eta = total > cur && bps > 0 ? FormatEta((long)((total - cur) / bps)) : "Downloading...";
                            DownloadProgress?.Invoke(state);
                        }
                    }
                    if (got != expected)
                        throw new InvalidDataException($"Incomplete range segment {seg} ({got}/{expected} bytes).");
                }
                catch { siblings.Cancel(); throw; }
                finally { segResp?.Dispose(); }
            }

            try
            {
                var tasks = new Task[segments];
                for (int s = 0; s < segments; s++)
                    tasks[s] = PumpSegmentAsync(s, s == 0 ? original : s == 1 ? probeResp : null);
                probeResp = null;
                await Task.WhenAll(tasks).ConfigureAwait(false);
                return Interlocked.Read(ref downloaded) == total;
            }
            catch (Exception)
            {
                probeResp?.Dispose();
                throw;
            }
        }

        sealed class HostPageException : IOException
        {
            public HostPageException() : base("This mirror requires confirmation.") { }
        }

        static bool IsPage(string path)
        {
            using var input = File.OpenRead(path);
            if (input.Length == 0) throw new InvalidDataException("The download is empty.");
            var head = new byte[512];
            int size = input.ReadAtLeast(head, head.Length, false);
            string text = System.Text.Encoding.UTF8.GetString(head, 0, size).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
            return text.StartsWith("<html", StringComparison.OrdinalIgnoreCase) || text.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase);
        }

        public static async Task<string> DownloadPartsAsync(CatalogDb? db, string gameId, string title, string cover,
            ArchivePart[] selected, bool unpack, string downloads, string? digest = null, CancellationToken ct = default,
            Func<ArchivePart, string, CancellationToken, Func<long, long, bool>, Task>? confirm = null,
            bool batchConfirmed = false, long? mirrorEntryId = null, ListingPlan? listing = null)
        {
            if (selected.Length == 0) throw new InvalidOperationException("Select some files.");
            listing?.ValidateSelection(selected);
            var groups = listing?.Combined == true ? new List<ArchivePart[]> { selected } : ArchivePart.Group(selected.Select(p => p.Link));
            if (groups.Count != 1 || groups[0].Length != selected.Length) throw new InvalidDataException("Select a single archive from one source.");
            var parts = groups[0];
            if (unpack && listing == null) ArchivePart.Validate(parts);
            var first = parts[0];
            string key = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
                gameId + "\n" + first.Link.IdnHost + "\n" + first.Set + (listing?.Combined == true ? "\n" + string.Join(",", parts.Select(p => p.Link.IdnHost)) : ""))))[..12];
            string folder = Path.Combine(downloads, FeedFetcher.SafeFolderSlug(title, 1) + "-" + key);
            if (IsReparsePoint(downloads) || IsReparsePoint(folder)) throw new IOException("Use a regular downloads folder.");
            string ready = Path.Combine(folder, "Unpacked");
            if (unpack && Directory.Exists(ready)) throw new IOException("Already unpacked. Open the downloads folder.");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var state = new DownloadProgressInfo { GameId = gameId, Title = title, CoverPath = cover, Cts = cts };
            if (!ActiveTasks.TryAdd(gameId, state)) throw new InvalidOperationException("Already downloading this game.");
            try
            {
                Directory.CreateDirectory(folder);
                var paths = new List<string>();
                for (int i = 0; i < parts.Length; i++)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    var part = parts[i];
                    string path = Path.Combine(folder, part.Name);
                    if (IsReparsePoint(path)) throw new IOException("Unexpected file link in downloads.");
                    string stamp = path + ":FriendsSource";
                    string identity = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(part.Link.AbsoluteUri)));
                    paths.Add(path);
                    if (File.Exists(path))
                    {
                        if (File.ReadAllText(stamp) != identity + ":" + new FileInfo(path).Length)
                            throw new IOException("File already exists and does not match this source.");
                        if (digest != null && parts.Length == 1 && !VerifySha256(path, digest, out _))
                            throw new InvalidDataException("Checksum mismatch in the existing download.");
                        continue;
                    }
                    state.Stage = $"Part {i+1}/{parts.Length} · {first.Link.Host}";
                    state.Percent = 96d * i / parts.Length;
                    state.BytesReceived = 0;
                    state.TotalBytes = 0;
                    DownloadProgress?.Invoke(state);
                    string temp = path + "." + Guid.NewGuid().ToString("N") + ".partial";
                    try
                    {
                        try
                        {
                            // Interactive mirrors need a browser session and may reject a preliminary GET.
                            if (confirm != null && part.BrowserMirror != null && FeedFetcher.IsSafeDownloadUrl(part.Link.AbsoluteUri))
                                throw new HostPageException();
                            await ReceiveAsync(part.Link.AbsoluteUri, temp, state, cts.Token, i, parts.Length).ConfigureAwait(false);
                            if (IsPage(temp)) throw new HostPageException();
                        }
                        catch (HostPageException) when (confirm != null)
                        {
                            File.Delete(temp);
                            state.Stage = $"Confirm {i + 1} of {parts.Length} on {part.Link.Host}";
                            state.Speed = state.Eta = "";
                            while (state.Paused) await Task.Delay(150, cts.Token).ConfigureAwait(false);
                            if (!batchConfirmed)
                            {
                                var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                                state.Pending = pending;
                                DownloadProgress?.Invoke(state);
                                try { await pending.Task.WaitAsync(cts.Token).ConfigureAwait(false); }
                                finally { state.Pending = null; }
                                batchConfirmed = true;
                            }
                            state.Stage = $"Waiting for {part.Link.Host} · {i+1}/{parts.Length}";
                            DownloadProgress?.Invoke(state);
                            var sw = new Stopwatch();
                            bool Report(long bytes, long total)
                            {
                                if (state.Paused) sw.Stop(); else sw.Start();
                                double bps = bytes / Math.Max(0.1, sw.Elapsed.TotalSeconds);
                                double fraction = total > 0 ? Math.Clamp((double)bytes / total, 0, 1) : 0;
                                state.Percent = (i + fraction) * 96d / parts.Length;
                                state.BytesReceived = bytes;
                                state.TotalBytes = total;
                                string progress = total > 0 ? $"{fraction:P0} · " : "";
                                state.Stage = $"Part {i+1}/{parts.Length} · {progress}{bytes / 1048576d:N1} MB";
                                state.Speed = state.Paused ? "Paused" : FormatSpeed(bps);
                                state.Eta = !state.Paused && total > bytes && bps > 0 ? FormatEta((long)((total - bytes) / bps)) : "";
                                DownloadProgress?.Invoke(state);
                                return state.Paused;
                            }
                            await confirm(part, temp, cts.Token, Report).ConfigureAwait(false);
                            cts.Token.ThrowIfCancellationRequested();
                            if (IsPage(temp)) throw new InvalidDataException("The host did not provide a file. Try another mirror.");
                        }
                        if (digest != null && parts.Length == 1 && !VerifySha256(temp, digest, out _))
                            throw new InvalidDataException("Checksum mismatch.");
                        File.WriteAllText(temp + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
                        File.WriteAllText(temp + ":FriendsSource", identity + ":" + new FileInfo(temp).Length);
                        File.Move(temp, path, false);
                    }
                    catch (Exception ex) when (db?.MirrorCacheEnabled == true && mirrorEntryId.HasValue &&
                        (ex is HttpRequestException or HostPageException or InvalidDataException ||
                         ex is OperationCanceledException && !cts.IsCancellationRequested))
                    {
                        try { db.MarkMirrorFailed(mirrorEntryId.Value, part.Link); }
                        catch (InvalidOperationException) { }
                        throw;
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                }
                if (unpack)
                {
                    state.Stage = "Unpacking " + parts.Length + (parts.Length == 1 ? " file" : " parts");
                    state.Percent = 98;
                    state.Speed = state.Eta = "";
                    DownloadProgress?.Invoke(state);
                    await Task.Run(() => ArchiveReader.Unpack(paths.ToArray(), ready, cts.Token, () =>
                    {
                        while (state.Paused) { cts.Token.ThrowIfCancellationRequested(); Thread.Sleep(120); }
                    }, listing == null ? null : first), cts.Token).ConfigureAwait(false);
                }
                state.Percent = 100;
                state.Done = true;
                db?.AddDownloadHistory(gameId, title, (unpack ? "Unpacked" : "Downloaded") + $" ({parts.Length}) from " +
                    (listing?.Combined == true ? string.Join(" + ", parts.Select(p => p.Link.Host).Distinct()) : first.Link.Host) +
                    (listing?.CoverageWarning is string warning ? " · " + warning : ""));
                CatalogUpdated?.Invoke(1);
                return unpack ? ready : folder;
            }
            finally
            {
                state.Done = true;
                ActiveTasks.TryRemove(new KeyValuePair<string, DownloadProgressInfo>(gameId, state));
                DownloadProgress?.Invoke(state);
            }
        }

        static async Task<HttpResponseMessage> SendValidatedDownloadAsync(string startUrl, CancellationToken ct) =>
            (await SendValidatedDownloadWithUrlAsync(startUrl, ct).ConfigureAwait(false)).Response;

        static async Task<(HttpResponseMessage Response, string ResolvedUrl)> SendValidatedDownloadWithUrlAsync(string startUrl, CancellationToken ct)
        {
            string current = startUrl;
            for (int hop = 0; hop <= 5; hop++)
            {
                if (!FeedFetcher.IsSafeDownloadUrl(current, allowLoopbackHttp: false))
                    throw new InvalidOperationException("Choose a supported HTTPS download link.");
                using var req = new HttpRequestMessage(HttpMethod.Get, current);
                req.Headers.UserAgent.ParseAdd(FeedFetcher.UserAgent);
                var resp = await DownloadHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                int code = (int)resp.StatusCode;
                if (code is >= 301 and <= 308 && resp.Headers.Location is { } loc)
                {
                    Uri next = loc.IsAbsoluteUri ? loc : new Uri(new Uri(current), loc);
                    resp.Dispose();
                    current = next.AbsoluteUri;
                    continue;
                }
                if (!resp.IsSuccessStatusCode)
                {
                    using (resp)
                    {
                        if (code == 429) throw new IOException("Download rate limit reached. Wait before retrying or choose another mirror.");
                        resp.EnsureSuccessStatusCode();
                    }
                }
                return (resp, current);
            }
            throw new HttpRequestException("Too many redirects while downloading update.");
        }

        /// <summary>
        /// Stages download to temp dir, verifies SHA-256 when provided, backs up saves to .backups,
        /// extracts safely into gameDir (with two-phase rollback & reparse-point checks), records history in SQLite,
        /// and emits throttled DownloadProgress events. Enforces one concurrent operation per game and per destination folder.
        /// </summary>
        public static async Task<string?> ApplyGameUpdateAsync(
            CatalogDb? db,
            string gameId,
            string title,
            string coverPath,
            string downloadUrl,
            string? expectedSha256,
            string gameDir,
            CancellationToken externalCt = default,
            string? setupConfigJson = null,
            string? requireOwnedSlug = null,
            bool downloadOnly = false)
        {
            if (!FeedFetcher.IsSafeDownloadUrl(downloadUrl, allowLoopbackHttp: false))
                throw new InvalidOperationException("Download URL must use HTTPS.");
            if (string.IsNullOrWhiteSpace(gameDir))
                throw new ArgumentException("Destination directory is required.", nameof(gameDir));
            string fullDir = Path.GetFullPath(gameDir);
            string? driveRoot = Path.GetPathRoot(fullDir);
            string canonicalDir = (!string.IsNullOrEmpty(driveRoot) && string.Equals(fullDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), driveRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                ? throw new InvalidOperationException("Refused to install directly into drive root.")
                : fullDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
            var state = new DownloadProgressInfo
            {
                GameId = gameId,
                Title = title,
                CoverPath = coverPath,
                Percent = 0,
                Speed = "0 KB/s",
                Eta = "Starting...",
                Stage = downloadOnly ? "Downloading file" : "Downloading Native PC Executable",
                SafeUpdate = !string.IsNullOrWhiteSpace(expectedSha256),
                Cts = cts
            };
            if (!ActiveTasks.TryAdd(gameId, state))
                throw new InvalidOperationException($"An update or setup for {title} is already in progress.");
            string reservation = downloadOnly ? Path.Combine(canonicalDir, Path.GetFileName(Uri.UnescapeDataString(new Uri(downloadUrl).AbsolutePath))) : canonicalDir;
            if (!ActiveByDir.TryAdd(reservation, state))
            {
                ActiveTasks.TryRemove(new KeyValuePair<string, DownloadProgressInfo>(gameId, state));
                throw new InvalidOperationException($"Another installation is already writing to {canonicalDir}.");
            }

            string? stageDir = null;
            try
            {
                DownloadProgress?.Invoke(state);
                if (downloadOnly && IsReparsePoint(canonicalDir)) throw new IOException("Select a regular downloads folder.");
                stageDir = Path.Combine(downloadOnly ? canonicalDir : Path.GetTempPath(), "osf-stage-" + Guid.NewGuid().ToString("N"));
                string stagedArchive = Path.Combine(stageDir, "update.zip");
                Directory.CreateDirectory(stageDir);
                await ReceiveAsync(downloadUrl, stagedArchive, state, cts.Token).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(expectedSha256))
                {
                    state.Percent = 80;
                    state.Stage = "Verifying SHA-256 Checksum";
                    state.Speed = "—";
                    state.Eta = "Verifying...";
                    DownloadProgress?.Invoke(state);
                    bool ok = await Task.Run(() => VerifySha256(stagedArchive, expectedSha256!, out _), cts.Token).ConfigureAwait(false);
                    if (!ok) throw new InvalidDataException("SHA-256 checksum mismatch: aborted before modifying live folder.");
                    state.HashVerified = true;
                }

                if (downloadOnly)
                {
                    var saved = SaveDownloadedFile(stagedArchive, canonicalDir, downloadUrl);
                    state.Percent = 100;
                    state.Stage = "Downloaded";
                    state.Done = true;
                    DownloadProgress?.Invoke(state);
                    if (db != null)
                    {
                        db.AddDownloadHistory(gameId, title, "Downloaded " + Path.GetFileName(saved));
                        CatalogUpdated?.Invoke(1);
                    }
                    return saved;
                }

                state.Percent = 88;
                state.Stage = "Backing Up Saves & Extracting";
                state.Eta = "Extracting...";
                DownloadProgress?.Invoke(state);

                string? backup = await Task.Run(() =>
                {
                    cts.Token.ThrowIfCancellationRequested();
                    if (!string.IsNullOrEmpty(requireOwnedSlug) && !IsDestinationOwnedOrEmpty(canonicalDir, requireOwnedSlug))
                        throw new InvalidOperationException("Destination folder is not empty and does not belong to this game.");
                    string? bk = BackupUserSaves(canonicalDir);
                    ExtractZipSafe(stagedArchive, canonicalDir, cts.Token, setupConfigJson);
                    return bk;
                }, cts.Token).ConfigureAwait(false);

                state.Percent = 100;
                state.Stage = state.HashVerified ? "Installed & Hash Verified" : "Installed";
                state.Eta = "Done";
                state.Done = true;
                DownloadProgress?.Invoke(state);

                if (db != null)
                {
                    await Task.Run(() => db.AddDownloadHistory(gameId, title, state.HashVerified ? "Installed & Hash Verified" : "Installed"), CancellationToken.None).ConfigureAwait(false);
                    CatalogUpdated?.Invoke(1);
                }
                return backup;
            }
            catch (Exception ex)
            {
                state.Error = ex.Message;
                state.Done = true;
                DownloadProgress?.Invoke(state);
                throw;
            }
            finally
            {
                ActiveTasks.TryRemove(new KeyValuePair<string, DownloadProgressInfo>(gameId, state));
                ActiveByDir.TryRemove(new KeyValuePair<string, DownloadProgressInfo>(reservation, state));
                try { if (!string.IsNullOrEmpty(stageDir) && Directory.Exists(stageDir)) Directory.Delete(stageDir, true); } catch { }
            }
        }
    }
}
