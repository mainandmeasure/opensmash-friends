// SPDX-License-Identifier: GPL-3.0-or-later
// GAMES: what was played last first, then all of them, each with its cover. One press plays. A long look (the card) changes the
// cover, adds a game by hand or takes one off the list. The list itself is core\Library.cs; nothing of a game is changed.
#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    sealed partial class FriendsPage
    {
        List<GameEntry> _games = new();
        GameLibrary? _library;
        bool _looking;
        readonly List<GameEntry> _addedDuringScan = new();
        DateTime _looked;
        string _starting = "";
        double _startedAt = -100;
        GameLibrary Library => _library ??= new GameLibrary(FriendsPlace.Folder);

        /// <summary>looks again when the last look is a while ago; the games that are known stay on the screen meanwhile</summary>
        void LookForGames(bool now = false)
        {
            if (_looking || !now && DateTime.UtcNow - _looked < TimeSpan.FromMinutes(2)) return;
            _looking = true;
            string root = _h.Root;
            var library = Library;
            string kart = _link.View.KartExe, tennis = _link.View.TennisExe;
            Task.Run(() => library.Look(root, kart, tennis)).ContinueWith(t =>
            {
                void Take()
                {
                    _looking = false;
                    _looked = DateTime.UtcNow;
                    if (t.IsCompletedSuccessfully)
                    {
                        _games = t.Result;
                        _genres.Clear(); _libraryAt=0; _nextSteam=default;
                        foreach (var entry in _addedDuringScan)
                            MergeDownload(entry);
                        Newer(_games);
                    }
                    else _note = "Your games could not be read";
                    _addedDuringScan.Clear();
                    _h.Redraw();
                }
                try { if (_h.Window.IsHandleCreated && !_h.Window.IsDisposed) _h.Window.BeginInvoke(new Action(Take)); else _looking = false; } catch (InvalidOperationException) { _looking = false; }
            }, TaskScheduler.Default);
        }

        readonly Dictionary<string, string> _downloadGames = new();
        GameEntry MergeDownload(GameEntry game)
        {
            var existing = _games.FirstOrDefault(g => g.Id == game.Id || g.File.Equals(game.File, StringComparison.OrdinalIgnoreCase));
            if (existing == null) { _games.Insert(0, game); return game; }
            if ((existing.NeedsCover || !File.Exists(existing.Cover)) && !game.NeedsCover && File.Exists(game.Cover))
            {
                existing.CatalogCover = game.CatalogCover;
                existing.Cover = game.Cover;
                existing.NeedsCover = false;
            }
            return existing;
        }

        async Task RegisterDownload(string folder, string title, string cover, string downloadId)
        {
            var library = Library;
            try
            {
                var game = await Task.Run(() => library.ImportDownload(folder, title, cover));
                if (_disposed) return;
                if (game == null)
                {
                    _note = "Unpacked. No single playable game found. Open the folder or use Add Game.";
                    return;
                }
                var targetGame = MergeDownload(game);
                if (_looking) _addedDuringScan.Add(game);
                _downloadGames[downloadId] = targetGame.Id;
                QueueAutoCover(targetGame);
                _nextSteam = DateTime.MinValue;
                if (GameIndex.Live && SteamLibrary.IsAutoSyncEnabled())
                {
                    var snap = _games.ToArray();
                    string steamRes;
                    try { steamRes = await Task.Run(() => SteamLibrary.Sync(snap)); }
                    catch (Exception) { steamRes = "Steam sync unavailable"; }
                    _steamStatus = steamRes;
                    _note = $"{targetGame.Name} is ready in Library · {steamRes}.";
                }
                else
                {
                    _note = targetGame.Name + " is ready in Library.";
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            { _note = "Unpacked. Could not add to Library. " + e.Message; }
            finally { if (!_disposed) _h.Redraw(); }
        }

        KartMod? _kartMod;
        async void KartBack()
        {
            if (_kartMod is not { } kart || !Sure("Go back to version " + kart.Back + " of Friends in Mario Kart?")) return;
            _note = "Going back...";
            _kartMod = kart with { Back = "" };   // (one press)
            string said = await Task.Run(kart.GoBack);
            _kartMod = await Task.Run(() => KartMod.Look(_games));
            _note = said.Length > 0 ? said : "Version " + kart.Back + " is back. The next new one goes in by itself";
            if (!_h.Window.IsDisposed) _h.Redraw();
        }

        async void Newer(List<GameEntry> games)
        {
            await Task.Run(() => Updates.Look(games));
            _kartMod = await Task.Run(() => KartMod.Look(games));
            if (!_h.Window.IsDisposed) _h.Redraw();
        }

        // ---- covers, kept in bucketed sizes with bounded decode concurrency, explicit lifetime disposal, and LRU eviction

        sealed class CoverSlot
        {
            public Bitmap? Image;
            public bool Icon;
            public bool Opaque;
            public Color Accent;
            public long Used;
        }
        const int MaxCovers = 144;
        const int MaxAccents = 256;
        readonly Dictionary<(string File, int Px), CoverSlot> _covers = new();
        readonly Dictionary<string, Color> _coverAccents = new(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<(string File, int Px)> _loading = new();
        readonly HashSet<string> _coverFetching = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, DateTime> _coverRetryAfter = new(StringComparer.OrdinalIgnoreCase);
        static readonly SemaphoreSlim CoverGate = new(2, 2);
        CancellationTokenSource? _coverCts;
        int _coverGen;
        bool _coverOptOutPending;
        bool _lastAutoCovers;
        bool _disposed;
        long _coverTick;
        static readonly (Color Top, Color Bottom)[] FallbackTints =
        {
            (Color.FromArgb(0, 150, 220), Color.FromArgb(0, 92, 180)),
            (Color.FromArgb(0, 176, 110), Color.FromArgb(0, 116, 90)),
            (Color.FromArgb(248, 128, 30), Color.FromArgb(214, 72, 20)),
            (Color.FromArgb(232, 40, 60), Color.FromArgb(170, 10, 40)),
            (Color.FromArgb(142, 98, 220), Color.FromArgb(88, 52, 170)),
        };

        void CancelAutoCovers()
        {
            Interlocked.Increment(ref _coverGen);
            var cts = Interlocked.Exchange(ref _coverCts, null);
            if (cts != null) { try { cts.Cancel(); } catch (ObjectDisposedException) { } cts.Dispose(); }
        }

        void SyncAutoCoversPreference()
        {
            if (!_link.Connected)
            {
                CancelAutoCovers();
                _lastAutoCovers = false;
                return;
            }
            if (_link.View.State.Length > 0 && !_link.View.AutoCovers) _coverOptOutPending = false;
            bool enabled = !_coverOptOutPending && _link.View.State.Length > 0 && _link.View.AutoCovers && !CoverArt.Disabled;
            if (!enabled) CancelAutoCovers();
            else if (!_lastAutoCovers) _coverRetryAfter.Clear();
            _lastAutoCovers = enabled;
        }

        void DisposeGamesResources()
        {
            _disposed = true;
            CancelAutoCovers();
            foreach (var slot in _covers.Values) slot.Image?.Dispose();
            _covers.Clear();
            _coverAccents.Clear();
            lock (_loading) _loading.Clear();
            lock (_coverFetching) _coverFetching.Clear();
            _coverRetryAfter.Clear();
        }

        internal static int CoverBucket(float size) => size <= 192 ? 192 : size <= 320 ? 320 : size <= 480 ? 480 : size <= 640 ? 640 : 896;

        static (Color Top, Color Bottom) FallbackTint(string name)
        {
            int sum = 0; foreach (char c in name) sum = sum * 31 + c;
            return FallbackTints[(sum & 0x7fffffff) % FallbackTints.Length];
        }

        static bool HasTransparentInterior(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            if (w <= 4 || h <= 4) return false;
            if ((bmp.PixelFormat & PixelFormat.Alpha) == 0 && (bmp.PixelFormat & PixelFormat.PAlpha) == 0) return false;
            int corner = Math.Max(4, (int)MathF.Ceiling(Math.Min(w, h) * .05f));
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = Math.Abs(data.Stride);
                var bytes = new byte[stride * h];
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
                for (int y = 0; y < h; y++)
                {
                    bool inCornerRow = y < corner || y >= h - corner;
                    int xStart = inCornerRow ? corner : 0;
                    int xEnd = inCornerRow ? w - corner : w;
                    int row = y * stride;
                    for (int x = xStart; x < xEnd; x++)
                    {
                        if (bytes[row + x * 4 + 3] < 245) return true;
                    }
                }
            }
            finally { bmp.UnlockBits(data); }
            return false;
        }

        internal static Color ExtractCoverAccent(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            if (w <= 0 || h <= 0) return Look.Back;
            const int grid = 16;
            double wr = 0, wg = 0, wb = 0, ws = 0;
            double ar = 0, ag = 0, ab = 0, ac = 0;
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = data.Stride;
                var bytes = new byte[Math.Abs(stride) * h];
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
                for (int gy = 0; gy < grid; gy++)
                {
                    int py = Math.Clamp((gy * 2 + 1) * h / (grid * 2), 0, h - 1);
                    int row = py * Math.Abs(stride);
                    for (int gx = 0; gx < grid; gx++)
                    {
                        int px = Math.Clamp((gx * 2 + 1) * w / (grid * 2), 0, w - 1);
                        int off = row + px * 4;
                        byte b = bytes[off], g = bytes[off + 1], r = bytes[off + 2], a = bytes[off + 3];
                        if (a < 160) continue;
                        int hi = Math.Max(r, Math.Max(g, b)), lo = Math.Min(r, Math.Min(g, b));
                        float sat = hi > 0 ? (hi - lo) / (float)hi : 0;
                        float lum = (r * .299f + g * .587f + b * .114f) / 255f;
                        ar += r; ag += g; ab += b; ac++;
                        if (lum is < .10f or > .94f) continue;
                        double weight = .20 + sat * sat * 3.0;
                        wr += r * weight; wg += g * weight; wb += b * weight; ws += weight;
                    }
                }
            }
            finally { bmp.UnlockBits(data); }
            if (ac == 0) return Look.Back;
            float cr = (float)(ws > 0 ? wr / ws : ar / ac), cg = (float)(ws > 0 ? wg / ws : ag / ac), cb = (float)(ws > 0 ? wb / ws : ab / ac);
            // Preserve richer saturation so the ambient frosted backdrop noticeably echoes the selected game's artwork
            return Color.FromArgb(
                Math.Clamp((int)MathF.Round(cr + (246f - cr) * .22f), 110, 250),
                Math.Clamp((int)MathF.Round(cg + (246f - cg) * .22f), 110, 250),
                Math.Clamp((int)MathF.Round(cb + (246f - cb) * .22f), 110, 250));
        }

        static Color SoftenAccent(Color c) => Color.FromArgb(
            Math.Clamp((int)MathF.Round(c.R + (246f - c.R) * .28f), 120, 250),
            Math.Clamp((int)MathF.Round(c.G + (246f - c.G) * .28f), 120, 250),
            Math.Clamp((int)MathF.Round(c.B + (246f - c.B) * .28f), 120, 250));

        (Color Accent, float Strength) SelectedGameAccent()
        {
            if (_screen == "catalog" && _catalogRows.Count > 0)
            {
                CatalogReleaseRow? rel = _card.StartsWith("setup:") ? _setupRelease : null;
                if (rel == null && _focus.StartsWith("fr:catopen:") && long.TryParse(_focus.AsSpan(11), out long cid))
                    rel = _catalogRows.FirstOrDefault(r => r.Id == cid);
                if (rel != null)
                {
                    var cov = CatalogCoverEntry(rel);
                    if (cov.Cover.Length > 0 && _coverAccents.TryGetValue(cov.Cover, out var cc)) return (cc, 1f);
                    return (SoftenAccent(FallbackTint(rel.Title).Top), .85f);
                }
            }
            if (_screen != "games" || _games.Count == 0) return (Look.Back, 0f);
            GameEntry? g = null;
            if (_card.StartsWith("game:")) g = _games.FirstOrDefault(o => "game:" + o.Id == _card);
            if (g == null)
            {
                string pick = _focus.StartsWith("fr:game:") ? _focus : _last.TryGetValue("games0/0", out var was) && was.StartsWith("fr:game:") ? was : "";
                if (pick.Length > 8)
                {
                    int sep = pick.IndexOf(':', 8);
                    if (sep > 0) g = _games.FirstOrDefault(o => o.Id == pick[(sep + 1)..]);
                }
            }
            g ??= _games[0];
            if (g.Cover.Length > 0 && _coverAccents.TryGetValue(g.Cover, out var cached)) return (cached, 1f);
            return (SoftenAccent(FallbackTint(g.Name).Top), .85f);
        }

        static (Bitmap? Image, bool Icon) Load(string file, int px) => LoadCore(file, px, rounded: false, computeAccent: false).Result;

        static ((Bitmap? Image, bool Icon) Result, Color Accent, bool Opaque, bool Missing) LoadCore(string file, int px, bool rounded = true, bool computeAccent = true)
        {
            // Negative cache buckets are catalog posters, kept separate from square library tiles.
            bool poster = px < 0;
            px = Math.Abs(px);
            int height = poster ? (int)Math.Round(px * 1.5) : px;
            try
            {
                if (!File.Exists(file)) return ((null, false), default, false, true);
                string end = Path.GetExtension(file).ToLowerInvariant();
                Bitmap? whole = null;
                bool icon = end is ".exe" or ".lnk" or ".ico";
                if (end == ".ico") { whole = Biggest(file); icon = !Filled(whole); if (!icon) using (var all = whole) whole = all.Clone(new Rectangle(2, 2, all.Width - 4, all.Height - 4), PixelFormat.Format32bppArgb); }   // (full to its corners: the game's cover. Its outermost line is often half see-through)
                else if (icon) whole = BigIcon(end == ".lnk" && Shortcuts.Target(file) is { Length: > 0 } t ? t : file);
                else if (new FileInfo(file).Length < 40 << 20) { using var stream = new MemoryStream(File.ReadAllBytes(file)); using var i = Image.FromStream(stream); if (i.Width <= 8192 && i.Height <= 8192) whole = new Bitmap(i); }
                if (whole == null) return ((null, false), default, false, false);
                using (whole)
                {
                    bool opaque = !icon && !HasTransparentInterior(whole);
                    // (the middle of it, in the tile's square; a small icon stays as it is)
                    var made = new Bitmap(px, height, PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(made))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        if (rounded && !icon)
                        {
                            using var clip = Pill(0, 0, px, height, Math.Max(4f, px * .045f));
                            g.SetClip(clip);
                        }
                        float by = icon ? Math.Min((float)px / whole.Width, (float)height / whole.Height) : Math.Max((float)px / whole.Width, (float)height / whole.Height), w = whole.Width * by, h = whole.Height * by;
                        using var how = new ImageAttributes(); how.SetWrapMode(WrapMode.TileFlipXY);
                        g.DrawImage(whole, Rectangle.Round(new RectangleF((px - w) / 2, icon ? (height - h) / 2 : Math.Min(0, (height - h) * .35f), w, h)), 0, 0, whole.Width, whole.Height, GraphicsUnit.Pixel, how);
                    }
                    Color accent = computeAccent ? ExtractCoverAccent(made) : default;
                    return ((made, icon), accent, opaque, false);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException or System.ComponentModel.Win32Exception) { return ((null, false), default, false, false); }
        }

        void EvictOldCovers()
        {
            int limit = Math.Max(48, _pcProfile.MaxCoverCache);
            if (_covers.Count >= limit)
            {
                int drop = Math.Max(16, _covers.Count - limit + 16);
                foreach (var old in _covers.OrderBy(kv => kv.Value.Used).Take(drop).ToList())
                {
                    old.Value.Image?.Dispose();
                    _covers.Remove(old.Key);
                }
            }
            if (_coverAccents.Count > MaxAccents)
            {
                var active = new HashSet<string>(_covers.Keys.Select(k => k.File), StringComparer.OrdinalIgnoreCase);
                foreach (var k in _coverAccents.Keys.Where(k => !active.Contains(k)).ToList()) _coverAccents.Remove(k);
                if (_coverAccents.Count > MaxAccents) _coverAccents.Clear();
            }
        }

        CoverSlot? FindAnyCover(string file)
        {
            CoverSlot? best = null;
            int bestPx = 0;
            foreach (var kv in _covers)
                if (kv.Key.File == file && kv.Value.Image != null && kv.Key.Px > bestPx) { best = kv.Value; bestPx = kv.Key.Px; }
            return best;
        }

        void DropCoverEntries(string file)
        {
            foreach (var key in _covers.Keys.Where(k => string.Equals(k.File, file, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                _covers[key].Image?.Dispose();
                _covers.Remove(key);
            }
            _coverAccents.Remove(file);
        }

        // (.NET takes the 128 one where the 256 one is a PNG)
        internal static Bitmap Biggest(string file)
        {
            if (new FileInfo(file).Length < 4 << 20)
            {
                var all = File.ReadAllBytes(file);
                int n = all.Length > 6 ? BitConverter.ToUInt16(all, 4) : 0;
                for (int i = 0; i < n && 22 + 16 * i <= all.Length; i++)
                {
                    long size = BitConverter.ToUInt32(all, 14 + 16 * i), at = BitConverter.ToUInt32(all, 18 + 16 * i);
                    if (all[6 + 16 * i] != 0 || size < 8 || at + size > all.Length || BitConverter.ToUInt32(all, (int)at) != 0x474E5089) continue;
                    using var stream = new MemoryStream(all, (int)at, (int)size);
                    using var png = Image.FromStream(stream);
                    if (png.Width == 256 && png.Height == 256) return new Bitmap(png);
                }
            }
            using var other = new Icon(file, 256, 256);
            return other.ToBitmap();
        }
        internal static bool Filled(Bitmap b)
        {
            int w = b.Width - 5, h = b.Height - 5;
            if (w < 90 || w != h) return false;
            for (int i = 0; i <= 8; i++)
                foreach (var (x, y) in new[] { (2 + w * i / 8, 2), (2 + w * i / 8, 2 + h), (2, 2 + h * i / 8), (2 + w, 2 + h * i / 8) })
                    if (b.GetPixel(x, y).A < 250) return false;
            return true;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern uint PrivateExtractIcons(string file, int index, int w, int h, IntPtr[] icons, uint[]? ids, uint count, uint flags);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
        static Bitmap? BigIcon(string program)
        {
            var found = new IntPtr[1];
            if (PrivateExtractIcons(program, 0, 256, 256, found, null, 1, 0) is 0 or uint.MaxValue || found[0] == IntPtr.Zero) return null;
            try { using var i = Icon.FromHandle(found[0]); return i.ToBitmap(); } finally { DestroyIcon(found[0]); }
        }

        bool HasOpaqueCover(GameEntry game, float size)
        {
            if (game.Cover.Length == 0) return false;
            int px = CoverBucket(size);
            var slot = _covers.TryGetValue((game.Cover, px), out var exact) ? exact : FindAnyCover(game.Cover);
            return slot is { Image: not null, Opaque: true } && _h.Alpha >= .995f;
        }

        // Windows Imaging Component handles WebP on systems with its codec installed.
        internal static byte[]? DecodeWebP(byte[] data)
        {
            try {
                using var input = new MemoryStream(data);
                var frameType=Type.GetType("System.Windows.Media.Imaging.BitmapFrame, PresentationCore");
                var encoderType=Type.GetType("System.Windows.Media.Imaging.PngBitmapEncoder, PresentationCore");
                if(frameType==null||encoderType==null)return null;
                object? frame=frameType.GetMethod("Create",new[]{typeof(Stream)})?.Invoke(null,new object[]{input});
                if(frame==null)return null;
                foreach(var dim in new[]{"PixelWidth","PixelHeight"})
                    if((int)frameType.GetProperty(dim)!.GetValue(frame)! is <32 or >4096)return null;
                var encoder=Activator.CreateInstance(encoderType);
                var frames=(System.Collections.IList)encoderType.GetProperty("Frames")!.GetValue(encoder)!;
                frames.Add(frame);
                using var output=new MemoryStream();
                encoderType.GetMethod("Save",new[]{typeof(Stream)})!.Invoke(encoder,new object[]{output});
                return output.ToArray();
            } catch(Exception) { return null; }
        }

        void QueueAutoCover(GameEntry game)
        {
            SyncAutoCoversPreference();
            if (_disposed || !game.NeedsCover || !_lastAutoCovers) return;
            string canonical = CoverArt.SanitizeTitle(game.Name);
            if (canonical.Length == 0) { game.NeedsCover = false; return; }
            bool poster=game.Id.StartsWith("cat|",StringComparison.Ordinal);
            string cacheName=CoverArt.PosterKey(canonical);
            string key = game.Id + "|" + canonical;
            DateTime now = DateTime.UtcNow;
            if (_coverRetryAfter.TryGetValue(key, out var waitUntil) && now < waitUntil) return;
            string folder = FriendsPlace.Folder;
            DateTime coreUntil = CoverArt.RetryAfterUtc(folder, cacheName);
            if (coreUntil > now) { _coverRetryAfter[key] = coreUntil; return; }
            lock (_coverFetching) { if ((poster && _coverFetching.Count >= 10 && _setupGame != game) || !_coverFetching.Add(key)) return; }
            string? feed=poster ? _posterUrls.GetValueOrDefault(game.Id) : null;
            _coverCts ??= new CancellationTokenSource();
            var token = _coverCts.Token;
            int gen = Volatile.Read(ref _coverGen);
            string title = canonical, gameId = game.Id;
            _ = Task.Run(async () =>
            {
                string found = "";
                try { found = await CoverArt.EnsurePosterAsync(folder,title,feed,token,DecodeWebP).ConfigureAwait(false); }
                finally { lock (_coverFetching) _coverFetching.Remove(key); }
                void Apply()
                {
                    if (_disposed || gen != Volatile.Read(ref _coverGen) || _coverOptOutPending || !_lastAutoCovers) return;
                    if (poster && _setupGame==game) { _setupInfo=CoverArt.ReadInfo(folder,title); _h.Redraw(); }
                    if (found.Length == 0)
                    {
                        DateTime next = CoverArt.RetryAfterUtc(folder, cacheName);
                        _coverRetryAfter[key] = next > DateTime.UtcNow ? next : DateTime.UtcNow.AddMinutes(5);
                        return;
                    }
                    _coverRetryAfter.Remove(key);
                    if(CoverArt.ReadInfo(folder,title) is {Title.Length:>0} meta && CoverArt.TitleKey(meta.Title)==CoverArt.TitleKey(game.Name)) game.Name=meta.Title;
                    _genres.Remove(game.Id);
                    if (poster)
                    {
                        if(game.NeedsCover){game.Cover=found;game.NeedsCover=false;}
                        _h.Redraw();
                        return;
                    }
                    if (Library.OwnCover(gameId)) { foreach (var o in _games) if (o.Id == gameId) o.NeedsCover = false; return; }
                    string normTitle = FeedFetcher.NormalizeTitleKey(title);
                    foreach (var o in _games)
                        if ((o.Id == gameId || FeedFetcher.NormalizeTitleKey(o.Name) == normTitle) && o.NeedsCover) { o.Cover = found; o.NeedsCover = false; }
                    if (normTitle.Length > 0)
                    {
                        _ = Task.Run(() => { try { TryGetCatalogStore()?.UpdateCoverPathByTitleKey(normTitle, found); } catch { } });
                    }
                    _h.Redraw();
                }
                try { if (!_disposed && _h.Window.IsHandleCreated && !_h.Window.IsDisposed) _h.Window.BeginInvoke(new Action(Apply)); }
                catch (InvalidOperationException) { }
            });
        }

        CoverSlot? PrepareCover(GameEntry game, float size, bool poster = false)
        {
            if (game.NeedsCover) QueueAutoCover(game);
            // For posters on a steady window, quantize to exact rendered pixel width (multiple of 2) so DrawImageUnscaled hits 100% in 4K!
            int targetPx = poster && !_windowMoving && !_shrinkingIntro
                ? Math.Clamp(((int)MathF.Round(size) + 1) & ~1, 64, 896)
                : CoverBucket(size);
            int px = poster ? -targetPx : targetPx;
            CoverSlot? slot = null;
            if (game.Cover.Length > 0)
            {
                if (_covers.TryGetValue((game.Cover, px), out slot))
                {
                    slot.Used = ++_coverTick;
                }
                else
                {
                    // Reuse another cached bucket immediately while the target bucket decodes (no blank flash on resize/GameCard).
                    slot = poster ? _covers.FirstOrDefault(kv=>kv.Key.Px<0 && kv.Key.File==game.Cover && kv.Value.Image!=null).Value : FindAnyCover(game.Cover);
                    if (slot != null) slot.Used = ++_coverTick;
                    bool start;
                    lock (_loading) start = !_disposed && _loading.Add((game.Cover, px));
                    if (start)
                    {
                        string file = game.Cover, gameId = game.Id, gameName = game.Name;
                        bool needAccent = !_coverAccents.ContainsKey(file);
                        _ = Task.Run(async () =>
                        {
                            await CoverGate.WaitAsync().ConfigureAwait(false);
                            ((Bitmap? Image, bool Icon) Result, Color Accent, bool Opaque, bool Missing) loaded;
                            try { loaded = _disposed ? ((null, false), default, false, false) : LoadCore(file, px, rounded: true, computeAccent: needAccent); }
                            finally { CoverGate.Release(); }
                            void Take()
                            {
                                lock (_loading) _loading.Remove((file, px));
                                if (_disposed) { loaded.Result.Image?.Dispose(); return; }
                                // If an auto-cached cover was pruned or failed to decode, invalidate it and restore fetch eligibility
                                if (loaded.Result.Image == null && CoverArt.IsAutoCoverPath(FriendsPlace.Folder, file))
                                {
                                    DropCoverEntries(file);
                                    CoverArt.InvalidateCached(FriendsPlace.Folder, gameName, file, backoff: !loaded.Missing);
                                    foreach (var cached in _catalogCovers.Values)
                                        if (string.Equals(cached.Cover, file, StringComparison.OrdinalIgnoreCase))
                                        {
                                            cached.Cover = "";
                                            cached.NeedsCover = CoverArt.SanitizeTitle(cached.Name).Length > 0;
                                        }
                                    if (!Library.OwnCover(gameId))
                                    {
                                        foreach (var o in _games)
                                            if (o.Id == gameId && string.Equals(o.Cover, file, StringComparison.OrdinalIgnoreCase))
                                            {
                                                o.Cover = o.Kind.StartsWith("Switch") ? "" : o.File;
                                                o.NeedsCover = CoverArt.SanitizeTitle(o.Name).Length > 0;
                                            }
                                    }
                                    _h.Redraw();
                                    return;
                                }
                                EvictOldCovers();
                                if (_covers.TryGetValue((file, px), out var prev)) prev.Image?.Dispose();
                                Color accent = loaded.Accent != default ? loaded.Accent : _coverAccents.GetValueOrDefault(file);
                                _covers[(file, px)] = new CoverSlot { Image = loaded.Result.Image, Icon = loaded.Result.Icon, Opaque = loaded.Opaque, Accent = accent, Used = ++_coverTick };
                                if (loaded.Result.Image != null && accent != default) _coverAccents[file] = accent;
                                _h.Redraw();
                            }
                            try
                            {
                                if (!_disposed && _h.Window.IsHandleCreated && !_h.Window.IsDisposed) _h.Window.BeginInvoke(new Action(Take));
                                else { loaded.Result.Image?.Dispose(); lock (_loading) _loading.Remove((file, px)); }
                            }
                            catch (InvalidOperationException) { loaded.Result.Image?.Dispose(); lock (_loading) _loading.Remove((file, px)); }
                        });
                    }
                }
            }
            return slot;
        }

        void Cover(Graphics g, GameEntry game, float x, float y, float size, float round)
        {
            var slot = PrepareCover(game, size);
            var img = slot?.Image;
            bool isIcon = slot?.Icon ?? false;
            bool isOpaque = slot?.Opaque ?? false;
            // Offscreen springs are discarded. Start a returning catalog tile at full opacity on a cache hit.
            float initial = img != null && game.Id.StartsWith("cat|", StringComparison.Ordinal) ? 1 : 0;
            float seen = game.Id.StartsWith("cat|", StringComparison.Ordinal)
                ? Sway("cover:" + game.Id, img != null ? 1 : 0, initial, 380, 34)
                : Sway("cover:" + game.Id, img != null ? 1 : 0, initial, 120, 22);
            float alpha = _h.Alpha * Math.Clamp(seen, 0, 1);
            // Fast path: pre-rounded opaque full-bleed cover avoids per-frame GraphicsPath clip & ImageAttributes allocation.
            if (img != null && isOpaque && alpha >= .995f)
            {
                var prevInterp = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.DrawImage(img, x, y, size, size);
                g.InterpolationMode = prevInterp;
                return;
            }
            using var shape = Pill(x, y, size, size, round);
            var tint = FallbackTint(game.Name);
            bool lightBack = isIcon || (img != null && !isOpaque);
            if (seen < .99f || isIcon || img == null)
            {
                Color cTop = lightBack ? (Look.Dark ? Color.FromArgb(52, 60, 74) : Color.FromArgb(250, 250, 251)) : tint.Top;
                Color cBot = lightBack ? (Look.Dark ? Color.FromArgb(36, 42, 54) : Color.FromArgb(226, 229, 233)) : tint.Bottom;
                using (var b = new LinearGradientBrush(new RectangleF(x, y - 1, size, size + 2), _h.A(cTop), _h.A(cBot), LinearGradientMode.Vertical)) g.FillPath(b, shape);
                if (img == null)
                {
                    if (game.Id.StartsWith("cat|", StringComparison.Ordinal) && size > 100 * _u)
                    {
                        var saved = g.Save();
                        g.SetClip(shape, CombineMode.Intersect);
                        using var wash = new SolidBrush(_h.A(Color.FromArgb(30, Color.White)));
                        using var rim = new Pen(_h.A(Color.FromArgb(60, Color.White)), Math.Max(1, size * .009f));
                        g.FillEllipse(wash, x - size * .33f, y + size * .40f, size, size);
                        g.DrawEllipse(rim, x + size * .43f, y - size * .31f, size, size);
                        g.DrawEllipse(rim, x + size * .49f, y - size * .25f, size * .88f, size * .88f);
                        Glyph(g, "play", x + size * .5f, y + size * .35f, size * .13f, Color.White);
                        Words(g, game.Name, size / _u * .095f, Color.White, x + size * .07f, y + size * .49f, size * .86f, size * .20f, 1, true);
                        g.Restore(saved);
                        return;
                    }
                    float ty = y + size * .5f, line = size * .15f;
                    int lines = Math.Min(4, (int)Math.Ceiling(FriendWords.Width(g, game.Name, F(size / _u * .115f)) / (size * .8f)));
                    ty -= line * lines / 2;
                    FriendWords.Middle(g, game.Name, F(size / _u * .115f), _h.A(Color.White), x + size * .08f, ref ty, line, size * .84f);
                }
            }
            if (img == null) return;
            float pad = isIcon ? size * .16f : 0;
            if (alpha >= .995f)
            {
                g.DrawImage(img, x + pad, y + pad, size - 2 * pad, size - 2 * pad);
            }
            else
            {
                using var how = new ImageAttributes(); how.SetColorMatrix(new ColorMatrix { Matrix33 = alpha });
                g.DrawImage(img, new[] { new PointF(x + pad, y + pad), new PointF(x + size - pad, y + pad), new PointF(x + pad, y + size - pad) }, new RectangleF(0, 0, img.Width, img.Height), GraphicsUnit.Pixel, how);
            }
        }

        // ---- the screen

        static string KindOf(GameEntry g) => g.Kind switch { "Recomp" => "On this PC", "Switch" => "Switch", "Switch 2" => "Switch 2", _ => "Added by you" };
        static bool IsFriendsMultiplayerCompatible(GameEntry g)
        {
            if (g == null) return false;
            string id = (g.Id ?? "").ToLowerInvariant();
            string name = (g.Name ?? "").ToLowerInvariant();
            string file = Path.GetFileName(g.File ?? "").ToLowerInvariant();
            return id == "smash" || id == "mkw" || id == "mtf"
                || name.Contains("smash") || name.Contains("mario kart") || name.Contains("mario tennis")
                || file.Contains("opensmash") || file == "mkw.exe" || file == "mtf.exe";
        }

        void DrawFriendsCompatBadge(Graphics g, GameEntry game, float x, float y, float size)
        {
            if (!IsFriendsMultiplayerCompatible(game) || size < 90 * _u) return;
            bool wide = size >= 220 * _u;
            string label = wide ? "Friends Multiplayer" : "Friends MP";
            float padX = 9 * _u, padY = 4.5f * _u, dotR = 3.6f * _u;
            var font = _h.FB(Math.Max(10.5f, (wide ? 12.5f : 11.5f) * _u), true);
            var ts = g.MeasureString(label, font);
            float bw = Math.Min(size - 16 * _u, ts.Width + padX * 2 + dotR * 2 + 7 * _u);
            float bh = ts.Height + padY * 2;
            float bx = x + 9 * _u, by = y + 9 * _u;
            using var pill = Pill(bx, by, bw, bh, bh / 2f);
            using var fill = new SolidBrush(Color.FromArgb(214, 14, 22, 38));
            using var border = new Pen(Color.FromArgb(195, 94, 219, 231), Math.Max(1f, 1.3f * _u));
            g.FillPath(fill, pill);
            g.DrawPath(border, pill);
            float dx = bx + padX + dotR, dy = by + bh / 2f;
            using var glow = new SolidBrush(Color.FromArgb(85, 94, 219, 231));
            using var dot = new SolidBrush(Color.FromArgb(255, 94, 235, 225));
            g.FillEllipse(glow, dx - dotR * 1.7f, dy - dotR * 1.7f, dotR * 3.4f, dotR * 3.4f);
            g.FillEllipse(dot, dx - dotR, dy - dotR, dotR * 2f, dotR * 2f);
            using var ink = new SolidBrush(Color.FromArgb(245, 236, 248, 255));
            using var fmt = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(label, font, ink, new RectangleF(dx + dotR + 5 * _u, by, bw - (padX + dotR * 2 + 9 * _u), bh), fmt);
        }

        static string Ago(DateTime at)
        {
            var d = DateTime.UtcNow - at.ToUniversalTime();
            return d.TotalMinutes < 2 ? "Just now" : d.TotalHours < 1 ? (int)d.TotalMinutes + " min ago" : d.TotalHours < 24 ? (int)d.TotalHours + " h ago" : d.TotalDays < 2 ? "Yesterday" : (int)d.TotalDays + " days ago";
        }

        void Games(Graphics g)
        {
            GamesTopBar(g, "games");
            if (_games.Count == 0)
            {
                Words(g, _looking || _looked == default ? "Looking for your games..." : "No games found. Add one yourself.", 30, Look.Soft, X(200), Y(330), 1200 * _u, 60 * _u);
                if (!_looking) RoundRow(g, 440);
                return;
            }
            float toolbar=Expanded?72:0;
            var shown=FilteredGames();
            if(Expanded) LibraryBar(g,shown.Count);
            int across = Expanded?7:5;
            float big = Expanded?238:300, small = Expanded?186:262, gap = 26, left = 82;
            var recent = shown.Where(o => o.Played != default).Take(4).ToList();
            float room = 674+_extra-toolbar, at = 0;
            var places = new List<(string Id, string Kind, GameEntry? Game, float X, float Y, float Size, string Head)>();
            if (recent.Count > 0)
            {
                places.Add(("", "head", null, left, at, 0, "Jump Back In")); at += 62;
                for (int i = 0; i < recent.Count; i++) places.Add(("fr:game:last:" + recent[i].Id, "game", recent[i], left + i * (big + gap), at, big, ""));
                at += big + 96;
                places.Add(("", "head", null, left, at, 0, "Library")); at += 62;
            }
            else at = 10;
            float step = (1436f - small) / (across - 1);
            for (int i = 0; i < shown.Count; i++) places.Add(("fr:game:play:" + shown[i].Id, "game", shown[i], left + i % across * step, at + i / across * (small + 92), small, ""));
            at += ((shown.Count + across - 1) / across) * (small + 92) + 10;
            float buttons = at; at += 190;
            float most = Math.Max(0, at - room);
            foreach (var p in places) if (p.Kind == "game" && Marked(p.Id) && _steer) { if (p.Y - 62 < _slide) _slide = p.Y - 62; else if (p.Y + p.Size + 84 > _slide + room) _slide = p.Y + p.Size + 84 - room; }
            if (_steer && _focus is "fr:gameadd" or "fr:gamemore" or "fr:gamescan") _slide = most;
            _steer = false;
            _slide = Math.Clamp(_slide, 0, most);
            float slide = Sway("slide", _slide, _slide, 460, 42);
            var clipRect = new RectangleF(0, Y(140+toolbar), _w, Y(826+_extra) - Y(140+toolbar));
            if (_card.Length == 0) _markerClip = clipRect;
            var keep = g.Save();
            g.SetClip(clipRect, CombineMode.Intersect);
            int n = 0;
            foreach (var p in places.OrderBy(p => p.Id.Length > 0 && Marked(p.Id) ? 1 : 0))
            {
                float x = X(p.X), y = Y(150 + toolbar + p.Y - slide);
                if (p.Kind == "head") { if (y + 54 * _u > Y(140+toolbar) && y < Y(830+_extra)) Words(g, p.Head, 32, Look.Ink, x, y + 4 * _u, 600 * _u, 50 * _u, 0); continue; }
                float size = p.Size * _u;
                bool seen = y + size + 80 * _u > Y(140+toolbar) && y < Y(830+_extra);
                if (seen)
                {
                    bool mark = Marked(p.Id) && _card.Length == 0;
                    float by = Size(p.Id, n++, .03f), hop = _starting == p.Game!.Id ? Hop() : FloatLift(p.Id);
                    Scaled(g, x, y, size, size, by, () => { Lifted(g, x, y - hop, size, size, 12 * _u, mark ? .8f : 0, !HasOpaqueCover(p.Game!, size)); Cover(g, p.Game!, x, y - hop, size, 12 * _u); DrawLibraryProgressOverlay(g, p.Game!, x, y - hop, size, 12 * _u); DrawFriendsCompatBadge(g, p.Game!, x, y - hop, size); });
                    Words(g, p.Game!.Name, 23, mark ? Look.Blue : Look.Ink, x - 6 * _u, y - hop + size + 12 * _u, size + 12 * _u, 32 * _u);
                    Words(g, p.Id.StartsWith("fr:game:last") ? Ago(p.Game.Played) : p.Game.Newer.Length > 0 ? "Update is out" : KindOf(p.Game), 19, p.Game.Newer.Length > 0 && !p.Id.StartsWith("fr:game:last") ? Look.Green : Look.Soft, x, y - hop + size + 43 * _u, size, 26 * _u);
                    float a = Math.Max(y, Y(140+toolbar)), b = Math.Min(y + size, Y(826+_extra));
                    if (b > a) _h.AddHit(p.Id, x, a, size, b - a);
                }
                _rounds[p.Id] = 12 * _u;
                _spots.Add(new(p.Id, new RectangleF(x, y, size, size)));
            }
            RoundRow(g, 150 + toolbar + buttons - slide, true);
            g.Restore(keep);
            _spots.Sort((a, b) => a.R.Y != b.R.Y ? a.R.Y.CompareTo(b.R.Y) : a.R.X.CompareTo(b.R.X));
        }

        void RoundRow(Graphics g, float top, bool clip = false)
        {
            var all = new[] { ("fr:gameadd", "add", "Add a Game", Look.Red), ("fr:gamemore", "down", "Get More", Look.Green), ("fr:gamefilter", "star", "Collections", Look.Green), ("fr:gamescan", "clock", _looking ? "Looking..." : "Look Again", Look.Blue) };
            float d = 92 * _u, y = Y(top);
            bool seen = !clip || (y + d + 50 * _u > Y(Expanded?212:140) && y < Y(830+_extra));
            for (int i = 0; i < all.Length; i++)
            {
                var (id, sign, name, ink) = all[i];
                float cx = X(800 + (i - 1.5f) * 210), x = cx - d / 2;
                if (seen)
                {
                    Scaled(g, x, y, d, d, Size(id, i, .08f), () => { Lifted(g, x, y, d, d, d / 2, Marked(id) ? .5f : 0); Glyph(g, sign, cx, y + d / 2, 46 * _u, ink); });
                    Words(g, name, 23, Marked(id) ? Look.Blue : Look.Ink, cx - 100 * _u, y + d + 10 * _u, 200 * _u, 34 * _u);
                }
                _rounds[id] = d / 2;
                if (clip)
                {
                    float a = Math.Max(y, Y(Expanded?212:140)), b = Math.Min(y + d, Y(826+_extra));
                    if (b > a) _h.AddHit(id, x, a, d, b - a);
                    _spots.Add(new(id, new RectangleF(x, y, d, d)));
                }
                else Place(id, x, y, d, d);
            }
        }

        // a game that was just started hops twice, until its window is there
        float Hop()
        {
            double t = _clock.Elapsed.TotalSeconds - _startedAt;
            if (t > 1.3 || Still) { if (t > 1.3) _starting = ""; return 0; }
            return MathF.Abs(MathF.Sin((float)(t * Math.PI / .65))) * 34 * _u * (float)(1.3 - t);
        }

        void GameCard(Graphics g, GameEntry game)
        {
            float dark = Math.Clamp(Sway("dim", 1, 0, 200, 28), 0, 1);
            using (var b = new SolidBrush(_h.A(Color.FromArgb((int)(118 * dark), 0, 0, 0)))) g.FillRectangle(b, 0, 0, _w, _hh);
            _spots.Clear();
            _h.AddHit("fr:backdrop", 0, _h.HeaderPx * _h.S, _w, _hh);
            var acts = new List<(string Id, string Name)> { ("fr:game:play:" + game.Id, "Play"), ("fr:gamecover:" + game.Id, "Change Cover") };
            if (game.Newer.Length > 0 && game.Id != "smash") acts.Insert(1, ("fr:gamenew:" + game.Id, "Get Version " + game.Newer.TrimStart('v')));
            if (Library.OwnCover(game.Id)) acts.Add(("fr:gameback:" + game.Id, "Original Cover"));
            if (game.Kind.StartsWith("Switch")) acts.Add(("fr:gameemu:" + game.Id, game.Emulator.Length > 0 ? "Emulator: " + Path.GetFileNameWithoutExtension(game.Emulator) : "Choose the Emulator"));
            acts.Add(("fr:gamefolder:"+game.Id,"Manage folders"));
            if (game.FilesLost) acts = new() { ("fr:gamefiles:" + game.Id, "Choose Folder"), ("fr:leave", "Not Now") };
            if (game.Id != "smash" && !game.FilesLost) acts.Add(("fr:gamehide:" + game.Id, "Remove From List"));
            const float w = 600, line = 60;
            float h = 372 + acts.Count * line + 24, x = X(500), y = Y(Math.Max(16, 415 - h / 2)), pop = Sway("pop", 1, .72f, 420, 21);
            var keep = g.Save();
            _h.AddHit("fr:panel",x,y,w*_u,h*_u);
            // Use a short vertical entrance with the same geometry for paint and hit testing.
            y += (1-pop)*48*_u;
            Lifted(g, x, y, w * _u, h * _u, 22 * _u, 1);
            Cover(g, game, X(690), y + (28 - 3 * _breath) * _u, 220 * _u, 12 * _u);
            Words(g, game.Name, 34, Look.Ink, x + 24 * _u, y + 262 * _u, (w - 48) * _u, 48 * _u);
            Words(g, game.FilesLost ? "Its game files (romfs) were not found on this PC" : KindOf(game), 24, game.FilesLost ? Look.Red : Look.Soft, x + 24 * _u, y + 310 * _u, (w - 48) * _u, 34 * _u);
            for (int i = 0; i < acts.Count; i++)
            {
                var (id, name) = acts[i];
                float ay = y + (364 + i * line) * _u, ax = x + 42 * _u, aw = (w - 84) * _u, ah = (line - 14) * _u;
                if (i > 0) using (var pen = new Pen(_h.A(Look.Line), Math.Max(1, 1.4f * _u))) g.DrawLine(pen, ax, ay - 7 * _u, ax + aw, ay - 7 * _u);
                Scaled(g, ax, ay, aw, ah, Size("card" + id, i, .02f), () => Words(g, name, 30, id.StartsWith("fr:gamehide") ? Look.Red : Look.Ink, ax, ay, aw, ah));
                _rounds[id] = 8 * _u;
                Place(id, ax, ay, aw, ah);
            }
            g.Restore(keep);
        }

        // ---- what a press does

        void GameClick(string id)
        {
            if (id=="fr:gamenextfeature"){_featured++; _h.Redraw(); return;}
            if(id is "fr:gamefiltertop" or "fr:gameaddtop" or "fr:gamescantop") id=id[..^3];
            if (id == "fr:gamefilter") { Collections(null); return; }
            if (id == "fr:gamescan") { _coverRetryAfter.Clear(); LookForGames(true); return; }
            if (id == "fr:gamemore") { _screen = "catalog"; _slide = 0; if (!_catalogLoaded) ReloadCatalogFromSqlite(); return; }
            if (id == "fr:gameadd")
            {
                using var ask = new OpenFileDialog { Title = "Add a game", Filter = "Games|*.exe;*.lnk;*.xci;*.nsp;*.nes;*.smc;*.sfc;*.gb;*.gbc;*.sms;*.pce", DereferenceLinks = false };
                if (ask.ShowDialog(_h.Window) != DialogResult.OK) return;
                if (Library.Add(ask.FileName).Length == 0) _note = "That file is an update or extra, not a game";
                LookForGames(true);
                return;
            }
            string key = id[(id.IndexOf(':', id.StartsWith("fr:game:") ? 8 : 3) + 1)..];
            if (_games.FirstOrDefault(o => o.Id == key) is not { } game) return;
            if (id.StartsWith("fr:gamefolder:")) { Collections(game); return; }
            if (id.StartsWith("fr:game:")) PlayGame(game);
            else if (id.StartsWith("fr:gamecard:")) _card = "game:" + key;
            else if (id.StartsWith("fr:gamecover:"))
            {
                using var ask = new OpenFileDialog { Title = "Cover for " + game.Name, Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
                if (ask.ShowDialog(_h.Window) != DialogResult.OK) return;
                if (Load(ask.FileName, 640).Image is not { } picture) { _note = "That picture cannot be used. Try a PNG or JPG file."; return; }
                using (picture) using (var to = new MemoryStream()) { picture.Save(to, ImageFormat.Png); if (!Library.SetCover(key, to.ToArray())) _note = "The cover was not saved"; }
                LookForGames(true);
            }
            else if (id.StartsWith("fr:gamenew:"))
            {
                if (game.Newer.Length == 0) { _note = game.Checked == "latest" ? game.Name + " is up to date" : "Friends can't tell for " + game.Name; return; }
                if (game.Id == "smash") { if (_link.View.KeepSays == "Ready") Send("keepnow"); else _note = _link.View.KeepWhy.Length > 0 ? _link.View.KeepWhy : "It goes in by itself once it is checked with Friends"; return; }
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://github.com/" + Updates.RepoOf(game) + "/releases/latest") { UseShellExecute = true })?.Dispose(); _card = ""; }
                catch (System.ComponentModel.Win32Exception) { _note = "Your browser did not open"; }
            }
            else if (id.StartsWith("fr:gameback:")) { Library.SetCover(key, null); LookForGames(true); }
            else if (id.StartsWith("fr:gamehide:")) { Library.Hide(key); _card = ""; _games = _games.Where(o => o.Id != key).ToList(); _note = "Removed from the list. The game itself stays."; }
            else if (id.StartsWith("fr:gameemu:")) ChooseEmulator(game);
            else if (id.StartsWith("fr:gamefiles:")) ChooseFiles(game);
        }

        // Mario Kart from another PC: its files are elsewhere here. One folder that fits is taken by itself, else the player shows it
        bool ChooseFiles(GameEntry game, bool byHand = true)
        {
            if (KartFiles.Works(game.File, out var fits)) { game.FilesLost = false; return true; }
            string folder = fits.Count == 1 ? fits[0] : "";
            if (folder.Length == 0)
            {
                if (!byHand) return false;
                using var ask = new FolderBrowserDialog { Description = fits.Count > 1 ? "Two folders fit. Choose the game files (romfs) that belong to this game" : "Where are the game files? Choose the folder named romfs", UseDescriptionForTitle = true, ShowNewFolderButton = false, InitialDirectory = fits.Count > 0 ? fits[0] : game.Folder };
                if (ask.ShowDialog(_h.Window) != DialogResult.OK) return false;
                folder = new[] { ask.SelectedPath, Path.Combine(ask.SelectedPath, "romfs") }.FirstOrDefault(KartFiles.IsGame) ?? "";
                if (folder.Length == 0) { _note = "Those are not Mario Kart World's files"; return false; }
            }
            if (!KartFiles.Set(game.File, folder)) { _note = "The new place could not be saved"; return false; }
            game.FilesLost = false;
            (_note, _card) = ("Game files found", "");
            return true;
        }

        bool ChooseEmulator(GameEntry game)
        {
            using var ask = new OpenFileDialog { Title = "Which program opens " + game.Kind + " games?", Filter = "Emulator|*.exe" };
            if (ask.ShowDialog(_h.Window) != DialogResult.OK) return false;
            Library.SetEmulator(game.Kind, ask.FileName);
            foreach (var o in _games.Where(o => o.Kind == game.Kind)) o.Emulator = ask.FileName;
            return true;
        }

        void PlayTennis()
        {
            string exe = _link.View.TennisExe;
            using var install = TennisInstall.Open(exe);
            if (install == null) { _note = "Could not verify the Tennis installation."; return; }
            if (TennisInstall.InUse()) { _note = "Tennis is already running."; return; }
            using var game = install.Start();
            if (game != null) Library.WasPlayed("recomp|mario tennis fever");
            else _note = "Mario Tennis Fever did not start.";
        }

        const string KartName = "Mario Kart World";
        /// <summary>a friend is in Mario Kart: it opens here too, and the game goes to that friend's room by itself</summary>
        void PlayKart(string friend)
        {
            string exe = _link.View.KartExe;
            var game = _games.FirstOrDefault(o => o.File.Equals(exe, StringComparison.OrdinalIgnoreCase)) ?? new GameEntry { Id = "kart", Name = KartName, Kind = "Recomp", File = exe, Folder = Path.GetDirectoryName(exe) ?? "" };
            if (friend.Length == 0) { PlayGame(game); return; }
            if (game.FilesLost && !ChooseFiles(game, false)) { _card = "game:" + game.Id; _h.Redraw(); return; }
            _card = "";
            Send("kartjoin", friend);
        }

        void PlayGame(GameEntry game)
        {
            if(game.Id.StartsWith("classic|")){ClassicSetup(0,game);return;}
            (_starting, _startedAt, _card) = (game.Id, _clock.Elapsed.TotalSeconds, "");
            if (game.Id == "smash") { Library.WasPlayed(game.Id); _h.PlaySmash(); }
            else
            {
                if (game.FilesLost && !ChooseFiles(game, false)) { _starting = ""; _card = "game:" + game.Id; _h.Redraw(); return; }   // (the card asks for the folder)
                string said = Library.Start(game);
                if (said == "emulator") { if (!ChooseEmulator(game)) { _starting = ""; return; } said = Library.Start(game); }
                if (said.Length > 0) { _starting = ""; _note = said; return; }
            }
            game.Played = DateTime.UtcNow;
        }
    }
}
