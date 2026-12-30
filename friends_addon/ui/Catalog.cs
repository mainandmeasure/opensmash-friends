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
        readonly Dictionary<string,string> _posterUrls = new();
        readonly Dictionary<long, (DateTime ExpiresAt, DownloadChoice[] Choices)> _resolvedParts = new();
        readonly HashSet<long> _startingDownloads = new();
        readonly Dictionary<long, CancellationTokenSource> _catalogResolveCts = new();
        readonly HashSet<long> _catalogResolvePaused = new();
        string _downloadDestination = "";
        string _downloadMirror = "Auto";
        bool _startDownloadsImmediately = true;
        CoverArt.GameInfo? _setupInfo;
        readonly Dictionary<long, long> _catalogNextProbe = new();
        bool _catalogLoaded, _catalogSyncing, _downloadsPaused;
        string _catalogFilter = "all";   // all | easy | verified | installed | updates
        string _catalogSearch = "";
        string _catalogCategory = "All";
        string _catalogSort = "Newest";  // Newest | A-Z | Most Sources | Verified
        bool _searchSelected, _editing;
        bool _searchEditing
        {
            get => _editing;
            set { _editing = value; _searchSelected = false; }
        }
        double _searchAnimAt = -10;
        readonly Dictionary<string, float> _tabSlides = new();
        readonly Dictionary<string, string> _tabFocus = new();
        readonly Dictionary<long, string> _catalogGenres = new();
        Dictionary<string, GameEntry>? _installedByKey;
        List<GameEntry>? _installedSnapshotRef;
        List<CatalogReleaseRow>? _filteredCache;
        (string, string, string, string, string) _filterKey;
        string _console = "All platforms";
        string _failedDownload = "";
        static readonly string[] Platforms = { "All platforms", "NES", "Nintendo Switch", "Nintendo Switch 2", "PC" };
        static readonly string[] CatalogCategories = { "All", "Action", "Action-Adventure", "RPG", "Racing", "Fighting", "Shooter", "Sports", "Platformer", "Horror", "Simulation", "Strategy", "Classic" };
        static readonly string[] CatalogSorts = { "Newest", "A-Z", "Most Sources", "Verified" };
        static IEnumerable<CatalogReleaseRow> Versions(CatalogReleaseRow r) => r.OtherSources.Prepend(r);
        bool OnConsole(CatalogReleaseRow r) => _console == Platforms[0] || r.ConsoleName == _console;

        Dictionary<string, GameEntry> InstalledMap()
        {
            if (_installedByKey != null && ReferenceEquals(_installedSnapshotRef, _games)) return _installedByKey;
            var map = new Dictionary<string, GameEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in _games)
            {
                string key = FeedFetcher.NormalizeTitleKey(g.Name);
                if (key.Length > 0) map.TryAdd(key, g);
            }
            _installedSnapshotRef = _games;
            return _installedByKey = map;
        }

        string CatalogGenreOf(CatalogReleaseRow r)
        {
            if (_catalogGenres.TryGetValue(r.Id, out var g)) return g;
            string? cached = CoverArt.ReadInfo(FriendsPlace.Folder, r.DisplayTitle)?.Genre;
            return _catalogGenres[r.Id] = GameIndex.InferCatalogGenre(r.DisplayTitle, r.ConsoleName, cached);
        }

        void SetCatalogSearch(string value)
        {
            if (_searchSelected) { _searchSelected = false; _h.Redraw(); }
            if (_catalogSearch == value) return;
            _catalogSearch = value;
            _filteredCache = null;
            _slide = 0;
            _springs.Remove("slide");
            _searchAnimAt = _clock.Elapsed.TotalSeconds;
            Kick("searchbar", 260f);
            _h.Redraw();
        }

        void HandleCharInput(KeyPressEventArgs e)
        {
            if (IntroActive || _screen != "catalog" || _card.Length > 0) return;
            if (char.IsControl(e.KeyChar)) return;
            if (!_searchEditing)
            {
                // Seamless typing: start filtering immediately when typing letters/digits on Catalog
                if (char.IsLetterOrDigit(e.KeyChar))
                {
                    _searchEditing = true;
                    _focus = "fr:catsearch";
                }
                else return;
            }
            if (_searchSelected || _catalogSearch.Length < 80)
                SetCatalogSearch((_searchSelected ? "" : _catalogSearch) + e.KeyChar);
            e.Handled = true;
        }

        void SwitchTab(string next)
        {
            _searchEditing = false;
            ClosePreview();
            // Save where we left off on the current tab (scroll position & focus)
            if (_screen.Length > 0 && _screen != "details")
            {
                _tabSlides[_screen] = _slide;
                if (_focus.Length > 0) _tabFocus[_screen] = _focus;
            }
            if (next == "home")
            {
                Tab(0);
                _focus = "";
                _steer = false;
                _springs.Remove("slide");
                return;
            }
            _card = "";
            _tab = 0;
            _screen = next;
            _slide = _tabSlides.GetValueOrDefault(next, 0f);
            _focus = _tabFocus.GetValueOrDefault(next, "");
            _springs.Remove("slide");
            _steer = false;
            if (next == "games") LookForGames();
            else if (!_catalogLoaded) ReloadCatalogFromSqlite();
        }
        void DownloadFailed(string title, Exception ex)
        {
            if (ex is OperationCanceledException || _disposed) return;
            _failedDownload = title + " — " + ex.Message;
            _h.Redraw();
        }
        bool _updatesExpanded = true;

        // Easy Setup modal state
        CatalogReleaseRow? _setupRelease;
        GameEntry? _setupGame;
        string _setupRomPath = "", _setupRomSha = "", _setupDest = "";
        bool _setupRomVerifying, _setupController = true, _setupHdPack = true, _setupMinimize = true;
        int _setupRomGen;
        bool _findingFiles;
        string _fileStatus = "";

        static bool SetupZip(CatalogReleaseRow row) => FeedFetcher.IsZipPackage(row.DownloadUrl) &&
            !System.Text.RegularExpressions.Regex.IsMatch(new Uri(row.DownloadUrl!).AbsolutePath,
                @"[._-]part[._-]?[0-9]+\.zip$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        internal static string CatalogFolder => Environment.GetEnvironmentVariable("OPENSMASH_CATALOG_DIR")
            is { Length: > 0 } dir && Path.IsPathFullyQualified(dir) ? dir : FriendsPlace.Folder;
        string DownloadFolder() => string.IsNullOrWhiteSpace(_downloadDestination)
            ? Path.Combine(CatalogFolder, "Downloads") : _downloadDestination;
        static string DriveFreeSummary(string folder)
        {
            try
            {
                string? root = Path.GetPathRoot(Path.GetFullPath(folder));
                if (string.IsNullOrEmpty(root)) return "Drive space unknown";
                var di = new DriveInfo(root);
                if (!di.IsReady) return "Drive unavailable";
                double gb = di.AvailableFreeSpace / (1024d * 1024d * 1024d);
                return $"\u2713 {gb:0.#} GB free on {root}";
            }
            catch (Exception) { return "Drive space unknown"; }
        }

        CatalogDb? TryGetCatalogStore()
        {
            lock (_catalogDbGate)
            {
                if (_disposed) return null;
                if (_catalogDb != null) return _catalogDb;
                return _catalogDb = CatalogDb.OpenInFolder(CatalogFolder);
            }
        }

        Action<int>? _onCatalogUpdated;
        Action<DownloadProgressInfo>? _onDownloadProgress;
        System.Windows.Forms.Timer? _catalogSyncTimer, _artTimer;
        int _warmAt, _snapshotBusy, _snapshotAgain;
        DateTime _nextPass, _nextSteam;
        bool _steamBusy;
        string _steamStatus = "";
        int _libraryAt;
        async void WarmCatalog()
        {
            if (_disposed || _link.View.Playing || _windowMoving || IsScrolling || _shrinkingIntro) return;
            var now = DateTime.UtcNow;
            if (now - _looked > TimeSpan.FromMinutes(10)) LookForGames();
            if (!_steamBusy && GameIndex.Live && SteamLibrary.IsAutoSyncEnabled() && _games.Count > 0 && now >= _nextSteam)
            {
                SteamLibrary.StartExitWatcher(() => _games.ToArray());
                _steamBusy = true;
                var snapshot = _games.ToArray();
                try { _steamStatus = await Task.Run(() => SteamLibrary.Sync(snapshot)); if (!_disposed && _screen == "games") _h.Redraw(); }
                catch (Exception) { _steamStatus = "Steam sync unavailable"; }
                finally { _steamBusy = false; _nextSteam = DateTime.UtcNow.AddSeconds(30); }
                return;
            }
            SyncAutoCoversPreference();
            if (!_lastAutoCovers) return;
            lock (_coverFetching) { if (_coverFetching.Count >= 5) return; }
            if (_libraryAt < _games.Count)
            {
                var game = _games[_libraryAt++];
                if (game.NeedsCover) { QueueAutoCover(game); return; }
                if (CoverArt.ReadInfo(FriendsPlace.Folder, game.Name)?.AppId is null or 0)
                {
                    try { await CoverArt.RefreshDetails(FriendsPlace.Folder, game.Name, game.SteamId, System.Threading.CancellationToken.None); _genres.Remove(game.Id); }
                    catch (Exception) { }
                    return;
                }
            }
            if (!_catalogLoaded || _catalogSyncing || now < _nextPass || _catalogRows.Count == 0) return;
            for (int i = 0; i < 4; i++)
            {
                if (_warmAt >= _catalogRows.Count) { _warmAt = 0; _nextPass = now.AddHours(1); }
                if (_warmAt % 100 == 0)
                {
                    int saveAt = _warmAt;
                    _ = Task.Run(() => { try { TryGetCatalogStore()?.SetSetting("art_cursor", saveAt.ToString()); } catch { } });
                }
                if (now < _nextPass) return;
                var entry = CatalogCoverEntry(_catalogRows[_warmAt++]);
                if (entry.NeedsCover) { QueueAutoCover(entry); return; }
            }
        }

        readonly HashSet<string> _knownDownloadIds = new(StringComparer.OrdinalIgnoreCase);

        void InitCatalog()
        {
            LoadDownloadSettings();
            _onCatalogUpdated = count =>
            {
                if (count == 0 || _disposed) return;   // ignore no-op updates
                ReloadCatalogFromSqlite();
            };
            _onDownloadProgress = info =>
            {
                if (_disposed) return;
                bool justStarted = false;
                if (info != null && !string.IsNullOrEmpty(info.GameId))
                {
                    if (info.Done || info.Error.Length > 0)
                    {
                        lock (_knownDownloadIds) _knownDownloadIds.Remove(info.GameId);
                    }
                    else
                    {
                        lock (_knownDownloadIds) justStarted = _knownDownloadIds.Add(info.GameId);
                    }
                }
                try
                {
                    if (_h.Window.IsHandleCreated && !_h.Window.IsDisposed)
                        _h.Window.BeginInvoke(new Action(() =>
                        {
                            if (_disposed || _h.Window.IsDisposed) return;
                            if (justStarted) NotifyDownloadStarted();
                            else _h.Redraw();
                        }));
                }
                catch (InvalidOperationException) { }
            };
            CatalogSync.CatalogUpdated += _onCatalogUpdated;
            CatalogSync.DownloadProgress += _onDownloadProgress;

            // Instant local-first load from SQLite on startup so Catalog renders immediately with zero spinner
            ReloadCatalogFromSqlite();

            // Silent background sync on startup (after UI renders from SQLite) and every 30 minutes
            bool allowBgSync = (Environment.GetEnvironmentVariable("OPENSMASH_CATALOG_SYNC")=="on" ||
                !string.Equals(Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_UPDATE"), "off", StringComparison.OrdinalIgnoreCase))
                && !string.Equals(Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_STILL"), "1", StringComparison.OrdinalIgnoreCase);
            if (allowBgSync || GameIndex.Live && Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_STILL")!="1")
            {
                _artTimer = new System.Windows.Forms.Timer { Interval = 600 };
                _artTimer.Tick += (_, _) => { if (!_windowMoving && !IsScrolling && !_shrinkingIntro) { WarmCatalog(); HoverPreview(); } };
                _artTimer.Start();
            }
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

        void LoadDownloadSettings()
        {
            try
            {
                var db = TryGetCatalogStore();
                if(int.TryParse(db?.GetSetting("art_cursor"),out var cursor)) _warmAt=Math.Max(0,cursor);
                _downloadDestination = db?.GetSetting("download_destination") ?? Path.Combine(CatalogFolder, "Downloads");
                _downloadMirror = db?.GetSetting("download_mirror") ?? "Auto";
                _startDownloadsImmediately = !string.Equals(db?.GetSetting("start_downloads_immediately"), "false", StringComparison.OrdinalIgnoreCase);
                if (!Path.IsPathFullyQualified(_downloadDestination)) _downloadDestination = Path.Combine(CatalogFolder, "Downloads");
            }
            catch (Exception) { _downloadDestination = Path.Combine(CatalogFolder, "Downloads"); }
        }

        void DisposeCatalogResources()
        {
            _inspectorPanel?.Dispose();
            _landscape?.Dispose();_heroCache?.Dispose();_heroCache=null;_detail=null;
            ClosePreview();
            _artTimer?.Dispose();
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
            if (Interlocked.Exchange(ref _snapshotBusy, 1) != 0) { Interlocked.Exchange(ref _snapshotAgain, 1); return; }
            Task.Run(() =>
            {
                var db = TryGetCatalogStore();
                return db == null ? ((List<CatalogReleaseRow>, List<DownloadHistoryRow>)?)null : (db.ListCatalog(), db.ListDownloadHistory());
            }).ContinueWith(t =>
            {
                Interlocked.Exchange(ref _snapshotBusy, 0);
                if (Interlocked.Exchange(ref _snapshotAgain, 0) != 0 && !_disposed) ReloadCatalogFromSqlite();
                if (_disposed || !t.IsCompletedSuccessfully || t.Result == null) return;
                void Apply()
                {
                    if (_disposed || _h.Window.IsDisposed) return;
                    (_catalogRows, _downloadHistory) = t.Result.Value;
                    _catalogRows.AddRange(Classics.Rows());
                    _news=null;
                    _nextPass=DateTime.MinValue;
                    // Keep already resolved artwork across refreshes when the source row is unchanged.
                    var retained = new HashSet<long>();
                    foreach (var row in _catalogRows)
                        if (_catalogCovers.TryGetValue(row.Id, out var previous) && previous.Cover.Length > 0 &&
                            previous.Name == row.DisplayTitle)
                            retained.Add(row.Id);
                    foreach (long id in _catalogCovers.Keys.Where(id => !retained.Contains(id)).ToList())
                        _catalogCovers.Remove(id);
                    // Feed URLs belong to this snapshot. SQLite can reuse a deleted row ID.
                    _posterUrls.Clear();
                    _catalogNextProbe.Clear();
                    _catalogGenres.Clear();
                    _filteredCache = null;
                    _catalogLoaded = true;
                    foreach(var item in _catalogRows.Take(24)){
                        var initial=CatalogCoverEntry(item);
                        if(initial.Cover.Length>0 && _u>0)PrepareCover(initial,185*_u,true);
                    }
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
                var summary = await CatalogSync.SyncAllAsync(db, onlyDue: silent,
                    browserFeed: DownloadConfirmation.BrowserFeedReader(_h.Window, interactive: !silent));
                // CatalogUpdated already schedules the SQLite reload for changed feeds.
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

        void DownloadRing(Graphics g, float ringX, float ringY, bool home)
        {
            var activeDl = CatalogSync.SnapshotDownloads();
            int activeCount = activeDl.Count;
            foreach (long sid in _startingDownloads)
            {
                string gid = "file-" + sid;
                if (!activeDl.Any(d => string.Equals(d.GameId, gid, StringComparison.OrdinalIgnoreCase)))
                    activeCount++;
            }
            bool failed = _failedDownload.Length > 0;
            float ringD = 58 * _u;
            _downloadRingCenter = new PointF(ringX + ringD / 2f, ringY + ringD / 2f);
            if (home && activeCount == 0 && !failed && _downloadFlies.Count == 0) return;

            bool hov = _hovered == "fr:gtab:downloads" || _h.Hover == "fr:gtab:downloads";
            float ringBounce = Still ? 1f : Sway("dlring", hov ? 1.08f : 1f, 1f, 380, 15);
            double sincePop = _clock.Elapsed.TotalSeconds - _downloadRingPopAt;

            // Expanding blue/cyan arrival ripple when a flying download orb lands in the icon!
            if (!Still && sincePop >= 0 && sincePop < 0.65)
            {
                float rp = (float)(sincePop / 0.65);
                float ripD = ringD * (1.0f + 0.85f * rp);
                int ripA = (int)(185 * (1f - rp) * (1f - rp));
                if (ripA > 2)
                {
                    using var ripPen = new Pen(_h.A(Color.FromArgb(ripA, 24, 144, 255)), Math.Max(1.2f, 3.6f * (1f - rp * 0.5f) * _u));
                    g.DrawEllipse(ripPen, ringX + (ringD - ripD) / 2f, ringY + (ringD - ripD) / 2f, ripD, ripD);
                }
            }

            Scaled(g, ringX, ringY, ringD, ringD, ringBounce, () =>
            {
                Fill(g, hov ? Look.ChipActiveBg : Look.GlassStrong, ringX, ringY, ringD, ringD, ringD / 2);
                using (var track = new Pen(_h.A(Color.FromArgb(hov ? 130 : 65, hov ? Look.Mark : Look.Ink)), 4.5f * _u))
                    g.DrawEllipse(track, ringX + 3 * _u, ringY + 3 * _u, ringD - 6 * _u, ringD - 6 * _u);
                if (activeDl.Count > 0)
                {
                    float avg = (float)activeDl.Average(d => d.Percent);
                    using var arc = new Pen(_h.A(Look.Mark), 5 * _u) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    g.DrawArc(arc, ringX + 3 * _u, ringY + 3 * _u, ringD - 6 * _u, ringD - 6 * _u, -90, Math.Max(12, avg * 3.6f));
                }
                Glyph(g, "down", ringX + ringD / 2, ringY + ringD / 2, 24 * _u, activeCount > 0 || hov ? Look.Blue : Look.Ink);

                // Crisp little blue circle with the number of active downloads
                float badgeScale = Still ? (activeCount > 0 ? 1f : 0f) : Math.Clamp(Sway("dlbadge", activeCount > 0 ? 1f : 0f, 0f, 440, 18), 0f, 1.25f);
                if (activeCount > 0 && badgeScale > 0.05f)
                {
                    float bd = 26 * _u * badgeScale;
                    float bcx = ringX + ringD - 6 * _u, bcy = ringY + 7 * _u;
                    float bx = bcx - bd / 2f, by = bcy - bd / 2f;
                    Color badgeBlue = Color.FromArgb(255, 24, 144, 255);
                    Fill(g, badgeBlue, bx, by, bd, bd, bd / 2);
                    using (var bp = new Pen(_h.A(Look.Back), Math.Max(1.4f, 2.0f * _u)))
                        g.DrawEllipse(bp, bx, by, bd, bd);
                    string num = activeCount > 99 ? "99+" : activeCount.ToString();
                    Words(g, num, activeCount > 9 ? 13 : 15, Color.White, bx, by, bd, bd, 1, true);
                }
                if (failed)
                {
                    float badge = 26 * _u;
                    Fill(g, Color.FromArgb(224, 44, 64), ringX - 6 * _u, ringY - 4 * _u, badge, badge, badge / 2);
                    Words(g, "!", 20, Color.White, ringX - 6 * _u, ringY - 4 * _u, badge, badge, 1, true);
                }
            });
            _rounds["fr:gtab:downloads"] = ringD / 2;
            Place("fr:gtab:downloads", ringX, ringY, ringD, ringD, false);
        }

        void GamesTopBar(Graphics g, string active)
        {
            var v = _link.View;
            float drop = Sway("topbar:" + active, 0, -24, 240, 22) * _u;

            // Left: mini Lumina Play wordmark + circular avatar + username
            LogoArtwork.DrawWordmark(g, X(54), Y(8) + drop, 124 * _u, _h.Alpha, Look.Dark);
            float avD = 62 * _u, avX = X(54), avY = Y(40) + drop;
            Lifted(g, avX, avY, avD, avD, avD / 2, 0);
            Face(g, v.MyPicture, v.MyName, v.Root, avX + 4 * _u, avY + 4 * _u, avD - 8 * _u, true);
            Words(g, v.MyName.Length > 0 ? v.MyName : "You", 28, Look.Ink, avX + avD + 14 * _u, avY + 12 * _u, 220 * _u, 40 * _u, 0);

            // Center: LB [ Home | Library | Catalog | Downloads | GTA Hub ] RB frosted pill strip
            float stripW = 604 * _u, stripH = 62 * _u, stripX = X(714) - stripW / 2, stripY = Y(40) + drop;
            Fill(g, Look.Glass, stripX, stripY, stripW, stripH, stripH / 2);
            using (var border = new Pen(_h.A(Look.GlassBorder), Math.Max(1, 1.5f * _u)))
            using (var path = Pill(stripX, stripY, stripW, stripH, stripH / 2))
                g.DrawPath(border, path);

            // LB / RB badges
            float bW = 40 * _u, bH = 28 * _u, bY = stripY + (stripH - bH) / 2;
            foreach (var (lbl, bx) in new[] { ("LB", stripX - bW - 10 * _u), ("RB", stripX + stripW + 10 * _u) })
            {
                Fill(g, Look.GlassStrong, bx, bY, bW, bH, 7 * _u);
                using var bp = new Pen(_h.A(Color.FromArgb(120, Look.Ink)), Math.Max(1, 1.4f * _u));
                using var bpath = Pill(bx, bY, bW, bH, 7 * _u);
                g.DrawPath(bp, bpath);
                Words(g, lbl, 16, Look.Ink, bx, bY, bW, bH);
            }

            var tabs = new[] { ("home", "Home"), ("games", "Library"), ("catalog", "Catalog"), ("downloads", "Downloads"), ("gta", "GTA Hub") };
            float tabW = (stripW - 12 * _u) / tabs.Length, tabH = stripH - 10 * _u;
            for (int i = 0; i < tabs.Length; i++)
            {
                var (id, label) = tabs[i];
                string hitId = "fr:gtab:" + id;
                float tx = stripX + 6 * _u + i * tabW, ty = stripY + 5 * _u;
                bool isOn = active == id;
                if (isOn) Fill(g, Look.TabActiveBg, tx, ty, tabW, tabH, tabH / 2);
                Words(g, label, 19, isOn ? (Look.Dark ? Color.White : Look.Ink) : Look.Soft, tx, ty, tabW, tabH, 1, isOn);
                _rounds[hitId] = tabH / 2;
                Place(hitId, tx, ty, tabW, tabH, false);
            }

            // Right: Downloads ring + Big Picture toggle + Manage Sources gear + live time
            float rightEdge = _h.HeaderPx > 0 ? 1546 : 1428;
            Words(g, DateTime.Now.ToString("t"), 26, Look.Ink, X(rightEdge - 124), Y(50) + drop, 124 * _u, 42 * _u, 2);

            float gearD = 50 * _u, gearX = X(rightEdge - 186), gearY = Y(46) + drop;
            Fill(g, Look.Glass, gearX, gearY, gearD, gearD, gearD / 2);
            var cog=g.Save();
            g.TranslateTransform(gearX+gearD/2,gearY+gearD/2);
            if(!Still&&!v.Playing)g.RotateTransform((float)(_clock.Elapsed.TotalSeconds*10%360));
            Glyph(g,"gear",0,0,24*_u,Look.Soft);
            g.Restore(cog);
            _rounds["fr:sources"] = gearD / 2;
            Place("fr:sources", gearX, gearY, gearD, gearD, false);

            if (_h.HeaderPx == 0)
            {
                float bpD = 54 * _u, bpX = X(rightEdge - 246), bpY = Y(44) + drop;
                bool bpHov = _hovered == "fr:cinema" || _h.Hover == "fr:cinema";
                float bpScale = bpHov ? 1.08f : 1.0f;
                Scaled(g, bpX, bpY, bpD, bpD, bpScale, () =>
                {
                    Fill(g, bpHov ? Look.Mark : _cinema ? Look.ChipActiveBg : Look.GlassStrong, bpX, bpY, bpD, bpD, bpD / 2);
                    if (_cinema || bpHov)
                    {
                        using var bpPen = new Pen(_h.A(bpHov ? Color.White : Look.Mark), Math.Max(1.5f, 2.0f * _u));
                        using var bpPath = Pill(bpX, bpY, bpD, bpD, bpD / 2);
                        g.DrawPath(bpPen, bpPath);
                    }
                    Words(g, _cinema ? "⤢" : "⛶", 23, bpHov ? Color.White : _cinema ? Look.Blue : Look.Ink, bpX, bpY, bpD, bpD);
                });
                _rounds["fr:cinema"] = bpD / 2;
                Place("fr:cinema", bpX - 4 * _u, bpY - 4 * _u, bpD + 8 * _u, bpD + 8 * _u, false);
                DownloadRing(g, X(rightEdge - 314), Y(42) + drop, false);
            }
            else
            {
                DownloadRing(g, X(rightEdge - 254), Y(42) + drop, false);
            }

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
            long now = Environment.TickCount64;
            if (_catalogCovers.TryGetValue(rel.Id, out var entry) &&
                (entry.Cover.Length > 0 || now < _catalogNextProbe.GetValueOrDefault(rel.Id))) return entry;
            _catalogNextProbe[rel.Id] = now + 3000;
            string gameTitle = rel.DisplayTitle.Length>0?rel.DisplayTitle:FeedFetcher.ResolveGameTitle(rel);
            string gameKey = FeedFetcher.NormalizeTitleKey(gameTitle);
            if (entry == null)
            {
                var matched = _games.FirstOrDefault(g => FeedFetcher.NormalizeTitleKey(g.Name) == gameKey || FeedFetcher.NormalizeTitleKey(g.Name) == rel.TitleKey);
                string? online = Versions(rel).Select(r=>r.CoverUrl).FirstOrDefault(s=>s?.StartsWith("https://nswvault.com/wp-content/uploads/",StringComparison.OrdinalIgnoreCase)==true || s?.StartsWith("https://img-eshop.cdn.nintendo.net/i/",StringComparison.OrdinalIgnoreCase)==true);
                if(CatalogExtras.Match(rel) is {Cover.Length:>0} project)online=project.Cover;
                if (online != null) _posterUrls["cat|" + rel.Id] = online;
                else _posterUrls.Remove("cat|" + rel.Id);
                string localPersisted = !string.IsNullOrEmpty(rel.CoverUrl) && Path.IsPathFullyQualified(rel.CoverUrl) &&
                    !rel.CoverUrl.StartsWith(@"\\") && !rel.CoverUrl.Replace('/','\\').Contains(@"\covers\auto\",StringComparison.OrdinalIgnoreCase) && File.Exists(rel.CoverUrl) ? rel.CoverUrl : "";
                string autoPath = localPersisted.Length > 0 ? localPersisted : CoverArt.CachedPath(FriendsPlace.Folder, CoverArt.PosterKey(gameTitle));
                string cover = autoPath.Length > 0 ? autoPath : (matched != null && !matched.NeedsCover && matched.Cover.Length > 0 && !CoverArt.IsAutoCoverPath(FriendsPlace.Folder,matched.Cover) ? matched.Cover : "");
                entry = new GameEntry
                {
                    Id = "cat|" + rel.Id,
                    Name = CoverArt.ReadInfo(FriendsPlace.Folder,gameTitle) is {Title.Length:>0} meta && CoverArt.TitleKey(meta.Title)==CoverArt.TitleKey(gameTitle) ? meta.Title : gameTitle,
                    Kind = "Recomp",
                    Cover = cover,
                    NeedsCover = cover.Length == 0 && CoverArt.SanitizeTitle(gameTitle).Length > 0,
                };
                _catalogCovers[rel.Id] = entry;
            }
            else if (entry.Cover.Length == 0)
            {
                string autoPath = CoverArt.CachedPath(FriendsPlace.Folder, CoverArt.PosterKey(gameTitle));
                if (autoPath.Length > 0) { entry.Cover = autoPath; entry.NeedsCover = false; }
                else
                {
                    var matched = _games.FirstOrDefault(g => FeedFetcher.NormalizeTitleKey(g.Name) == gameKey && !g.NeedsCover && g.Cover.Length > 0 && !CoverArt.IsAutoCoverPath(FriendsPlace.Folder,g.Cover));
                    if (matched != null) { entry.Cover = matched.Cover; entry.NeedsCover = false; }
                }
            }
            return entry;
        }

        void Catalog(Graphics g)
        {
            if (!_catalogLoaded && _snapshotBusy == 0) ReloadCatalogFromSqlite();
            GamesTopBar(g, "catalog");

            // Inline live search bar (no pop-out modal!) + clear (X) button + platform + status filter pills
            float tbY = Y(150), tbH = 46 * _u;
            float searchPulse = Still ? 0 : Sway("searchbar", 0, 0, 320, 14) * 0.01f;
            float searchW = (288 + searchPulse * 14f) * _u, searchX = X(82);
            bool hasSearch = _catalogSearch.Length > 0;
            float clearD = 32 * _u, clearX = searchX + searchW - clearD - 8 * _u, clearY = tbY + (tbH - clearD) / 2;
            Fill(g, _searchEditing ? Look.InputBg : Look.GlassStrong, searchX, tbY, searchW, tbH, tbH / 2);
            if (_searchEditing || Marked("fr:catsearch"))
            {
                using var sp = new Pen(_h.A(_searchEditing ? Look.Mark : Look.GlassBorder), Math.Max(1.5f, 2.2f * _u));
                using var spath = Pill(searchX, tbY, searchW, tbH, tbH / 2);
                g.DrawPath(sp, spath);
            }
            bool caretOn = _searchEditing && !Still && ((int)(_clock.Elapsed.TotalSeconds * 2.0) % 2 == 0);
            string searchLabel = hasSearch
                ? _catalogSearch
                : (_searchEditing ? "Type to filter..." : "Search games... ( / )");
            float searchTextX = searchX + 22 * _u;
            float searchTextMaxW = searchW - (hasSearch ? clearD + 40 * _u : 38 * _u);
            if (_searchSelected && hasSearch)
            {
                using var selection = new SolidBrush(Color.FromArgb(90, _h.A(Look.Mark)));
                g.FillRectangle(selection, searchTextX, tbY + 9 * _u, Math.Min(searchTextMaxW, FriendWords.Width(g, _catalogSearch, F(20))), tbH - 18 * _u);
            }
            Words(g, searchLabel, 20, hasSearch ? Look.Ink : Look.Soft,
                searchTextX, tbY, searchTextMaxW, tbH, 0, hasSearch);
            if (caretOn && !_searchSelected)
            {
                float caretOffset = hasSearch ? Math.Min(searchTextMaxW - 2 * _u, FriendWords.Width(g, _catalogSearch, F(20)) + 2 * _u) : 0f;
                float caretX = searchTextX + caretOffset;
                using var caretPen = new Pen(_h.A(Look.Mark), Math.Max(1.5f, 2.2f * _u)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(caretPen, caretX, tbY + 11 * _u, caretX, tbY + tbH - 11 * _u);
            }
            _rounds["fr:catsearch"] = tbH / 2;
            Place("fr:catsearch", searchX, tbY, hasSearch ? searchW - clearD - 14 * _u : searchW, tbH);
            if (hasSearch)
            {
                Fill(g, Look.SurfaceAlt, clearX, clearY, clearD, clearD, clearD / 2);
                Words(g, "\u2715", 17, Look.Ink, clearX, clearY, clearD, clearD);
                _rounds["fr:catsearchclear"] = clearD / 2;
                Place("fr:catsearchclear", clearX, clearY, clearD, clearD);
            }

            var chips = new[] { ("all", "All"), ("easy", "Easy Setup"), ("verified", "Verified"), ("installed", "Installed"), ("updates", "Updates") };
            float cx = searchX + searchW + 14 * _u;
            float consoleW = 182 * _u;
            Fill(g, Look.GlassStrong, cx, tbY, consoleW, tbH, 12 * _u);
            Words(g, _console + "  ›", 19, Look.Ink, cx, tbY, consoleW, tbH, 1, true);
            Place("fr:console", cx, tbY, consoleW, tbH);
            cx += consoleW + 10 * _u;
            foreach (var (cid, cname) in chips)
            {
                string hit = "fr:catflt:" + cid;
                float cw = Math.Max(68 * _u, FriendWords.Width(g, cname, F(19)) + 24 * _u);
                bool on = _catalogFilter == cid;
                Fill(g, on ? Look.ChipActiveBg : Look.Glass, cx, tbY, cw, tbH, tbH / 2);
                Words(g, cname, 19, on ? Look.Blue : Look.Ink, cx, tbY, cw, tbH);
                _rounds[hit] = tbH / 2;
                Place(hit, cx, tbY, cw, tbH);
                cx += cw + 10 * _u;
            }

            // Download preferences live beside the catalog sync controls.
            float syncW = 132 * _u, syncX = X(1518) - syncW;
            Fill(g, Look.GlassStrong, syncX, tbY, syncW, tbH, tbH / 2);
            Words(g, _catalogSyncing ? "Syncing..." : "Sync Now", 19, Look.Blue, syncX, tbY, syncW, tbH);
            _rounds["fr:catsync"] = tbH / 2;
            Place("fr:catsync", syncX, tbY, syncW, tbH);
            float prefW = 166 * _u, prefX = syncX - 10 * _u - prefW;
            Fill(g, Look.GlassStrong, prefX, tbY, prefW, tbH, tbH / 2);
            Words(g, "Download Settings", 16, Look.Ink, prefX, tbY, prefW, tbH);
            _rounds["fr:catsettings"] = tbH / 2;
            Place("fr:catsettings", prefX, tbY, prefW, tbH);

            // Second compact row: Category / Genre pills + Sort selector + game count
            float catRowY = Y(204), catRowH = 32 * _u;
            float gx = X(82);
            float sortW = 164 * _u, sortX = X(1518) - sortW;
            float countW = 112 * _u, countX = sortX - countW - 10 * _u;
            float maxCatRight = countX - 10 * _u;
            foreach (var cat in CatalogCategories)
            {
                string hit = "fr:catgenre:" + cat;
                string lbl = cat == "Action-Adventure" ? "Adventure" : cat;
                float gw = FriendWords.Width(g, lbl, F(15)) + 20 * _u;
                if (gx + gw > maxCatRight) break;
                bool on = _catalogCategory == cat;
                Fill(g, on ? Look.ChipActiveBg : Look.Glass, gx, catRowY, gw, catRowH, catRowH / 2);
                if (on)
                {
                    using var gp = new Pen(_h.A(Look.Mark), Math.Max(1, 1.3f * _u));
                    using var gpath = Pill(gx, catRowY, gw, catRowH, catRowH / 2);
                    g.DrawPath(gp, gpath);
                }
                Words(g, lbl, 15, on ? Look.Blue : Look.Soft, gx, catRowY, gw, catRowH, 1, on);
                _rounds[hit] = catRowH / 2;
                Place(hit, gx, catRowY, gw, catRowH);
                gx += gw + 7 * _u;
            }
            Fill(g, Look.GlassStrong, sortX, catRowY, sortW, catRowH, catRowH / 2);
            Words(g, "Sort: " + _catalogSort + " ›", 15, Look.Ink, sortX, catRowY, sortW, catRowH, 1, true);
            _rounds["fr:catsort"] = catRowH / 2;
            Place("fr:catsort", sortX, catRowY, sortW, catRowH);

            // Cached installed map (no per-frame HashSet/NormalizeTitleKey allocations!)
            var installedMap = InstalledMap();
            var filterKey = (_catalogSearch, _console, _catalogFilter, _catalogCategory, _catalogSort);
            if (_filterKey != filterKey || _catalogFilter is "installed" or "updates") _filteredCache = null;
            _filterKey = filterKey;
            var filtered = _filteredCache ??= BuildFilteredCatalog(installedMap);

            Words(g, filtered.Count == 1 ? "1 game" : $"{filtered.Count:N0} games", 16, Look.Soft, countX, catRowY, countW, catRowH, 2, false);

            if (filtered.Count == 0)
            {
                string empty = _catalogRows.Count == 0 ? "No games cached yet. Press Sync Now or add feeds in Manage Sources."
                    : _catalogSearch.Length == 0 ? "No games match these filters. Clear filters to see all games."
                    : $"No games matching \"{_catalogSearch}\". Press Esc or clear filters.";
                Words(g, empty, 25, Look.Soft, X(160), Y(400), 1280 * _u, 50 * _u);
                return;
            }

            // When Expanded (fullscreen / large window), reveal a sleek Spotlight Quick-Inspector on the right!
            bool showInspector = Expanded && _w >= 1500;
            float gridRight = showInspector ? 1172f : 1518f;
            float gridWidth = gridRight - 82f;
            int across = showInspector ? 6 : _w < 1020 ? 5 : 7;
            const float left = 82;
            float cardW = (gridWidth - (across - 1) * 18f) / across, cardH = cardW * 1.5f + 60;
            // Round to the nearest even pixel before the cover cache buckets the
            // width. Rounding up at 125% scaling can miss the native-height tolerance.
            float posterWidth = 2f * MathF.Round(cardW * _u / 2f);
            float stepX = (gridWidth - cardW) / Math.Max(1, across - 1);
            float rowStep = cardH + 24;
            int rows = (filtered.Count + across - 1) / across;
            float whole = rows * rowStep + 20, room = 574 + _extra, most = Math.Max(0, whole - room);
            for (int i = 0; _steer && i < filtered.Count; i++)
            {
                string id = filtered[i].CardId;
                float ry = (i / across) * rowStep;
                if (Marked(id))
                {
                    if (ry - 24 < _slide) _slide = ry - 24;
                    else if (ry + cardH + 24 > _slide + room) _slide = ry + cardH + 24 - room;
                    break;
                }
            }
            _steer = false;
            _slide = Math.Clamp(_slide, 0, most);
            float slide = Sway("slide", _slide, _slide, 460, 42);
            bool fastScroll = Math.Abs(slide - _slide) > 0.75f || _clock.Elapsed.TotalSeconds - _wheelAt < 0.22;
            bool rubberBandActive = !Still && (_clock.Elapsed.TotalSeconds - _searchAnimAt < 0.75);

            var clipRect = new RectangleF(0, Y(244), showInspector ? X(gridRight + 16) : _w, Y(826 + _extra) - Y(244));
            if (_card.Length == 0) _markerClip = clipRect;
            var keep = g.Save();
            g.SetClip(clipRect, CombineMode.Intersect);

            // O(visible rows) rendering — iterate visible rows + 1 buffer row above/below instead of all 12,000+ entries
            int firstRow = Math.Max(0, (int)Math.Floor((slide - 16) / rowStep) - 1);
            int lastRow = Math.Min(rows - 1, (int)Math.Ceiling((slide + room + 16) / rowStep) + 1);
            int startIdx = firstRow * across;
            int endIdx = Math.Min(filtered.Count, (lastRow + 1) * across);

            CatalogReleaseRow? inspectorRow = null;
            for (int i = startIdx; i < endIdx; i++)
            {
                var rel = filtered[i];
                string id = rel.CardId;
                float targetX = X(left + i % across * stepX);
                float targetY = Y(252 + i / across * rowStep - slide);
                float x = targetX, y = targetY;
                float rubberScale = 1f;
                if (rubberBandActive)
                {
                    // Elastic rubber-band spring animation as results narrow/expand while typing!
                    string rKey = "rb:" + rel.Id;
                    x = Sway(rKey + ":x", targetX, targetX + (i % across - across * 0.5f) * 26f * _u, 270, 14);
                    y = Sway(rKey + ":y", targetY, targetY + 34f * _u, 260, 14);
                    rubberScale = Sway(rKey + ":s", 1f, 0.86f, 290, 14);
                }
                float cw = cardW * _u, ch = cardH * _u;
                string? downloadCancelId = null;
                RectangleF downloadCancelRect = RectangleF.Empty;
                string? downloadPauseId = null;
                RectangleF downloadPauseRect = RectangleF.Empty;
                bool visible = y + ch > Y(238) && y < Y(830 + _extra);
                if (visible)
                {
                    bool mark = Marked(id) && _card.Length == 0;
                    if (mark || _hovered == id) inspectorRow = rel;
                    string gameTitle = rel.DisplayTitle;
                    string gameKey = rel.DisplayKey;
                    bool inst = installedMap.TryGetValue(gameKey, out var ig) || installedMap.TryGetValue(rel.TitleKey, out ig);
                    bool upd = ig != null && !string.IsNullOrEmpty(rel.Version) && rel.Version != "Latest" && GameLibrary.IsNewer(rel.Version, ig.Version);
                    var covEntry = CatalogCoverEntry(rel);
                    gameTitle = covEntry.Name;

                    // Keep native poster pixels during 4K navigation. Lift and the focus
                    // marker still follow selection, and presses and search still scale.
                    bool large = _w * _hh >= 2400 * 1300;
                    bool pressed = _down == id || _h.Press(id) > 0;
                    float cardScale = large ? (pressed ? .95f : 1f) :
                        (mark || pressed || _springs.ContainsKey("size:" + Same(id)) ? Size(id, i - startIdx, .025f) : 1f);
                    cardScale *= rubberScale;
                    var floated = g.Save();
                    float lift = FloatLift(id);
                    g.TranslateTransform(0, large ? -MathF.Round(lift) : -lift);
                    Scaled(g, x, y, cw, ch, cardScale, () =>
                    {
                        float artH = cw * 1.5f;
                        var slot = PrepareCover(covEntry, posterWidth, true);
                        if (slot?.Image is Bitmap poster)
                        {
                            if (Math.Abs(poster.Width - cw) <= 1.5f && Math.Abs(poster.Height - artH) <= 1.5f && Math.Abs(cardScale - 1f) < 0.002f)
                            {
                                g.DrawImageUnscaled(poster, (int)MathF.Round(x), (int)MathF.Round(y));
                            }
                            else
                            {
                                var sampling = g.InterpolationMode;
                                g.InterpolationMode = fastScroll ? InterpolationMode.Low : InterpolationMode.Bilinear;
                                g.DrawImage(poster, x, y, cw, artH);
                                g.InterpolationMode = sampling;
                            }
                        }
                        else
                        {
                            using var clip = Pill(x, y, cw, artH, 12 * _u);
                            var tint = FallbackTint(gameTitle);
                            var top=Mood.Mix(Color.FromArgb(25,34,50),tint.Top,.24f);
                            var low=Mood.Mix(Color.FromArgb(15,20,33),tint.Bottom,.09f);
                            using var brush=new LinearGradientBrush(new RectangleF(x,y,cw,artH),_h.A(top),_h.A(low),65f);
                            g.FillPath(brush,clip);
                            var state=g.Save();
                            g.SetClip(clip,CombineMode.Intersect);
                            using var rim=new Pen(_h.A(Color.FromArgb(45,tint.Top)),cw*.07f);
                            g.DrawEllipse(rim,x+cw*.23f,y-cw*.44f,cw,cw);
                            Fill(g,Mood.Mix(tint.Top,Color.White,.4f),x+cw*.10f,y+artH*.39f,cw*.16f,3*_u,1.5f*_u);
                            using var label=new SolidBrush(_h.A(Color.White));
                            using var fmt=new StringFormat{Trimming=StringTrimming.EllipsisWord,FormatFlags=StringFormatFlags.LineLimit};
                            g.DrawString(gameTitle,F(20),label,new RectangleF(x+cw*.09f,y+artH*.44f,cw*.82f,artH*.4f),fmt);
                            g.Restore(state);
                        }
                        string badge = upd ? "Update" : inst ? "Installed" : SetupZip(rel) ? "Easy Setup" : "";
                        if (badge.Length > 0)
                        {
                            float bw = FriendWords.Width(g, badge, F(15)) + 20 * _u;
                            Fill(g, Look.BadgeGreenBg, x + 8 * _u, y + 8 * _u, bw, 28 * _u, 12 * _u);
                            Words(g, badge, 15, Look.Green, x + 8 * _u, y + 8 * _u, bw, 28 * _u);
                        }
                        if (rel.OtherSources.Count > 0)
                        {
                            float bw = 60 * _u, by = y + artH - 38 * _u, bx = x + cw - bw - 8 * _u;
                            Fill(g, Color.FromArgb(225, 22, 30, 43), bx, by, bw, 30 * _u, 13 * _u);
                            Words(g, "≡  " + (rel.OtherSources.Count + 1), 16, Color.White, bx, by, bw, 30 * _u, 1, true);
                        }
                        Words(g, gameTitle, 19, mark ? Look.Blue : Look.Ink, x, y + artH + 6 * _u, cw, 27 * _u, 0, true);
                        Words(g, _console == Platforms[0] ? rel.PlatformLabel : _console, 16, Look.Soft, x, y + artH + 34 * _u, cw, 22 * _u, 0, false);
                        var download = CatalogSync.ProgressOf("file-" + rel.Id);
                        if (download != null || _startingDownloads.Contains(rel.Id))
                        {
                            float rowY = y + artH - 34 * _u;
                            bool resolvingPaused = download == null && _catalogResolvePaused.Contains(rel.Id);
                            string line = download == null ? (resolvingPaused ? "Paused · Resolving direct links..." : "Resolving direct links...") :
                                $"{download.Stage} · {download.BytesReceived / 1048576d:N1}/{(download.TotalBytes > 0 ? (download.TotalBytes / 1048576d).ToString("N1") : "?")} MB · {(download.Paused ? "Paused" : download.Speed)} · {download.Eta}";
                            Fill(g, Color.FromArgb(Look.Dark ? 224 : 236, Look.Dark ? 21 : 245, Look.Dark ? 27 : 247, Look.Dark ? 37 : 251), x, rowY, cw, 32 * _u, 7 * _u);
                            if (download != null || _startingDownloads.Contains(rel.Id))
                            {
                                float cancelW = 44 * _u, pauseW = 34 * _u;
                                float textW = Math.Max(20 * _u, cw - cancelW - pauseW - 10 * _u);
                                Words(g, line, 11, Look.Ink, x + 5 * _u, rowY, textW, 32 * _u, 0, false);
                                string pauseId = "fr:catpause:" + rel.Id;
                                float pauseX = x + cw - cancelW - pauseW;
                                Words(g, (download?.Paused ?? resolvingPaused) ? "▶" : "Ⅱ", 13, Look.Ink, pauseX, rowY, pauseW, 32 * _u);
                                _rounds[pauseId] = 6 * _u;
                                downloadPauseId = pauseId;
                                downloadPauseRect = new RectangleF(pauseX, rowY, pauseW, 30 * _u);
                                Words(g, "Cancel", 11, Look.Red, x + cw - cancelW, rowY, cancelW, 32 * _u);
                                downloadCancelId = "fr:catcancel:" + rel.Id;
                                downloadCancelRect = new RectangleF(x + cw - cancelW, rowY, cancelW, 30 * _u);
                                _rounds[downloadCancelId] = 6 * _u;
                            }
                            else Words(g, line, 12, Look.Ink, x + 5 * _u, rowY, cw - 10 * _u, 32 * _u, 0, false);
                        }
                    });

                    g.Restore(floated);
                    float a = Math.Max(y, Y(236)), b = Math.Min(y + ch, Y(826 + _extra));
                    if (b > a) _h.AddHit(id, x, a, cw, b - a);
                    if (downloadCancelId != null)
                    {
                        _h.AddHit(downloadCancelId, downloadCancelRect.X, downloadCancelRect.Y, downloadCancelRect.Width, downloadCancelRect.Height);
                        _spots.Add(new(downloadCancelId, downloadCancelRect));
                    }
                    if (downloadPauseId != null)
                    {
                        _h.AddHit(downloadPauseId, downloadPauseRect.X, downloadPauseRect.Y, downloadPauseRect.Width, downloadPauseRect.Height);
                        _spots.Add(new(downloadPauseId, downloadPauseRect));
                    }
                }
                if (visible) _rounds[id] = 13 * _u;
                _spots.Add(new(id, new RectangleF(x, y, cw, ch)));
            }
            // Queue one row after the visible cards. Do not enqueue a backlog during a fast scroll.
            if (_card.Length == 0 && !fastScroll)
            {
                int next = (int)Math.Ceiling((slide + 830 + _extra - 252) / rowStep) * across;
                for (int i = next; i < Math.Min(next + across, filtered.Count); i++)
                {
                    var upcoming = CatalogCoverEntry(filtered[i]);
                    if (upcoming.Cover.Length > 0) PrepareCover(upcoming, posterWidth, true);
                    else if (upcoming.NeedsCover)
                    {
                        lock (_coverFetching) { if (_coverFetching.Count >= 2) continue; }
                        if (_lastAutoCovers) { QueueAutoCover(upcoming); }
                    }
                }
            }
            g.Restore(keep);

            // Expanded / Fullscreen Spotlight Quick-Inspector Sidebar (hidden in compact windowed mode!)
            if (showInspector)
            {
                if (inspectorRow == null && _focus.StartsWith("fr:catopen:", StringComparison.Ordinal))
                    inspectorRow = filtered.FirstOrDefault(r => r.CardId == _focus);
                inspectorRow ??= filtered[0];
                DrawCatalogInspector(g, inspectorRow, posterWidth, X(gridRight + 22), Y(252), (1518f - (gridRight + 22)) * _u, (562f + _extra) * _u);
            }
        }

        List<CatalogReleaseRow> BuildFilteredCatalog(Dictionary<string, GameEntry> installedMap)
        {
            IEnumerable<CatalogReleaseRow> query = _catalogRows;
            bool needFilter = _catalogSearch.Length > 0 || _catalogFilter != "all" || _console != Platforms[0] || _catalogCategory != "All";
            if (needFilter)
            {
                query = query.Where(group =>
                {
                    if (_catalogCategory != "All" && !string.Equals(CatalogGenreOf(group), _catalogCategory, StringComparison.OrdinalIgnoreCase))
                        return false;
                    return Versions(group).Any(r =>
                    {
                        if (!OnConsole(r)) return false;
                        string gameTitle = r.DisplayTitle;
                        string gameKey = r.DisplayKey;
                        if (_catalogSearch.Length > 0 &&
                            !gameTitle.Contains(_catalogSearch, StringComparison.OrdinalIgnoreCase) &&
                            !r.Title.Contains(_catalogSearch, StringComparison.OrdinalIgnoreCase) &&
                            !r.SourceName.Contains(_catalogSearch, StringComparison.OrdinalIgnoreCase))
                            return false;
                        bool inst = installedMap.TryGetValue(gameKey, out var ig) || installedMap.TryGetValue(r.TitleKey, out ig);
                        bool upd = ig != null && !string.IsNullOrEmpty(r.Version) && r.Version != "Latest" && GameLibrary.IsNewer(r.Version, ig.Version);
                        return _catalogFilter switch
                        {
                            "easy" => SetupZip(r),
                            "verified" => !string.IsNullOrEmpty(r.Sha256),
                            "installed" => inst,
                            "updates" => upd,
                            _ => true
                        };
                    });
                });
            }
            return _catalogSort switch
            {
                "A-Z" => query.OrderBy(r => r.DisplayTitle, StringComparer.OrdinalIgnoreCase).ToList(),
                "Most Sources" => query.OrderByDescending(r => r.OtherSources.Count).ThenBy(r => r.DisplayTitle, StringComparer.OrdinalIgnoreCase).ToList(),
                "Verified" => query.OrderByDescending(r => !string.IsNullOrEmpty(r.Sha256)).ThenByDescending(r => r.OtherSources.Count).ToList(),
                _ => query.ToList()
            };
        }

        // Only the panel and shadow are static. Keep art, text and hit targets live.
        Bitmap? _inspectorPanel;
        (float Width, float Height, float Scale, bool Dark) _inspectorStyle;

        void DrawCatalogInspector(Graphics g, CatalogReleaseRow rel, float posterWidth, float ix, float iy, float iw, float ih)
        {
            if (_w * _hh >= 1920 * 1000 && !_windowMoving && _h.Alpha >= 1)
            {
                var style = (iw, ih, _u, Look.Dark);
                int margin = (int)MathF.Ceiling(5 * _u);
                if (_inspectorPanel == null || _inspectorStyle != style)
                {
                    _inspectorPanel?.Dispose();
                    _inspectorPanel = new Bitmap((int)MathF.Ceiling(iw) + margin * 2,
                        (int)MathF.Ceiling(ih) + margin * 2, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using var panel = Graphics.FromImage(_inspectorPanel);
                    panel.SmoothingMode = SmoothingMode.AntiAlias;
                    Lifted(panel, margin, margin, iw, ih, 18 * _u, 0.2f);
                    _inspectorStyle = style;
                }
                g.DrawImageUnscaled(_inspectorPanel, (int)MathF.Round(ix) - margin, (int)MathF.Round(iy) - margin);
            }
            else Lifted(g, ix, iy, iw, ih, 18 * _u, 0.2f);
            var covEntry = CatalogCoverEntry(rel);
            float pad = 18 * _u;
            // Share the grid's exact 2:3 cover bucket. Selection needs no second decode.
            float artW = Math.Min(iw - 2 * pad, posterWidth);
            float artH = artW * 1.5f;
            float artX = ix + (iw - artW) / 2f, artY = iy + pad;
            if (PrepareCover(covEntry, artW, true)?.Image is Bitmap art)
            {
                if (Math.Abs(art.Width - artW) <= 1.5f && Math.Abs(art.Height - artH) <= 1.5f)
                    g.DrawImageUnscaled(art, (int)MathF.Round(artX), (int)MathF.Round(artY));
                else
                    g.DrawImage(art, artX, artY, artW, artH);
            }
            else
            {
                Cover(g, covEntry, artX, artY, Math.Min(artW, artH), 12 * _u);
            }

            float ty = artY + artH + 14 * _u;
            Words(g, covEntry.Name, 21, Look.Ink, ix + pad, ty, iw - 2 * pad, 30 * _u, 0, true);
            ty += 32 * _u;
            string genre = CatalogGenreOf(rel);
            string metaLine = $"{rel.PlatformLabel}  •  {genre}  •  {1 + rel.OtherSources.Count} src";
            Words(g, metaLine, 14, Look.Mark, ix + pad, ty, iw - 2 * pad, 22 * _u, 0, true);
            ty += 26 * _u;
            var info = CoverArt.ReadInfo(FriendsPlace.Folder, covEntry.Name);
            string summary = info?.Summary is { Length: > 0 } s ? s : Notes(rel);
            float summaryH = Math.Max(48 * _u, iy + ih - ty - 118 * _u);
            if (summaryH > 26 * _u)
            {
                using var fmt = new StringFormat { Trimming = StringTrimming.EllipsisWord, FormatFlags = StringFormatFlags.LineLimit };
                using var sb = new SolidBrush(_h.A(Look.Soft));
                g.DrawString(summary, F(15, false), sb, new RectangleF(ix + pad, ty, iw - 2 * pad, summaryH), fmt);
            }

            // Quick action buttons at bottom of inspector
            float btnH = 42 * _u, btnW = iw - 2 * pad;
            float openY = iy + ih - btnH * 2 - 22 * _u;
            string openId = rel.CardId;
            Fill(g, Look.Mark, ix + pad, openY, btnW, btnH, 12 * _u);
            Words(g, GameIndex.IsGtaSixTitle(rel.DisplayTitle) ? "Open Page & Emulators" : "Open Game Page", 17, Color.White, ix + pad, openY, btnW, btnH);
            _rounds[openId + "|insp"] = 12 * _u;
            Place("fr:catinspopen:" + rel.Id, ix + pad, openY, btnW, btnH, false);

            float dlY = openY + btnH + 10 * _u;
            Fill(g, Look.SurfaceAlt, ix + pad, dlY, btnW, btnH, 12 * _u);
            Words(g, _startingDownloads.Contains(rel.Id) ? "Downloading..." : "Quick Download", 17, Look.Ink, ix + pad, dlY, btnW, btnH);
            Place("fr:catinspdl:" + rel.Id, ix + pad, dlY, btnW, btnH, false);
        }

        // ---- Downloads & Recompilation screen

        void Downloads(Graphics g)
        {
            if (!_catalogLoaded && _snapshotBusy == 0) ReloadCatalogFromSqlite();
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

            var clipRect = new RectangleF(0, Y(232), _w, Y(826+_extra) - Y(232));
            if (_card.Length == 0) _markerClip = clipRect;
            var keep = g.Save();
            g.SetClip(clipRect, CombineMode.Intersect);

            float y = 240 - Sway("slide", Math.Max(0, _slide), Math.Max(0, _slide), 460, 42);
            const float x0 = 82, w = 1436;

            if (_failedDownload.Length > 0)
            {
                Fill(g, Color.FromArgb(140, 33, 51), X(x0), Y(y), w * _u, 52 * _u, 12 * _u);
                Words(g, "!  " + _failedDownload, 19, Color.White, X(x0 + 18), Y(y), (w - 170) * _u, 52 * _u, 0, true);
                Words(g, "Dismiss", 19, Color.White, X(x0 + w - 140), Y(y), 134 * _u, 52 * _u);
                Place("fr:dismissfailure", X(x0 + w - 140), Y(y), 134 * _u, 52 * _u);
                y += 66;
            }
            // Section 1: Recompiling / Setup
            Fill(g, Look.SurfaceAlt, X(1280), Y(y), 236 * _u, 34 * _u, 10 * _u);
            Words(g, "Open downloads folder", 17, Look.Ink, X(1280), Y(y), 236 * _u, 34 * _u);
            Place("fr:filesfolder", X(1280), Y(y), 236 * _u, 34 * _u);
            Words(g, "Active downloads & setup", 21, Look.Ink, X(x0), Y(y), 400 * _u, 30 * _u, 0);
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
                    bool confirm = d.NeedsConfirmation;
                    float buttonW = confirm ? 132 * _u : bd;
                    float buttonX = X(x0 + w - 66) - buttonW;
                    Fill(g, confirm ? Look.Mark : Look.SurfaceAlt, buttonX, yy + 32 * _u, buttonW, bd, bd / 2);
                    Words(g, confirm ? "Confirm" : d.Paused ? "\u25b6" : "||", 16, confirm ? Color.White : Look.Ink, buttonX, yy + 32 * _u, buttonW, bd);
                    _rounds[pid] = bd / 2; Place(pid, buttonX, yy + 32 * _u, buttonW, bd);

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
                    Words(g, $"{h.Title}  \u2022  {h.Status}  \u2022  {h.CompletedAt}", 19, Look.Ink, X(x0 + 22), yy, (w - 178) * _u, rh, 0, false);
                    if (_downloadGames.TryGetValue(h.GameId, out var gameId) && _games.Any(game => game.Id == gameId))
                    {
                        string play = "fr:dlplay:" + h.Id;
                        float bx = X(x0 + w - 146);
                        Fill(g, Look.Mark, bx, yy + 8 * _u, 128 * _u, 40 * _u, 12 * _u);
                        Words(g, "Play", 18, Color.White, bx, yy + 8 * _u, 128 * _u, 40 * _u);
                        Place(play, bx, yy + 8 * _u, 128 * _u, 40 * _u);
                    }
                    else Glyph(g, "check", X(x0 + w - 34), yy + rh / 2, 20 * _u, Look.Green);
                    y += 64;
                }
            }

            g.Restore(keep);
        }

        // ---- Easy Setup Frosted-Glass Modal (matches Image 3 reference mockup)

        void ChooseVersion(CatalogReleaseRow main)
        {
            var options = Versions(main).OrderByDescending(OnConsole).ToList();
            float scale = _h.Window.DeviceDpi / 96f;
            using var pick = new Sheet($"Sources ({options.Count})", 780, scale);
            pick.Title($"{main.DisplayTitle}  —  Available Sources & Providers");
            if (CoverArt.ReadInfo(FriendsPlace.Folder, main.DisplayTitle) is { } desc)
            {
                pick.Words(string.Join("   ·   ", new[] { desc.Source, desc.Studio, desc.Year, desc.Modes }.Where(t => !string.IsNullOrWhiteSpace(t))), 14, Theme.Text);
                if (!string.IsNullOrWhiteSpace(desc.Summary)) pick.Words(desc.Summary, 14, Theme.Muted);
            }
            var list = pick.Add(new ListBox { Width = (int)(756 * scale), Height = (int)(246 * scale),
                Font = Theme.Body(15 * scale), BackColor = Modern.Field, ForeColor = Modern.Ink,
                HorizontalScrollbar = true, AccessibleName = "Sources and providers" });
            foreach (var r in options)
            {
                string tag = !string.IsNullOrEmpty(r.Sha256) ? "SHA-256" : FeedFetcher.IsArchiveLink(r.DownloadUrl) ? "Direct" : "Provider";
                list.Items.Add($"[{tag}]  {r.SourceName}   /   {r.ConsoleName}   ·   {r.Version ?? "Latest"}   —   {r.Title}");
            }
            list.SelectedIndex = 0;
            int action = 0; // 1 = download, 2 = setup modal
            list.DoubleClick += (_, _) => { action = 1; pick.DialogResult = DialogResult.OK; };
            pick.Row(
                ("Download Selected", true, () => { action = 1; pick.DialogResult = DialogResult.OK; }),
                ("Setup & Folder", false, () => { action = 2; pick.DialogResult = DialogResult.OK; }),
                ("Back", false, () => pick.DialogResult = DialogResult.Cancel));
            if (pick.ShowDialog(_h.Window) == DialogResult.OK && list.SelectedIndex >= 0)
            {
                var chosen = options[list.SelectedIndex];
                if (action == 2 || SetupZip(chosen)) OpenEasySetup(chosen);
                else DownloadCatalogFile(chosen);
            }
        }

        void OpenEasySetup(CatalogReleaseRow rel)
        {
            _setupRelease = rel;
            _fileStatus = "";
            _setupGame = CatalogCoverEntry(rel);
            _setupInfo = CoverArt.ReadInfo(FriendsPlace.Folder,_setupGame.Name);
            if (_setupInfo==null && !_setupGame.NeedsCover && _lastAutoCovers)
            {
                _coverCts ??= new CancellationTokenSource();
                var token=_coverCts.Token;
                var title=_setupGame.Name;
                _=Task.Run(async ()=>{
                    await CoverArt.EnsurePosterAsync(FriendsPlace.Folder,title,null,token,DecodeWebP);
                    var info=CoverArt.ReadInfo(FriendsPlace.Folder,title);
                    try { if(!token.IsCancellationRequested && !_disposed) _h.Window.BeginInvoke(new Action(()=>{
                        if(!token.IsCancellationRequested && _setupRelease==rel){_setupInfo=info;_h.Redraw();}
                    })); } catch(InvalidOperationException) {}
                });
            }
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
            _h.AddHit("fr:backdrop", 0, _h.HeaderPx * _h.S, _w, _hh);

            const float mw = 1120, mh = 640;
            float x = X((1600 - mw) / 2f), y = Y((840 + _extra - mh) / 2f), w = mw * _u, h = mh * _u;
            float pop = Sway("pop", 1, .76f, 420, 21);
            var keep = g.Save();
            y += (1-pop)*48*_u;
            _h.AddHit("fr:panel",x,y,w,h);

            Lifted(g, x, y, w, h, 24 * _u, 1);
            // Header with vertical cyan accent bar (shows actual game title; underlying recomp/repo details below cover)
            string gameTitle = FeedFetcher.ResolveGameTitle(rel);
            string repoSlug = FeedFetcher.RepoSlugFromUrl(rel.SourceUrl) ?? rel.SourceName;
            Fill(g, Look.Mark, x + 34 * _u, y + 30 * _u, 6 * _u, 36 * _u, 3 * _u);
            bool metadataOnly = !SetupZip(rel);
            Words(g, (metadataOnly ? "Download" : "Easy Setup") + "  \u2022  " + gameTitle, 32, Look.Ink, x + 54 * _u, y + 26 * _u, w - 120 * _u, 44 * _u, 0);
            Words(g, "\u2715", 26, Look.Soft, x + w - 66 * _u, y + 26 * _u, 40 * _u, 40 * _u);


            // Left column: cover art + badges + underlying recomp project/repo source + description
            float lx = x + 36 * _u, ly = y + 96 * _u, covS = 310 * _u;
            var detailPoster=PrepareCover(_setupGame, covS, true);
            if(detailPoster?.Image is Bitmap coverImage)
                g.DrawImage(coverImage,lx+covS/6,ly,covS*2/3,covS);
            else Cover(g, _setupGame, lx, ly, covS, 16 * _u);
            string leftBadge = metadataOnly ? rel.PlatformLabel : !string.IsNullOrEmpty(rel.Sha256) ? "\u2713 Checksum Provided   \u26a1 Easy Setup" :
                rel.SourceKind == "github_releases" ? "\u26a1 Easy Setup  \u2022  GitHub Source" : rel.SourceName;
            Words(g, leftBadge, 18, Look.Blue, lx, ly + covS + 14 * _u, covS, 28 * _u, 0);
            Words(g, $"Source: {repoSlug}", 17, Look.Ink, lx, ly + covS + 44 * _u, covS, 24 * _u, 0, false);
            Words(g, $"Build: {rel.Title} ({rel.Version ?? "Latest"})", 16, Look.Soft, lx, ly + covS + 70 * _u, covS, 24 * _u, 0, false);
            if (!metadataOnly) Words(g, "Bring your own legal dump; no game files included.", 16, Look.Soft, lx, ly + covS + 98 * _u, covS, 38 * _u, 0, false);
            if(_setupInfo!=null || !metadataOnly) {
                Fill(g,Look.SurfaceAlt,lx,ly+covS+150*_u,covS,48*_u,14*_u);
                Words(g,"Game details",18,Look.Ink,lx,ly+covS+150*_u,covS,48*_u);
                Place("fr:aboutgame",lx,ly+covS+150*_u,covS,48*_u);
            }

            // Right column: ROM picker + hash pill + destination + switches + progress + buttons
            float rx = x + 382 * _u, rw = w - 418 * _u;
            if (metadataOnly)
            {
                var info=_setupInfo;
                string about=info==null ? "About this game" : string.Join("   ·   ",new[]{info.Source,info.Studio,info.Year}.Where(t=>!string.IsNullOrWhiteSpace(t)));
                Words(g,about,22,Look.Ink,rx,ly,rw,32*_u,0);
                Words(g,string.IsNullOrWhiteSpace(info?.Modes) ? "Player modes unknown" : info.Modes,18,Look.Blue,rx,ly+38*_u,rw,28*_u,0);
                using(var ink=new SolidBrush(_h.A(Look.Ink)))
                using(var fmt=new StringFormat { Trimming=StringTrimming.EllipsisWord,FormatFlags=StringFormatFlags.LineLimit })
                    g.DrawString(string.IsNullOrWhiteSpace(info?.Summary) ? "No verified description available." : info.Summary,
                        F(19,false),ink,new RectangleF(rx,ly+78*_u,rw,134*_u),fmt);

                // Setup readiness strip (free disk space + source safety/checksum check)
                string dlFolder = DownloadFolder();
                string freeTxt = DriveFreeSummary(dlFolder);
                string checkTxt = !string.IsNullOrEmpty(rel.Sha256) ? "\u2713 SHA-256 provided"
                    : rel.SourceKind == "github_releases" ? "\u2713 Official GitHub source"
                    : "Popups & ad-locker redirects blocked";
                Fill(g, Look.SurfaceAlt, rx, ly + 216 * _u, rw, 34 * _u, 10 * _u);
                Words(g, $"{checkTxt}   \u2022   {freeTxt}", 16, Look.Blue, rx + 14 * _u, ly + 216 * _u, rw - 28 * _u, 34 * _u, 0);

                Words(g,"Destination",18,Look.Soft,rx,ly+258*_u,rw,24*_u,0);
                Words(g,dlFolder,16,Look.Ink,rx,ly+286*_u,rw-165*_u,36*_u,0,false);
                Fill(g,Look.SurfaceAlt,rx+rw-154*_u,ly+282*_u,154*_u,42*_u,10*_u);
                Words(g,"Open folder",17,Look.Ink,rx+rw-154*_u,ly+282*_u,154*_u,42*_u);
                Place("fr:filesfolder",rx+rw-154*_u,ly+282*_u,154*_u,42*_u);
                string status = _findingFiles ? "Looking for direct verified files..." : _fileStatus.Length > 0 ? _fileStatus :
                    FeedFetcher.IsArchiveLink(rel.DownloadUrl) ? "Ready to download direct file." : "Direct files & official sources are preferred; ad-redirect lockers are blocked.";
                Words(g, status, 17, _fileStatus.StartsWith("Blocked", StringComparison.OrdinalIgnoreCase) ? Look.Orange : Look.Ink, rx, ly + 338 * _u, rw, 54 * _u, 0, false);
            }
            else
            {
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

            }
            // Bottom action buttons
            float actY = y + h - 82 * _u, actH = 52 * _u, halfW = (rw - 16 * _u) / 2f;
            Fill(g, Look.Mark, rx, actY, halfW, actH, 12 * _u);
            Words(g, metadataOnly ? (_findingFiles ? "Checking..." : "Download") : "Easy Setup (Recompile)", 22, Color.White, rx, actY, halfW, actH);
            _rounds["fr:setupgo"] = 12 * _u;
            Place("fr:setupgo", rx, actY, halfW, actH);

            Fill(g, Look.SurfaceAlt, rx + halfW + 16 * _u, actY, halfW, actH, 12 * _u);
            Words(g, "Cancel", 22, Look.Ink, rx + halfW + 16 * _u, actY, halfW, actH);
            _rounds["fr:leave"] = 12 * _u;
            Place("fr:leave", rx + halfW + 16 * _u, actY, halfW, actH);
            _rounds["fr:closecard"] = 20 * _u;
            Place("fr:closecard", x + w - 66 * _u, y + 26 * _u, 40 * _u, 40 * _u);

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
            if(DetailClick(id))return true;
            if (id.StartsWith("fr:gtab:"))
            {
                SwitchTab(id[8..]);
                return true;
            }
            if (id == "fr:dismissfailure") { _failedDownload = ""; return true; }
            if (id == "fr:console")
            {
                _console = Platforms[(Array.IndexOf(Platforms, _console) + 1) % Platforms.Length];
                _filteredCache = null; _slide = 0; _focus = id; _searchAnimAt = _clock.Elapsed.TotalSeconds;
                return true;
            }
            if (id.StartsWith("fr:catgenre:"))
            {
                _catalogCategory = id[12..];
                _filteredCache = null; _slide = 0; _springs.Remove("slide"); _searchAnimAt = _clock.Elapsed.TotalSeconds;
                return true;
            }
            if (id == "fr:catsort")
            {
                _catalogSort = CatalogSorts[(Array.IndexOf(CatalogSorts, _catalogSort) + 1) % CatalogSorts.Length];
                _filteredCache = null; _slide = 0; _springs.Remove("slide"); _searchAnimAt = _clock.Elapsed.TotalSeconds;
                return true;
            }
            if (id.StartsWith("fr:catinspopen:") && long.TryParse(id.AsSpan(15), out long inspOpenId))
            {
                if (_catalogRows.FirstOrDefault(r => r.Id == inspOpenId) is { } inspRel) OpenDetails(inspRel);
                return true;
            }
            if (id.StartsWith("fr:catinspdl:") && long.TryParse(id.AsSpan(13), out long inspDlId))
            {
                if (_catalogRows.FirstOrDefault(r => r.Id == inspDlId) is { } inspRel) StartCatalogCardDownload(inspRel);
                return true;
            }
            if (id=="fr:aboutgame" && _setupGame!=null) {
                using var details=new Sheet("Game details",680,_h.Window.DeviceDpi/96f);
                details.Title(_setupGame.Name);
                if(_setupInfo is {} info) {
                    details.Words(string.Join("   ·   ",new[]{info.Source,info.Studio,info.Year}.Where(t=>!string.IsNullOrWhiteSpace(t))),16,Theme.Muted);
                    details.Words(string.IsNullOrEmpty(info.Modes)?"Player modes unknown":info.Modes,16,Theme.Text);
                    details.Words(info.Summary,17,Theme.Text);
                } else details.Words("No verified description available.",16,Theme.Muted);
                details.Row(("Back",true,()=>details.Close()));details.ShowDialog(_h.Window);return true;
            }
            if (id == "fr:sources") { OpenManageSources(); return true; }
            if (id == "fr:catsync") { TriggerCatalogSync(silent: false); return true; }
            if (id.StartsWith("fr:catflt:")) { _catalogFilter = id[10..]; _slide = 0; return true; }
            if (id == "fr:catsearch")
            {
                _searchEditing = true;
                _focus = "fr:catsearch";
                _h.Redraw();
                return true;
            }
            if (id == "fr:catsearchclear")
            {
                SetCatalogSearch("");
                _searchEditing = true;
                _focus = "fr:catsearch";
                return true;
            }
            if (id == "fr:catsettings") { OpenCatalogDownloadSettings(); return true; }
            if (id.StartsWith("fr:catcancel:") && long.TryParse(id.AsSpan(13), out long cancelReleaseId))
            {
                if (CatalogSync.ProgressOf("file-" + cancelReleaseId) is { }) CatalogSync.CancelDownload("file-" + cancelReleaseId);
                else if (_catalogResolveCts.TryGetValue(cancelReleaseId, out var resolving)) resolving.Cancel();
                return true;
            }
            if (id.StartsWith("fr:catpause:") && long.TryParse(id.AsSpan(12), out long pauseReleaseId))
            {
                if (CatalogSync.ProgressOf("file-" + pauseReleaseId) is { } active)
                    CatalogSync.SetPaused(active.GameId, !active.Paused);
                else if (_startingDownloads.Contains(pauseReleaseId))
                {
                    if (!_catalogResolvePaused.Add(pauseReleaseId)) _catalogResolvePaused.Remove(pauseReleaseId);
                }
                return true;
            }
            if (id.StartsWith("fr:catopen:") && long.TryParse(id.AsSpan(11), out long rid))
            {
                if (_catalogRows.FirstOrDefault(r => r.Id == rid) is { } rel)
                {
                    if (rel.SourceKind!="homebrew" && (Control.ModifierKeys & Keys.Shift) != 0) ChooseVersion(rel);
                    else OpenDetails(rel);
                }
                return true;
            }
            if (id.StartsWith("fr:dlplay:") && long.TryParse(id.AsSpan(10), out long historyId))
            {
                if (_downloadHistory.FirstOrDefault(r => r.Id == historyId) is { } history &&
                    _downloadGames.TryGetValue(history.GameId, out var gameId) && _games.FirstOrDefault(g => g.Id == gameId) is { } gameToPlay)
                    PlayGame(gameToPlay);
                return true;
            }
            if (id == "fr:dlupdtoggle") { _updatesExpanded = !_updatesExpanded; return true; }
            if (id == "fr:dlpauseall") { _downloadsPaused = !_downloadsPaused; CatalogSync.SetAllPaused(_downloadsPaused); return true; }
            if (id.StartsWith("fr:dlpause:"))
            {
                string gid = id[11..];
                var cur = CatalogSync.ProgressOf(gid);
                if (cur?.NeedsConfirmation == true) cur.Confirm();
                else if (cur != null) CatalogSync.SetPaused(gid, !cur.Paused);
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
            if (id == "fr:filesfolder")
            {
                try { Directory.CreateDirectory(DownloadFolder()); Process.Start(new ProcessStartInfo(DownloadFolder()) { UseShellExecute = true }); }
                catch (Exception ex) { _fileStatus = ex.Message; }
                return true;
            }
            if (id == "fr:setupgo" && _setupRelease is { } setupRel)
            {
                if (!SetupZip(setupRel)) { if (!_findingFiles) DownloadCatalogFile(setupRel); return true; }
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
            var rel = _catalogRows.SelectMany(Versions).FirstOrDefault(r =>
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
                catch (Exception ex) { DownloadFailed(game.Name, ex); _note = $"Update failed for {game.Name}: {ex.Message}"; }
            }
            else
            {
                OpenSafeHttpsUrl("https://github.com/" + repo + "/releases/latest", ref _note, $"Opened verified release page for {game.Name}.");
            }
        }

        sealed record DownloadChoice(ArchivePart[] Files, bool Unpack, CatalogReleaseRow? Source);

        void OpenCatalogDownloadSettings()
        {
            float scale = _h.Window.DeviceDpi / 96f;
            using var sheet = new Sheet("Download Settings", 650, scale);
            sheet.Title("Catalog downloads");
            sheet.Words("Destination folder (the most recently selected folder is reused):", 15, Modern.MutedInk);
            var destination = sheet.Words(DownloadFolder(), 15, Modern.Ink);
            sheet.Pill("choose-download-folder", "Choose destination folder", false, () =>
            {
                using var dialog = new FolderBrowserDialog { Description = "Choose the catalog download folder", UseDescriptionForTitle = true,
                    SelectedPath = Directory.Exists(DownloadFolder()) ? DownloadFolder() : CatalogFolder };
                if (dialog.ShowDialog(sheet) == DialogResult.OK) destination.Text = dialog.SelectedPath;
            });
            sheet.Title("Preferred mirror");
            var mirror = sheet.Add(new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = (int)(600 * scale),
                Font = Theme.Body(15 * scale), BackColor = Modern.Field, ForeColor = Modern.Ink });
            foreach (string name in new[] { "Auto", "FileKeeper", "FuckingFast", "DataNodes", "Keeplinks", "Gofile" }) mirror.Items.Add(name);
            mirror.SelectedItem = mirror.Items.Contains(_downloadMirror) ? _downloadMirror : "Auto";
            var immediate = sheet.Add(new CheckBox { AutoSize = true, Text = "Start downloads immediately", Checked = _startDownloadsImmediately,
                Font = Theme.Body(15 * scale), ForeColor = Modern.Ink, Margin = new Padding(0, (int)(14 * scale), 0, 0) });
            sheet.Row(("Save", true, () => sheet.DialogResult = DialogResult.OK), ("Cancel", false, () => sheet.DialogResult = DialogResult.Cancel));
            if (sheet.ShowDialog(_h.Window) != DialogResult.OK) return;
            if (!Path.IsPathFullyQualified(destination.Text)) { _note = "Choose a full destination folder path."; return; }
            _downloadDestination = Path.GetFullPath(destination.Text);
            _downloadMirror = mirror.SelectedItem?.ToString() ?? "Auto";
            _startDownloadsImmediately = immediate.Checked;
            try
            {
                var db = TryGetCatalogStore();
                db?.SetSetting("download_destination", _downloadDestination);
                db?.SetSetting("download_mirror", _downloadMirror);
                db?.SetSetting("start_downloads_immediately", _startDownloadsImmediately ? "true" : "false");
                _note = "Download settings saved.";
            }
            catch (Exception ex) { _note = "Could not save download settings: " + ex.Message; }
        }

        void StartCatalogCardDownload(CatalogReleaseRow rel)
        {
            string gameId = "file-" + rel.Id;
            if (CatalogSync.ProgressOf(gameId) is { } active)
            {
                CatalogSync.SetPaused(gameId, !active.Paused);
                return;
            }
            if (_startingDownloads.Contains(rel.Id))
            {
                if (!_catalogResolvePaused.Add(rel.Id)) _catalogResolvePaused.Remove(rel.Id);
                _h.Redraw();
                return;
            }
            if (!_startDownloadsImmediately) { ChooseVersion(rel); return; }
            StartDownload(rel.Id);
        }

        static string ProviderName(ArchivePart part)
        {
            if (part.BrowserMirror is { } known) return known.Replace(".net", "", StringComparison.OrdinalIgnoreCase);
            string host = part.Link.IdnHost.ToLowerInvariant();
            if (host.Contains("keeplinks", StringComparison.Ordinal)) return "Keeplinks";
            if (host.Contains("gofile", StringComparison.Ordinal)) return "Gofile";
            return host;
        }

        static int ProviderRank(CatalogReleaseRow source, ArchivePart part, string preferred)
        {
            string provider = ProviderName(part);
            if (!string.Equals(preferred, "Auto", StringComparison.OrdinalIgnoreCase))
                return string.Equals(provider, preferred, StringComparison.OrdinalIgnoreCase) ? 0 : 100 + ProviderRank(source, part, "Auto");
            int seeded=CatalogExtras.Rank(source.SourceName,provider);
            if(seeded>=0)return seeded;
            if (source.SourceName.Contains("FitGirl", StringComparison.OrdinalIgnoreCase))
                return provider switch { "FileKeeper" => 0, "FuckingFast" => 1, "DataNodes" => 2, _ => 10 };
            if (source.SourceName.Contains("ElAmigos", StringComparison.OrdinalIgnoreCase))
                return provider switch { "Keeplinks" => 0, "FileKeeper" => 1, "FuckingFast" => 2, "DataNodes" => 3, "Gofile" => 4, _ => 10 };
            if (source.SourceName.Contains("GameDrive", StringComparison.OrdinalIgnoreCase))
                return provider switch { "Gofile" => 0, "FileKeeper" => 1, "FuckingFast" => 2, "DataNodes" => 3, "Keeplinks" => 4, _ => 10 };
            return provider switch { "FileKeeper" => 0, "FuckingFast" => 1, "DataNodes" => 2, "Keeplinks" => 3, "Gofile" => 4, _ => 10 };
        }

        async Task<DownloadChoice[]> ResolveParts(long id, CancellationToken token)
        {
            var store = _catalogDb;
            bool persist = store?.MirrorCacheEnabled == true;
            if (!persist && _resolvedParts.TryGetValue(id, out var cached) && cached.ExpiresAt > DateTime.UtcNow)
                return cached.Choices.OrderBy(choice => ProviderRank(choice.Source!, choice.Files[0], _downloadMirror))
                    .ThenByDescending(choice => DownloadConfirmation.Rate(choice.Files[0].BrowserMirror)).ToArray();
            var main = _catalogRows.FirstOrDefault(r => r.Id == id);
            if (main == null) return Array.Empty<DownloadChoice>();
            var resolved = new List<DownloadChoice>();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            var backgroundBudget = TimeSpan.FromSeconds(25);
            var interactionBudget = TimeSpan.FromSeconds(90);
            var budgetClock = Stopwatch.StartNew();
            timeout.CancelAfter(backgroundBudget);
            void ChangeDiscoveryBudget(bool interactive)
            {
                if (interactive) backgroundBudget -= budgetClock.Elapsed;
                else interactionBudget -= budgetClock.Elapsed;
                TimeSpan remaining = interactive ? interactionBudget : backgroundBudget;
                if (remaining <= TimeSpan.Zero) timeout.Cancel();
                else if (!timeout.IsCancellationRequested) timeout.CancelAfter(remaining);
                budgetClock.Restart();
            }
            Action<bool>? interaction = DownloadConfirmation.BrowserFeedsEnabled ? ChangeDiscoveryBudget : null;
            foreach (var row in Versions(main))
            {
                if (timeout.IsCancellationRequested) break;
                try
                {
                    if (persist)
                    {
                        try
                        {
                            var stored = ArchivePart.Group(store!.ReadDiscoveredMirrors(row.Id, DateTimeOffset.UtcNow)
                                .Where(DownloadConfirmation.IsExpectedDirectUrl));
                            if (stored.Count > 0)
                            {
                                foreach (var files in stored) resolved.Add(new(files, false, row));
                                continue;
                            }
                        }
                        catch (InvalidOperationException) { }
                    }
                    var discoveryStarted = DateTimeOffset.UtcNow;
                    List<Uri> links = await FindSourceFiles(row, timeout.Token).ConfigureAwait(true);
                    var direct = links.Where(DownloadConfirmation.IsExpectedDirectUrl).DistinctBy(u => u.AbsoluteUri).ToList();
                    var providerPages = links.Where(DownloadConfirmation.IsProviderPageUrl).ToList();
                    bool rejectedResolvedUrl = links.Any(link => !DownloadConfirmation.IsExpectedDirectUrl(link));
                    if ((direct.Count == 0 || rejectedResolvedUrl) && Uri.TryCreate(row.SourceUrl, UriKind.Absolute, out var page) &&
                        DownloadConfirmation.IsSafePublicHttps(page) && !DownloadConfirmation.IsBlockedAdHost(page.Host))
                    {
                        try
                        {
                            // Background WebView extraction is the fallback for script-rendered provider links.
                            // If a single source routes through a blocked ad-locker (e.g. link-vault.org), skip ONLY that source and try the remaining sources!
                            var listings = await DownloadConfirmation.DiscoverAsync(_h.Window, page, false,
                                timeout.Token, interaction).ConfigureAwait(true);
                            direct = direct.Concat(listings.Select(l => l.Link).Where(DownloadConfirmation.IsExpectedDirectUrl))
                                .DistinctBy(u => u.AbsoluteUri).ToList();
                            providerPages.AddRange(listings.Select(l => l.Link).Where(DownloadConfirmation.IsProviderPageUrl));
                        }
                        catch (Exception) when (!timeout.IsCancellationRequested) { }
                    }
                    foreach (var hostPage in providerPages.DistinctBy(u => u.AbsoluteUri))
                    {
                        if (timeout.IsCancellationRequested) break;
                        try
                        {
                            var hostLinks = await DownloadConfirmation.DiscoverAsync(_h.Window, hostPage, false,
                                timeout.Token, interaction).ConfigureAwait(true);
                            direct.AddRange(hostLinks.Select(l => l.Link).Where(DownloadConfirmation.IsExpectedDirectUrl));
                        }
                        catch (Exception) when (!timeout.IsCancellationRequested) { }
                    }
                    var groups = ArchivePart.Group(direct);
                    if (persist && groups.Count > 0 && !timeout.IsCancellationRequested)
                    {
                        try { store!.StoreDiscoveredMirrors(row, direct, discoveryStarted); }
                        catch (InvalidOperationException) { }
                    }
                    foreach (var files in groups) resolved.Add(new(files, false, row));
                }
                catch (Exception) when (!timeout.IsCancellationRequested) { }
            }
            var ordered = resolved.OrderBy(choice => ProviderRank(choice.Source!, choice.Files[0], _downloadMirror))
                .ThenByDescending(choice => DownloadConfirmation.Rate(choice.Files[0].BrowserMirror)).ToArray();
            if (!persist) _resolvedParts[id] = (DateTime.UtcNow.AddMinutes(20), ordered);
            return ordered;
        }

        async void StartDownload(long id)
        {
            var rel = _catalogRows.FirstOrDefault(r => r.Id == id);
            if (rel == null || !_startingDownloads.Add(id)) return;
            string gameId = "file-" + id;
            using var resolve = new CancellationTokenSource();
            _catalogResolveCts[id] = resolve;
            try
            {
                if (GatewayListing.Enabled && await TryDownloadGatewayListing(rel, gameId, resolve.Token)) return;
                var choices = await ResolveParts(id, resolve.Token);
                resolve.Token.ThrowIfCancellationRequested();
                if (_disposed) return;
                if (choices.Length == 0)
                {
                    // Instead of throwing a dead-end red error banner, route smoothly to the source/manual provider selector.
                    _startingDownloads.Remove(id);
                    _catalogResolveCts.Remove(id);
                    _catalogResolvePaused.Remove(id);
                    _note = $"No automatic direct link found for {rel.DisplayTitle} — choose a source or open provider page.";
                    _h.Redraw();
                    ChooseVersion(rel);
                    return;
                }
                Exception? last = null;
                foreach (var choice in choices)
                {
                    try
                    {
                        var transfer = CatalogSync.DownloadPartsAsync(TryGetCatalogStore(), gameId, rel.DisplayTitle,
                            CatalogCoverEntry(rel).Cover, choice.Files, false, DownloadFolder(), null, resolve.Token,
                            batchConfirmed: true, mirrorEntryId: choice.Source?.Id);
                        if (_catalogResolvePaused.Contains(id)) CatalogSync.SetPaused(gameId, true);
                        await transfer;
                        _failedDownload = "";
                        _note = "Downloaded " + rel.DisplayTitle + " to " + DownloadFolder();
                        return;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { last = ex; }
                }
                _resolvedParts.Remove(id);
                throw new IOException("Every verified mirror failed. " + (last?.Message ?? "No provider response."), last);
            }
            catch (OperationCanceledException) { _note = "Download canceled."; }
            catch (Exception ex) { DownloadFailed(rel.DisplayTitle, ex); _note = "Download failed: " + ex.Message; }
            finally
            {
                _catalogResolveCts.Remove(id);
                _catalogResolvePaused.Remove(id);
                _startingDownloads.Remove(id);
                if (!_disposed) _h.Redraw();
            }
        }

        static async Task<List<Uri>> FindSourceFiles(CatalogReleaseRow row, CancellationToken ct)
        {
            var links = new List<Uri>();
            if (FeedFetcher.IsArchiveLink(row.DownloadUrl)) links.Add(new Uri(row.DownloadUrl!));
            if (row.SourceKind == "json_feed")
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(row.RawJson);
                    if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                        doc.RootElement.TryGetProperty("attachments", out var attachments) &&
                        attachments.ValueKind == System.Text.Json.JsonValueKind.Array)
                        foreach (var item in attachments.EnumerateArray())
                            if (item.ValueKind == System.Text.Json.JsonValueKind.Object && item.TryGetProperty("url", out var addr) &&
                                addr.ValueKind == System.Text.Json.JsonValueKind.String && FeedFetcher.IsArchiveLink(addr.GetString()))
                                links.Add(new Uri(addr.GetString()!));
                }
                catch (System.Text.Json.JsonException) { }
            }
            bool skipStaticPage = links.Count == 0 && Uri.TryCreate(row.SourceUrl, UriKind.Absolute, out var srcUri) &&
                (srcUri.Host.EndsWith("gamedrive.org", StringComparison.OrdinalIgnoreCase) ||
                 srcUri.Host.EndsWith("nswvault.com", StringComparison.OrdinalIgnoreCase));
            if (!skipStaticPage && (links.Count == 0 || links.Count == 1 && ArchivePart.Group(links).FirstOrDefault()?[0].Number > 0 ||
                links.Count > 0 && !FeedFetcher.IsArchiveLink(row.SourceUrl) && ArchivePart.Group(links).Any(set => set[0].BrowserMirror != null)))
            {
                try { links.AddRange(await FeedFetcher.FindFilesAsync(row.SourceUrl, ct).ConfigureAwait(false)); }
                catch (Exception e) when (e is System.Net.Http.HttpRequestException or OperationCanceledException or InvalidOperationException) { }
            }
            return links;
        }

        static DownloadChoice? PickDownload(Form owner, List<(CatalogReleaseRow Source, ArchivePart[] Files)> groups,
            DownloadChoice? previous, IReadOnlyDictionary<ArchivePart[], ListingPlan>? listingPlans = null, int? missingVolume = null)
        {
            float scale = owner.DeviceDpi / 96f;
            using var sheet = new Sheet("Choose download", 600, scale);
            int width = (int)(588 * scale);
            sheet.Title(missingVolume is int needed ? $"PART {needed} MISSING — TRY ANOTHER PROVIDER" : previous == null ? "CHOOSE PROVIDER" : "SWITCH PROVIDER  /  PARTS STAY SEPARATE");
            var source = sheet.Add(new ListBox { Width = width, Height = (int)(112 * scale),
                BackColor = Modern.Field, ForeColor = Modern.Ink, Font = Theme.Body(15 * scale),
                HorizontalScrollbar = true, IntegralHeight = false, AccessibleName = "Download provider" });
            foreach (var (row, files) in groups)
            {
                double rate = DownloadConfirmation.Rate(files[0].BrowserMirror);
                string measured = rate > 0 ? $" · {rate / 1048576:N1} MB/s" : "";
                var provider = listingPlans?.TryGetValue(files, out var listing) == true && listing.Combined
                    ? string.Join(" + ", files.Select(p => p.Link.IdnHost).Distinct()) : files[0].BrowserMirror ?? files[0].Link.IdnHost;
                source.Items.Add($"{provider}{measured}   /   {row.SourceName}   •   {files.Length} file(s)   •   {files[0].Set}");
            }
            source.Items.Add("Paste direct HTTPS links");
            var check = sheet.Add(new CheckedListBox { Width = width, Height = (int)(186 * scale), CheckOnClick = true,
                BackColor = Modern.Field, ForeColor = Modern.Ink, BorderStyle = BorderStyle.None, Font = Theme.Body(15 * scale), HorizontalScrollbar = true });
            var paste = sheet.Add(new TextBox { Width = width, Height = (int)(180 * scale), Multiline = true, ScrollBars = ScrollBars.Vertical,
                BackColor = Modern.Field, ForeColor = Modern.Ink, Font = Theme.Body(14 * scale), PlaceholderText = "One direct HTTPS file link per line" });
            var unpack = sheet.Add(new CheckBox { AutoSize = true, Text = "Unpack together when complete", Font = Theme.Body(15 * scale), ForeColor = Modern.Ink });
            var hint = sheet.Words("", 14, Modern.MutedInk);
            string coverage = "";
            void UpdateCount(int count)
            {
                hint.Text = $"{count} of {check.Items.Count} selected. Original parts are kept." + coverage;
            }
            check.ItemCheck += (_, e) => UpdateCount(check.CheckedItems.Count + (e.NewValue == CheckState.Checked ? 1 : -1));
            source.SelectedIndexChanged += (_, _) =>
            {
                if (source.SelectedIndex < 0) return;
                bool manual = source.SelectedIndex == groups.Count;
                check.Items.Clear();
                check.Visible = !manual;
                paste.Visible = manual;
                unpack.Enabled = manual || groups[source.SelectedIndex].Files[0].Format is "zip" or "rar" or "7z";
                unpack.Checked = unpack.Enabled && !manual;
                if (manual) { hint.Text = "Use one mirror and one archive per batch."; return; }
                var files = groups[source.SelectedIndex].Files;
                ListingPlan? plan = null;
                listingPlans?.TryGetValue(files, out plan);
                coverage = plan?.CoverageWarning is string warning ? " " + warning + "." : "";
                var names = previous?.Files.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                bool matches = names != null && names.IsSubsetOf(files.Select(f => f.Name));
                if (matches) unpack.Checked = unpack.Enabled && previous!.Unpack;
                foreach (var f in files) check.Items.Add(f.Name, matches ? names!.Contains(f.Name) : plan != null || files.Length == 1);
                UpdateCount(check.CheckedItems.Count);
                if (missingVolume is int n) check.SelectedIndex = Array.FindIndex(files, f => f.Number == n);
            };
            if (listingPlans != null && (missingVolume != null || listingPlans.Values.Any(p => p.Combined) || groups.Select(group => group.Files[0].Link.IdnHost).Distinct().Skip(1).Any()))
            {
                check.Visible = paste.Visible = false;
                unpack.Enabled = false;
                hint.Text = missingVolume is int missing
                    ? $"Part {missing} missing. Choose another provider or paste a complete set."
                    : "Choose a provider to see its files.";
            }
            else source.SelectedIndex = 0;
            DownloadChoice? result = null;
            sheet.Row(("Select All", false, () => {
                if (source.SelectedIndex < 0) return;
                if (source.SelectedIndex == groups.Count) { paste.SelectAll(); return; }
                for (int i = 0; i < check.Items.Count; i++) check.SetItemChecked(i, true);
                UpdateCount(check.CheckedItems.Count);
            }), ("Clear", false, () => {
                if (source.SelectedIndex < 0) return;
                if (source.SelectedIndex == groups.Count) { paste.Clear(); return; }
                for (int i = 0; i < check.Items.Count; i++) check.SetItemChecked(i, false);
                UpdateCount(0);
            }));
            sheet.Row(("Download", true, () => {
                try
                {
                    if (source.SelectedIndex < 0) throw new InvalidDataException("Choose a provider.");
                    ArchivePart[] files;
                    bool combined = false;
                    CatalogReleaseRow? row = null;
                    if (source.SelectedIndex == groups.Count)
                    {
                        var urls = paste.Lines.Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
                        if (urls.Length == 0 || urls.Any(x => !FeedFetcher.IsArchiveLink(x))) throw new InvalidDataException("Enter direct HTTPS file links.");
                        var parsed = ArchivePart.Group(urls.Select(x => new Uri(x)));
                        if (parsed.Count != 1 || parsed[0].Length != urls.Length) throw new InvalidDataException("Choose one mirror and avoid duplicate files.");
                        files = parsed[0];
                    }
                    else
                    {
                        var group = groups[source.SelectedIndex];
                        row = group.Source;
                        files = check.CheckedIndices.Cast<int>().Select(i => group.Files[i]).ToArray();
                        if (listingPlans?.TryGetValue(group.Files, out var plan) == true)
                        {
                            plan.CheckCoverage(unpack.Checked);
                            combined = plan.Combined;
                            if (files.Length != group.Files.Length)
                                throw new InvalidDataException("Select all parts in this provider's plan.");
                        }
                        if (unpack.Checked && files.Length != group.Files.Length)
                            throw new InvalidDataException("Select All to unpack, or uncheck unpack to save individual parts.");
                    }
                    if (files.Length == 0) throw new InvalidDataException("Select at least one file.");
                    if (unpack.Checked)
                    {
                        if (!combined) ArchivePart.Validate(files);
                        if (files[0].Format is not ("zip" or "rar" or "7z")) throw new InvalidDataException("Unpacking supports RAR, ZIP and 7Z.");
                    }
                    result = new(files, unpack.Checked, row);
                    sheet.DialogResult = DialogResult.OK;
                }
                catch (InvalidDataException ex) { hint.Text = ex.Message; }
            }), ("Cancel", false, () => sheet.DialogResult = DialogResult.Cancel));
            return sheet.ShowDialog(owner) == DialogResult.OK ? result : null;
        }

        static IEnumerable<DownloadChoice> ProviderChoices(DownloadChoice first, List<(CatalogReleaseRow Source, ArchivePart[] Files)> groups)
        {
            yield return first;
            var mirror = first.Files[0].BrowserMirror;
            if (mirror == null || first.Source == null) yield break;
            var used = new HashSet<string> { mirror };
            var original = groups.FirstOrDefault(g => ReferenceEquals(g.Source, first.Source) && g.Files.Contains(first.Files[0])).Files;
            if (original == null) yield break;
            foreach (var (source, files) in groups)
            {
                if (!ReferenceEquals(source, first.Source) || files[0].BrowserMirror is not string other || used.Contains(other) ||
                    !original.Select(p => p.Name).SequenceEqual(files.Select(p => p.Name), StringComparer.OrdinalIgnoreCase)) continue;
                var selected = first.Files.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                used.Add(other);
                yield return new(files.Where(p => selected.Contains(p.Name)).ToArray(), first.Unpack, source);
            }
        }

        async Task<List<ArchivePart[]>> ResolveProviders(CatalogReleaseRow row, int gen)
        {
            bool Current() => !_disposed && gen == _setupRomGen && _card == "setup:" + row.Id;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var groups = ArchivePart.Group(await FindSourceFiles(row, timeout.Token));
            if (groups.Count != 0 || !Current()) return groups;
            if (!Uri.TryCreate(row.SourceUrl, UriKind.Absolute, out var page) ||
                page.Host is not ("gamedrive.org" or "nswvault.com" or "fitgirl-repacks.site")) return groups;
            var listings = await DownloadConfirmation.DiscoverAsync(_h.Window, page, false, CancellationToken.None);
            if (!Current()) return new();
            groups = ArchivePart.Group(listings.Where(l => l.Label.Length == 0).Select(l => l.Link));
            if (groups.Count > 0) return groups;
            var items = listings.Where(l => l.Label.Length > 0)
                .Select(l => (Listing: l, Mirror: l.Label.ToUpperInvariant() switch
                {
                    var s when s.Contains("FUCKINGFAST") => "FuckingFast",
                    var s when s.Contains("FILEKEEPER") => "FileKeeper.net",
                    var s when s.Contains("DATANODES") => "DataNodes",
                    _ => null
                }))
                .OrderByDescending(x => DownloadConfirmation.Rate(x.Mirror))
                .ThenByDescending(x => DownloadConfirmation.DefaultTier(x.Mirror))
                .Select(x => x.Listing).ToList();
            while (items.Count > 0 && Current())
            {
                float scale = _h.Window.DeviceDpi / 96f;
                using var pick = new Sheet("Choose provider", 640, scale);
                pick.Title(row.DisplayTitle);
                var list = pick.Add(new ListBox { Width = (int)(620 * scale), Height = (int)(205 * scale),
                    Font = Theme.Body(16 * scale), BackColor = Modern.Field, ForeColor = Modern.Ink,
                    HorizontalScrollbar = true, AccessibleName = "Providers from " + row.SourceName });
                foreach (var l in items) list.Items.Add(l.Label);
                list.SelectedIndex = 0;
                pick.Words("Provider checks will open here if needed.", 15, Modern.MutedInk);
                list.DoubleClick += (_,_) => pick.DialogResult = DialogResult.OK;
                pick.Row(("Continue", true, () => pick.DialogResult = DialogResult.OK), ("Back", false, () => pick.DialogResult = DialogResult.Cancel));
                if (pick.ShowDialog(_h.Window) != DialogResult.OK || list.SelectedIndex < 0) throw new OperationCanceledException();
                try
                {
                    var links = await DownloadConfirmation.DiscoverAsync(_h.Window, items[list.SelectedIndex].Link, true, CancellationToken.None);
                    groups = ArchivePart.Group(links.Select(l => l.Link));
                    if (groups.Count > 0) return groups;
                }
                catch (OperationCanceledException) when (Current()) { }
            }
            return groups;
        }

        async void DownloadCatalogFile(CatalogReleaseRow rel)
        {
            int gen = _setupRomGen;
            _findingFiles = true;
            bool choosing = true;
            _h.Redraw();
            try
            {
                var sets = await ResolveProviders(rel, gen);
                if (_disposed || gen != _setupRomGen || _card != "setup:" + rel.Id) return;
                if (sets.Count == 0)
                {
                    var main = _catalogRows.FirstOrDefault(r => r.Id == rel.Id || r.OtherSources.Contains(rel));
                    if (main != null && main.OtherSources.Count > 0)
                    {
                        _fileStatus = "No files found for this release. Choose a different version.";
                        ChooseVersion(main);
                    }
                    else _fileStatus = "No supported file links found. Check the source or try again later.";
                    return;
                }
                var groups = sets.Select(files => (Source: rel, Files: files))
                    .OrderByDescending(g => DownloadConfirmation.Rate(g.Files[0].BrowserMirror))
                    .ThenByDescending(g => DownloadConfirmation.DefaultTier(g.Files[0].BrowserMirror)).ToList();
                DownloadChoice? previous = null;
                while (!_disposed)
                {
                    var choice = PickDownload(_h.Window, groups, previous);
                    try
                    {
                        if (choice == null) return;

                        _findingFiles = choosing = false;
                        _card = "";
                        _screen = "downloads";
                        _slide = 0;
                        _h.Redraw();
                        string cover = _setupGame?.Cover ?? "";
                        var ui = TaskScheduler.FromCurrentSynchronizationContext();
                        var attempts = ProviderChoices(choice, groups).ToArray();
                        string folder;
                        string? digest = choice.Files.Length == 1 && choice.Source?.DownloadUrl == choice.Files[0].Link.AbsoluteUri
                            ? choice.Source.Sha256 : null;
                        for (int attempt = 0; ; attempt++)
                        {
                            choice = attempts[attempt];
                            bool more = attempt + 1 < attempts.Length;
                            try
                            {
                                folder = await CatalogSync.DownloadPartsAsync(TryGetCatalogStore(), "file-" + rel.Id,
                                    rel.DisplayTitle, cover, choice.Files, choice.Unpack, DownloadFolder(), digest,
                                    confirm: (part, target, token, report) => Task.Factory.StartNew(async () =>
                                    {
                                        if (_disposed || _h.Window.IsDisposed) throw new OperationCanceledException();
                                        await DownloadConfirmation.ShowAsync(_h.Window, part, target, token, report, more);
                                    }, token, TaskCreationOptions.None, ui).Unwrap(), batchConfirmed: true);
                                break;
                            }
                            catch (DownloadConfirmation.ProviderUnavailable) when (more && !_disposed)
                            {
                                _note = "Trying " + attempts[attempt + 1].Files[0].BrowserMirror + "…";
                                _h.Redraw();
                            }
                        }
                        if (choice.Unpack || choice.Files.Length == 1 && choice.Files[0].Format is "xci" or "nsp")
                            await RegisterDownload(folder, rel.DisplayTitle, cover, "file-" + rel.Id);
                        else if (!_disposed) _note = "Downloaded to " + folder;
                        return;
                    }
                    catch (DownloadConfirmation.ChangeProvider)
                    {
                        // DownloadPartsAsync has disposed its pending request and removed the active job.
                        previous = choice!;
                        var current = previous.Files[0];
                        groups = groups.OrderBy(g => g.Files[0].Link.IdnHost == current.Link.IdnHost)
                            .ThenBy(g => !string.Equals(g.Files[0].Set, current.Set, StringComparison.OrdinalIgnoreCase)).ToList();
                    }
                }
            }
            catch (DownloadConfirmation.BlockedAdHostException blocked)
            {
                if (_disposed) return;
                _note = _fileStatus = blocked.Message;
            }
            catch (Exception ex)
            {
                if (_disposed || ex is OperationCanceledException && choosing) return;
                DownloadFailed(rel.DisplayTitle, ex);
                _note = _fileStatus = ex is OperationCanceledException ? "Download canceled." : "Download failed. " + ex.Message;
                if (gen == _setupRomGen && _screen == "downloads" && _card.Length == 0 && ex is not OperationCanceledException)
                { _screen = "catalog"; _card = "setup:" + rel.Id; }
            }
            finally { if (choosing) _findingFiles = false; if (!_disposed) _h.Redraw(); }
        }

        async void StartEasySetupDownload(CatalogReleaseRow rel)
        {
            string gameTitle = FeedFetcher.ResolveGameTitle(rel);
            string slug = FeedFetcher.SafeFolderSlug(string.IsNullOrEmpty(rel.TitleKey) ? gameTitle : rel.TitleKey, rel.Id);
            string romPath = _setupRomPath, romSha = _setupRomSha;
            bool ctrl = _setupController, hdPack = _setupHdPack;

            if (SetupZip(rel))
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
                    string cover = _setupGame?.Cover ?? "";
                    await CatalogSync.ApplyGameUpdateAsync(TryGetCatalogStore(), slug, gameTitle, cover, rel.DownloadUrl!, rel.Sha256, dest, setupConfigJson: cfgJson, requireOwnedSlug: slug);
                    await RegisterDownload(dest, gameTitle, cover, slug);
                }
                catch (Exception ex) { DownloadFailed(gameTitle, ex); _note = $"Setup failed: {ex.Message}"; }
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
