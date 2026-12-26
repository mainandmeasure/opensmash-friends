// SPDX-License-Identifier: GPL-3.0-or-later
// Native GDI+ Catalog, Downloads & Recompilation, Easy Setup modal, and shared frosted-glass top navigation bar
// (LB [ Library | Catalog | Downloads ] RB + Downloads circular progress ring) for OpenSmash Friends.
// Reuses FriendsPage's existing Spring/Sway animations, Lifted cards, Cover cache, CoverArt auto-fetcher, and PaintMarker.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    sealed partial class FriendsPage
    {
        readonly object _catalogDbGate = new();
        CatalogDb? _catalogDb;
        List<CatalogReleaseRow> _catalogRows = new();
        List<DownloadHistoryRow> _downloadHistory = new();
        readonly Dictionary<long, GameEntry> _catalogCovers = new();
        bool _catalogLoaded, _catalogSyncing, _downloadsPaused;
        string _catalogFilter = "all";   // all | easy | verified | installed | updates
        string _catalogSearch = "";
        bool _updatesExpanded = true;

        // Easy Setup modal state
        CatalogReleaseRow? _setupRelease;
        GameEntry? _setupGame;
        string _setupRomPath = "", _setupRomSha = "", _setupDest = "";
        bool _setupRomVerifying, _setupController = true, _setupHdPack = true, _setupMinimize = true;
        int _setupRomGen;

        CatalogDb? TryGetCatalogStore()
        {
            lock (_catalogDbGate)
            {
                if (_disposed) return null;
                if (_catalogDb != null) return _catalogDb;
                var db = CatalogDb.OpenInFolder(FriendsPlace.Folder);
                try
                {
                    db.SeedDefaultsIfEmpty();
                    _catalogDb = db;
                    return _catalogDb;
                }
                catch
                {
                    db.Dispose();
                    throw;
                }
            }
        }

        Action<int>? _onCatalogUpdated;
        Action<DownloadProgressInfo>? _onDownloadProgress;
        System.Windows.Forms.Timer? _catalogSyncTimer;

        void InitCatalog()
        {
            _onCatalogUpdated = count =>
            {
                if (count == 0 || _disposed) return;   // ignore no-op updates
                ReloadCatalogFromSqlite();
            };
            _onDownloadProgress = _ =>
            {
                if (_disposed) return;
                try { if (_h.Window.IsHandleCreated && !_h.Window.IsDisposed) _h.Window.BeginInvoke(new Action(() => { if (!_disposed && !_h.Window.IsDisposed) _h.Redraw(); })); }
                catch (InvalidOperationException) { }
            };
            CatalogSync.CatalogUpdated += _onCatalogUpdated;
            CatalogSync.DownloadProgress += _onDownloadProgress;

            // Instant local-first load from SQLite on startup so Catalog renders immediately with zero spinner
            ReloadCatalogFromSqlite();

            // Silent background sync on startup (after UI renders from SQLite) and every 30 minutes
            bool allowBgSync = !string.Equals(Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_UPDATE"), "off", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_STILL"), "1", StringComparison.OrdinalIgnoreCase);
            if (allowBgSync)
            {
                _catalogSyncTimer = new System.Windows.Forms.Timer { Interval = 30 * 60 * 1000 };
                _catalogSyncTimer.Tick += (_, _) => { if (!_disposed && !_catalogSyncing && !_link.View.Playing) TriggerCatalogSync(silent: true); };
                _catalogSyncTimer.Start();
                _ = Task.Delay(5000).ContinueWith(_ =>
                {
                    if (_disposed || _catalogSyncing || _link.View.Playing) return;
                    try { if (_h.Window.IsHandleCreated && !_h.Window.IsDisposed) _h.Window.BeginInvoke(new Action(() => { if (!_disposed && !_catalogSyncing) TriggerCatalogSync(silent: true); })); }
                    catch (InvalidOperationException) { }
                }, TaskScheduler.Default);
            }
        }

        void DisposeCatalogResources()
        {
            if (_catalogSyncTimer != null) { _catalogSyncTimer.Stop(); _catalogSyncTimer.Dispose(); _catalogSyncTimer = null; }
            if (_onCatalogUpdated != null) CatalogSync.CatalogUpdated -= _onCatalogUpdated;
            if (_onDownloadProgress != null) CatalogSync.DownloadProgress -= _onDownloadProgress;
            lock (_catalogDbGate)
            {
                _catalogDb?.Dispose();
                _catalogDb = null;
            }
        }

        /// <summary>Non-blocking read from local SQLite only (never triggers network I/O or clears visible cards).</summary>
        void ReloadCatalogFromSqlite()
        {
            if (_disposed) return;
            Task.Run(() =>
            {
                var db = TryGetCatalogStore();
                return db == null ? ((List<CatalogReleaseRow>, List<DownloadHistoryRow>)?)null : (db.ListCatalog(), db.ListDownloadHistory());
            }).ContinueWith(t =>
            {
                if (_disposed || !t.IsCompletedSuccessfully || t.Result == null) return;
                void Apply()
                {
                    if (_disposed || _h.Window.IsDisposed) return;
                    (_catalogRows, _downloadHistory) = t.Result.Value;
                    _catalogCovers.Clear();
                    _catalogLoaded = true;
                    _h.Redraw();
                }
                try { if (_h.Window.IsHandleCreated && !_h.Window.IsDisposed) _h.Window.BeginInvoke(new Action(Apply)); }
                catch (InvalidOperationException) { }
            }, TaskScheduler.Default);
        }

        async void TriggerCatalogSync(bool silent = false)
        {
            if (_catalogSyncing) return;
            _catalogSyncing = true;
            if (!silent) { _note = "Checking custom feeds and updates..."; _h.Redraw(); }
            try
            {
                var db = TryGetCatalogStore();
                if (db == null) return;
                var summary = await CatalogSync.SyncAllAsync(db);
                if (!silent) LookForGames(true);
                // Only reload visible Catalog grid when changed_count > 0
                if (summary.ChangedCount > 0) ReloadCatalogFromSqlite();
                if (!silent)
                {
                    _note = summary.Errors.Count > 0
                        ? $"Checked {summary.SourcesChecked} feeds ({summary.ChangedCount} updated, {summary.Errors.Count} issues)"
                        : summary.ChangedCount > 0
                            ? $"Catalog updated ({summary.ChangedCount} new releases)"
                            : "All feeds are up to date";
                }
            }
            catch (Exception ex) { if (!silent) _note = "Sync error: " + ex.Message; }
            finally
            {
                _catalogSyncing = false;
                if (!_disposed && !_h.Window.IsDisposed) _h.Redraw();
            }
        }

        void OpenManageSources()
        {
            var db = TryGetCatalogStore();
            if (db == null) return;
            using var form = new SourcesForm(db, _h.Window.DeviceDpi / 96f);
            form.ShowDialog(_h.Window);
            if (form.Changed) ReloadCatalogFromSqlite();
            _h.Redraw();
        }

        // ---- Shared top navigation bar for Library (games) / Catalog / Downloads (matches reference mockups)

        void GamesTopBar(Graphics g, string active)
        {
            var v = _link.View;
            float drop = Sway("topbar:" + active, 0, -24, 240, 22) * _u;

            // Left: circular avatar + username
            float avD = 62 * _u, avX = X(54), avY = Y(40) + drop;
            Lifted(g, avX, avY, avD, avD, avD / 2, 0);
            Face(g, v.MyPicture, v.MyName, v.Root, avX + 4 * _u, avY + 4 * _u, avD - 8 * _u, true);
            Words(g, v.MyName.Length > 0 ? v.MyName : "You", 30, Look.Ink, avX + avD + 16 * _u, avY + 12 * _u, 320 * _u, 40 * _u, 0);

            // Center: LB [ Library | Catalog | Downloads ] RB frosted pill strip
            float stripW = 540 * _u, stripH = 62 * _u, stripX = X(800) - stripW / 2, stripY = Y(40) + drop;
            Fill(g, Look.Glass, stripX, stripY, stripW, stripH, stripH / 2);
            using (var border = new Pen(_h.A(Look.GlassBorder), Math.Max(1, 1.5f * _u)))
            using (var path = Pill(stripX, stripY, stripW, stripH, stripH / 2))
                g.DrawPath(border, path);

            // LB / RB badges
            float bW = 42 * _u, bH = 28 * _u, bY = stripY + (stripH - bH) / 2;
            foreach (var (lbl, bx) in new[] { ("LB", stripX - bW - 14 * _u), ("RB", stripX + stripW + 14 * _u) })
            {
                Fill(g, Look.GlassStrong, bx, bY, bW, bH, 7 * _u);
                using var bp = new Pen(_h.A(Color.FromArgb(120, Look.Ink)), Math.Max(1, 1.4f * _u));
                using var bpath = Pill(bx, bY, bW, bH, 7 * _u);
                g.DrawPath(bp, bpath);
                Words(g, lbl, 16, Look.Ink, bx, bY, bW, bH);
            }

            var tabs = new[] { ("games", "Library"), ("catalog", "Catalog"), ("downloads", "Downloads") };
            float tabW = (stripW - 12 * _u) / 3f, tabH = stripH - 10 * _u;
            for (int i = 0; i < tabs.Length; i++)
            {
                var (id, label) = tabs[i];
                string hitId = "fr:gtab:" + id;
                float tx = stripX + 6 * _u + i * tabW, ty = stripY + 5 * _u;
                bool isOn = active == id;
                if (isOn) Fill(g, Look.TabActiveBg, tx, ty, tabW, tabH, tabH / 2);
                Words(g, label, 25, isOn ? (Look.Dark ? Color.White : Look.Ink) : Look.Soft, tx, ty, tabW, tabH, 1, isOn);
                _rounds[hitId] = tabH / 2;
                Place(hitId, tx, ty, tabW, tabH, false);
            }

            // Right: Downloads circular progress ring + Manage Sources gear + live time
            float rightEdge = _h.HeaderPx > 0 ? 1546 : 1440;
            Words(g, DateTime.Now.ToString("t"), 28, Look.Ink, X(rightEdge - 140), Y(50) + drop, 140 * _u, 42 * _u, 2);

            float gearD = 54 * _u, gearX = X(rightEdge - 210), gearY = Y(44) + drop;
            Fill(g, Look.Glass, gearX, gearY, gearD, gearD, gearD / 2);
            Glyph(g, "gear", gearX + gearD / 2, gearY + gearD / 2, 26 * _u, Look.Soft);
            _rounds["fr:sources"] = gearD / 2;
            Place("fr:sources", gearX, gearY, gearD, gearD, false);

            var activeDl = CatalogSync.SnapshotDownloads();
            float ringD = 58 * _u, ringX = X(rightEdge - 282), ringY = Y(42) + drop;
            Fill(g, Look.GlassStrong, ringX, ringY, ringD, ringD, ringD / 2);
            using (var track = new Pen(_h.A(Color.FromArgb(65, Look.Ink)), 4.5f * _u))
                g.DrawEllipse(track, ringX + 3 * _u, ringY + 3 * _u, ringD - 6 * _u, ringD - 6 * _u);
            if (activeDl.Count > 0)
            {
                float avg = (float)activeDl.Average(d => d.Percent);
                using var arc = new Pen(_h.A(Look.Mark), 5 * _u) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(arc, ringX + 3 * _u, ringY + 3 * _u, ringD - 6 * _u, ringD - 6 * _u, -90, Math.Max(12, avg * 3.6f));
                float bd = 24 * _u;
                Fill(g, Look.Card, ringX + ringD - bd * .75f, ringY - 3 * _u, bd, bd, bd / 2);
                Words(g, activeDl.Count.ToString(), 15, Look.Ink, ringX + ringD - bd * .75f, ringY - 3 * _u, bd, bd);
            }
            Glyph(g, "down", ringX + ringD / 2, ringY + ringD / 2, 24 * _u, activeDl.Count > 0 ? Look.Blue : Look.Ink);
            _rounds["fr:gtab:downloads"] = ringD / 2;
            Place("fr:gtab:downloads", ringX, ringY, ringD, ringD, false);

            using var line = new Pen(_h.A(Color.FromArgb(Look.Dark ? 90 : 160, Look.Ink)), Math.Max(1, 1.5f * _u));
            g.DrawLine(line, X(50), Y(136), X(1550), Y(136));
        }

        // Greyed-out progress overlay for a Library tile when a download / Easy Setup task is active
        void DrawLibraryProgressOverlay(Graphics g, GameEntry game, float x, float y, float size, float round)
        {
            var prog = CatalogSync.ProgressOf(game.Id) ?? CatalogSync.ProgressOf(FeedFetcher.NormalizeTitleKey(game.Name));
            if (prog == null) return;
            Fill(g, Look.Dark ? Color.FromArgb(180, 22, 26, 34) : Color.FromArgb(155, 220, 224, 230), x, y, size, size, round);
            float pad = size * .10f, bh = 10 * _u, by = y + size - pad - bh - 30 * _u, bw = size - 2 * pad;
            Fill(g, Look.Dark ? Color.FromArgb(180, 74, 84, 100) : Color.FromArgb(200, 255, 255, 255), x + pad, by, bw, bh, bh / 2);
            Fill(g, Look.Mark, x + pad, by, Math.Max(bh, bw * (float)(Math.Clamp(prog.Percent, 0, 100) / 100.0)), bh, bh / 2);
            Words(g, $"{(prog.Stage.Contains("Recomp") ? "Setting up" : "Downloading")}... {(int)Math.Round(prog.Percent)}%", 18, Look.Ink, x + 8 * _u, by + bh + 6 * _u, size - 16 * _u, 24 * _u);
        }

        // ---- Catalog screen (instant local SQLite read, games-first box art grid)

        GameEntry CatalogCoverEntry(CatalogReleaseRow rel)
        {
            string gameTitle = FeedFetcher.ResolveGameTitle(rel);
            string gameKey = FeedFetcher.NormalizeTitleKey(gameTitle);
            if (!_catalogCovers.TryGetValue(rel.Id, out var entry))
            {
                var matched = _games.FirstOrDefault(g => FeedFetcher.NormalizeTitleKey(g.Name) == gameKey || FeedFetcher.NormalizeTitleKey(g.Name) == rel.TitleKey);
                string localPersisted = !string.IsNullOrEmpty(rel.CoverUrl) && File.Exists(rel.CoverUrl) ? rel.CoverUrl : "";
                string autoPath = localPersisted.Length > 0 ? localPersisted : CoverArt.CachedPath(FriendsPlace.Folder, gameTitle);
                string cover = autoPath.Length > 0 ? autoPath : (matched != null && !matched.NeedsCover && matched.Cover.Length > 0 ? matched.Cover : "");
                entry = new GameEntry
                {
                    Id = "cat|" + rel.Id,
                    Name = gameTitle,
                    Kind = "Recomp",
                    Cover = cover,
                    NeedsCover = cover.Length == 0 && CoverArt.SanitizeTitle(gameTitle).Length > 0,
                };
                _catalogCovers[rel.Id] = entry;
            }
            else if (entry.Cover.Length == 0)
            {
                string autoPath = CoverArt.CachedPath(FriendsPlace.Folder, gameTitle);
                if (autoPath.Length > 0) { entry.Cover = autoPath; entry.NeedsCover = false; }
                else
                {
                    var matched = _games.FirstOrDefault(g => FeedFetcher.NormalizeTitleKey(g.Name) == gameKey && !g.NeedsCover && g.Cover.Length > 0);
                    if (matched != null) { entry.Cover = matched.Cover; entry.NeedsCover = false; }
                }
            }
            return entry;
        }

        void Catalog(Graphics g)
        {
            if (!_catalogLoaded) ReloadCatalogFromSqlite();
            GamesTopBar(g, "catalog");

            // Search bar + filter pills
            float tbY = Y(154), tbH = 48 * _u;
            float searchW = 470 * _u, searchX = X(82);
            Fill(g, Look.GlassStrong, searchX, tbY, searchW, tbH, tbH / 2);
            Words(g, _catalogSearch.Length > 0 ? "Search: " + _catalogSearch : "Search games...", 21, _catalogSearch.Length > 0 ? Look.Ink : Look.Soft, searchX + 24 * _u, tbY, searchW - 44 * _u, tbH, 0, false);
            _rounds["fr:catsearch"] = tbH / 2;
            Place("fr:catsearch", searchX, tbY, searchW, tbH);

            var chips = new[] { ("all", "All"), ("easy", "Easy Setup"), ("verified", "Verified"), ("installed", "Installed"), ("updates", "Updates") };
            float cx = searchX + searchW + 16 * _u;
            foreach (var (cid, cname) in chips)
            {
                string hit = "fr:catflt:" + cid;
                float cw = Math.Max(92 * _u, FriendWords.Width(g, cname, F(20)) + 36 * _u);
                bool on = _catalogFilter == cid;
                Fill(g, on ? Look.ChipActiveBg : Look.Glass, cx, tbY, cw, tbH, tbH / 2);
                if (on)
                {
                    using var pen = new Pen(_h.A(Look.Mark), 2.2f * _u);
                    using var p = Pill(cx, tbY, cw, tbH, tbH / 2);
                    g.DrawPath(pen, p);
                }
                Words(g, cname, 20, on ? Look.Blue : Look.Ink, cx, tbY, cw, tbH);
                _rounds[hit] = tbH / 2;
                Place(hit, cx, tbY, cw, tbH);
                cx += cw + 12 * _u;
            }

            // Right-side Sync Now button
            float syncW = 148 * _u, syncX = X(1518) - syncW;
            Fill(g, Look.GlassStrong, syncX, tbY, syncW, tbH, tbH / 2);
            Words(g, _catalogSyncing ? "Syncing..." : "Sync Now", 20, Look.Blue, syncX, tbY, syncW, tbH);
            _rounds["fr:catsync"] = tbH / 2;
            Place("fr:catsync", syncX, tbY, syncW, tbH);

            // Filter catalog rows (search matches both actual game title and underlying source/release)
            var installedKeys = new HashSet<string>(_games.Select(o => FeedFetcher.NormalizeTitleKey(o.Name)), StringComparer.OrdinalIgnoreCase);
            var filtered = _catalogRows.Where(r =>
            {
                string gameTitle = FeedFetcher.ResolveGameTitle(r);
                string gameKey = FeedFetcher.NormalizeTitleKey(gameTitle);
                if (_catalogSearch.Length > 0 && !gameTitle.Contains(_catalogSearch, StringComparison.OrdinalIgnoreCase) && !r.Title.Contains(_catalogSearch, StringComparison.OrdinalIgnoreCase) && !r.SourceName.Contains(_catalogSearch, StringComparison.OrdinalIgnoreCase))
                    return false;
                bool inst = installedKeys.Contains(gameKey) || installedKeys.Contains(r.TitleKey);
                var ig = inst ? _games.FirstOrDefault(o => FeedFetcher.NormalizeTitleKey(o.Name) == gameKey || FeedFetcher.NormalizeTitleKey(o.Name) == r.TitleKey) : null;
                bool upd = ig != null && !string.IsNullOrEmpty(r.Version) && r.Version != "Latest" && GameLibrary.IsNewer(r.Version, ig.Version);
                return _catalogFilter switch
                {
                    "verified" => !string.IsNullOrEmpty(r.Sha256),
                    "installed" => inst,
                    "updates" => upd,
                    _ => true
                };
            }).ToList();

            Words(g, $"{filtered.Count} Games Available", 19, Look.Soft, X(1100), Y(206), 418 * _u, 28 * _u, 2, false);

            if (filtered.Count == 0)
            {
                Words(g, _catalogRows.Count == 0 ? "No games cached yet. Press Sync Now or add feeds in Manage Sources." : "No matching games.", 26, Look.Soft, X(160), Y(400), 1280 * _u, 50 * _u);
                return;
            }

            const int across = 5;
            const float cardW = 264, cardH = 338, left = 82;
            float stepX = (1436f - cardW) / (across - 1);
            int rows = (filtered.Count + across - 1) / across;
            float whole = rows * (cardH + 26) + 20, room = 582, most = Math.Max(0, whole - room);
            for (int i = 0; i < filtered.Count; i++)
            {
                string id = "fr:catopen:" + filtered[i].Id;
                float ry = (i / across) * (cardH + 26);
                if (Marked(id) && _steer)
                {
                    if (ry - 24 < _slide) _slide = ry - 24;
                    else if (ry + cardH + 24 > _slide + room) _slide = ry + cardH + 24 - room;
                }
            }
            _steer = false;
            _slide = Math.Clamp(_slide, 0, most);
            float slide = Sway("slide", _slide, _slide, 240, 30);

            var clipRect = new RectangleF(0, Y(236), _w, Y(826) - Y(236));
            if (_card.Length == 0) _markerClip = clipRect;
            var keep = g.Save();
            g.SetClip(clipRect, CombineMode.Intersect);

            for (int i = 0; i < filtered.Count; i++)
            {
                var rel = filtered[i];
                string id = "fr:catopen:" + rel.Id;
                float x = X(left + i % across * stepX), y = Y(244 + i / across * (cardH + 26) - slide);
                float cw = cardW * _u, ch = cardH * _u;
                bool visible = y + ch > Y(230) && y < Y(830);
                if (visible)
                {
                    bool mark = Marked(id) && _card.Length == 0;
                    string gameTitle = FeedFetcher.ResolveGameTitle(rel);
                    string gameKey = FeedFetcher.NormalizeTitleKey(gameTitle);
                    bool inst = installedKeys.Contains(gameKey) || installedKeys.Contains(rel.TitleKey);
                    var ig = inst ? _games.FirstOrDefault(o => FeedFetcher.NormalizeTitleKey(o.Name) == gameKey || FeedFetcher.NormalizeTitleKey(o.Name) == rel.TitleKey) : null;
                    bool upd = ig != null && !string.IsNullOrEmpty(rel.Version) && rel.Version != "Latest" && GameLibrary.IsNewer(rel.Version, ig.Version);
                    var covEntry = CatalogCoverEntry(rel);

                    Scaled(g, x, y, cw, ch, Size(id, i, .025f), () =>
                    {
                        Lifted(g, x, y, cw, ch, 16 * _u, mark ? .8f : 0);
                        float pad = 10 * _u, artS = cw - 2 * pad;
                        Cover(g, covEntry, x + pad, y + pad, artS, 12 * _u);

                        // Top-left status badge
                        string badge = upd ? "Update Ready" : inst ? "Installed" : "Easy Setup";
                        Color bBg = upd || inst ? Look.BadgeGreenBg : Look.BadgeCyanBg;
                        Color bInk = upd || inst ? Look.Green : Look.Blue;
                        float bw = FriendWords.Width(g, badge, F(15)) + 20 * _u;
                        Fill(g, bBg, x + pad + 8 * _u, y + pad + 8 * _u, bw, 28 * _u, 14 * _u);
                        Words(g, badge, 15, bInk, x + pad + 8 * _u, y + pad + 8 * _u, bw, 28 * _u);

                        // Top-right blue verified badge ONLY when release provides an actual SHA-256 digest
                        if (!string.IsNullOrEmpty(rel.Sha256))
                        {
                            float vd = 26 * _u;
                            Fill(g, Look.Blue, x + pad + artS - vd - 8 * _u, y + pad + 8 * _u, vd, vd, vd / 2);
                            Glyph(g, "check", x + pad + artS - vd / 2 - 8 * _u, y + pad + 8 * _u + vd / 2, 13 * _u, Color.White);
                        }

                        // Games-first card face: actual game title + clean version/status (recomp/repo details stay inside Details / Easy Setup)
                        Words(g, gameTitle, 20, mark ? Look.Blue : Look.Ink, x + pad + 2 * _u, y + pad + artS + 8 * _u, artS - 4 * _u, 28 * _u, 0);
                        string cleanVer = !string.IsNullOrEmpty(rel.Version) && rel.Version != "Latest" ? rel.Version : "";
                        string sub = cleanVer.Length > 0 ? $"Native PC Port  \u2022  {cleanVer}" : "Native PC Port";
                        Words(g, sub, 16, Look.Soft, x + pad + 2 * _u, y + pad + artS + 38 * _u, artS - 4 * _u, 22 * _u, 0, false);
                    });

                    float a = Math.Max(y, Y(236)), b = Math.Min(y + ch, Y(826));
                    if (b > a) _h.AddHit(id, x, a, cw, b - a);
                }
                _rounds[id] = 16 * _u;
                _spots.Add(new(id, new RectangleF(x, y, cw, ch)));
            }
            g.Restore(keep);
        }

        // ---- Downloads & Recompilation screen

        void Downloads(Graphics g)
        {
            if (!_catalogLoaded) ReloadCatalogFromSqlite();
            GamesTopBar(g, "downloads");

            // Header + action buttons
            Words(g, "Downloads & Recompilation", 32, Look.Ink, X(82), Y(150), 760 * _u, 44 * _u, 0);
            Words(g, "Active tasks, staged updates, and asset preparation. SHA-256 checksums are verified when published.", 19, Look.Soft, X(82), Y(194), 920 * _u, 28 * _u, 0, false);

            float btnY = Y(158), btnH = 44 * _u;
            float checkW = 210 * _u, pauseW = 148 * _u;
            float pauseX = X(1518) - pauseW, checkX = pauseX - checkW - 14 * _u;
            Fill(g, Look.GlassStrong, checkX, btnY, checkW, btnH, 11 * _u);
            Words(g, _catalogSyncing ? "Checking..." : "Check for Updates", 19, Look.Ink, checkX, btnY, checkW, btnH);
            _rounds["fr:catsync"] = 11 * _u;
            Place("fr:catsync", checkX, btnY, checkW, btnH);

            Fill(g, Look.GlassStrong, pauseX, btnY, pauseW, btnH, 11 * _u);
            Words(g, _downloadsPaused ? "Resume All" : "Pause All", 19, Look.Ink, pauseX, btnY, pauseW, btnH);
            _rounds["fr:dlpauseall"] = 11 * _u;
            Place("fr:dlpauseall", pauseX, btnY, pauseW, btnH);

            var active = CatalogSync.SnapshotDownloads();
            var updatesReady = _games.Where(o => o.Newer.Length > 0).ToList();

            var clipRect = new RectangleF(0, Y(232), _w, Y(826) - Y(232));
            if (_card.Length == 0) _markerClip = clipRect;
            var keep = g.Save();
            g.SetClip(clipRect, CombineMode.Intersect);

            float y = 240 - Sway("slide", Math.Max(0, _slide), Math.Max(0, _slide), 240, 30);
            const float x0 = 82, w = 1436;

            // Section 1: Recompiling / Setup
            Words(g, "Recompiling / Setup", 21, Look.Ink, X(x0), Y(y), 400 * _u, 30 * _u, 0);
            y += 38;
            if (active.Count == 0)
            {
                Lifted(g, X(x0), Y(y), w * _u, 74 * _u, 14 * _u, 0);
                Words(g, "No active downloads or setup tasks right now.", 21, Look.Soft, X(x0 + 24), Y(y), (w - 48) * _u, 74 * _u, 0, false);
                y += 92;
            }
            else
            {
                foreach (var d in active)
                {
                    float cardH = 104 * _u, yy = Y(y);
                    Lifted(g, X(x0), yy, w * _u, cardH, 14 * _u, 0);
                    var ge = _games.FirstOrDefault(o => o.Id == d.GameId) ?? new GameEntry { Id = d.GameId, Name = d.Title, Cover = d.CoverPath };
                    Cover(g, ge, X(x0 + 14), yy + 14 * _u, 76 * _u, 10 * _u);
                    Words(g, d.Title, 23, Look.Ink, X(x0 + 106), yy + 12 * _u, 640 * _u, 32 * _u, 0);
                    Words(g, $"{d.Stage}  \u2022  {(int)Math.Round(d.Percent)}%  \u2022  {d.Speed}  \u2022  {d.Eta}", 18, Look.Soft, X(x0 + 106), yy + 44 * _u, 900 * _u, 24 * _u, 0, false);

                    // Badges on right
                    if (d.HashVerified)
                    {
                        float pw = 158 * _u;
                        Fill(g, Look.BadgeGreenBg, X(x0 + w - 280), yy + 14 * _u, pw, 28 * _u, 14 * _u);
                        Words(g, "\u2713 Hash Verified", 16, Look.Green, X(x0 + w - 280), yy + 14 * _u, pw, 28 * _u);
                    }
                    else if (d.SafeUpdate)
                    {
                        float pw = 166 * _u;
                        Fill(g, Look.BadgeCyanBg, X(x0 + w - 288), yy + 14 * _u, pw, 28 * _u, 14 * _u);
                        Words(g, "SHA-256 Expected", 15, Look.Blue, X(x0 + w - 288), yy + 14 * _u, pw, 28 * _u);
                    }

                    // Progress bar
                    float barX = X(x0 + 106), barY = yy + 76 * _u, barW = (w - 236) * _u, barH = 10 * _u;
                    Fill(g, Look.Line, barX, barY, barW, barH, barH / 2);
                    Fill(g, Look.Mark, barX, barY, Math.Max(barH, barW * (float)(Math.Clamp(d.Percent, 0, 100) / 100.0)), barH, barH / 2);

                    // Pause / Cancel circular buttons
                    string pid = "fr:dlpause:" + d.GameId, cid = "fr:dlcancel:" + d.GameId;
                    float bd = 38 * _u;
                    Fill(g, Look.SurfaceAlt, X(x0 + w - 104), yy + 32 * _u, bd, bd, bd / 2);
                    Words(g, d.Paused ? "\u25b6" : "||", 16, Look.Ink, X(x0 + w - 104), yy + 32 * _u, bd, bd);
                    _rounds[pid] = bd / 2; Place(pid, X(x0 + w - 104), yy + 32 * _u, bd, bd);

                    Fill(g, Look.SurfaceAlt, X(x0 + w - 54), yy + 32 * _u, bd, bd, bd / 2);
                    Words(g, "\u2715", 16, Look.Ink, X(x0 + w - 54), yy + 32 * _u, bd, bd);
                    _rounds[cid] = bd / 2; Place(cid, X(x0 + w - 54), yy + 32 * _u, bd, bd);

                    y += 120;
                }
            }

            // Section 2: Updates Ready
            string upHeadId = "fr:dlupdtoggle";
            Words(g, $"{(_updatesExpanded ? "\u25be" : "\u25b8")}  Updates Ready ({updatesReady.Count})", 21, Look.Ink, X(x0), Y(y), 400 * _u, 30 * _u, 0);
            _rounds[upHeadId] = 8 * _u;
            Place(upHeadId, X(x0), Y(y), 300 * _u, 32 * _u);
            y += 40;

            if (_updatesExpanded)
            {
                if (updatesReady.Count == 0)
                {
                    Lifted(g, X(x0), Y(y), w * _u, 68 * _u, 14 * _u, 0);
                    Words(g, "All installed games are up to date.", 20, Look.Soft, X(x0 + 24), Y(y), (w - 48) * _u, 68 * _u, 0, false);
                    y += 84;
                }
                else
                {
                    foreach (var ug in updatesReady)
                    {
                        float cardH = 88 * _u, yy = Y(y);
                        Lifted(g, X(x0), yy, w * _u, cardH, 14 * _u, 0);
                        Cover(g, ug, X(x0 + 14), yy + 12 * _u, 64 * _u, 10 * _u);
                        Words(g, ug.Name, 22, Look.Ink, X(x0 + 96), yy + 14 * _u, 700 * _u, 30 * _u, 0);
                        Words(g, $"Update {ug.Version} \u2192 {ug.Newer}  \u2022  Staged Safe Update", 18, Look.Soft, X(x0 + 96), yy + 46 * _u, 760 * _u, 24 * _u, 0, false);

                        string uid = "fr:dlapply:" + ug.Id;
                        float ubW = 134 * _u, ubH = 42 * _u, ubX = X(x0 + w - 154), ubY = yy + 23 * _u;
                        Fill(g, Look.Mark, ubX, ubY, ubW, ubH, 10 * _u);
                        Words(g, "Update", 20, Color.White, ubX, ubY, ubW, ubH);
                        _rounds[uid] = 10 * _u;
                        Place(uid, ubX, ubY, ubW, ubH);
                        y += 102;
                    }
                }
            }

            // Section 3: Recently Completed
            y += 8;
            Words(g, "Recently Completed", 21, Look.Ink, X(x0), Y(y), 400 * _u, 30 * _u, 0);
            y += 38;
            if (_downloadHistory.Count == 0)
            {
                Lifted(g, X(x0), Y(y), w * _u, 64 * _u, 14 * _u, 0);
                Words(g, "Completed installations and verified updates appear here.", 19, Look.Soft, X(x0 + 24), Y(y), (w - 48) * _u, 64 * _u, 0, false);
            }
            else
            {
                foreach (var h in _downloadHistory.Take(6))
                {
                    float rh = 56 * _u, yy = Y(y);
                    Lifted(g, X(x0), yy, w * _u, rh, 12 * _u, 0);
                    Words(g, $"{h.Title}  \u2022  {h.Status}  \u2022  {h.CompletedAt}", 19, Look.Ink, X(x0 + 22), yy, (w - 80) * _u, rh, 0, false);
                    Glyph(g, "check", X(x0 + w - 34), yy + rh / 2, 20 * _u, Look.Green);
                    y += 64;
                }
            }

            g.Restore(keep);
        }

        // ---- Easy Setup Frosted-Glass Modal (matches Image 3 reference mockup)

        void OpenEasySetup(CatalogReleaseRow rel)
        {
            _setupRelease = rel;
            _setupGame = CatalogCoverEntry(rel);
            _setupRomGen++;
            _setupRomPath = "";
            _setupRomSha = "";
            _setupRomVerifying = false;
            string parentDir = Path.GetDirectoryName(_h.Root) ?? _h.Root;
            string slug = FeedFetcher.SafeFolderSlug(string.IsNullOrEmpty(rel.TitleKey) ? FeedFetcher.ResolveGameTitle(rel) : rel.TitleKey, rel.Id);
            _setupDest = Path.Combine(parentDir, slug);
            _card = "setup:" + rel.Id;
        }

        void EasySetupCard(Graphics g)
        {
            if (_setupRelease == null || _setupGame == null) { _card = ""; return; }
            var rel = _setupRelease;

            float dark = Math.Clamp(Sway("dim", 1, 0, 200, 28), 0, 1);
            using (var b = new SolidBrush(_h.A(Color.FromArgb((int)(110 * dark), 0, 0, 0)))) g.FillRectangle(b, 0, 0, _w, _hh);
            _spots.Clear();
            _h.AddHit("fr:leave", 0, _h.HeaderPx * _h.S, _w, _hh);

            const float mw = 1120, mh = 640;
            float x = X((1600 - mw) / 2f), y = Y((840 - mh) / 2f), w = mw * _u, h = mh * _u;
            float pop = Sway("pop", 1, .76f, 420, 21);
            var keep = g.Save();
            g.TranslateTransform(X(800), y + h / 2); g.ScaleTransform(pop, pop); g.TranslateTransform(-X(800), -y - h / 2);

            Lifted(g, x, y, w, h, 24 * _u, 1);
            // Header with vertical cyan accent bar (shows actual game title; underlying recomp/repo details below cover)
            string gameTitle = FeedFetcher.ResolveGameTitle(rel);
            string repoSlug = FeedFetcher.RepoSlugFromUrl(rel.SourceUrl) ?? rel.SourceName;
            Fill(g, Look.Mark, x + 34 * _u, y + 30 * _u, 6 * _u, 36 * _u, 3 * _u);
            Words(g, "Easy Setup  \u2022  " + gameTitle, 32, Look.Ink, x + 54 * _u, y + 26 * _u, w - 120 * _u, 44 * _u, 0);
            Words(g, "\u2715", 26, Look.Soft, x + w - 66 * _u, y + 26 * _u, 40 * _u, 40 * _u);
            _rounds["fr:leave"] = 20 * _u;
            Place("fr:leave", x + w - 66 * _u, y + 26 * _u, 40 * _u, 40 * _u, false);

            // Left column: cover art + badges + underlying recomp project/repo source + description
            float lx = x + 36 * _u, ly = y + 96 * _u, covS = 310 * _u;
            Cover(g, _setupGame, lx, ly, covS, 16 * _u);
            string leftBadge = !string.IsNullOrEmpty(rel.Sha256) ? "\u2713 Checksum Provided   \u26a1 Easy Setup" : "\u26a1 Easy Setup  \u2022  GitHub Source";
            Words(g, leftBadge, 18, Look.Blue, lx, ly + covS + 14 * _u, covS, 28 * _u, 0);
            Words(g, $"Source: {repoSlug}", 17, Look.Ink, lx, ly + covS + 44 * _u, covS, 24 * _u, 0, false);
            Words(g, $"Build: {rel.Title} ({rel.Version ?? "Latest"})", 16, Look.Soft, lx, ly + covS + 70 * _u, covS, 24 * _u, 0, false);
            Words(g, "Bring your own legal dump; no game files included.", 16, Look.Soft, lx, ly + covS + 98 * _u, covS, 38 * _u, 0, false);

            // Right column: ROM picker + hash pill + destination + switches + progress + buttons
            float rx = x + 382 * _u, rw = w - 418 * _u;
            Words(g, "Select Game File (ROM / Dump)", 21, Look.Ink, rx, ly, rw, 28 * _u, 0);
            float inY = ly + 34 * _u, inH = 44 * _u, brW = 132 * _u;
            Fill(g, Look.InputBg, rx, inY, rw - brW - 12 * _u, inH, 10 * _u);
            using (var pen = new Pen(_h.A(Look.Line), 1.4f * _u)) using (var p = Pill(rx, inY, rw - brW - 12 * _u, inH, 10 * _u)) g.DrawPath(pen, p);
            Words(g, _setupRomPath.Length > 0 ? _setupRomPath : "Choose a legal .xci / .nsp / ROM dump...", 18, _setupRomPath.Length > 0 ? Look.Ink : Look.Soft, rx + 12 * _u, inY, rw - brW - 32 * _u, inH, 0, false);

            Fill(g, Look.Mark, rx + rw - brW, inY, brW, inH, 10 * _u);
            Words(g, "Browse...", 20, Color.White, rx + rw - brW, inY, brW, inH);
            _rounds["fr:setuprom"] = 10 * _u;
            Place("fr:setuprom", rx + rw - brW, inY, brW, inH);

            // Local SHA-256 digest pill (honest: reports computed digest without falsely claiming verification against an unknown reference)
            float pillY = inY + 54 * _u;
            string hashTxt = _setupRomVerifying ? "Computing local SHA-256..." : _setupRomSha.Length > 0 ? $"SHA-256 computed \u2022 {_setupRomSha[..12]}... (saved to setup options)" : "Select a dump to compute its local SHA-256 digest";
            Fill(g, _setupRomSha.Length > 0 ? Look.BadgeCyanBg : Look.SurfaceAlt, rx, pillY, rw, 34 * _u, 10 * _u);
            Words(g, hashTxt, 17, _setupRomSha.Length > 0 ? Look.Blue : Look.Soft, rx + 14 * _u, pillY, rw - 28 * _u, 34 * _u, 0);

            // Destination
            float dstY = pillY + 48 * _u;
            Words(g, "Setup Destination", 20, Look.Ink, rx, dstY, rw - 120 * _u, 26 * _u, 0);
            Words(g, "Installed to: " + _setupDest, 18, Look.Soft, rx, dstY + 28 * _u, rw - 130 * _u, 26 * _u, 0, false);
            Fill(g, Look.SurfaceAlt, rx + rw - 116 * _u, dstY + 12 * _u, 116 * _u, 36 * _u, 9 * _u);
            Words(g, "Change...", 17, Look.Ink, rx + rw - 116 * _u, dstY + 12 * _u, 116 * _u, 36 * _u);
            _rounds["fr:setupdest"] = 9 * _u;
            Place("fr:setupdest", rx + rw - 116 * _u, dstY + 12 * _u, 116 * _u, 36 * _u);

            // Configuration toggles (reusing Home.cs Sway switch style!)
            float cfgY = dstY + 72 * _u;
            Words(g, "Configuration", 20, Look.Ink, rx, cfgY, rw, 26 * _u, 0);
            DrawMiniSwitch(g, "fr:setupctrl", "Enable Controller Support", _setupController, rx, cfgY + 34 * _u, 320 * _u);
            DrawMiniSwitch(g, "fr:setuphd", "Install HD Asset Pack", _setupHdPack, rx + 340 * _u, cfgY + 34 * _u, 300 * _u);

            // Progress bar (uses same SafeFolderSlug operation ID as StartEasySetupDownload)
            string setupOpId = FeedFetcher.SafeFolderSlug(string.IsNullOrEmpty(rel.TitleKey) ? gameTitle : rel.TitleKey, rel.Id);
            var prog = CatalogSync.ProgressOf(setupOpId);
            float prY = cfgY + 86 * _u;
            float pct = prog != null ? (float)prog.Percent : 0f;
            Words(g, prog?.Stage ?? (string.IsNullOrEmpty(rel.DownloadUrl) ? "Ready to open release or stage local setup" : "Ready to download, verify SHA-256, back up saves & extract"), 18, Look.Ink, rx, prY, rw - 70 * _u, 26 * _u, 0, false);
            if (prog != null) Words(g, $"{(int)Math.Round(pct)}%", 18, Look.Ink, rx + rw - 64 * _u, prY, 64 * _u, 26 * _u, 2);
            Fill(g, Look.Line, rx, prY + 32 * _u, rw, 10 * _u, 5 * _u);
            if (pct > 0) Fill(g, Look.Mark, rx, prY + 32 * _u, Math.Max(10 * _u, rw * pct / 100f), 10 * _u, 5 * _u);

            DrawMiniSwitch(g, "fr:setupmin", "Run in background & minimize to Library", _setupMinimize, rx, prY + 54 * _u, 460 * _u);

            // Bottom action buttons
            float actY = y + h - 82 * _u, actH = 52 * _u, halfW = (rw - 16 * _u) / 2f;
            Fill(g, Look.Mark, rx, actY, halfW, actH, 12 * _u);
            Words(g, "Easy Setup (Recompile)", 22, Color.White, rx, actY, halfW, actH);
            _rounds["fr:setupgo"] = 12 * _u;
            Place("fr:setupgo", rx, actY, halfW, actH);

            Fill(g, Look.SurfaceAlt, rx + halfW + 16 * _u, actY, halfW, actH, 12 * _u);
            Words(g, "Cancel", 22, Look.Ink, rx + halfW + 16 * _u, actY, halfW, actH);
            _rounds["fr:leave"] = 12 * _u;
            Place("fr:leave", rx + halfW + 16 * _u, actY, halfW, actH);

            g.Restore(keep);
        }

        void DrawMiniSwitch(Graphics g, string id, string label, bool on, float x, float y, float w)
        {
            float sw = 54 * _u, sh = 28 * _u, k = Math.Clamp(Sway("switch:" + id, on ? 1 : 0, on ? 1 : 0, 420, 22), 0, 1);
            Fill(g, Mood.Mix(Look.Off, Look.Mark, k), x, y, sw, sh, sh / 2);
            float d = sh - 6 * _u;
            Fill(g, Color.White, x + 3 * _u + (sw - sh) * k, y + 3 * _u, d, d, d / 2);
            Words(g, label, 18, Look.Ink, x + sw + 12 * _u, y, w - sw - 12 * _u, sh, 0, false);
            _rounds[id] = 8 * _u;
            Place(id, x, y - 4 * _u, w, sh + 8 * _u);
        }

        bool CatalogClick(string id)
        {
            if (id.StartsWith("fr:gtab:"))
            {
                string next = id[8..];
                _card = ""; _slide = 0; _screen = next;
                if (next == "games") LookForGames();
                else if (!_catalogLoaded) ReloadCatalogFromSqlite();
                return true;
            }
            if (id == "fr:sources") { OpenManageSources(); return true; }
            if (id == "fr:catsync") { TriggerCatalogSync(silent: false); return true; }
            if (id.StartsWith("fr:catflt:")) { _catalogFilter = id[10..]; _slide = 0; return true; }
            if (id == "fr:catsearch")
            {
                string? q = PromptText("Search Catalog", "Filter by game title or source (leave blank to clear):", _catalogSearch);
                if (q != null) { _catalogSearch = q.Trim(); _slide = 0; }
                return true;
            }
            if (id.StartsWith("fr:catopen:") && long.TryParse(id.AsSpan(11), out long rid))
            {
                if (_catalogRows.FirstOrDefault(r => r.Id == rid) is { } rel) OpenEasySetup(rel);
                return true;
            }
            if (id == "fr:dlupdtoggle") { _updatesExpanded = !_updatesExpanded; return true; }
            if (id == "fr:dlpauseall") { _downloadsPaused = !_downloadsPaused; CatalogSync.SetAllPaused(_downloadsPaused); return true; }
            if (id.StartsWith("fr:dlpause:"))
            {
                string gid = id[11..];
                var cur = CatalogSync.ProgressOf(gid);
                if (cur != null) CatalogSync.SetPaused(gid, !cur.Paused);
                return true;
            }
            if (id.StartsWith("fr:dlcancel:")) { CatalogSync.CancelDownload(id[12..]); return true; }
            if (id.StartsWith("fr:dlapply:"))
            {
                string gid = id[11..];
                var game = _games.FirstOrDefault(o => o.Id == gid);
                if (game != null) StartSafeUpdateForGame(game);
                return true;
            }
            if (id == "fr:setupctrl") { _setupController = !_setupController; return true; }
            if (id == "fr:setuphd") { _setupHdPack = !_setupHdPack; return true; }
            if (id == "fr:setupmin") { _setupMinimize = !_setupMinimize; return true; }
            if (id == "fr:setuprom")
            {
                using var dlg = new OpenFileDialog { Title = "Select Game File (ROM / Dump)", Filter = "Game Dumps|*.xci;*.nsp;*.z64;*.n64;*.iso;*.bin|All Files|*.*" };
                if (dlg.ShowDialog(_h.Window) == DialogResult.OK)
                {
                    int gen = ++_setupRomGen;
                    _setupRomPath = dlg.FileName;
                    _setupRomSha = "";
                    _setupRomVerifying = true;
                    string path = dlg.FileName;
                    Task.Run(() =>
                    {
                        using var fs = File.OpenRead(path);
                        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
                    }).ContinueWith(t =>
                    {
                        if (_disposed) return;
                        try
                        {
                            _h.Window.BeginInvoke(new Action(() =>
                            {
                                if (gen != _setupRomGen) return;   // ignore stale verification from an earlier selection
                                _setupRomVerifying = false;
                                if (t.IsCompletedSuccessfully && _setupRomPath == path) _setupRomSha = t.Result;
                                _h.Redraw();
                            }));
                        }
                        catch (InvalidOperationException) { }
                    }, TaskScheduler.Default);
                }
                return true;
            }
            if (id == "fr:setupdest" && _setupRelease is { } destRel)
            {
                using var dlg = new FolderBrowserDialog { Description = "Choose setup parent folder (a dedicated game subfolder will be used)", UseDescriptionForTitle = true };
                if (dlg.ShowDialog(_h.Window) == DialogResult.OK)
                {
                    string slug = FeedFetcher.SafeFolderSlug(string.IsNullOrEmpty(destRel.TitleKey) ? FeedFetcher.ResolveGameTitle(destRel) : destRel.TitleKey, destRel.Id);
                    string chosenFull = Path.GetFullPath(dlg.SelectedPath);
                    string? chosenRoot = Path.GetPathRoot(chosenFull);
                    bool isDriveRoot = !string.IsNullOrEmpty(chosenRoot) && string.Equals(chosenFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), chosenRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
                    if (isDriveRoot)
                    {
                        _setupDest = Path.Combine(chosenFull, slug);
                    }
                    else
                    {
                        string chosen = chosenFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                        _setupDest = (string.Equals(Path.GetFileName(chosen), slug, StringComparison.OrdinalIgnoreCase) && CatalogSync.IsDestinationOwnedOrEmpty(chosen, slug))
                            ? chosen
                            : Path.Combine(chosen, slug);
                    }
                }
                return true;
            }
            if (id == "fr:setupgo" && _setupRelease is { } setupRel)
            {
                if (_setupRomVerifying) { _note = "Wait a moment for the local SHA-256 digest to finish."; return true; }
                StartEasySetupDownload(setupRel);
                if (_setupMinimize) { _card = ""; _screen = "games"; }
                return true;
            }
            return false;
        }

        static void OpenSafeHttpsUrl(string? url, ref string note, string okNote)
        {
            if (!FeedFetcher.IsSafeHttpsUrl(url))
            {
                note = "Blocked unsafe or non-HTTPS release URL.";
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(url!) { UseShellExecute = true })?.Dispose();
                if (okNote.Length > 0) note = okNote;
            }
            catch (System.ComponentModel.Win32Exception) { note = "Could not open release page."; }
        }

        async void StartSafeUpdateForGame(GameEntry game)
        {
            if (game.Id == "smash")
            {
                if (_link.View.KeepSays == "Ready") Send("keepnow");
                else _note = _link.View.KeepWhy.Length > 0 ? _link.View.KeepWhy : "Waiting for verification with Friends";
                return;
            }
            string repo = Updates.RepoOf(game);
            if (repo.Length == 0)
            {
                _note = $"No verified source repository configured for {game.Name}.";
                return;
            }
            // Bind automatic executable replacement strictly to the configured trusted GitHub API repository
            // (custom_source.url), a trusted GitHub release asset URL, AND a provided SHA-256 digest
            var rel = _catalogRows.FirstOrDefault(r =>
                r.SourceKind == "github_releases"
                && string.Equals(FeedFetcher.TrustedGitHubApiRepo(r.SourceFeedUrl), repo, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(r.Sha256)
                && FeedFetcher.IsTrustedGitHubAssetUrl(r.DownloadUrl)
                && r.DownloadUrl!.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
            if (rel?.DownloadUrl is { Length: > 0 } dlUrl)
            {
                try
                {
                    await CatalogSync.ApplyGameUpdateAsync(TryGetCatalogStore(), game.Id, game.Name, game.Cover, dlUrl, rel.Sha256, game.Folder);
                    _note = $"{game.Name} updated & hash verified (saves backed up to .backups).";
                    LookForGames(true);
                }
                catch (Exception ex) { _note = $"Update failed for {game.Name}: {ex.Message}"; }
            }
            else
            {
                OpenSafeHttpsUrl("https://github.com/" + repo + "/releases/latest", ref _note, $"Opened verified release page for {game.Name}.");
            }
        }

        async void StartEasySetupDownload(CatalogReleaseRow rel)
        {
            string gameTitle = FeedFetcher.ResolveGameTitle(rel);
            string slug = FeedFetcher.SafeFolderSlug(string.IsNullOrEmpty(rel.TitleKey) ? gameTitle : rel.TitleKey, rel.Id);
            string romPath = _setupRomPath, romSha = _setupRomSha;
            bool ctrl = _setupController, hdPack = _setupHdPack;

            if (FeedFetcher.IsSafeHttpsUrl(rel.DownloadUrl) && rel.DownloadUrl!.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string parentFull = Path.GetFullPath(Path.GetDirectoryName(_h.Root) ?? _h.Root);
                    string parentTrim = parentFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    string destFull = string.IsNullOrWhiteSpace(_setupDest) ? "" : Path.GetFullPath(_setupDest);
                    string? destRoot = destFull.Length > 0 ? Path.GetPathRoot(destFull) : null;
                    bool isDriveRoot = !string.IsNullOrEmpty(destRoot) && string.Equals(destFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), destRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
                    string dest = (destFull.Length == 0 || isDriveRoot || string.Equals(destFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), parentTrim, StringComparison.OrdinalIgnoreCase))
                        ? Path.Combine(parentFull, slug)
                        : destFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                    if (!CatalogSync.IsDestinationOwnedOrEmpty(dest, slug))
                    {
                        _note = "Destination folder is not empty or belongs to another app. Choose an empty subfolder.";
                        _h.Redraw();
                        return;
                    }

                    string cfgJson = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        slug,
                        game = gameTitle,
                        source_url = rel.SourceUrl,
                        version = rel.Version,
                        rom_path = romPath,
                        rom_sha256 = romSha,
                        controller_support = ctrl,
                        hd_asset_pack = hdPack,
                        configured_at = DateTime.UtcNow.ToString("O")
                    }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                    await CatalogSync.ApplyGameUpdateAsync(TryGetCatalogStore(), slug, gameTitle, _setupGame?.Cover ?? "", rel.DownloadUrl, rel.Sha256, dest, setupConfigJson: cfgJson, requireOwnedSlug: slug);
                    _note = !string.IsNullOrEmpty(rel.Sha256)
                        ? $"{gameTitle} installed & hash verified."
                        : $"{gameTitle} installed (no upstream SHA-256 published).";
                    LookForGames(true);
                }
                catch (Exception ex) { _note = $"Setup failed: {ex.Message}"; }
            }
            else
            {
                OpenSafeHttpsUrl(rel.SourceUrl, ref _note, "Opened release page. Run Sync Now after installing.");
            }
        }

        string? PromptText(string title, string prompt, string initial)
        {
            using var sheet = new Sheet(title, 420, _h.Window.DeviceDpi / 96f);
            sheet.Words(prompt, 14, Modern.MutedInk);
            var tb = new TextBox { Text = initial };
            sheet.Field(tb);
            string? result = null;
            sheet.Row(("OK", true, () => { result = tb.Text; sheet.DialogResult = DialogResult.OK; }), ("Cancel", false, () => sheet.DialogResult = DialogResult.Cancel));
            sheet.StartPosition = FormStartPosition.CenterParent;
            return sheet.ShowDialog(_h.Window) == DialogResult.OK ? result : null;
        }
    }
}
