// SPDX-License-Identifier: GPL-3.0-or-later
// Profile pictures on the FRIENDS page: a fighter's icon from the launcher's own icon pack, a picture of one's own
// (core\Pictures.cs), or the name's first letter while there is neither.
#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    // Text that fits: a name is cut with "..." where its room ends, and its emojis are drawn with the font that has them
    // (GDI+ shows boxes for them in any other).
    static class FriendWords
    {
        static readonly Dictionary<float, Font> Emojis = new();
        static readonly Dictionary<(string Text, float Size, FontStyle Style, string Family), float> WidthCache = new();
        static readonly Dictionary<(string Text, float Size, FontStyle Style, string Family, int Room), (string Fitted, float Width)> FitCache = new();

        static Font Emoji(float px)
        {
            if (!Emojis.TryGetValue(px, out var f)) Emojis[px] = f = new Font("Segoe UI Emoji", px, FontStyle.Regular, GraphicsUnit.Pixel);
            return f;
        }

        static bool HasEmoji(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsSurrogate(c) || (c is >= '\u2600' and <= '\u27bf' && c != '\u2605')) return true;
            }
            return false;
        }

        static bool IsEmoji(string element) => char.IsSurrogate(element[0]) || element[0] is >= '\u2600' and <= '\u27bf' && element[0] != '\u2605';

        static IEnumerable<string> Elements(string text)
        {
            var e = System.Globalization.StringInfo.GetTextElementEnumerator(text);
            while (e.MoveNext()) yield return e.GetTextElement();
        }

        /// <summary>without emojis, for where they cannot be drawn</summary>
        public static string Plain(string text) => !HasEmoji(text) ? string.Join(" ", text.Split(' ', StringSplitOptions.RemoveEmptyEntries)) : string.Join(" ", string.Concat(Elements(text).Where(e => !IsEmoji(e))).Split(' ', StringSplitOptions.RemoveEmptyEntries));

        static List<(string Text, bool Emoji)> Runs(string text)
        {
            var runs = new List<(string Text, bool Emoji)>();
            if (!HasEmoji(text)) { if (text.Length > 0) runs.Add((text, false)); return runs; }
            var buf = new System.Text.StringBuilder(text.Length);
            bool? cur = null;
            foreach (var element in Elements(text))
            {
                bool emoji = IsEmoji(element);
                string shown = emoji ? element.Replace("\u200d", "").Replace("\ufe0f", "") : element;
                if (cur != null && cur != emoji) { runs.Add((buf.ToString(), cur.Value)); buf.Clear(); }
                cur = emoji;
                buf.Append(shown);
            }
            if (cur != null && buf.Length > 0) runs.Add((buf.ToString(), cur.Value));
            return runs;
        }

        public static float Width(Graphics g, string text, Font f, float spacing = 0)
        {
            if (text.Length == 0) return 0;
            if (spacing == 0)
            {
                var key = (text, f.Size, f.Style, f.Name);
                if (WidthCache.TryGetValue(key, out float cached)) return cached;
                float measured = !HasEmoji(text) ? Theme.TextWidth(g, text, f, 0) : MeasureRuns(g, text, f, 0);
                if (WidthCache.Count > 2048) WidthCache.Clear();
                return WidthCache[key] = measured;
            }
            return !HasEmoji(text) ? Theme.TextWidth(g, text, f, spacing) : MeasureRuns(g, text, f, spacing);
        }

        static float MeasureRuns(Graphics g, string text, Font f, float spacing)
        {
            float sum = 0;
            foreach (var r in Runs(text)) sum += r.Emoji ? g.MeasureString(r.Text, Emoji(f.Size), 100000, Theme.Typo).Width : Theme.TextWidth(g, r.Text, f, spacing);
            return sum;
        }

        public static (string Fitted, float Width) FitMeasured(Graphics g, string text, Font f, float room, float spacing = 0)
        {
            if (text.Length == 0) return ("", 0);
            int roomKey = (int)MathF.Floor(room);
            if (spacing == 0)
            {
                var key = (text, f.Size, f.Style, f.Name, roomKey);
                if (FitCache.TryGetValue(key, out var cached)) return cached;
                float full = Width(g, text, f, 0);
                (string, float) res;
                if (full <= room) res = (text, full);
                else
                {
                    string cut = FitSlow(g, text, f, room, 0);
                    res = (cut, Width(g, cut, f, 0));
                }
                if (FitCache.Count > 2048) FitCache.Clear();
                return FitCache[key] = res;
            }
            float w = Width(g, text, f, spacing);
            if (w <= room) return (text, w);
            string s = FitSlow(g, text, f, room, spacing);
            return (s, Width(g, s, f, spacing));
        }

        public static string Fit(Graphics g, string text, Font f, float room, float spacing = 0) => FitMeasured(g, text, f, room, spacing).Fitted;

        static string FitSlow(Graphics g, string text, Font f, float room, float spacing)
        {
            var elements = Elements(text).ToList();
            int low = 0, high = elements.Count;
            while (low < high)
            {
                int half = (low + high + 1) / 2;
                if (Width(g, string.Concat(elements.Take(half)) + "\u2026", f, spacing) <= room) low = half; else high = half - 1;
            }
            return string.Concat(elements.Take(low)).TrimEnd() + "\u2026";
        }

        /// <summary>as Theme.Label, in no more than the room</summary>
        /// <summary>words on up to that many lines, with emojis</summary>
        public static void Wrapped(Graphics g, string text, Font f, Color color, float x, float y, float line, float room, int lines)
        {
            var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0, n = 0; i < words.Length && n < lines; n++)
            {
                string now = words[i++];
                while (i < words.Length && (n == lines - 1 || Width(g, now + " " + words[i], f) <= room)) now += " " + words[i++];   // (the last line takes the rest and is cut)
                Label(g, now, f, color, x, y + n * line, line, room);
            }
        }

        /// <summary>words on as many lines as they need, each in the middle; y goes on to below them</summary>
        public static void Middle(Graphics g, string text, Font f, Color color, float x, ref float y, float line, float room)
        {
            var words = UiLocale.Text(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < words.Length; y += line)
            {
                string now = words[i++];
                while (i < words.Length && Width(g, now + " " + words[i], f) <= room) now += " " + words[i++];
                var (fitted, w) = FitMeasured(g, now, f, room);
                DrawFitted(g, fitted, f, color, x + Math.Max(0, (room - w) / 2), y, line);
            }
        }

        public static void DrawFitted(Graphics g, string fitted, Font f, Color color, float x, float y, float h)
        {
            if (fitted.Length == 0) return;
            if (!HasEmoji(fitted)) { Theme.Label(g, fitted, f, color, x, y, h); return; }
            foreach (var (run, emoji) in Runs(fitted))
            {
                if (!emoji) { x += Theme.Label(g, run, f, color, x, y, h); continue; }
                var (cap, top) = Theme.Caps(f);
                using var ink = new SolidBrush(color);
                g.DrawString(run, Emoji(f.Size), ink, x, y + (h - cap) / 2 - top, Theme.Typo);
                x += g.MeasureString(run, Emoji(f.Size), 100000, Theme.Typo).Width;
            }
        }

        public static void Label(Graphics g, string text, Font f, Color color, float x, float y, float h, float room) =>
            DrawFitted(g, Fit(g, text, f, room), f, color, x, y, h);
    }

    static class Avatar
    {
        const string Pack = "opensmash-fighter-icons.zip";
        const int MaxIcon = 512 * 1024;
        static readonly Dictionary<string, (Bitmap? Image, DateTime At)> Kept = new();   // (the window's thread only)

        static Bitmap? Get(string picture, string root)
        {
            if (!Pictures.Valid(picture)) return null;
            if (Kept.TryGetValue(picture, out var k) && (k.Image != null || DateTime.UtcNow - k.At < TimeSpan.FromMinutes(1))) return k.Image;
            Bitmap? image = null;
            try { image = Pictures.IsOwn(picture) ? Pictures.Read(FriendsPlace.Folder, picture) is { } pixels ? From565(pixels) : null : Icon(picture, root); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or ExternalException or OutOfMemoryException) { }
            if (Kept.Count > 300) { foreach (var old in Kept.Values) old.Image?.Dispose(); Kept.Clear(); }
            Kept[picture] = (image, DateTime.UtcNow);
            return image;
        }

        // The launcher downloads and checks that pack itself (OpenSmash.Core/Fighters.cs); here it is only read.
        static Bitmap? Icon(string fighter, string root)
        {
            string settings = Environment.GetEnvironmentVariable("OPENSMASH_SETTINGS_DIR") is { Length: > 0 } dir ? dir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenSmash");
            string folder = Path.Combine(settings, "fighter-icons"), single = Path.Combine(folder, fighter + ".png");
            foreach (string pack in new[] { Path.Combine(folder, Pack), root.Length > 0 ? Path.Combine(root, Pack) : "" })
            {
                if (pack.Length == 0 || !File.Exists(pack)) continue;
                using var file = new FileStream(pack, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var zip = new ZipArchive(file);
                if (zip.GetEntry(fighter + "/1.png") is not { Length: > 8 and <= MaxIcon } entry) continue;
                using var from = entry.Open();
                var bytes = new byte[entry.Length];
                from.ReadExactly(bytes);
                return Png(bytes);
            }
            return File.Exists(single) && new FileInfo(single).Length is > 8 and <= MaxIcon ? Png(File.ReadAllBytes(single)) : null;
        }

        static Bitmap? Png(byte[] bytes)
        {
            if (!bytes.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 })) return null;
            using var stream = new MemoryStream(bytes);
            using var image = Image.FromStream(stream);
            return image.Width <= 1024 && image.Height <= 1024 ? new Bitmap(image) : null;
        }

        static Bitmap From565(byte[] pixels)
        {
            var image = new Bitmap(Pictures.Side, Pictures.Side, PixelFormat.Format16bppRgb565);
            var data = image.LockBits(new Rectangle(0, 0, Pictures.Side, Pictures.Side), ImageLockMode.WriteOnly, PixelFormat.Format16bppRgb565);
            for (int y = 0; y < Pictures.Side; y++) Marshal.Copy(pixels, y * Pictures.Side * 2, data.Scan0 + y * data.Stride, Pictures.Side * 2);
            image.UnlockBits(data);
            return image;
        }

        public static byte[] To565(Bitmap image)
        {
            using var small = image.Clone(new Rectangle(0, 0, Pictures.Side, Pictures.Side), PixelFormat.Format16bppRgb565);
            var pixels = new byte[Pictures.Bytes];
            var data = small.LockBits(new Rectangle(0, 0, Pictures.Side, Pictures.Side), ImageLockMode.ReadOnly, PixelFormat.Format16bppRgb565);
            for (int y = 0; y < Pictures.Side; y++) Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * Pictures.Side * 2, Pictures.Side * 2);
            small.UnlockBits(data);
            return pixels;
        }

        /// <summary>the same in a circle that fills the whole picture</summary>
        public static void Round(Graphics g, string picture, string name, string root, int size, bool there, Font letter)
        {
            using var shape = new GraphicsPath();
            shape.AddEllipse(.5f, .5f, size - 1, size - 1);
            var image = Get(picture, root);
            // (without a picture: the first letter on a color that is always the same for that name)
            int sum = 0; foreach (char c in name) sum = sum * 31 + c;
            var colors = new[] { Color.FromArgb(0, 137, 220), Color.FromArgb(0, 158, 96), Color.FromArgb(236, 104, 0), Color.FromArgb(210, 44, 84), Color.FromArgb(128, 84, 200), Color.FromArgb(0, 150, 160) };
            Color back = !there ? Color.FromArgb(176, 176, 180) : image != null ? Color.FromArgb(224, 228, 232) : colors[(sum & 0x7fffffff) % colors.Length];
            using (var b = new SolidBrush(back)) g.FillPath(b, shape);
            if (image != null)
            {
                float pad = Pictures.IsOwn(picture) ? 0 : size * 0.08f;
                using var full = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
                using (var to = Graphics.FromImage(full))
                {
                    to.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    to.SmoothingMode = SmoothingMode.HighQuality;
                    to.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    using var how = new ImageAttributes();
                    float l = there ? 0 : .28f;   // (offline: grey)
                    if (!there) how.SetColorMatrix(new ColorMatrix(new[] { new[] { .22f, .22f, .22f, 0, 0 }, new[] { .43f, .43f, .43f, 0, 0 }, new[] { .07f, .07f, .07f, 0, 0 }, new[] { 0, 0, 0, 1f, 0 }, new[] { l, l, l, 0, 1f } }));
                    how.SetWrapMode(WrapMode.TileFlipXY);
                    to.DrawImage(image, new[] { new PointF(pad, pad), new PointF(size - pad, pad), new PointF(pad, size - pad) }, new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel, how);
                }
                // Auto-sharpen upscaled small profile avatars so they look crisp instead of blurry
                if (image.Width < size * 1.15f || image.Height < size * 1.15f) SharpenAvatar(full, 0.55f);
                using var paint = new TextureBrush(full, WrapMode.Clamp);
                g.FillPath(paint, shape);
                return;
            }
            string first = name.FirstOrDefault(char.IsLetterOrDigit) is var d && d != 0 ? char.ToUpperInvariant(d).ToString() : name.Trim() is { Length: > 0 } n ? System.Globalization.StringInfo.GetNextTextElement(n) : "?";
            using var sign = new Font("Segoe UI Emoji", letter.Size, FontStyle.Regular, GraphicsUnit.Pixel);
            using var middle = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(first, char.IsLetterOrDigit(first, 0) || first == "?" ? letter : sign, Brushes.White, new RectangleF(0, 0, size, size), middle);
        }

        /// <summary>there: online (else it is shown darker)</summary>
        public static void Draw(Graphics g, string picture, string name, string root, float x, float y, float size, bool there, Color line, Font letter, Func<Color, Color> a)
        {
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var shape = new GraphicsPath();
            float r = size * 0.36f;
            shape.AddArc(x, y, r, r, 180, 90); shape.AddArc(x + size - r, y, r, r, 270, 90); shape.AddArc(x + size - r, y + size - r, r, r, 0, 90); shape.AddArc(x, y + size - r, r, r, 90, 90);
            shape.CloseFigure();
            using (var back = new SolidBrush(a(Theme.Bg))) g.FillPath(back, shape);
            if (Get(picture, root) is { } image)
            {
                g.SetClip(shape, CombineMode.Intersect);
                float pad = Pictures.IsOwn(picture) ? 0 : size * 0.06f;
                using var how = new ImageAttributes();
                how.SetColorMatrix(new ColorMatrix { Matrix33 = a(Color.White).A / 255f * (there ? 1f : 0.4f) });
                how.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(image, new[] { new PointF(x + pad, y + pad), new PointF(x + size - pad, y + pad), new PointF(x + pad, y + size - pad) }, new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel, how);
            }
            else
            {
                // (the first letter or number; a name of emojis alone shows its first one)
                string first = name.FirstOrDefault(char.IsLetterOrDigit) is var c && c != 0 ? char.ToUpperInvariant(c).ToString() : name.Trim() is { Length: > 0 } n ? System.Globalization.StringInfo.GetNextTextElement(n) : "?";
                using var sign = new Font("Segoe UI Emoji", letter.Size, FontStyle.Regular, GraphicsUnit.Pixel);
                using var ink = new SolidBrush(a(there ? Theme.Text : Theme.Dim));
                using var middle = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
                g.DrawString(first, char.IsLetterOrDigit(first, 0) ? letter : sign, ink, new RectangleF(x, y, size, size), middle);
            }
            g.Restore(state);
            state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(a(line), Math.Max(1, size / 26))) g.DrawPath(pen, shape);
            g.Restore(state);
        }

        /// <summary>Fast 3x3 unsharp-mask pass on upscaled profile avatars so small source images look crisp.</summary>
        static void SharpenAvatar(Bitmap bmp, float amount)
        {
            int w = bmp.Width, h = bmp.Height;
            if (w < 16 || h < 16) return;
            var rect = new Rectangle(0, 0, w, h);
            var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
            try
            {
                int stride = data.Stride;
                var src = new byte[stride * h];
                var dst = new byte[stride * h];
                Marshal.Copy(data.Scan0, src, 0, src.Length);
                Buffer.BlockCopy(src, 0, dst, 0, src.Length);
                for (int y = 1; y < h - 1; y++)
                {
                    int row = y * stride;
                    for (int x = 1; x < w - 1; x++)
                    {
                        int off = row + x * 4;
                        if (src[off + 3] < 24) continue;
                        for (int c = 0; c < 3; c++)
                        {
                            int center = src[off + c];
                            int avg = (src[off - 4 + c] + src[off + 4 + c] + src[off - stride + c] + src[off + stride + c]) >> 2;
                            int v = (int)(center + (center - avg) * amount);
                            dst[off + c] = (byte)Math.Clamp(v, 0, 255);
                        }
                    }
                }
                Marshal.Copy(dst, 0, data.Scan0, dst.Length);
            }
            finally { bmp.UnlockBits(data); }
        }
    }

    // MY PICTURE: a file of the player's choice, moved with the mouse and sized with the wheel; or their fighter again.
    internal sealed class PictureForm : Sheet
    {
        sealed class Preview : Panel { public Preview() { DoubleBuffered = true; SetStyle(ControlStyles.Selectable, true); } }

        readonly Preview _view = new() { Name = "picture-view" };
        readonly Button _save;
        Bitmap? _image;
        float _zoom = 1, _x, _y;   // (_x, _y: the picture's middle, in parts of the square, from the square's middle)
        Point _from;

        /// <summary>the chosen picture's pixels, "" for the fighter played most</summary>
        public string Pixels { get; private set; } = "";

        public PictureForm(string now, string name, string root, float scale) : base("My picture", 320, scale)
        {
            int width = Wide;
            _view.Size = new Size(width, width);
            _view.Margin = new Padding(0);
            _view.BackColor = Modern.Raised;
            _view.Paint += (_, e) =>
            {
                if (_image != null) { Render(e.Graphics, width); return; }
                Modern.Smooth(e.Graphics);
                Modern.Fill(e.Graphics, new RectangleF(width * 0.08f, width * 0.08f, width * 0.84f, width * 0.84f), width * 0.14f, Modern.Field);
                Modern.Line(e.Graphics, new RectangleF(width * 0.08f, width * 0.08f, width * 0.84f, width * 0.84f), width * 0.14f, Modern.Edge, 1.5f);
                using var letter = Theme.Body(width * 0.4f, true);
                Avatar.Draw(e.Graphics, now, name, root, width * 0.12f, width * 0.12f, width * 0.76f, true, Modern.Edge, letter, c => c);
            };
            _view.MouseDown += (_, e) => { _from = e.Location; _view.Focus(); };
            _view.MouseMove += (_, e) =>
            {
                if (e.Button != MouseButtons.Left || _image == null) return;
                _x += (e.X - _from.X) / (float)width; _y += (e.Y - _from.Y) / (float)width; _from = e.Location;
                Bound();
            };
            _view.MouseWheel += (_, e) => { if (_image == null) return; float to = Math.Clamp(_zoom * (e.Delta > 0 ? 1.1f : 1 / 1.1f), 1, 8); _x *= to / _zoom; _y *= to / _zoom; _zoom = to; Bound(); };
            Add(_view);
            var hint = Words("Without a picture of your own, friends see the fighter you play most.", 13, Theme.Muted);
            hint.Margin = new Padding(0, (int)(10 * S), 0, 0);

            Pill("choose", "CHOOSE A PICTURE...", false, () =>
            {
                using var dialog = new OpenFileDialog { Title = "My picture", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (!Take(dialog.FileName)) { Modern.Tell(this, "That picture cannot be used. Try a PNG or JPG file of up to 30 MB."); return; }
                hint.Text = "Move it with the mouse, size it with the wheel.";
            });
            Pill("fighter", "USE MY FIGHTER", false, () => { Pixels = ""; DialogResult = DialogResult.OK; });
            _save = Pill("save", "SAVE", true, () => { Pixels = Convert.ToBase64String(Result()); DialogResult = DialogResult.OK; });
            _save.Enabled = false;
            _save.EnabledChanged += (_, _) => _save.Visible = _save.Enabled;
            _save.Visible = false;   // (nothing chosen yet: a dead button's words cannot be read)
            UiLocale.Attach(this);
        }

        internal bool Take(string path)
        {
            try
            {
                if (new FileInfo(path).Length > 30 << 20) return false;
                using var stream = new MemoryStream(File.ReadAllBytes(path));
                using var image = Image.FromStream(stream);
                if (image.Width < 1 || image.Height < 1 || (long)image.Width * image.Height > 100_000_000) return false;
                if (image.PropertyIdList.Contains(0x112) && image.GetPropertyItem(0x112)?.Value is { Length: > 0 } turned)   // (how the camera was held)
                    image.RotateFlip(turned[0] switch { 2 => RotateFlipType.RotateNoneFlipX, 3 => RotateFlipType.Rotate180FlipNone, 4 => RotateFlipType.RotateNoneFlipY, 5 => RotateFlipType.Rotate90FlipX,
                        6 => RotateFlipType.Rotate90FlipNone, 7 => RotateFlipType.Rotate270FlipX, 8 => RotateFlipType.Rotate270FlipNone, _ => RotateFlipType.RotateNoneFlipNone });
                float less = Math.Min(1, 1600f / Math.Min(image.Width, image.Height));   // (a huge one is moved smoothly too)
                var mine = new Bitmap(Math.Max(1, (int)(image.Width * less)), Math.Max(1, (int)(image.Height * less)), PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(mine)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(image, 0, 0, mine.Width, mine.Height); }
                _image?.Dispose();
                _image = mine;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or ExternalException or OutOfMemoryException) { return false; }
            _zoom = 1; _x = _y = 0;
            _save.Enabled = true;
            Bound();
            return true;
        }

        // (the square is always covered)
        void Bound()
        {
            float least = Math.Min(_image!.Width, _image.Height), w = _image.Width / least * _zoom, h = _image.Height / least * _zoom;
            _x = Math.Clamp(_x, (1 - w) / 2, (w - 1) / 2); _y = Math.Clamp(_y, (1 - h) / 2, (h - 1) / 2);
            _view.Invalidate();
        }

        void Render(Graphics g, float side)
        {
            float least = Math.Min(_image!.Width, _image.Height), w = _image.Width / least * _zoom * side, h = _image.Height / least * _zoom * side;
            g.Clear(Theme.Bg);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var how = new ImageAttributes();
            how.SetWrapMode(WrapMode.TileFlipXY);
            float x = side / 2 + _x * side - w / 2, y = side / 2 + _y * side - h / 2;
            g.DrawImage(_image, new[] { new PointF(x, y), new PointF(x + w, y), new PointF(x, y + h) }, new RectangleF(0, 0, _image.Width, _image.Height), GraphicsUnit.Pixel, how);
        }

        internal byte[] Result()
        {
            using var small = new Bitmap(Pictures.Side, Pictures.Side, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(small)) Render(g, Pictures.Side);
            return Avatar.To565(small);
        }

        protected override void Dispose(bool disposing) { if (disposing) _image?.Dispose(); base.Dispose(disposing); }
    }
}
