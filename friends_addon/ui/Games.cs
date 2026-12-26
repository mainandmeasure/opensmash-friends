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
                void Take() { _looking = false; _looked = DateTime.UtcNow; if (t.IsCompletedSuccessfully) { _games = t.Result; Newer(_games); } else _note = "Your games could not be read"; _h.Redraw(); }
                try { if (_h.Window.IsHandleCreated && !_h.Window.IsDisposed) _h.Window.BeginInvoke(new Action(Take)); else _looking = false; } catch (InvalidOperationException) { _looking = false; }
            }, TaskScheduler.Default);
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

        // ---- covers, kept in the size they are shown

        static readonly Dictionary<(string, int), (Bitmap? Image, bool Icon)> Covers = new();
        static readonly HashSet<string> Loading = new();
        static (Bitmap? Image, bool Icon) Load(string file, int px)
        {
            try
            {
                string end = Path.GetExtension(file).ToLowerInvariant();
                Bitmap? whole = null;
                bool icon = end is ".exe" or ".lnk" or ".ico";
                if (end == ".ico") { whole = Biggest(file); icon = !Filled(whole); if (!icon) using (var all = whole) whole = all.Clone(new Rectangle(2, 2, all.Width - 4, all.Height - 4), PixelFormat.Format32bppArgb); }   // (full to its corners: the game's cover. Its outermost line is often half see-through)
                else if (icon) whole = BigIcon(end == ".lnk" && Shortcuts.Target(file) is { Length: > 0 } t ? t : file);
                else if (new FileInfo(file).Length < 40 << 20) { using var stream = new MemoryStream(File.ReadAllBytes(file)); using var i = Image.FromStream(stream); if (i.Width <= 8192 && i.Height <= 8192) whole = new Bitmap(i); }
                if (whole == null) return (null, false);
                using (whole)
                {
                    // (the middle of it, in the tile's square; a small icon stays as it is)
                    var made = new Bitmap(px, px, PixelFormat.Format32bppPArgb);
                    using var g = Graphics.FromImage(made);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    float by = icon ? Math.Min((float)px / whole.Width, (float)px / whole.Height) : Math.Max((float)px / whole.Width, (float)px / whole.Height), w = whole.Width * by, h = whole.Height * by;
                    using var how = new ImageAttributes(); how.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(whole, Rectangle.Round(new RectangleF((px - w) / 2, icon ? (px - h) / 2 : Math.Min(0, (px - h) * .35f), w, h)), 0, 0, whole.Width, whole.Height, GraphicsUnit.Pixel, how);
                    return (made, icon);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException or System.ComponentModel.Win32Exception) { return (null, false); }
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

        void Cover(Graphics g, GameEntry game, float x, float y, float size, float round)
        {
            int px = Math.Max(16, (int)MathF.Ceiling(size));
            (Bitmap? Image, bool Icon) cover = (null, false);
            if (game.Cover.Length > 0 && !Covers.TryGetValue((game.Cover, px), out cover) && Loading.Add(game.Cover + px))
            {   // (read beside the window's thread: the tile shows its name until then)
                string file = game.Cover;
                Task.Run(() => Load(file, px)).ContinueWith(t =>
                {
                    void Take()
                    {
                        Loading.Remove(file + px);
                        if (Covers.Count > 160) { foreach (var c in Covers.Values) c.Image?.Dispose(); Covers.Clear(); }
                        Covers[(file, px)] = t.Result;
                        _h.Redraw();
                    }
                    try { if (_h.Window.IsHandleCreated && !_h.Window.IsDisposed) _h.Window.BeginInvoke(new Action(Take)); } catch (InvalidOperationException) { }
                }, TaskScheduler.Default);
            }
            float seen = Sway("cover:" + game.Id, cover.Image != null ? 1 : 0, 0, 120, 22);
            using var shape = Pill(x, y, size, size, round);
            int sum = 0; foreach (char c in game.Name) sum = sum * 31 + c;
            var tints = new[] { (Color.FromArgb(0, 150, 220), Color.FromArgb(0, 92, 180)), (Color.FromArgb(0, 176, 110), Color.FromArgb(0, 116, 90)), (Color.FromArgb(248, 128, 30), Color.FromArgb(214, 72, 20)), (Color.FromArgb(232, 40, 60), Color.FromArgb(170, 10, 40)), (Color.FromArgb(142, 98, 220), Color.FromArgb(88, 52, 170)) };
            var tint = tints[(sum & 0x7fffffff) % tints.Length];
            if (seen < .99f || cover.Icon || cover.Image == null)
            {
                using (var b = new LinearGradientBrush(new RectangleF(x, y - 1, size, size + 2), _h.A(cover.Icon ? Color.FromArgb(250, 250, 251) : tint.Item1), _h.A(cover.Icon ? Color.FromArgb(226, 229, 233) : tint.Item2), LinearGradientMode.Vertical)) g.FillPath(b, shape);
                if (cover.Image == null)
                {
                    float ty = y + size * .5f, line = size * .15f;
                    int lines = Math.Min(4, (int)Math.Ceiling(FriendWords.Width(g, game.Name, F(size / _u * .115f)) / (size * .8f)));
                    ty -= line * lines / 2;
                    FriendWords.Middle(g, game.Name, F(size / _u * .115f), _h.A(Color.White), x + size * .08f, ref ty, line, size * .84f);
                }
            }
            if (cover.Image == null) return;
            var keep = g.Save();
            g.SetClip(shape, CombineMode.Intersect);
            using var how = new ImageAttributes(); how.SetColorMatrix(new ColorMatrix { Matrix33 = _h.Alpha * Math.Clamp(seen, 0, 1) });
            float pad = cover.Icon ? size * .16f : 0;
            g.DrawImage(cover.Image, new[] { new PointF(x + pad, y + pad), new PointF(x + size - pad, y + pad), new PointF(x + pad, y + size - pad) }, new RectangleF(0, 0, cover.Image.Width, cover.Image.Height), GraphicsUnit.Pixel, how);
            g.Restore(keep);
        }

        // ---- the screen

        static string KindOf(GameEntry g) => g.Kind switch { "Recomp" => "On this PC", "Switch" => "Switch", "Switch 2" => "Switch 2", _ => "Added by you" };
        static string Ago(DateTime at)
        {
            var d = DateTime.UtcNow - at.ToUniversalTime();
            return d.TotalMinutes < 2 ? "Just now" : d.TotalHours < 1 ? (int)d.TotalMinutes + " min ago" : d.TotalHours < 24 ? (int)d.TotalHours + " h ago" : d.TotalDays < 2 ? "Yesterday" : (int)d.TotalDays + " days ago";
        }

        void Games(Graphics g)
        {
            Title(g, "Games");
            if (_games.Count == 0)
            {
                Words(g, _looking || _looked == default ? "Looking for your games..." : "No games found. Add one yourself.", 30, Look.Soft, X(200), Y(330), 1200 * _u, 60 * _u);
                if (!_looking) RoundRow(g, 440);
                return;
            }
            const int across = 5;
            const float big = 300, small = 262, gap = 26, left = 82;
            var recent = _games.Where(o => o.Played != default).Take(4).ToList();
            float room = 684, at = 0;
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
            for (int i = 0; i < _games.Count; i++) places.Add(("fr:game:play:" + _games[i].Id, "game", _games[i], left + i % across * step, at + i / across * (small + 92), small, ""));
            at += ((_games.Count + across - 1) / across) * (small + 92) + 10;
            float buttons = at; at += 190;
            float most = Math.Max(0, at - room);
            foreach (var p in places) if (p.Kind == "game" && Marked(p.Id) && _steer) { if (p.Y - 62 < _slide) _slide = p.Y - 62; else if (p.Y + p.Size + 84 > _slide + room) _slide = p.Y + p.Size + 84 - room; }
            if (_steer && _focus is "fr:gameadd" or "fr:gamemore" or "fr:gamescan" && _steer) _slide = most;
            _steer = false;
            _slide = Math.Clamp(_slide, 0, most);
            float slide = Sway("slide", _slide, _slide, 240, 30);
            var keep = g.Save();
            g.SetClip(new RectangleF(0, Y(140), _w, Y(826) - Y(140)), CombineMode.Intersect);
            int n = 0;
            foreach (var p in places.OrderBy(p => p.Id.Length > 0 && Marked(p.Id) ? 1 : 0))
            {
                float x = X(p.X), y = Y(150 + p.Y - slide);
                if (p.Kind == "head") { Words(g, p.Head, 32, Look.Ink, x, y + 4 * _u, 600 * _u, 50 * _u, 0); continue; }
                float size = p.Size * _u;
                bool seen = y + size + 80 * _u > Y(140) && y < Y(830);
                if (seen)
                {
                    bool mark = Marked(p.Id) && _card.Length == 0;
                    float by = Size(p.Id, n++, .03f), hop = _starting == p.Game!.Id ? Hop() : 0;
                    Scaled(g, x, y, size, size, by, () => { Lifted(g, x, y - hop, size, size, 12 * _u, mark ? .8f : 0); Cover(g, p.Game!, x, y - hop, size, 12 * _u); });
                    Words(g, p.Game!.Name, 23, mark ? Look.Blue : Look.Ink, x - 6 * _u, y + size + 12 * _u, size + 12 * _u, 32 * _u);
                    Words(g, p.Id.StartsWith("fr:game:last") ? Ago(p.Game.Played) : p.Game.Newer.Length > 0 ? "Update is out" : KindOf(p.Game), 19, p.Game.Newer.Length > 0 && !p.Id.StartsWith("fr:game:last") ? Look.Green : Look.Soft, x, y + size + 43 * _u, size, 26 * _u);
                    float a = Math.Max(y, Y(140)), b = Math.Min(y + size, Y(826));
                    if (b > a) _h.AddHit(p.Id, x, a, size, b - a);
                }
                _rounds[p.Id] = 12 * _u;
                _spots.Add(new(p.Id, new RectangleF(x, y, size, size)));
            }
            RoundRow(g, 150 + buttons - slide);
            g.Restore(keep);
            _spots.Sort((a, b) => a.R.Y != b.R.Y ? a.R.Y.CompareTo(b.R.Y) : a.R.X.CompareTo(b.R.X));
        }

        void RoundRow(Graphics g, float top)
        {
            var all = new[] { ("fr:gameadd", "add", "Add a Game", Look.Red), ("fr:gamemore", "down", "Get More", Look.Green), ("fr:gamescan", "clock", _looking ? "Looking..." : "Look Again", Look.Blue) };
            for (int i = 0; i < all.Length; i++)
            {
                var (id, sign, name, ink) = all[i];
                float d = 92 * _u, cx = X(800 + (i - 1) * 210), y = Y(top), x = cx - d / 2;
                Scaled(g, x, y, d, d, Size(id, i, .08f), () => { Lifted(g, x, y, d, d, d / 2, Marked(id) ? .5f : 0); Glyph(g, sign, cx, y + d / 2, 46 * _u, ink); });
                Words(g, name, 23, Marked(id) ? Look.Blue : Look.Ink, cx - 100 * _u, y + d + 10 * _u, 200 * _u, 34 * _u);
                _rounds[id] = d / 2;
                Place(id, x, y, d, d);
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
            _h.AddHit("fr:leave", 0, _h.HeaderPx * _h.S, _w, _hh);
            var acts = new List<(string Id, string Name)> { ("fr:game:play:" + game.Id, "Play"), ("fr:gamecover:" + game.Id, "Change Cover") };
            if (game.Newer.Length > 0 && game.Id != "smash") acts.Insert(1, ("fr:gamenew:" + game.Id, "Get Version " + game.Newer.TrimStart('v')));
            if (Library.OwnCover(game.Id)) acts.Add(("fr:gameback:" + game.Id, "Original Cover"));
            if (game.Kind.StartsWith("Switch")) acts.Add(("fr:gameemu:" + game.Id, game.Emulator.Length > 0 ? "Emulator: " + Path.GetFileNameWithoutExtension(game.Emulator) : "Choose the Emulator"));
            if (game.FilesLost) acts = new() { ("fr:gamefiles:" + game.Id, "Choose Folder"), ("fr:leave", "Not Now") };
            if (game.Id != "smash" && !game.FilesLost) acts.Add(("fr:gamehide:" + game.Id, "Remove From List"));
            const float w = 600, line = 74;
            float h = 372 + acts.Count * line + 24, x = X(500), y = Y(Math.Max(16, 415 - h / 2)), pop = Sway("pop", 1, .72f, 420, 21);
            var keep = g.Save();
            g.TranslateTransform(X(800), y + h * _u / 2); g.ScaleTransform(pop, pop); g.TranslateTransform(-X(800), -y - h * _u / 2);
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
            if (id == "fr:gamescan") { LookForGames(true); return; }
            if (id == "fr:gamemore") { _screen = "more"; _slide = 0; return; }
            if (id == "fr:gameadd")
            {
                using var ask = new OpenFileDialog { Title = "Add a game", Filter = "Games|*.exe;*.lnk;*.xci;*.nsp", DereferenceLinks = false };
                if (ask.ShowDialog(_h.Window) != DialogResult.OK) return;
                if (Library.Add(ask.FileName).Length == 0) _note = "That file is an update or extra, not a game";
                LookForGames(true);
                return;
            }
            string key = id[(id.IndexOf(':', id.StartsWith("fr:game:") ? 8 : 3) + 1)..];
            if (_games.FirstOrDefault(o => o.Id == key) is not { } game) return;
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
