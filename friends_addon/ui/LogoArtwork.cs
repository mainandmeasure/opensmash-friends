// SPDX-License-Identifier: GPL-3.0-or-later
// Original Lumina Play wordmark. Drawn as vectors so the splash stays sharp at every DPI.
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace OpenSmash.Launcher;

static partial class LogoArtwork
{
    static readonly Color Ivory = Color.FromArgb(248, 248, 244);
    static readonly Color Coral = Color.FromArgb(255, 91, 88);
    static readonly Color Cyan = Color.FromArgb(94, 219, 231);

    public static void Draw(Graphics g, RectangleF bounds, int option = 1, float opacity = 1)
    {
        var saved = g.Save();
        int alpha = (int)(255 * Math.Clamp(opacity, 0, 1));
        Color whiteInk = Color.FromArgb(alpha, Ivory), coralInk = Color.FromArgb(alpha, Coral), cyanInk = Color.FromArgb(alpha, Cyan);
        float scale = Math.Min(bounds.Width / 1200f, bounds.Height / 320f);
        g.TranslateTransform(bounds.X + (bounds.Width - 1200 * scale) / 2, bounds.Y + (bounds.Height - 320 * scale) / 2);
        g.ScaleTransform(scale, scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        float x;
        if (option == 1)
        {
            FlatEmblem(g, whiteInk, coralInk, cyanInk);
            x = 300;
        }
        else if (option == 2)
        {
            using var main = new Pen(coralInk, 35) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            using var accent = new Pen(cyanInk, 11) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var path = new GraphicsPath();
            path.AddBezier(218, 54, 143, 31, 79, 82, 72, 169);
            path.AddBezier(72, 169, 62, 244, 137, 262, 229, 247);
            g.DrawPath(main, path);
            g.DrawArc(accent, 55, 48, 198, 200, 193, 79);
            using var white = new SolidBrush(whiteInk);
            g.FillPolygon(white, new[] { new PointF(137, 107), new PointF(137, 197), new PointF(211, 152) });
            x = 300;
        }
        else
        {
            x = 34;
        }

        Name(g, option, x, whiteInk, coralInk);
        if (option == 3)
        {
            using var coral = new SolidBrush(coralInk);
            using var line = new Pen(cyanInk, 7) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(line, 54, 266, 1100, 266);
            g.FillPolygon(coral, new[] { new PointF(1090, 248), new PointF(1090, 284), new PointF(1146, 266) });
        }
        g.Restore(saved);
    }

    static void Name(Graphics g, int option, float x, Color whiteInk, Color coralInk)
    {
        using var white = new SolidBrush(whiteInk);
        using var coral = new SolidBrush(coralInk);
        using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
        using var font = new Font("Segoe UI Variable Display", option == 3 ? 172 : 151, FontStyle.Bold, GraphicsUnit.Pixel);
        float y = option == 3 ? 27 : 50;
        g.DrawString("Lumina", font, white, x, y, format);
        float first = g.MeasureString("Lumina", font, 1600, format).Width;
        g.DrawString("Play", font, coral, x + first + 14, y, format);
    }

    static void FlatEmblem(Graphics g, Color whiteInk, Color coralInk, Color cyanInk)
    {
        using var main = new Pen(coralInk, 29) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var accent = new Pen(cyanInk, 14) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var white = new SolidBrush(whiteInk);
        g.DrawArc(main, 36, 32, 225, 225, 54, 292);
        g.DrawArc(accent, 49, 45, 199, 199, 207, 73);
        g.FillPolygon(white, new[] { new PointF(110, 91), new PointF(110, 200), new PointF(201, 145.5f) });
    }

    public static void DrawEmblem(Graphics g, RectangleF bounds, float opacity = 1) =>
        DrawEmblemRotated(g, bounds, 0f, opacity);

    /// <summary>Draws the coral/cyan ring + white play triangle rotated cleanly around the ring's exact geometric center (zero wobble).</summary>
    public static void DrawEmblemRotated(Graphics g, RectangleF bounds, float angleDegrees, float opacity = 1)
    {
        var saved = g.Save();
        float scale = Math.Min(bounds.Width, bounds.Height) / 300f;
        float cx = bounds.X + bounds.Width / 2f;
        float cy = bounds.Y + bounds.Height / 2f;
        g.TranslateTransform(cx, cy);
        if (MathF.Abs(angleDegrees) > 0.001f) g.RotateTransform(angleDegrees);
        g.ScaleTransform(scale, scale);
        g.TranslateTransform(-148.5f, -144.5f);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int alpha = (int)(255 * Math.Clamp(opacity, 0, 1));
        FlatEmblem(g, Color.FromArgb(alpha, Ivory), Color.FromArgb(alpha, Coral), Color.FromArgb(alpha, Cyan));
        g.Restore(saved);
    }

    static readonly System.Collections.Generic.Dictionary<(int WidthPx, bool Dark), Bitmap> WordmarkCache = new();

    /// <summary>Draws the Lumina Play header wordmark without the circular icon, matching the final docked intro frame (cached for 0.03ms blit).</summary>
    public static void DrawWordmark(Graphics g, float x, float y, float targetWidth, float opacity = 1, bool dark = true)
    {
        int alpha = (int)(255 * Math.Clamp(opacity, 0, 1));
        if (alpha <= 0 || targetWidth < 8f) return;
        int wPx = Math.Clamp((int)MathF.Round(targetWidth), 32, 900);
        var key = (wPx, dark);
        if (!WordmarkCache.TryGetValue(key, out var cached))
        {
            if (WordmarkCache.Count > 16)
            {
                foreach (var old in WordmarkCache.Values) old.Dispose();
                WordmarkCache.Clear();
            }
            int pad = 6;
            float fontPx = Math.Max(10f, wPx * 0.215f);
            int bmpH = Math.Max(20, (int)MathF.Ceiling(fontPx * 1.45f) + pad * 2);
            int bmpW = wPx + pad * 2;
            cached = new Bitmap(bmpW, bmpH, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var cg = Graphics.FromImage(cached))
            {
                cg.SmoothingMode = SmoothingMode.AntiAlias;
                cg.CompositingQuality = CompositingQuality.HighSpeed;
                cg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
                format.FormatFlags |= StringFormatFlags.NoWrap;
                using var font = new Font("Segoe UI Variable Display", fontPx, FontStyle.Bold, GraphicsUnit.Pixel);
                float luminaW = cg.MeasureString("Lumina", font, 2000, format).Width;
                float playW = cg.MeasureString("Play", font, 2000, format).Width;
                float gap = fontPx * 0.10f;
                float naturalW = luminaW + gap + playW;
                float fit = naturalW > 1f ? wPx / naturalW : 1f;
                cg.TranslateTransform(pad, pad);
                cg.ScaleTransform(fit, fit);

                using (var glowCyan = new SolidBrush(Color.FromArgb((int)(255 * (dark ? 0.26f : 0.14f)), Cyan)))
                using (var glowCoral = new SolidBrush(Color.FromArgb((int)(255 * (dark ? 0.30f : 0.16f)), Coral)))
                using (var shadow = new SolidBrush(Color.FromArgb((int)(255 * 0.42f), 8, 12, 24)))
                {
                    cg.DrawString("Lumina", font, glowCyan, -1.2f, 0f, format);
                    cg.DrawString("Play", font, glowCoral, luminaW + gap + 1.2f, 0f, format);
                    cg.DrawString("Lumina", font, shadow, 0f, 1.8f, format);
                    cg.DrawString("Play", font, shadow, luminaW + gap, 1.8f, format);
                }

                Color firstInk = dark ? Ivory : Color.FromArgb(255, 28, 34, 46);
                using var firstBrush = new SolidBrush(firstInk);
                using var secondBrush = new SolidBrush(Coral);
                cg.DrawString("Lumina", font, firstBrush, 0f, 0f, format);
                cg.DrawString("Play", font, secondBrush, luminaW + gap, 0f, format);
            }
            WordmarkCache[key] = cached;
        }

        if (alpha >= 254)
        {
            g.DrawImageUnscaled(cached, (int)MathF.Round(x - 6), (int)MathF.Round(y - 6));
        }
        else
        {
            using var how = new System.Drawing.Imaging.ImageAttributes();
            how.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = opacity });
            g.DrawImage(cached, new Rectangle((int)MathF.Round(x - 6), (int)MathF.Round(y - 6), cached.Width, cached.Height),
                0, 0, cached.Width, cached.Height, GraphicsUnit.Pixel, how);
        }
    }
}
