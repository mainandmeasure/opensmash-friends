// SPDX-License-Identifier: GPL-3.0-or-later
// Perspective projection of the logo's extruded ring and play prism for the startup scene.
using System.Drawing;
using System.Drawing.Drawing2D;

namespace OpenSmash.Launcher;

static partial class LogoArtwork
{
    public static void DrawCinematic(Graphics g, RectangleF bounds, float yawDegrees, float wordOpacity, float opacity, float markShift, float markScale)
    {
        var saved = g.Save();
        float scale = Math.Min(bounds.Width / 1200f, bounds.Height / 320f);
        g.TranslateTransform(bounds.X + (bounds.Width - 1200 * scale) / 2, bounds.Y + (bounds.Height - 320 * scale) / 2);
        g.ScaleTransform(scale, scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var mark = g.Save();
        g.TranslateTransform(148.5f + markShift, 144.5f);
        g.ScaleTransform(markScale, markScale);
        g.TranslateTransform(-148.5f, -144.5f);
        DrawMark3D(g, yawDegrees, opacity);
        g.Restore(mark);
        float words = Math.Clamp(wordOpacity * opacity, 0, 1);
        if (words > 0)
        {
            for (int depth = 5; depth >= 1; depth--)
            {
                var layer = g.Save();
                g.TranslateTransform(-depth * 1.2f, depth * 1.7f);
                Name(g, 1, 300, Color.FromArgb((int)(words * 42), 18, 12, 44), Color.FromArgb((int)(words * 55), 79, 19, 63));
                g.Restore(layer);
            }
            Name(g, 1, 300, Color.FromArgb((int)(words * 255), Ivory), Color.FromArgb((int)(words * 255), Coral));
        }
        g.Restore(saved);
    }

    static PointF Project(float x, float y, float z, float yaw)
    {
        float rad = yaw * MathF.PI / 180f, c = MathF.Cos(rad), s = MathF.Sin(rad);
        float px = x - 148.5f, py = y - 144.5f;
        float turnedX = px * c + z * s, turnedZ = z * c - px * s;
        float tiltedY = py * .977f - turnedZ * .213f;
        float tiltedZ = py * .213f + turnedZ * .977f;
        float perspective = 610f / (610f - tiltedZ);
        return new PointF(148.5f + turnedX * perspective, 144.5f + tiltedY * perspective);
    }

    static void DrawMark3D(Graphics g, float yaw, float opacity)
    {
        int alpha = (int)(255 * Math.Clamp(opacity, 0, 1));
        if (alpha == 0) return;
        using var back = new SolidBrush(Color.FromArgb(alpha, 88, 33, 69));
        using var edge = new SolidBrush(Color.FromArgb(alpha, 156, 45, 77));
        using var front = new SolidBrush(Color.FromArgb(alpha, Coral));
        using var cyan = new SolidBrush(Color.FromArgb(alpha, Cyan));
        using var triangleSide = new SolidBrush(Color.FromArgb(alpha, 96, 128, 151));
        using var ivory = new SolidBrush(Color.FromArgb(alpha, Ivory));
        const int segments = 72;
        PointF Ring(float radius, float degree, float z)
        {
            float a = degree * MathF.PI / 180f;
            return Project(148.5f + radius * MathF.Cos(a), 144.5f + radius * MathF.Sin(a), z, yaw);
        }
        PointF[] Ribbon(float outer, float outerZ, float inner, float innerZ, float start, float sweep, int count)
        {
            var points = new PointF[(count + 1) * 2];
            for (int i = 0; i <= count; i++)
            {
                float a = start + sweep * i / count;
                points[i] = Ring(outer, a, outerZ);
                points[points.Length - 1 - i] = Ring(inner, a, innerZ);
            }
            return points;
        }
        g.FillPolygon(back, Ribbon(127, -18, 98, -18, 54, 292, segments));
        g.FillPolygon(edge, Ribbon(127, -18, 127, 18, 54, 292, segments));
        g.FillPolygon(back, Ribbon(98, -18, 98, 18, 54, 292, segments));
        g.FillPolygon(front, Ribbon(127, 18, 98, 18, 54, 292, segments));
        foreach (float a in new[] { 54f, 346f })
            g.FillPolygon(edge, new[] { Ring(127, a, -18), Ring(98, a, -18), Ring(98, a, 18), Ring(127, a, 18) });
        g.FillPolygon(cyan, Ribbon(107, 19, 93, 19, 207, 73, 24));
        PointF[] face = { Project(110, 91, 21, yaw), Project(201, 145.5f, 21, yaw), Project(110, 200, 21, yaw) };
        PointF[] rear = { Project(110, 91, -18, yaw), Project(201, 145.5f, -18, yaw), Project(110, 200, -18, yaw) };
        for (int i = 0; i < 3; i++)
        {
            int next = (i + 1) % 3;
            g.FillPolygon(triangleSide, new[] { rear[i], rear[next], face[next], face[i] });
        }
        g.FillPolygon(ivory, face);
    }
}
