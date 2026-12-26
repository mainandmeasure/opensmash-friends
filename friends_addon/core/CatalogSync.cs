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
        public string Speed { get; set; } = "";
        public string Eta { get; set; } = "";
        public string Stage { get; set; } = "";
        public bool HashVerified { get; set; }
        public bool SafeUpdate { get; set; }
        public bool Paused { get; set; }
        public bool Done { get; set; }
        public string Error { get; set; } = "";
        internal CancellationTokenSource? Cts;
    }

    public static class CatalogSync
    {
        static readonly HttpClient DownloadHttp = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromMinutes(5)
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
        public static async Task<CatalogSyncSummary> SyncAllAsync(CatalogDb db, CancellationToken ct = default)
        {
            var enabled = await Task.Run(() => db.ListSources().Where(s => s.Enabled).ToList(), ct).ConfigureAwait(false);
            int totalChanged = 0;
            var errors = new List<string>();

            foreach (var src in enabled)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var outcome = await FeedFetcher.FetchSourceAsync(src.Url, src.Kind, src.Etag, ct).ConfigureAwait(false);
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

        static async Task<HttpResponseMessage> SendValidatedDownloadAsync(string startUrl, CancellationToken ct)
        {
            string current = startUrl;
            for (int hop = 0; hop <= 5; hop++)
            {
                if (!FeedFetcher.IsSafeDownloadUrl(current, allowLoopbackHttp: false))
                    throw new InvalidOperationException("Download URL must use HTTPS.");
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
                resp.EnsureSuccessStatusCode();
                return resp;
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
            string? requireOwnedSlug = null)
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
                Stage = "Downloading Native PC Executable",
                SafeUpdate = !string.IsNullOrWhiteSpace(expectedSha256),
                Cts = cts
            };
            if (!ActiveTasks.TryAdd(gameId, state))
                throw new InvalidOperationException($"An update or setup for {title} is already in progress.");
            if (!ActiveByDir.TryAdd(canonicalDir, state))
            {
                ActiveTasks.TryRemove(new KeyValuePair<string, DownloadProgressInfo>(gameId, state));
                throw new InvalidOperationException($"Another installation is already writing to {canonicalDir}.");
            }

            string? stageDir = null;
            try
            {
                DownloadProgress?.Invoke(state);
                stageDir = Path.Combine(Path.GetTempPath(), "osf-stage-" + Guid.NewGuid().ToString("N")[..10]);
                string stagedArchive = Path.Combine(stageDir, "update.zip");
                Directory.CreateDirectory(stageDir);
                using var resp = await SendValidatedDownloadAsync(downloadUrl, cts.Token).ConfigureAwait(false);

                long total = resp.Content.Headers.ContentLength ?? 0;
                long downloaded = 0;
                var sw = Stopwatch.StartNew();
                long lastEmitMs = -1000;

                await using (var from = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false))
                await using (var to = new FileStream(stagedArchive, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
                {
                    var buf = new byte[65536];
                    int n;
                    while ((n = await from.ReadAsync(buf, cts.Token).ConfigureAwait(false)) > 0)
                    {
                        while (state.Paused) await Task.Delay(150, cts.Token).ConfigureAwait(false);
                        await to.WriteAsync(buf.AsMemory(0, n), cts.Token).ConfigureAwait(false);
                        downloaded += n;
                        if (sw.ElapsedMilliseconds - lastEmitMs >= 120)
                        {
                            double bps = downloaded / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                            state.Percent = total > 0 ? Math.Min(75.0, downloaded * 75.0 / total) : 35.0;
                            state.Speed = FormatSpeed(bps);
                            state.Eta = total > downloaded && bps > 0 ? FormatEta((long)((total - downloaded) / bps)) : "Downloading...";
                            DownloadProgress?.Invoke(state);
                            lastEmitMs = sw.ElapsedMilliseconds;
                        }
                    }
                }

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
                ActiveByDir.TryRemove(new KeyValuePair<string, DownloadProgressInfo>(canonicalDir, state));
                try { if (!string.IsNullOrEmpty(stageDir) && Directory.Exists(stageDir)) Directory.Delete(stageDir, true); } catch { }
            }
        }
    }
}
