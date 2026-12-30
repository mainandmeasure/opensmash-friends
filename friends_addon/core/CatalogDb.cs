// SPDX-License-Identifier: GPL-3.0-or-later
// Local SQLite storage for custom game feed sources, sync state (ETag/cursor), discovered game releases,
// and download/setup history. Uses Windows' built-in winsqlite3.dll (zero external NuGet packages or bundled DLLs)
// with PRAGMA foreign_keys = ON and WAL journal mode. Preserves existing library.json and friends.json untouched.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenSmash.FriendsCore
{
    public sealed class CustomSourceRow
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
        public string Url { get; set; } = "";
        public string Kind { get; set; } = "github_releases";   // github_releases | rss | json_feed
        public bool Enabled { get; set; } = true;
        public string CreatedAt { get; set; } = "";
        public string UpdatedAt { get; set; } = "";
        public string? LastOkAt { get; set; }
        public string? LastError { get; set; }
        public string? Etag { get; set; }
        public string? Cursor { get; set; }
    }

    public sealed class SyncStateRow
    {
        public long SourceId { get; set; }
        public string? LastOkAt { get; set; }
        public string? LastError { get; set; }
        public string? Etag { get; set; }
        public string? Cursor { get; set; }
    }

    public sealed class CatalogReleaseInput
    {
        public string SourcePostId { get; set; } = "";
        public string SourceUrl { get; set; } = "";
        public string Title { get; set; } = "";
        public string TitleKey { get; set; } = "";
        public string? Version { get; set; }
        public string? DownloadUrl { get; set; }
        public string? Sha256 { get; set; }
        public string? PublishedAt { get; set; }
        public string? ModifiedAt { get; set; }
        public string? CoverUrl { get; set; }
        public string RawJson { get; set; } = "{}";
    }

    public sealed class CatalogReleaseRow
    {
        public long Id { get; set; }
        public long SourceId { get; set; }
        public string SourceName { get; set; } = "";
        public string SourceKind { get; set; } = "";
        public string SourceFeedUrl { get; set; } = "";
        public string DisplayTitle { get; internal set; } = "";
        public string PlatformLabel { get; internal set; } = "";
        public string ConsoleName { get; internal set; } = "PC";
        public string DisplayKey { get; internal set; } = "";
        public string CardId { get; internal set; } = "";
        public List<CatalogReleaseRow> OtherSources { get; } = new();
        public string SourcePostId { get; set; } = "";
        public string SourceUrl { get; set; } = "";
        public string Title { get; set; } = "";
        public string TitleKey { get; set; } = "";
        public string? Version { get; set; }
        public string? DownloadUrl { get; set; }
        public string? Sha256 { get; set; }
        public string? PublishedAt { get; set; }
        public string? ModifiedAt { get; set; }
        public string? CoverUrl { get; set; }
        public string RawJson { get; set; } = "{}";
        public string FirstSeenAt { get; set; } = "";
    }

    public sealed class DownloadHistoryRow
    {
        public long Id { get; set; }
        public string GameId { get; set; } = "";
        public string Title { get; set; } = "";
        public string Status { get; set; } = "";
        public string CompletedAt { get; set; } = "";
    }

    public sealed partial class CatalogDb : IDisposable
    {
        const int SQLITE_OK = 0;
        const int SQLITE_ROW = 100;
        const int SQLITE_DONE = 101;
        const int SQLITE_NULL = 5;
        const int SQLITE_OPEN_READWRITE = 0x00000002;
        const int SQLITE_OPEN_CREATE = 0x00000004;
        const int SQLITE_OPEN_FULLMUTEX = 0x00010000;
        static readonly nint SQLITE_TRANSIENT = (nint)(-1);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_open_v2(byte[] filename, out nint db, int flags, nint vfs);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_close_v2(nint db);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_busy_timeout(nint db, int ms);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_exec(nint db, byte[] sql, nint cb, nint arg, out nint errmsg);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern void sqlite3_free(nint ptr);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_prepare_v2(nint db, byte[] sql, int nByte, out nint stmt, nint tail);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_bind_text(nint stmt, int idx, byte[] value, int nByte, nint destructor);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_bind_int64(nint stmt, int idx, long value);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_bind_null(nint stmt, int idx);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_step(nint stmt);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_finalize(nint stmt);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_column_type(nint stmt, int col);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern nint sqlite3_column_text(nint stmt, int col);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_column_bytes(nint stmt, int col);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern long sqlite3_column_int64(nint stmt, int col);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_changes(nint db);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern long sqlite3_last_insert_rowid(nint db);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern nint sqlite3_errmsg(nint db);

        readonly object _gate = new();
        nint _db;
        bool _disposed;

        public string DbPath { get; }
        public string Folder { get; }

        public CatalogDb(string path) : this(path, mirrorCacheEnabled: false) { }

        public CatalogDb(string path, bool mirrorCacheEnabled)
        {
            MirrorCacheEnabled = mirrorCacheEnabled;
            DbPath = path;
            Folder = path == ":memory:" ? "" : Path.GetDirectoryName(path) ?? "";
            if (path != ":memory:")
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            }
            byte[] fileBytes = Utf8Z(path);
            int rc = sqlite3_open_v2(fileBytes, out _db, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE | SQLITE_OPEN_FULLMUTEX, 0);
            if (rc != SQLITE_OK || _db == 0)
            {
                string msg = _db != 0 ? ErrMsg() : $"sqlite3_open_v2 failed ({rc})";
                if (_db != 0) { sqlite3_close_v2(_db); _db = 0; }
                throw new InvalidOperationException(msg);
            }
            sqlite3_busy_timeout(_db, 5000);
            try
            {
                InitSchema();
                if (MirrorCacheEnabled) InitMirrorCache();
            }
            catch
            {
                if (_db != 0) { sqlite3_close_v2(_db); _db = 0; }
                throw;
            }
        }

        public static CatalogDb OpenInFolder(string folder)
        {
            var db = new CatalogDb(Path.Combine(folder, "catalog.sqlite3"),
                string.Equals(Environment.GetEnvironmentVariable("OPENSMASH_CATALOG_MIRROR_CACHE"), "on", StringComparison.OrdinalIgnoreCase));
            try { db.SeedDefaultsIfEmpty(); return db; }
            catch { db.Dispose(); throw; }
        }
        public static CatalogDb OpenMemory() => new(":memory:");

        public static bool IsValidKind(string kind) => kind is "github_releases" or "rss" or "json_feed";

        static byte[] Utf8Z(string s)
        {
            int n = Encoding.UTF8.GetByteCount(s);
            var buf = new byte[n + 1];
            Encoding.UTF8.GetBytes(s, 0, s.Length, buf, 0);
            return buf;
        }

        string ErrMsg()
        {
            nint p = sqlite3_errmsg(_db);
            return p == 0 ? "sqlite error" : Marshal.PtrToStringUTF8(p) ?? "sqlite error";
        }

        void Exec(string sql)
        {
            int rc = sqlite3_exec(_db, Utf8Z(sql), 0, 0, out nint err);
            if (rc != SQLITE_OK)
            {
                string msg = err != 0 ? Marshal.PtrToStringUTF8(err) ?? ErrMsg() : ErrMsg();
                if (err != 0) sqlite3_free(err);
                throw new InvalidOperationException($"SQLite error ({rc}): {msg}");
            }
        }

        nint Prepare(string sql)
        {
            byte[] bytes = Utf8Z(sql);
            int rc = sqlite3_prepare_v2(_db, bytes, bytes.Length - 1, out nint stmt, 0);
            if (rc != SQLITE_OK) throw new InvalidOperationException($"SQLite prepare failed ({rc}): {ErrMsg()}");
            return stmt;
        }

        static void Bind(nint stmt, int idx, string? value)
        {
            if (value == null) sqlite3_bind_null(stmt, idx);
            else
            {
                byte[] b = Encoding.UTF8.GetBytes(value);
                sqlite3_bind_text(stmt, idx, b, b.Length, SQLITE_TRANSIENT);
            }
        }

        static void Bind(nint stmt, int idx, long value) => sqlite3_bind_int64(stmt, idx, value);

        static string? ColStr(nint stmt, int col)
        {
            if (sqlite3_column_type(stmt, col) == SQLITE_NULL) return null;
            nint ptr = sqlite3_column_text(stmt, col);
            int len = sqlite3_column_bytes(stmt, col);
            return ptr == 0 ? "" : Marshal.PtrToStringUTF8(ptr, len);
        }

        static long ColLong(nint stmt, int col) => sqlite3_column_int64(stmt, col);

        void InitSchema()
        {
            lock (_gate)
            {
                Exec(@"
                    PRAGMA foreign_keys = ON;
                    PRAGMA journal_mode = WAL;

                    CREATE TABLE IF NOT EXISTS custom_source (
                        id          INTEGER PRIMARY KEY AUTOINCREMENT,
                        name        TEXT NOT NULL,
                        url         TEXT NOT NULL UNIQUE,
                        kind        TEXT NOT NULL CHECK (kind IN ('github_releases', 'rss', 'json_feed')),
                        enabled     INTEGER NOT NULL DEFAULT 1,
                        created_at  TEXT NOT NULL,
                        updated_at  TEXT NOT NULL
                    );

                    CREATE TABLE IF NOT EXISTS sync_state (
                        source_id   INTEGER PRIMARY KEY REFERENCES custom_source(id) ON DELETE CASCADE,
                        last_ok_at  TEXT,
                        last_error  TEXT,
                        etag        TEXT,
                        cursor      TEXT
                    );

                    CREATE TABLE IF NOT EXISTS game_release (
                        id              INTEGER PRIMARY KEY AUTOINCREMENT,
                        source_id       INTEGER NOT NULL REFERENCES custom_source(id) ON DELETE CASCADE,
                        source_post_id  TEXT NOT NULL,
                        source_url      TEXT NOT NULL,
                        title           TEXT NOT NULL,
                        title_key       TEXT NOT NULL,
                        version         TEXT,
                        download_url    TEXT,
                        sha256          TEXT,
                        published_at    TEXT,
                        modified_at     TEXT,
                        cover_url       TEXT,
                        raw_json        TEXT NOT NULL,
                        first_seen_at   TEXT NOT NULL,
                        UNIQUE(source_id, source_post_id)
                    );

                    CREATE INDEX IF NOT EXISTS idx_game_release_title_key ON game_release(title_key);
                    CREATE INDEX IF NOT EXISTS idx_game_release_source_id ON game_release(source_id);

                    CREATE TABLE IF NOT EXISTS download_history (
                        id              INTEGER PRIMARY KEY AUTOINCREMENT,
                        game_id         TEXT NOT NULL,
                        title           TEXT NOT NULL,
                        status          TEXT NOT NULL,
                        completed_at    TEXT NOT NULL
                    );

                    CREATE TABLE IF NOT EXISTS catalog_meta (
                        key             TEXT PRIMARY KEY,
                        value           TEXT NOT NULL
                    );
                ");
            }
        }

        string? GetMetaLocked(string key)
        {
            nint stmt = Prepare("SELECT value FROM catalog_meta WHERE key = ?1");
            try { Bind(stmt, 1, key); return sqlite3_step(stmt) == SQLITE_ROW ? ColStr(stmt, 0) : null; }
            finally { sqlite3_finalize(stmt); }
        }

        void SetMetaLocked(string key, string value)
        {
            nint stmt = Prepare("INSERT INTO catalog_meta (key, value) VALUES (?1, ?2) ON CONFLICT(key) DO UPDATE SET value = excluded.value");
            try { Bind(stmt, 1, key); Bind(stmt, 2, value); sqlite3_step(stmt); }
            finally { sqlite3_finalize(stmt); }
        }

        /// <summary>Small launcher-owned preferences stored beside the catalog and download history.</summary>
        public string? GetSetting(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("A setting key is required.", nameof(key));
            lock (_gate) { if (_disposed) throw new ObjectDisposedException(nameof(CatalogDb)); return GetMetaLocked("setting:" + key); }
        }

        public void SetSetting(string key, string value)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("A setting key is required.", nameof(key));
            lock (_gate) { if (_disposed) throw new ObjectDisposedException(nameof(CatalogDb)); SetMetaLocked("setting:" + key, value ?? ""); }
        }

        public static readonly (string GameTitle, string Repo, string Note)[] DefaultCatalogSources =
        {
            ("Super Smash Bros. Ultimate", "OpenSmash-Ultimate/OpenSmash-Ultimate", "Native PC recompilation. Needs your own Switch copy."),
            ("Mario Kart World", "adriadam10/mkw-recomp", "Native PC recompilation. Needs your own Switch 2 copy."),
            ("Kirby Air Riders", "Duck912/kar-ns2-recomp", "Native PC recompilation. Needs your own Switch 2 copy."),
            ("Mario Tennis Fever", "InfinityMP/mtf-recompiled", "Native PC recompilation. Needs your own Switch 2 copy."),
            ("Donkey Kong Bananza", "Lucas-blip-png/dkb-pc-recomp", "Native PC recompilation. Needs your own Switch 2 copy."),
            ("The Legend of Zelda: Ocarina of Time", "HarbourMasters/Shipwright", "Ship of Harkinian native PC port. Needs your own N64 copy."),
            ("The Legend of Zelda: Majora's Mask", "Zelda64Recomp/Zelda64Recomp", "Zelda 64 Recompiled native PC port. Needs your own N64 copy."),
            ("Star Fox 64", "HarbourMasters/Starship", "Starship native PC port. Needs your own N64 copy."),
            ("Mario Kart 64", "HarbourMasters/SpaghettiKart", "SpaghettiKart native PC port. Needs your own N64 copy."),
            ("Super Mario 64", "HarbourMasters/Ghostship", "Ghostship native PC port. Needs your own N64 copy."),
            ("Banjo-Kazooie", "BanjoRecomp/BanjoRecomp", "Banjo Recompiled native PC port. Needs your own N64 copy."),
            ("Banjo-Tooie", "Vidanox/BanjoTooieRecompiled", "Banjo-Tooie Recompiled native PC port. Needs your own N64 copy."),
            ("Sonic Unleashed", "hedge-dev/UnleashedRecomp", "Unleashed Recompiled native PC port. Needs your own Xbox 360 copy."),
            ("Kirby Air Ride", "sonsegajp/Kirby-Air-Ride-Recompiled", "Kirby Air Ride Recompiled native PC port. Needs your own GameCube copy."),
            ("Jak and Daxter: The Precursor Legacy", "open-goal/jak-project", "OpenGOAL native PC port. Needs your own PS2 copy."),
            ("Grand Theft Auto: Vice City Stories", "gothamor/gta-vcs-recomp", "Native PC recompilation. Needs your own PSP copy."),
            ("Super Smash Bros.", "n64hub/super-smash-bros-recomp", "Native PC recompilation. Needs your own N64 copy."),
            ("Mystical Ninja Starring Goemon", "klorfmorf/Goemon64Recomp", "Goemon 64 Recompiled native PC port. Needs your own N64 copy."),
            ("Dinosaur Planet", "DinosaurPlanetRecomp/dino-recomp", "Dinosaur Planet Recompiled native PC port. Needs your own N64 copy."),
            ("Super Mario 64 Co-op DX", "coop-deluxe/sm64coopdx", "Multiplayer native PC port. Needs your own N64 copy."),
        };

        static readonly (string Name, string Url)[] BuiltInFeeds = CatalogExtras.Feeds();

        static readonly (string Name,string Url,string Kind)[] AdditionalSources =
        {
            ("DODI Repacks","https://dodi-repacks.site/","rss"),
            ("NXbrew","https://nxbrew.net/","rss"),
            ("SteamRIP","https://steamrip.com/","json_feed"),
            ("Romslab Switch","https://romslab.com/category/switch-games-1/","rss"),
            ("Ziperto","https://www.ziperto.com/home/","rss"),
            ("Sakura Shop","https://sakurashop.st/","json_feed")
        };

        public void SeedDefaultsIfEmpty()
        {
            lock (_gate)
            {
                if (_disposed) return;

                // Repair legacy broken Kirby Air Riders URL (gooner-team/kar-recomp -> 404) & raw codename source names in existing DBs
                RepairLegacySourcesLocked();
                // Fetch unchanged releases once with the Windows package selector.
                if (GetMetaLocked("windows_asset_selection_v1") != "1")
                {
                    Exec("UPDATE sync_state SET etag=NULL, last_ok_at=NULL WHERE source_id IN (SELECT id FROM custom_source WHERE kind='github_releases')");
                    SetMetaLocked("windows_asset_selection_v1", "1");
                }

                // Seed defaults only on initial database creation or one-time v2 catalog expansion so user-deleted defaults stay deleted
                bool seedRepos = GetMetaLocked("defaults_seeded_v2") != "1";
                bool seedFeeds = GetMetaLocked("metadata_feeds_v1") != "1";
                bool seedElAmigos = GetMetaLocked("metadata_feed_elamigos_v1") != "1";
                bool seedExtra = GetMetaLocked("additional_catalog_sources_v1") != "1";
                if (!seedRepos && !seedFeeds && !seedElAmigos && !seedExtra) return;

                var existingUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                nint urlStmt = Prepare("SELECT url FROM custom_source");
                try { while (sqlite3_step(urlStmt) == SQLITE_ROW) if (ColStr(urlStmt, 0) is { Length: > 0 } u) existingUrls.Add(u); }
                finally { sqlite3_finalize(urlStmt); }

                // Upgrade existing catalogs once, preserving disabled feeds and subsequent removals.
                if (seedFeeds)
                {
                    foreach (var (name, url) in BuiltInFeeds)
                        if (existingUrls.Add(url)) AddSourceLocked(name, url, "json_feed", true);
                    SetMetaLocked("metadata_feeds_v1", "1");
                }
                else if (seedElAmigos)
                {
                    foreach (var (name, url) in BuiltInFeeds)
                    {
                        if (name != "ElAmigos") continue;
                        if (existingUrls.Add(url)) AddSourceLocked(name, url, "json_feed", true);
                        break;
                    }
                }
                if (seedElAmigos) SetMetaLocked("metadata_feed_elamigos_v1", "1");
                if (seedExtra)
                {
                    foreach(var (name,url,kind) in AdditionalSources)
                        if (!existingUrls.Contains(url.TrimEnd('/')) && !existingUrls.Contains(FeedFetcher.FeedEndpoint(new Uri(url),kind).AbsoluteUri) && existingUrls.Add(url))
                            AddSourceLocked(name,url,kind,true);
                    SetMetaLocked("additional_catalog_sources_v1","1");
                }
                if (!seedRepos) return;

                string now = DateTime.UtcNow.ToString("O");
                foreach (var (name, repo, note) in DefaultCatalogSources)
                {
                    string apiUrl = $"https://api.github.com/repos/{repo}/releases";
                    if (existingUrls.Contains(apiUrl)) continue;
                    var src = AddSourceLocked(name, apiUrl, "github_releases", true);
                    existingUrls.Add(apiUrl);
                    UpsertGameReleaseLocked(src.Id, new CatalogReleaseInput
                    {
                        SourcePostId = "seed:" + repo.ToLowerInvariant(),
                        SourceUrl = $"https://github.com/{repo}/releases/latest",
                        Title = name,
                        TitleKey = FeedFetcher.NormalizeTitleKey(name),
                        Version = "Latest",
                        DownloadUrl = null,
                        Sha256 = null,
                        PublishedAt = now,
                        ModifiedAt = now,
                        CoverUrl = null,
                        RawJson = $"{{\"repo\":\"{repo}\",\"why\":\"{note.Replace("\"", "\\\"")}\",\"seeded\":true}}"
                    });
                }
                SetMetaLocked("defaults_seeded_v2", "1");
            }
        }

        void RepairLegacySourcesLocked()
        {
            // 1. Replace broken 404 gooner-team/kar-recomp source with working Duck912/kar-ns2-recomp
            const string brokenKirby = "https://api.github.com/repos/gooner-team/kar-recomp/releases";
            const string fixedKirby = "https://api.github.com/repos/Duck912/kar-ns2-recomp/releases";
            long brokenId = 0, fixedId = 0;
            nint find = Prepare("SELECT id, url FROM custom_source WHERE url IN (?1, ?2)");
            try
            {
                Bind(find, 1, brokenKirby);
                Bind(find, 2, fixedKirby);
                while (sqlite3_step(find) == SQLITE_ROW)
                {
                    long id = ColLong(find, 0);
                    string u = ColStr(find, 1) ?? "";
                    if (u.Equals(brokenKirby, StringComparison.OrdinalIgnoreCase)) brokenId = id;
                    else if (u.Equals(fixedKirby, StringComparison.OrdinalIgnoreCase)) fixedId = id;
                }
            }
            finally { sqlite3_finalize(find); }

            if (brokenId > 0)
            {
                if (fixedId > 0)
                {
                    nint del = Prepare("DELETE FROM custom_source WHERE id = ?1");
                    try { Bind(del, 1, brokenId); sqlite3_step(del); } finally { sqlite3_finalize(del); }
                }
                else
                {
                    nint upd = Prepare("UPDATE custom_source SET name = 'Kirby Air Riders', url = ?1, updated_at = ?2 WHERE id = ?3");
                    try { Bind(upd, 1, fixedKirby); Bind(upd, 2, DateTime.UtcNow.ToString("O")); Bind(upd, 3, brokenId); sqlite3_step(upd); } finally { sqlite3_finalize(upd); }
                    nint clr = Prepare("UPDATE sync_state SET last_error = NULL, etag = NULL WHERE source_id = ?1");
                    try { Bind(clr, 1, brokenId); sqlite3_step(clr); } finally { sqlite3_finalize(clr); }
                }
            }

            // 2. Normalize legacy raw recomp codenames to real game titles on default sources
            foreach (var (oldName, newName) in new[] { ("Ship of Harkinian", "The Legend of Zelda: Ocarina of Time"), ("Starship", "Star Fox 64"), ("SpaghettiKart", "Mario Kart 64") })
            {
                nint ren = Prepare("UPDATE custom_source SET name = ?1 WHERE name = ?2");
                try { Bind(ren, 1, newName); Bind(ren, 2, oldName); sqlite3_step(ren); } finally { sqlite3_finalize(ren); }
            }
        }

        public void UpdateCoverPath(long releaseId, string localCoverPath)
        {
            if (string.IsNullOrWhiteSpace(localCoverPath)) return;
            lock (_gate)
            {
                if (_disposed) return;
                nint stmt = Prepare("UPDATE game_release SET cover_url = ?1 WHERE id = ?2");
                try { Bind(stmt, 1, localCoverPath); Bind(stmt, 2, releaseId); sqlite3_step(stmt); }
                finally { sqlite3_finalize(stmt); }
            }
        }

        public void UpdateCoverPathByTitleKey(string titleKey, string localCoverPath)
        {
            if (string.IsNullOrWhiteSpace(titleKey) || string.IsNullOrWhiteSpace(localCoverPath)) return;
            lock (_gate)
            {
                if (_disposed) return;
                nint stmt = Prepare("UPDATE game_release SET cover_url = ?1 WHERE title_key = ?2");
                try { Bind(stmt, 1, localCoverPath); Bind(stmt, 2, titleKey); sqlite3_step(stmt); }
                finally { sqlite3_finalize(stmt); }
            }
        }

        long QueryScalarLong(string sql)
        {
            nint stmt = Prepare(sql);
            try { return sqlite3_step(stmt) == SQLITE_ROW ? ColLong(stmt, 0) : 0; }
            finally { sqlite3_finalize(stmt); }
        }

        public List<CustomSourceRow> ListSources()
        {
            lock (_gate)
            {
                if (_disposed) return new();
                var list = new List<CustomSourceRow>();
                nint stmt = Prepare(@"
                    SELECT s.id, s.name, s.url, s.kind, s.enabled, s.created_at, s.updated_at,
                           st.last_ok_at, st.last_error, st.etag, st.cursor
                    FROM custom_source s
                    LEFT JOIN sync_state st ON st.source_id = s.id
                    ORDER BY s.id ASC");
                try
                {
                    while (sqlite3_step(stmt) == SQLITE_ROW) list.Add(ReadSource(stmt));
                }
                finally { sqlite3_finalize(stmt); }
                return list;
            }
        }

        static CustomSourceRow ReadSource(nint stmt) => new()
        {
            Id = ColLong(stmt, 0),
            Name = ColStr(stmt, 1) ?? "",
            Url = ColStr(stmt, 2) ?? "",
            Kind = ColStr(stmt, 3) ?? "github_releases",
            Enabled = ColLong(stmt, 4) != 0,
            CreatedAt = ColStr(stmt, 5) ?? "",
            UpdatedAt = ColStr(stmt, 6) ?? "",
            LastOkAt = ColStr(stmt, 7),
            LastError = ColStr(stmt, 8),
            Etag = ColStr(stmt, 9),
            Cursor = ColStr(stmt, 10),
        };

        CustomSourceRow? GetSourceLocked(long id)
        {
            nint stmt = Prepare(@"
                SELECT s.id, s.name, s.url, s.kind, s.enabled, s.created_at, s.updated_at,
                       st.last_ok_at, st.last_error, st.etag, st.cursor
                FROM custom_source s
                LEFT JOIN sync_state st ON st.source_id = s.id
                WHERE s.id = ?1");
            try
            {
                Bind(stmt, 1, id);
                return sqlite3_step(stmt) == SQLITE_ROW ? ReadSource(stmt) : null;
            }
            finally { sqlite3_finalize(stmt); }
        }

        public CustomSourceRow AddSource(string name, string url, string kind, bool enabled = true)
        {
            lock (_gate) return AddSourceLocked(name, url, kind, enabled);
        }

        CustomSourceRow AddSourceLocked(string name, string url, string kind, bool enabled)
        {
            if (!IsValidKind(kind)) throw new ArgumentException("Invalid feed kind: " + kind);
            string now = DateTime.UtcNow.ToString("O");
            nint stmt = Prepare("INSERT INTO custom_source (name, url, kind, enabled, created_at, updated_at) VALUES (?1, ?2, ?3, ?4, ?5, ?6)");
            try
            {
                Bind(stmt, 1, name.Trim());
                Bind(stmt, 2, url.Trim());
                Bind(stmt, 3, kind);
                Bind(stmt, 4, enabled ? 1 : 0);
                Bind(stmt, 5, now);
                Bind(stmt, 6, now);
                int rc = sqlite3_step(stmt);
                if (rc != SQLITE_DONE) throw new InvalidOperationException($"AddSource failed ({rc}): {ErrMsg()}");
            }
            finally { sqlite3_finalize(stmt); }

            long id = sqlite3_last_insert_rowid(_db);
            nint st = Prepare("INSERT OR IGNORE INTO sync_state (source_id) VALUES (?1)");
            try { Bind(st, 1, id); sqlite3_step(st); }
            finally { sqlite3_finalize(st); }
            return GetSourceLocked(id)!;
        }

        static bool UrlsEqual(string a, string b)
        {
            if (Uri.TryCreate(a, UriKind.Absolute, out var ua) && Uri.TryCreate(b, UriKind.Absolute, out var ub))
            {
                return string.Equals(ua.Scheme, ub.Scheme, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(ua.Host, ub.Host, StringComparison.OrdinalIgnoreCase)
                    && ua.Port == ub.Port
                    && string.Equals(ua.PathAndQuery, ub.PathAndQuery, StringComparison.Ordinal);
            }
            return string.Equals(a, b, StringComparison.Ordinal);
        }

        public CustomSourceRow? UpdateSource(long id, string name, string url, string kind, bool enabled)
        {
            if (!IsValidKind(kind)) throw new ArgumentException("Invalid feed kind: " + kind);
            lock (_gate)
            {
                if (_disposed) return null;
                var prev = GetSourceLocked(id);
                if (prev == null) return null;
                string cleanUrl = url.Trim();
                bool identityChanged = !UrlsEqual(prev.Url, cleanUrl)
                    || !string.Equals(prev.Kind, kind, StringComparison.Ordinal);

                string now = DateTime.UtcNow.ToString("O");
                Exec("BEGIN IMMEDIATE;");
                try
                {
                    nint stmt = Prepare("UPDATE custom_source SET name = ?1, url = ?2, kind = ?3, enabled = ?4, updated_at = ?5 WHERE id = ?6");
                    try
                    {
                        Bind(stmt, 1, name.Trim());
                        Bind(stmt, 2, cleanUrl);
                        Bind(stmt, 3, kind);
                        Bind(stmt, 4, enabled ? 1 : 0);
                        Bind(stmt, 5, now);
                        Bind(stmt, 6, id);
                        int rc = sqlite3_step(stmt);
                        if (rc != SQLITE_DONE) throw new InvalidOperationException($"UpdateSource failed ({rc}): {ErrMsg()}");
                    }
                    finally { sqlite3_finalize(stmt); }

                    if (identityChanged)
                    {
                        nint delRel = Prepare("DELETE FROM game_release WHERE source_id = ?1");
                        try { Bind(delRel, 1, id); sqlite3_step(delRel); } finally { sqlite3_finalize(delRel); }
                        nint rstSync = Prepare("UPDATE sync_state SET last_ok_at = NULL, last_error = NULL, etag = NULL, cursor = NULL WHERE source_id = ?1");
                        try { Bind(rstSync, 1, id); sqlite3_step(rstSync); } finally { sqlite3_finalize(rstSync); }
                    }
                    Exec("COMMIT;");
                }
                catch
                {
                    try { Exec("ROLLBACK;"); } catch { }
                    throw;
                }
                return GetSourceLocked(id);
            }
        }

        public CustomSourceRow? ToggleSource(long id, bool enabled)
        {
            lock (_gate)
            {
                if (_disposed) return null;
                string now = DateTime.UtcNow.ToString("O");
                nint stmt = Prepare("UPDATE custom_source SET enabled = ?1, updated_at = ?2 WHERE id = ?3");
                try
                {
                    Bind(stmt, 1, enabled ? 1 : 0);
                    Bind(stmt, 2, now);
                    Bind(stmt, 3, id);
                    sqlite3_step(stmt);
                }
                finally { sqlite3_finalize(stmt); }
                return GetSourceLocked(id);
            }
        }

        public void DeleteSource(long id)
        {
            lock (_gate)
            {
                if (_disposed) return;
                nint stmt = Prepare("DELETE FROM custom_source WHERE id = ?1");
                try { Bind(stmt, 1, id); sqlite3_step(stmt); }
                finally { sqlite3_finalize(stmt); }
            }
        }

        /// <summary>Records a successful sync. Preserves existing etag/cursor if null is passed. Validates expected source identity when provided.</summary>
        public void RecordSyncOk(long sourceId, string? etag, string? cursor, string? expectedUrl = null, string? expectedKind = null)
        {
            lock (_gate)
            {
                if (_disposed) return;
                if (expectedUrl != null || expectedKind != null)
                {
                    var cur = GetSourceLocked(sourceId);
                    if (cur == null || (expectedUrl != null && !UrlsEqual(cur.Url, expectedUrl)) || (expectedKind != null && cur.Kind != expectedKind))
                        return;
                }
                string now = DateTime.UtcNow.ToString("O");
                nint stmt = Prepare(@"
                    INSERT INTO sync_state (source_id, last_ok_at, last_error, etag, cursor)
                    VALUES (?1, ?2, NULL, ?3, ?4)
                    ON CONFLICT(source_id) DO UPDATE SET
                        last_ok_at = excluded.last_ok_at,
                        last_error = NULL,
                        etag = COALESCE(excluded.etag, sync_state.etag),
                        cursor = COALESCE(excluded.cursor, sync_state.cursor)");
                try
                {
                    Bind(stmt, 1, sourceId);
                    Bind(stmt, 2, now);
                    Bind(stmt, 3, etag);
                    Bind(stmt, 4, cursor);
                    sqlite3_step(stmt);
                }
                finally { sqlite3_finalize(stmt); }
            }
        }

        /// <summary>Records a failed sync WITHOUT overwriting valid etag, cursor, or last_ok_at. Validates expected source identity when provided.</summary>
        public void RecordSyncError(long sourceId, string error, string? expectedUrl = null, string? expectedKind = null)
        {
            lock (_gate)
            {
                if (_disposed) return;
                if (expectedUrl != null || expectedKind != null)
                {
                    var cur = GetSourceLocked(sourceId);
                    if (cur == null || (expectedUrl != null && !UrlsEqual(cur.Url, expectedUrl)) || (expectedKind != null && cur.Kind != expectedKind))
                        return;
                }
                nint stmt = Prepare(@"
                    INSERT INTO sync_state (source_id, last_error)
                    VALUES (?1, ?2)
                    ON CONFLICT(source_id) DO UPDATE SET
                        last_error = excluded.last_error");
                try
                {
                    Bind(stmt, 1, sourceId);
                    Bind(stmt, 2, error.Length > 300 ? error[..300] : error);
                    sqlite3_step(stmt);
                }
                finally { sqlite3_finalize(stmt); }
            }
        }

        public SyncStateRow? GetSyncState(long sourceId)
        {
            lock (_gate)
            {
                if (_disposed) return null;
                nint stmt = Prepare("SELECT source_id, last_ok_at, last_error, etag, cursor FROM sync_state WHERE source_id = ?1");
                try
                {
                    Bind(stmt, 1, sourceId);
                    if (sqlite3_step(stmt) != SQLITE_ROW) return null;
                    return new SyncStateRow
                    {
                        SourceId = ColLong(stmt, 0),
                        LastOkAt = ColStr(stmt, 1),
                        LastError = ColStr(stmt, 2),
                        Etag = ColStr(stmt, 3),
                        Cursor = ColStr(stmt, 4),
                    };
                }
                finally { sqlite3_finalize(stmt); }
            }
        }

        /// <summary>
        /// Inserts a game_release or updates it ONLY if modified_at or version actually changed.
        /// Returns 1 if inserted or updated, 0 if unchanged.
        /// </summary>
        public int UpsertGameRelease(long sourceId, CatalogReleaseInput item)
        {
            lock (_gate) return UpsertGameReleaseLocked(sourceId, item);
        }

        int UpsertGameReleaseLocked(long sourceId, CatalogReleaseInput item)
        {
            if (_disposed) return 0;
            string now = DateTime.UtcNow.ToString("O");
            nint stmt = Prepare(@"
                INSERT INTO game_release (
                    source_id, source_post_id, source_url, title, title_key, version,
                    download_url, sha256, published_at, modified_at, cover_url, raw_json, first_seen_at
                ) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13)
                ON CONFLICT(source_id, source_post_id) DO UPDATE SET
                    source_url   = excluded.source_url,
                    title        = excluded.title,
                    title_key    = excluded.title_key,
                    version      = excluded.version,
                    download_url = excluded.download_url,
                    sha256       = excluded.sha256,
                    published_at = excluded.published_at,
                    modified_at  = excluded.modified_at,
                    cover_url    = CASE WHEN game_release.title_key IS NOT excluded.title_key THEN excluded.cover_url
                                        WHEN game_release.cover_url LIKE 'https://%' OR game_release.cover_url IS NULL
                                          OR game_release.cover_url = '' THEN COALESCE(NULLIF(excluded.cover_url, ''), game_release.cover_url)
                                        ELSE game_release.cover_url END,
                    raw_json     = excluded.raw_json
                WHERE COALESCE(game_release.modified_at, '') != COALESCE(excluded.modified_at, '')
                   OR COALESCE(game_release.version, '') != COALESCE(excluded.version, '')
                   OR COALESCE(game_release.download_url, '') != COALESCE(excluded.download_url, '')
                   OR COALESCE(game_release.sha256, '') != COALESCE(excluded.sha256, '')
                   OR COALESCE(game_release.source_url, '') != COALESCE(excluded.source_url, '')
                   OR game_release.title_key IS NOT excluded.title_key
                   OR (excluded.cover_url LIKE 'https://%' AND excluded.cover_url IS NOT game_release.cover_url
                       AND (game_release.cover_url LIKE 'https://%' OR COALESCE(game_release.cover_url, '') = ''))
                   OR COALESCE(game_release.title, '') != COALESCE(excluded.title, '')");
            try
            {
                Bind(stmt, 1, sourceId);
                Bind(stmt, 2, item.SourcePostId);
                Bind(stmt, 3, item.SourceUrl);
                Bind(stmt, 4, item.Title);
                Bind(stmt, 5, item.TitleKey);
                Bind(stmt, 6, item.Version);
                Bind(stmt, 7, item.DownloadUrl);
                Bind(stmt, 8, item.Sha256);
                Bind(stmt, 9, item.PublishedAt);
                Bind(stmt, 10, item.ModifiedAt);
                Bind(stmt, 11, item.CoverUrl);
                Bind(stmt, 12, item.RawJson);
                Bind(stmt, 13, now);
                int rc = sqlite3_step(stmt);
                if (rc != SQLITE_DONE) throw new InvalidOperationException($"UpsertGameRelease failed ({rc}): {ErrMsg()}");
                return sqlite3_changes(_db);
            }
            finally { sqlite3_finalize(stmt); }
        }

        public int CommitFeedSync(long sourceId, IReadOnlyList<CatalogReleaseInput> items, string? etag, string? cursor, string? expectedUrl = null, string? expectedKind = null)
        {
            lock (_gate)
            {
                if (_disposed) return 0;
                int changed = 0;
                Exec("BEGIN IMMEDIATE;");
                try
                {
                    if (expectedUrl != null || expectedKind != null)
                    {
                        var cur = GetSourceLocked(sourceId);
                        if (cur == null || (expectedUrl != null && !UrlsEqual(cur.Url, expectedUrl)) || (expectedKind != null && cur.Kind != expectedKind))
                        {
                            Exec("ROLLBACK;");
                            return 0;
                        }
                    }
                    if (items.Count > 0)
                    {
                        // Remove placeholder seed row once live releases arrive for this source
                        nint delSeed = Prepare("DELETE FROM game_release WHERE source_id = ?1 AND source_post_id LIKE 'seed:%'");
                        try { Bind(delSeed, 1, sourceId); sqlite3_step(delSeed); }
                        finally { sqlite3_finalize(delSeed); }
                    }
                    foreach (var item in items) changed += UpsertGameReleaseLocked(sourceId, item);
                    string now = DateTime.UtcNow.ToString("O");
                    nint st = Prepare(@"
                        INSERT INTO sync_state (source_id, last_ok_at, last_error, etag, cursor)
                        VALUES (?1, ?2, NULL, ?3, ?4)
                        ON CONFLICT(source_id) DO UPDATE SET
                            last_ok_at = excluded.last_ok_at,
                            last_error = NULL,
                            etag = COALESCE(excluded.etag, sync_state.etag),
                            cursor = COALESCE(excluded.cursor, sync_state.cursor)");
                    try { Bind(st, 1, sourceId); Bind(st, 2, now); Bind(st, 3, etag); Bind(st, 4, cursor); sqlite3_step(st); }
                    finally { sqlite3_finalize(st); }
                    Exec("COMMIT;");
                }
                catch
                {
                    try { Exec("ROLLBACK;"); } catch { }
                    throw;
                }
                return changed;
            }
        }

        public List<CatalogReleaseRow> ListCatalog()
        {
            lock (_gate)
            {
                if (_disposed) return new();
                var list = new List<CatalogReleaseRow>();
                // Group releases so each GitHub repo / project appears as ONE clean card with its newest release
                nint stmt = Prepare(@"
                    SELECT r.id, r.source_id, s.name, s.kind, s.url, r.source_post_id, r.source_url,
                           r.title, r.title_key, r.version, r.download_url, r.sha256,
                           r.published_at, r.modified_at, r.cover_url, r.raw_json, r.first_seen_at
                    FROM game_release r
                    JOIN custom_source s ON s.id = r.source_id
                    WHERE s.enabled = 1
                    ORDER BY COALESCE(r.published_at, r.modified_at, r.first_seen_at) DESC, r.id DESC");
                var seenKeys = new Dictionary<string, CatalogReleaseRow>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    while (sqlite3_step(stmt) == SQLITE_ROW)
                    {
                        var row = new CatalogReleaseRow
                        {
                            Id = ColLong(stmt, 0),
                            SourceId = ColLong(stmt, 1),
                            SourceName = ColStr(stmt, 2) ?? "",
                            SourceKind = ColStr(stmt, 3) ?? "",
                            SourceFeedUrl = ColStr(stmt, 4) ?? "",
                            SourcePostId = ColStr(stmt, 5) ?? "",
                            SourceUrl = ColStr(stmt, 6) ?? "",
                            Title = ColStr(stmt, 7) ?? "",
                            TitleKey = ColStr(stmt, 8) ?? "",
                            Version = ColStr(stmt, 9),
                            DownloadUrl = ColStr(stmt, 10),
                            Sha256 = ColStr(stmt, 11),
                            PublishedAt = ColStr(stmt, 12),
                            ModifiedAt = ColStr(stmt, 13),
                            CoverUrl = ColStr(stmt, 14),
                            RawJson = ColStr(stmt, 15) ?? "{}",
                            FirstSeenAt = ColStr(stmt, 16) ?? "",
                        };
                        row.DisplayTitle = GameIndex.Title(FeedFetcher.ResolveGameTitle(row));
                        row.DisplayKey = FeedFetcher.NormalizeTitleKey(row.DisplayTitle);
                        row.ConsoleName = FeedFetcher.ConsoleOf(row);
                        row.CardId = "fr:catopen:" + row.Id;
                        // Canonical deduplication key merges alias/edition duplicates (e.g. GTA 6 / Grand Theft Auto VI)
                        // while preserving sequel numbers and distinct spin-offs.
                        string groupKey = GameIndex.CanonicalGroupKey(row.DisplayTitle);
                        if (groupKey.Length == 0)
                            groupKey = System.Text.RegularExpressions.Regex.Replace(
                                row.DisplayTitle.Replace("’", "").Replace("'", "").Replace("™", "").Replace("®", ""),
                                @"[^\p{L}\p{N}]+", " ").Trim();
                        if (groupKey.Length == 0) groupKey = "#" + row.Id;
                        if (row.SourceKind == "github_releases")
                        {
                            string repo = "repo:" + row.SourceId;
                            if (seenKeys.TryGetValue(repo, out var project))
                            {
                                project.OtherSources.Add(row);
                                continue;
                            }
                            seenKeys[repo] = seenKeys.TryGetValue(groupKey, out var parent) ? parent : row;
                        }
                        if (seenKeys.TryGetValue(groupKey, out var existing))
                        {
                            // Keep the cleanest, best-equipped listing as the primary card and merge the duplicate into OtherSources
                            static int QualityScore(CatalogReleaseRow x)
                            {
                                int score = 0;
                                if (!string.IsNullOrWhiteSpace(x.CoverUrl)) score += 3;
                                if (!string.IsNullOrWhiteSpace(x.Sha256)) score += 3;
                                if (!string.IsNullOrWhiteSpace(x.DownloadUrl)) score += 2;
                                if (x.SourceKind == "github_releases") score += 2;
                                if (!x.Title.Contains('/') && !x.Title.Contains('|')) score += 2;
                                if (!x.DisplayTitle.Contains('(') && !x.DisplayTitle.Contains('[')) score += 1;
                                return score;
                            }
                            if (QualityScore(row) > QualityScore(existing))
                            {
                                row.OtherSources.Add(existing);
                                row.OtherSources.AddRange(existing.OtherSources);
                                existing.OtherSources.Clear();
                                int idx = list.IndexOf(existing);
                                if (idx >= 0) list[idx] = row;
                                seenKeys[groupKey] = row;
                            }
                            else
                            {
                                existing.OtherSources.Add(row);
                            }
                            continue;
                        }
                        seenKeys[groupKey] = row;
                        list.Add(row);
                    }
                }
                finally { sqlite3_finalize(stmt); }
                foreach (var card in list)
                {
                    var labels = new List<string> { card.ConsoleName };
                    foreach (var variant in card.OtherSources)
                        if (!labels.Contains(variant.ConsoleName)) labels.Add(variant.ConsoleName);
                    card.PlatformLabel = labels.Count == 1 ? card.ConsoleName :
                        string.Join(" · ", labels.ConvertAll(name => name.Replace("Nintendo ", "")));
                }
                return list;
            }
        }

        public int CountReleases()
        {
            lock (_gate) return _disposed ? 0 : (int)QueryScalarLong("SELECT COUNT(*) FROM game_release");
        }

        public int CountSyncStates()
        {
            lock (_gate) return _disposed ? 0 : (int)QueryScalarLong("SELECT COUNT(*) FROM sync_state");
        }

        public void AddDownloadHistory(string gameId, string title, string status)
        {
            lock (_gate)
            {
                if (_disposed) return;
                string when = "Today " + DateTime.Now.ToString("t");
                nint stmt = Prepare("INSERT INTO download_history (game_id, title, status, completed_at) VALUES (?1, ?2, ?3, ?4)");
                try { Bind(stmt, 1, gameId); Bind(stmt, 2, title); Bind(stmt, 3, status); Bind(stmt, 4, when); sqlite3_step(stmt); }
                finally { sqlite3_finalize(stmt); }
            }
        }

        public List<DownloadHistoryRow> ListDownloadHistory(int limit = 20)
        {
            lock (_gate)
            {
                if (_disposed) return new();
                var list = new List<DownloadHistoryRow>();
                nint stmt = Prepare("SELECT id, game_id, title, status, completed_at FROM download_history ORDER BY id DESC LIMIT ?1");
                try
                {
                    Bind(stmt, 1, limit);
                    while (sqlite3_step(stmt) == SQLITE_ROW)
                    {
                        list.Add(new DownloadHistoryRow
                        {
                            Id = ColLong(stmt, 0),
                            GameId = ColStr(stmt, 1) ?? "",
                            Title = ColStr(stmt, 2) ?? "",
                            Status = ColStr(stmt, 3) ?? "",
                            CompletedAt = ColStr(stmt, 4) ?? "",
                        });
                    }
                }
                finally { sqlite3_finalize(stmt); }
                return list;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                if (_db != 0) { sqlite3_close_v2(_db); _db = 0; }
            }
        }
    }
}
