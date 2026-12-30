// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenSmash.FriendsCore;

public sealed partial class CatalogDb
{
    public bool MirrorCacheEnabled { get; }

    void InitMirrorCache()
    {
        Exec(@"
            CREATE TABLE IF NOT EXISTS mirrors (
                id INTEGER PRIMARY KEY,
                entry_id INTEGER NOT NULL REFERENCES game_release(id) ON DELETE CASCADE,
                hoster TEXT NOT NULL,
                url TEXT NOT NULL,
                ordinal INTEGER NOT NULL,
                group_key TEXT NOT NULL,
                kind TEXT NOT NULL CHECK (kind IN ('archive_part', 'individual_file')),
                discovered_at TEXT NOT NULL,
                expires_at TEXT NOT NULL,
                failed_at TEXT,
                UNIQUE(entry_id, url)
            );
            CREATE INDEX IF NOT EXISTS ix_mirrors_entry ON mirrors(entry_id, hoster, ordinal);
            CREATE INDEX IF NOT EXISTS ix_mirrors_expiry ON mirrors(expires_at);
            CREATE TRIGGER IF NOT EXISTS clear_updated_release_mirrors
              AFTER UPDATE OF source_url, modified_at, download_url, raw_json ON game_release
              WHEN old.source_url IS NOT new.source_url OR old.modified_at IS NOT new.modified_at
                OR old.download_url IS NOT new.download_url OR old.raw_json IS NOT new.raw_json
              BEGIN DELETE FROM mirrors WHERE entry_id = old.id; END;
            CREATE TRIGGER IF NOT EXISTS clear_changed_build_mirrors
              AFTER UPDATE OF title, version, sha256 ON game_release
              WHEN old.title IS NOT new.title OR old.version IS NOT new.version OR old.sha256 IS NOT new.sha256
              BEGIN DELETE FROM mirrors WHERE entry_id = old.id; END;");
        if (QueryScalarLong("SELECT COUNT(*) FROM pragma_table_info('mirrors') WHERE name='part_number'") == 0)
            Exec("ALTER TABLE mirrors ADD COLUMN part_number INTEGER NULL;");
        nint sweep = Prepare("DELETE FROM mirrors WHERE expires_at <= ?1");
        try
        {
            Bind(sweep, 1, DateTime.UtcNow.ToString("O"));
            FinishMirrorStatement(sweep);
        }
        finally { sqlite3_finalize(sweep); }
    }

    public IReadOnlyList<Uri> ReadDiscoveredMirrors(long entryId, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!MirrorCacheEnabled || _disposed) return Array.Empty<Uri>();
            var urls = new List<Uri>();
            nint stmt = Prepare("SELECT url, expires_at, failed_at FROM mirrors WHERE entry_id = ?1 ORDER BY ordinal");
            try
            {
                Bind(stmt, 1, entryId);
                string cutoff = now.UtcDateTime.ToString("O");
                int step;
                while ((step = sqlite3_step(stmt)) == SQLITE_ROW)
                {
                    if (string.CompareOrdinal(ColStr(stmt, 1), cutoff) <= 0 || ColStr(stmt, 2) != null ||
                        !Uri.TryCreate(ColStr(stmt, 0), UriKind.Absolute, out var url) || !FeedFetcher.IsSafeDownloadUrl(url.AbsoluteUri))
                        return Array.Empty<Uri>();
                    urls.Add(url);
                }
                if (step != SQLITE_DONE) throw new InvalidOperationException(ErrMsg());
                return urls;
            }
            finally { sqlite3_finalize(stmt); }
        }
    }

    public void StoreDiscoveredMirrors(CatalogReleaseRow release, IEnumerable<Uri> urls, DateTimeOffset discoveredAt)
    {
        if (!MirrorCacheEnabled) return;
        var parts = new List<(ArchivePart Part, int Ordinal)>();
        int ordinal = 0;
        foreach (var url in urls)
        {
            ordinal++;
            if (!url.IsAbsoluteUri || url.IsLoopback || url.UserInfo.Length != 0 || !url.IsDefaultPort ||
                !FeedFetcher.IsArchiveLink(url.AbsoluteUri)) continue;
            try { parts.Add((ArchivePart.Parse(url), ordinal)); }
            catch (System.IO.InvalidDataException) { }
        }
        if (parts.Count == 0) return;
        var archiveSets = parts.Where(p => p.Part.Number > 0)
            .Select(p => (p.Part.Link.IdnHost, p.Part.Set.ToUpperInvariant())).ToHashSet();
        string discovered = discoveredAt.UtcDateTime.ToString("O");
        string expires = discoveredAt.UtcDateTime.AddMinutes(30).ToString("O");
        lock (_gate)
        {
            if (_disposed) return;
            Exec("BEGIN IMMEDIATE;");
            try
            {
                nint current = Prepare(@"SELECT id FROM game_release
                    WHERE id = ?1 AND source_url = ?2 AND modified_at IS ?3 AND download_url IS ?4
                      AND raw_json = ?5 AND title = ?7 AND version IS ?8 AND sha256 IS ?9
                      AND NOT EXISTS (
                        SELECT 1 FROM mirrors WHERE entry_id = ?1 AND discovered_at > ?6)");
                bool matches;
                try
                {
                    Bind(current, 1, release.Id);
                    Bind(current, 2, release.SourceUrl);
                    Bind(current, 3, release.ModifiedAt);
                    Bind(current, 4, release.DownloadUrl);
                    Bind(current, 5, release.RawJson);
                    Bind(current, 6, discovered);
                    Bind(current, 7, release.Title);
                    Bind(current, 8, release.Version);
                    Bind(current, 9, release.Sha256);
                    int step = sqlite3_step(current);
                    if (step != SQLITE_ROW && step != SQLITE_DONE) throw new InvalidOperationException(ErrMsg());
                    matches = step == SQLITE_ROW;
                }
                finally { sqlite3_finalize(current); }
                if (matches)
                {
                    nint delete = Prepare("DELETE FROM mirrors WHERE entry_id = ?1");
                    try { Bind(delete, 1, release.Id); FinishMirrorStatement(delete); }
                    finally { sqlite3_finalize(delete); }

                    foreach (var (part, index) in parts.DistinctBy(p => p.Part.Link.AbsoluteUri))
                    {
                        nint insert = Prepare(@"INSERT INTO mirrors
                            (entry_id, hoster, url, ordinal, group_key, kind, discovered_at, expires_at, part_number)
                            VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9)");
                        try
                        {
                            Bind(insert, 1, release.Id);
                            Bind(insert, 2, part.Link.IdnHost);
                            Bind(insert, 3, part.Link.AbsoluteUri);
                            Bind(insert, 4, index);
                            Bind(insert, 5, part.Set);
                            bool archive = archiveSets.Contains((part.Link.IdnHost, part.Set.ToUpperInvariant()));
                            Bind(insert, 6, archive ? "archive_part" : "individual_file");
                            Bind(insert, 7, discovered);
                            Bind(insert, 8, expires);
                            if (part.Number > 0) Bind(insert, 9, part.Number);
                            else Bind(insert, 9, (string?)null);
                            FinishMirrorStatement(insert);
                        }
                        finally { sqlite3_finalize(insert); }
                    }
                }
                Exec("COMMIT;");
            }
            catch
            {
                try { Exec("ROLLBACK;"); } catch (InvalidOperationException) { }
                throw;
            }
        }
    }

    public void MarkMirrorFailed(long entryId, Uri url)
    {
        lock (_gate)
        {
            if (!MirrorCacheEnabled || _disposed) return;
            nint stmt = Prepare("UPDATE mirrors SET failed_at = ?1 WHERE entry_id = ?2 AND url = ?3");
            try
            {
                Bind(stmt, 1, DateTime.UtcNow.ToString("O"));
                Bind(stmt, 2, entryId);
                Bind(stmt, 3, url.AbsoluteUri);
                FinishMirrorStatement(stmt);
            }
            finally { sqlite3_finalize(stmt); }
        }
    }

    void FinishMirrorStatement(nint stmt)
    {
        if (sqlite3_step(stmt) != SQLITE_DONE) throw new InvalidOperationException(ErrMsg());
    }
}
