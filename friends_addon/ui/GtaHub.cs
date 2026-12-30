// SPDX-License-Identifier: GPL-3.0-or-later
// GTA VI Community Compatibility & Recompilation Hub (Projects, Official Releases, and Evidence-Based Leaderboard).
#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading.Tasks;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    sealed partial class FriendsPage
    {
        List<GtaProjectEntry>? _gtaProjects;
        List<GtaBenchmarkEntry>? _gtaBenchmarks;
        List<GtaRankedEmulator>? _gtaRanked;
        string _gtaSubTab = "ranked";   // "ranked" | "projects" | "leaderboard"
        bool _gtaRefreshing;
        string _gtaStatus = "";

        void EnsureGtaLoaded()
        {
            _gtaProjects ??= GtaCommunity.LoadProjectsWithCache(CatalogFolder);
            _gtaBenchmarks ??= GtaCommunity.DefaultBenchmarks();
            _gtaRanked ??= GtaCommunity.RankedEmulators(_gtaProjects);
        }

        async void RefreshGtaMetadata()
        {
            if (_gtaRefreshing || _disposed) return;
            EnsureGtaLoaded();
            _gtaRefreshing = true;
            _gtaStatus = "Checking official GitHub release metadata (read-only)...";
            _h.Redraw();
            try
            {
                var projects = _gtaProjects!;
                var res = await GtaCommunity.RefreshMetadataAsync(CatalogFolder, projects);
                if (_disposed) return;
                _gtaRanked = GtaCommunity.RankedEmulators(projects);
                _gtaStatus = res.Errors.Count > 0
                    ? $"Checked {res.Checked} GitHub repos ({res.Updated} updated, {res.Errors.Count} note(s): {res.Errors[0]})"
                    : $"Checked {res.Checked} official GitHub repos ({res.Updated} updated). Metadata only — nothing installed or executed.";
                _note = _gtaStatus;
            }
            catch (Exception ex)
            {
                if (!_disposed) _gtaStatus = "Metadata refresh failed: " + ex.Message;
            }
            finally
            {
                _gtaRefreshing = false;
                if (!_disposed) _h.Redraw();
            }
        }

        void GtaHub(Graphics g)
        {
            EnsureGtaLoaded();
            GamesTopBar(g, "gta");

            float tbY = Y(150);
            Words(g, "GTA VI Community Recomp & Compatibility Hub", 30, Look.Ink, X(82), tbY, 940 * _u, 40 * _u, 0);
            Words(g, _gtaStatus.Length > 0 ? _gtaStatus : "Official maintainer links & transparent evidence-only leaderboard. No game files included; nothing auto-executed.",
                17, Look.Soft, X(82), tbY + 40 * _u, 1180 * _u, 26 * _u, 0, false);

            // Sub-tab buttons + Refresh Metadata button
            float pillY = Y(218), pillH = 44 * _u;
            var subTabs = new[]
            {
                ("ranked", $"Ranked Best → Worst ({_gtaRanked!.Count})"),
                ("projects", $"Projects & Releases ({_gtaProjects!.Count})"),
                ("leaderboard", $"Evidence Leaderboard ({_gtaBenchmarks!.Count})")
            };
            float px = X(82);
            foreach (var (sid, label) in subTabs)
            {
                string hit = "fr:gtasub:" + sid;
                float pw = Math.Max(220 * _u, FriendWords.Width(g, label, F(19)) + 36 * _u);
                bool on = _gtaSubTab == sid;
                Fill(g, on ? Look.ChipActiveBg : Look.Glass, px, pillY, pw, pillH, pillH / 2);
                if (on)
                {
                    using var pen = new Pen(_h.A(Look.Mark), 2.2f * _u);
                    using var path = Pill(px, pillY, pw, pillH, pillH / 2);
                    g.DrawPath(pen, path);
                }
                Words(g, label, 19, on ? Look.Blue : Look.Ink, px, pillY, pw, pillH);
                _rounds[hit] = pillH / 2;
                Place(hit, px, pillY, pw, pillH);
                px += pw + 14 * _u;
            }

            float refW = 228 * _u, refX = X(1518) - refW;
            Fill(g, Look.GlassStrong, refX, pillY, refW, pillH, pillH / 2);
            Words(g, _gtaRefreshing ? "Refreshing..." : "Refresh Metadata", 19, Look.Blue, refX, pillY, refW, pillH);
            _rounds["fr:gtarefresh"] = pillH / 2;
            Place("fr:gtarefresh", refX, pillY, refW, pillH);

            var clipRect = new RectangleF(0, Y(274), _w, Y(826 + _extra) - Y(274));
            if (_card.Length == 0) _markerClip = clipRect;
            var keep = g.Save();
            g.SetClip(clipRect, CombineMode.Intersect);

            const float x0 = 82, w = 1436;
            float room = 544 + _extra;

            if (_gtaSubTab == "ranked")
            {
                const float bannerH = 50, cardH = 142, gap = 14;
                float whole = bannerH + 14 + _gtaRanked!.Count * (cardH + gap) + 24;
                float most = Math.Max(0, whole - room);
                _slide = Math.Clamp(_slide, 0, most);
                float slide = Sway("slide", _slide, _slide, 460, 42);
                float y = 282 - slide;

                if (Y(y + bannerH) > Y(268))
                {
                    Fill(g, Look.BadgeCyanBg, X(x0), Y(y), w * _u, bannerH * _u, 12 * _u);
                    Words(g, "Ranked Best → Worst from verified 1440p RTX frame-time captures, VICTORY_PIPELINE_BOOK support, SHA-256 verification, and active release cadence. Unmeasured forks are clearly tagged.",
                        15, Look.Blue, X(x0 + 18), Y(y), (w - 36) * _u, bannerH * _u, 0, true);
                }
                y += bannerH + 14;

                for (int i = 0; i < _gtaRanked.Count; i++)
                {
                    var rk = _gtaRanked[i];
                    float yy = Y(y);
                    float ch = cardH * _u;
                    bool visible = yy + ch > Y(268) && yy < Y(832 + _extra);
                    string openId = "fr:gtaopen:" + rk.ProjectId;

                    if (visible)
                    {
                        Lifted(g, X(x0), yy, w * _u, ch, 16 * _u, Marked(openId) ? .5f : 0);

                        Color tierColor = rk.Tier switch
                        {
                            "S" => Look.Green,
                            "A" => Look.Mark,
                            "B" => Look.Blue,
                            "C" => Look.Orange,
                            _ => Look.Soft
                        };
                        // Rank + Tier pill on left
                        float rkW = 72 * _u, rkH = 72 * _u;
                        Fill(g, Color.FromArgb(Look.Dark ? 54 : 36, tierColor), X(x0 + 20), yy + (ch - rkH) / 2, rkW, rkH, 16 * _u);
                        Words(g, $"#{rk.Rank}", 24, tierColor, X(x0 + 20), yy + (ch - rkH) / 2 + 6 * _u, rkW, 34 * _u, 1, true);
                        Words(g, $"TIER {rk.Tier}", 13, tierColor, X(x0 + 20), yy + (ch - rkH) / 2 + 42 * _u, rkW, 22 * _u, 1, true);

                        float tx = X(x0 + 110), tw = (w - 350) * _u;
                        Words(g, $"{rk.Name}   •   {rk.Version}", 22, Look.Ink, tx, yy + 14 * _u, tw, 30 * _u, 0, true);
                        Words(g, rk.BestFor, 17, tierColor, tx, yy + 45 * _u, tw, 24 * _u, 0, true);
                        Words(g, rk.MeasuredSummary, 16, rk.Measured ? Look.Ink : Look.Soft, tx, yy + 73 * _u, tw, 24 * _u, 0, false);
                        Words(g, "Source: " + rk.EvidenceBasis, 15, Look.Soft, tx, yy + 101 * _u, tw, 22 * _u, 0, false);

                        float btnW = 204 * _u, btnH = 44 * _u;
                        float btnX = X(x0 + w - 224), btnY = yy + (ch - btnH) / 2;
                        bool downloading = CatalogSync.ProgressOf("gta-" + rk.ProjectId) != null;
                        Fill(g, Marked(openId) ? Look.Green : Look.Mark, btnX, btnY, btnW, btnH, 12 * _u);
                        Words(g, downloading ? "Downloading..." : "Download", 18, Color.White, btnX, btnY, btnW, btnH);
                        _rounds[openId] = 12 * _u;
                        Place(openId, btnX, btnY, btnW, btnH);
                    }
                    else
                    {
                        _spots.Add(new(openId, new RectangleF(X(x0 + w - 224), yy + (ch - 44 * _u) / 2, 204 * _u, 44 * _u)));
                    }
                    y += cardH + gap;
                }
            }
            else if (_gtaSubTab == "projects")
            {
                const float cardH = 158, gap = 16;
                float whole = _gtaProjects!.Count * (cardH + gap) + 24;
                float most = Math.Max(0, whole - room);
                _slide = Math.Clamp(_slide, 0, most);
                float slide = Sway("slide", _slide, _slide, 460, 42);
                float y = 282 - slide;

                for (int i = 0; i < _gtaProjects.Count; i++)
                {
                    var p = _gtaProjects[i];
                    float yy = Y(y);
                    float ch = cardH * _u;
                    bool visible = yy + ch > Y(268) && yy < Y(832 + _extra);
                    string openId = "fr:gtaopen:" + p.Id;

                    if (visible)
                    {
                        Lifted(g, X(x0), yy, w * _u, ch, 16 * _u, Marked(openId) ? .5f : 0);

                        // Title + maintainer + version
                        Words(g, p.Name, 24, Look.Ink, X(x0 + 22), yy + 14 * _u, 360 * _u, 32 * _u, 0, true);
                        Words(g, $"by {p.Maintainer}  •  {p.LatestVersion}  •  Updated {p.UpdatedDate}",
                            17, Look.Blue, X(x0 + 22), yy + 46 * _u, 880 * _u, 24 * _u, 0, false);

                        // Badges: License + VICTORY_PIPELINE_BOOK
                        float bx = X(x0 + 390);
                        float licW = Math.Min(360 * _u, FriendWords.Width(g, p.License, F(15)) + 24 * _u);
                        Fill(g, Look.SurfaceAlt, bx, yy + 16 * _u, licW, 26 * _u, 10 * _u);
                        Words(g, p.License, 15, Look.Soft, bx, yy + 16 * _u, licW, 26 * _u);
                        bx += licW + 10 * _u;
                        if (p.PipelineBookSupport)
                        {
                            const string pbText = "VICTORY_PIPELINE_BOOK";
                            float pbW = FriendWords.Width(g, pbText, F(15)) + 24 * _u;
                            Fill(g, Look.BadgeCyanBg, bx, yy + 16 * _u, pbW, 26 * _u, 10 * _u);
                            Words(g, pbText, 15, Look.Blue, bx, yy + 16 * _u, pbW, 26 * _u);
                        }

                        // Architecture, summary & integrity line
                        Words(g, p.Architecture + "  —  " + p.Status, 17, Look.Ink, X(x0 + 22), yy + 74 * _u, (w - 260) * _u, 24 * _u, 0, false);
                        Words(g, p.Summary, 16, Look.Soft, X(x0 + 22), yy + 100 * _u, (w - 260) * _u, 24 * _u, 0, false);
                        Words(g, "Integrity: " + p.IntegrityNote + (p.MetadataCheckedAt.Length > 0 ? $"  (checked {p.MetadataCheckedAt})" : ""),
                            15, Look.Green, X(x0 + 22), yy + 126 * _u, (w - 260) * _u, 22 * _u, 0, false);

                        // Right-side in-app Download button
                        float btnW = 204 * _u, btnH = 44 * _u;
                        float btnX = X(x0 + w - 224), btnY = yy + (ch - btnH) / 2;
                        bool downloading = CatalogSync.ProgressOf("gta-" + p.Id) != null;
                        Fill(g, Look.Mark, btnX, btnY, btnW, btnH, 12 * _u);
                        Words(g, downloading ? "Downloading..." : "Download", 18, Color.White, btnX, btnY, btnW, btnH);
                        _rounds[openId] = 12 * _u;
                        Place(openId, btnX, btnY, btnW, btnH);
                    }
                    else
                    {
                        _spots.Add(new(openId, new RectangleF(X(x0 + w - 224), yy + (ch - 44 * _u) / 2, 204 * _u, 44 * _u)));
                    }

                    y += cardH + gap;
                }
            }
            else
            {
                const float bannerH = 54, cardH = 190, gap = 16;
                float whole = bannerH + 14 + _gtaBenchmarks!.Count * (cardH + gap) + 24;
                float most = Math.Max(0, whole - room);
                _slide = Math.Clamp(_slide, 0, most);
                float slide = Sway("slide", _slide, _slide, 460, 42);
                float y = 282 - slide;

                // Transparency policy banner
                if (Y(y + bannerH) > Y(268))
                {
                    Fill(g, Look.BadgeCyanBg, X(x0), Y(y), w * _u, bannerH * _u, 12 * _u);
                    Words(g, "Comparability Rule: Only runs with matching Game Build, GPU class, Resolution, Settings, and measured Capture Method are marked Comparable. Missing or mismatched runs stay Unranked / Incomparable.",
                        16, Look.Blue, X(x0 + 18), Y(y), (w - 36) * _u, bannerH * _u, 0, true);
                }
                y += bannerH + 14;

                for (int i = 0; i < _gtaBenchmarks.Count; i++)
                {
                    var b = _gtaBenchmarks[i];
                    float yy = Y(y);
                    float ch = cardH * _u;
                    bool visible = yy + ch > Y(268) && yy < Y(832 + _extra);
                    string rowId = "fr:gtabench:" + b.Id;

                    if (visible)
                    {
                        Lifted(g, X(x0), yy, w * _u, ch, 16 * _u, Marked(rowId) ? .4f : 0);

                        string badge = b.Comparable ? "Comparable (12 GB RTX · 1440p · DLSS Q)" :
                            b.MedianFps.HasValue ? "Incomparable (Different Conditions)" : "Unmeasured / Unranked";
                        Color bBg = b.Comparable ? Look.BadgeGreenBg : Look.SurfaceAlt;
                        Color bInk = b.Comparable ? Look.Green : b.MedianFps.HasValue ? Look.Orange : Look.Soft;

                        Words(g, $"{b.ProjectName}  •  {b.ProjectVersion}", 22, Look.Ink, X(x0 + 22), yy + 14 * _u, 820 * _u, 30 * _u, 0, true);
                        float bw = Math.Min(420 * _u, FriendWords.Width(g, badge, F(15)) + 26 * _u);
                        Fill(g, bBg, X(x0 + w - 22) - bw, yy + 14 * _u, bw, 28 * _u, 11 * _u);
                        Words(g, badge, 15, bInk, X(x0 + w - 22) - bw, yy + 14 * _u, bw, 28 * _u);

                        Words(g, "Result: " + b.MeasuredResult, 18, b.Comparable ? Look.Blue : Look.Ink, X(x0 + 22), yy + 48 * _u, (w - 44) * _u, 26 * _u, 0, true);

                        // Structured metadata columns (all 9 required comparability fields visible!)
                        float col1 = X(x0 + 22), col2 = X(x0 + 730), colW = 685 * _u;
                        Words(g, $"Build: {b.GameBuild}   |   Date: {b.Date}", 16, Look.Soft, col1, yy + 80 * _u, colW, 22 * _u, 0, false);
                        Words(g, $"Hardware: {b.Hardware}", 16, Look.Soft, col2, yy + 80 * _u, colW, 22 * _u, 0, false);
                        Words(g, $"Resolution & Settings: {b.Resolution}  •  {b.Settings}", 16, Look.Soft, col1, yy + 105 * _u, colW, 22 * _u, 0, false);
                        Words(g, $"Driver: {b.Driver}", 16, Look.Soft, col2, yy + 105 * _u, colW, 22 * _u, 0, false);
                        Words(g, $"Scene: {b.Scene}", 16, Look.Soft, col1, yy + 130 * _u, colW, 22 * _u, 0, false);
                        Words(g, $"Capture: {b.CaptureMethod}", 16, Look.Soft, col2, yy + 130 * _u, colW, 22 * _u, 0, false);
                        Words(g, "Note: " + b.ComparabilityNote, 15, bInk, col1, yy + 157 * _u, (w - 44) * _u, 22 * _u, 0, false);

                        _rounds[rowId] = 16 * _u;
                        Place(rowId, X(x0), yy, w * _u, ch);
                    }
                    else
                    {
                        _spots.Add(new(rowId, new RectangleF(X(x0), yy, w * _u, ch)));
                    }
                    y += cardH + gap;
                }
            }

            g.Restore(keep);
        }

        bool GtaClick(string id)
        {
            if (id.StartsWith("fr:gtasub:"))
            {
                _gtaSubTab = id[10..];
                _slide = 0;
                _springs.Remove("slide");
                return true;
            }
            if (id == "fr:gtarefresh")
            {
                RefreshGtaMetadata();
                return true;
            }
            if (id.StartsWith("fr:gtaopen:"))
            {
                EnsureGtaLoaded();
                string pid = id[11..];
                if (_gtaProjects!.FirstOrDefault(p => p.Id == pid) is { } proj)
                {
                    _ = DownloadGtaProjectInAppAsync(proj);
                }
                return true;
            }
            if (id.StartsWith("fr:gtabench:"))
            {
                EnsureGtaLoaded();
                string bid = id[12..];
                if (_gtaBenchmarks!.FirstOrDefault(b => b.Id == bid) is { } bench &&
                    _gtaProjects!.FirstOrDefault(p => p.Id == bench.ProjectId) is { } proj)
                {
                    _note = $"{proj.Name}: {bench.ComparabilityNote}";
                }
                return true;
            }
            return false;
        }

        async Task DownloadGtaProjectInAppAsync(GtaProjectEntry proj)
        {
            string gameId = "gta-" + proj.Id;
            if (CatalogSync.ProgressOf(gameId) != null)
            {
                SwitchTab("downloads");
                _h.Redraw();
                return;
            }
            _note = $"Fetching latest release for {proj.Name} in-app...";
            _h.Redraw();
            try
            {
                var asset = await GtaCommunity.ResolveLatestAssetAsync(proj);
                if (_disposed) return;
                if (asset == null)
                {
                    // Check if already present locally in D:\Games\Emulators\Xbox Series
                    string localHint = proj.IntegrityNote.Contains("Xbox Series\\", StringComparison.OrdinalIgnoreCase)
                        ? " (already staged in your Xbox Series folder)" : "";
                    _note = string.IsNullOrEmpty(proj.GitHubRepoSlug)
                        ? $"{proj.Name} is hosted on git.gtahub.st without a direct GitHub API archive{localHint}."
                        : $"{proj.Name} has no prebuilt Windows archive on GitHub Releases (source-only repo).";
                    _h.Redraw();
                    return;
                }
                var groups = ArchivePart.Group(new[] { new Uri(asset.DownloadUrl) });
                if (groups.Count == 0)
                {
                    _note = $"Could not queue {asset.FileName} for {proj.Name}.";
                    _h.Redraw();
                    return;
                }
                _note = $"Downloading {proj.Name} ({asset.Version}) in Downloads...";
                SwitchTab("downloads");
                _h.Redraw();
                string dest = await CatalogSync.DownloadPartsAsync(
                    TryGetCatalogStore(), gameId, $"{proj.Name} {asset.Version}", "", groups[0],
                    unpack: false, DownloadFolder(), asset.Sha256, default, batchConfirmed: true);
                if (!_disposed)
                {
                    _note = $"Downloaded {proj.Name} ({asset.Version}) to {Path.GetFileName(dest)}";
                    _h.Redraw();
                }
            }
            catch (OperationCanceledException) { if (!_disposed) { _note = $"{proj.Name} download canceled."; _h.Redraw(); } }
            catch (Exception ex) { if (!_disposed) { DownloadFailed(proj.Name, ex); _note = $"{proj.Name} download failed: {ex.Message}"; _h.Redraw(); } }
        }
    }
}
