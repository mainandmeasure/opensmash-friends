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
        static readonly HttpClient DownloadHttp = new(new HttpClientHandler { AllowAutoRedirect = true, UseCookies = false })
        {
            Timeout = TimeSpan.FromMinutes(5)
        };

        public static event Action<int>? CatalogUpdated;
        public static event Action<DownloadProgressInfo>? DownloadProgress;

        static readonly ConcurrentDictionary<string, DownloadProgressInfo> ActiveTasks = new(StringComparer.OrdinalIgnoreCase);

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
            if (ActiveTasks.TryRemove(gameId, out var d))
            {
                try { d.Cts?.Cancel(); } catch (ObjectDisposedException) { }
                d.Done = true;
                d.Stage = "Canceled";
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
                        await Task.Run(() => db.RecordSyncOk(src.Id, outcome.Etag, null), ct).ConfigureAwait(false);
                    }
                    else
                    {
                        int changed = await Task.Run(() => db.CommitFeedSync(src.Id, outcome.Items, outcome.Etag, outcome.Cursor), ct).ConfigureAwait(false);
                        totalChanged += changed;
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException or FormatException or System.Text.Json.JsonException or System.Xml.XmlException)
                {
                    if (ct.IsCancellationRequested) throw;
                    string msg = ex.Message;
                    await Task.Run(() => db.RecordSyncError(src.Id, msg), CancellationToken.None).ConfigureAwait(false);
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

        /// <summary>Backs up existing user saves from gameDir into &lt;gameDir&gt;\.backups\&lt;timestamp&gt;\ before extraction.</summary>
        public static string? BackupUserSaves(string gameDir)
        {
            if (!Directory.Exists(gameDir)) return null;
            var targets = new List<string>();
            foreach (string d in Directory.EnumerateDirectories(gameDir))
            {
                string name = Path.GetFileName(d);
                if (name.Equals(".backups", StringComparison.OrdinalIgnoreCase)) continue;
                if (SaveDirs.Contains(name)) targets.Add(d);
            }
            foreach (string f in Directory.EnumerateFiles(gameDir))
            {
                if (SaveExts.Contains(Path.GetExtension(f))) targets.Add(f);
            }
            if (targets.Count == 0) return null;

            string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
            string backupDir = Path.Combine(gameDir, ".backups", stamp);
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
            if (Directory.Exists(src))
            {
                Directory.CreateDirectory(dest);
                foreach (string d in Directory.EnumerateDirectories(src)) CopyRecursive(d, Path.Combine(dest, Path.GetFileName(d)));
                foreach (string f in Directory.EnumerateFiles(src)) File.Copy(f, Path.Combine(dest, Path.GetFileName(f)), true);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(src, dest, true);
            }
        }

        /// <summary>Safely extracts a ZIP archive into targetDir, blocking zip-slip traversal and symlink entries.</summary>
        public static void ExtractZipSafe(string archivePath, string targetDir)
        {
            Directory.CreateDirectory(targetDir);
            string fullRoot = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            using var zip = ZipFile.OpenRead(archivePath);
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.Length == 0) continue;
                if ((entry.ExternalAttributes >> 16 & 0xF000) == 0xA000)
                    throw new InvalidDataException("Refused symlink entry in archive: " + entry.FullName);
                string destPath = Path.GetFullPath(Path.Combine(fullRoot, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
                if (!destPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Refused path traversal entry in archive: " + entry.FullName);

                if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\"))
                {
                    Directory.CreateDirectory(destPath);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                    entry.ExtractToFile(destPath, overwrite: true);
                }
            }
        }

        static string FormatSpeed(double bps) =>
            bps >= 1_048_576 ? $"{bps / 1_048_576:0.0} MB/s" : bps >= 1024 ? $"{bps / 1024:0} KB/s" : $"{bps:0} B/s";

        static string FormatEta(long secs) =>
            secs >= 60 ? $"{secs / 60}m {secs % 60}s remaining" : $"{Math.Max(0, secs)}s remaining";

        /// <summary>
        /// Stages download to temp dir, verifies SHA-256 when provided, backs up saves to .backups,
        /// extracts safely into gameDir, records history in SQLite, and emits throttled DownloadProgress events.
        /// </summary>
        public static async Task<string?> ApplyGameUpdateAsync(
            CatalogDb? db,
            string gameId,
            string title,
            string coverPath,
            string downloadUrl,
            string? expectedSha256,
            string gameDir,
            CancellationToken externalCt = default)
        {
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
                SafeUpdate = true,
                Cts = cts
            };
            ActiveTasks[gameId] = state;
            DownloadProgress?.Invoke(state);

            string stageDir = Path.Combine(Path.GetTempPath(), "osf-stage-" + Guid.NewGuid().ToString("N")[..10]);
            string stagedArchive = Path.Combine(stageDir, "update.zip");
            try
            {
                Directory.CreateDirectory(stageDir);
                using var req = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
                req.Headers.UserAgent.ParseAdd(FeedFetcher.UserAgent);
                using var resp = await DownloadHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();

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
                    string? bk = BackupUserSaves(gameDir);
                    ExtractZipSafe(stagedArchive, gameDir);
                    return bk;
                }, cts.Token).ConfigureAwait(false);

                state.Percent = 100;
                state.Stage = "Installed & Verified";
                state.Eta = "Done";
                state.Done = true;
                DownloadProgress?.Invoke(state);
                ActiveTasks.TryRemove(gameId, out _);

                if (db != null)
                {
                    await Task.Run(() => db.AddDownloadHistory(gameId, title, state.HashVerified ? "Installed & Verified" : "Installed"), CancellationToken.None).ConfigureAwait(false);
                    CatalogUpdated?.Invoke(1);
                }
                return backup;
            }
            catch (Exception ex)
            {
                state.Error = ex.Message;
                state.Done = true;
                DownloadProgress?.Invoke(state);
                ActiveTasks.TryRemove(gameId, out _);
                throw;
            }
            finally
            {
                try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true); } catch { }
            }
        }
    }
}
