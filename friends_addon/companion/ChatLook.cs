// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Drawing;
using System.Globalization;

namespace OpenSmash.Launcher
{
    static class ChatLook
    {
        public const int Life = 9000, Entrance = 140, Exit = 220;
        public const int Writing = 6000, Patience = 30000;

        public readonly record struct Settings(
            string Mode, double X, double Y, double Width, double Height, double Opacity);

        public readonly record struct Row(string Who, bool Mine, float TextHeight, long Age);

        public readonly record struct Slot(float Y, float Height, bool Header, float Alpha, float Offset);

        public static readonly Settings Default = new("fade",
            28d / 1920, .56 - 165d / 1080, 520d / 1920, 330d / 1080, .80);

        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        public static Settings Parse(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 256) return Default;
            string[] parts = value.Split('|');
            if (parts.Length != 6 || parts[0] is not ("stay" or "fade")) return Default;
            Span<double> numbers = stackalloc double[5];
            for (int i = 0; i < numbers.Length; i++)
                if (!double.TryParse(parts[i + 1], NumberStyles.Float, Invariant, out numbers[i]) ||
                    !double.IsFinite(numbers[i])) return Default;
            if (numbers[2] <= 0 || numbers[3] <= 0) return Default;
            return Clamp(new Settings(parts[0], numbers[0], numbers[1],
                numbers[2], numbers[3], numbers[4]));
        }

        public static Settings Clamp(Settings value)
        {
            if (value.Mode is not ("stay" or "fade") ||
                !double.IsFinite(value.X) || !double.IsFinite(value.Y) ||
                !double.IsFinite(value.Width) || !double.IsFinite(value.Height) ||
                !double.IsFinite(value.Opacity) || value.Width <= 0 || value.Height <= 0)
                return Default;
            double width = Math.Min(.70, value.Width);
            double height = Math.Min(.70, value.Height);
            return new Settings(value.Mode,
                Math.Clamp(value.X, 0, 1 - width),
                Math.Clamp(value.Y, 0, 1 - height),
                width, height, Math.Clamp(value.Opacity, .15, 1));
        }

        public static string Format(Settings value)
        {
            var v = Clamp(value);
            return string.Create(Invariant,
                $"{v.Mode}|{v.X:R}|{v.Y:R}|{v.Width:R}|{v.Height:R}|{v.Opacity:R}");
        }

        static void Limits(Rectangle area, out int minW, out int minH, out int maxW, out int maxH)
        {
            if (area.Width < 1 || area.Height < 1)
                throw new ArgumentOutOfRangeException(nameof(area));
            double scale = area.Height / 1080d;
            maxW = Math.Max(1, (int)Math.Floor(area.Width * .70));
            maxH = Math.Max(1, (int)Math.Floor(area.Height * .70));
            minW = Math.Min(maxW, Math.Max(1, (int)Math.Ceiling(280 * scale)));
            minH = Math.Min(maxH, Math.Max(1, (int)Math.Ceiling(160 * scale)));
        }

        static int Pixels(double fraction, int extent) =>
            (int)Math.Round(fraction * extent, MidpointRounding.AwayFromZero);

        public static Rectangle Bounds(Settings value, Rectangle area)
        {
            Limits(area, out int minW, out int minH, out int maxW, out int maxH);
            var v = Clamp(value);
            int w = Math.Clamp(Pixels(v.Width, area.Width), minW, maxW);
            int h = Math.Clamp(Pixels(v.Height, area.Height), minH, maxH);
            int x = Math.Clamp(Pixels(v.X, area.Width), 0, area.Width - w);
            int y = Math.Clamp(Pixels(v.Y, area.Height), 0, area.Height - h);
            return new Rectangle(area.Left + x, area.Top + y, w, h);
        }

        public static Settings FromBounds(Settings value, Rectangle bounds, Rectangle area)
        {
            Limits(area, out int minW, out int minH, out int maxW, out int maxH);
            int w = Math.Clamp(bounds.Width, minW, maxW);
            int h = Math.Clamp(bounds.Height, minH, maxH);
            int x = Math.Clamp(bounds.X - area.X, 0, area.Width - w);
            int y = Math.Clamp(bounds.Y - area.Y, 0, area.Height - h);
            return Clamp(value with
            {
                X = x / (double)area.Width,
                Y = y / (double)area.Height,
                Width = w / (double)area.Width,
                Height = h / (double)area.Height
            });
        }

        // Edges are 1 left, 2 right, 4 top and 8 bottom. 16 moves the whole panel.
        public static Rectangle Drag(Rectangle start, Rectangle area, int dx, int dy, int edges)
        {
            Limits(area, out int minW, out int minH, out int maxW, out int maxH);
            int w = Math.Clamp(start.Width, minW, maxW);
            int h = Math.Clamp(start.Height, minH, maxH);
            int left = Math.Clamp(start.Left, area.Left, area.Right - w);
            int top = Math.Clamp(start.Top, area.Top, area.Bottom - h);
            int right = left + w, bottom = top + h;

            static int Shift(int origin, int delta, int min, int max) =>
                (int)Math.Clamp((long)origin + delta, min, max);

            if (edges == 16)
                return new Rectangle(Shift(left, dx, area.Left, area.Right - w),
                    Shift(top, dy, area.Top, area.Bottom - h), w, h);

            if ((edges & 1) != 0)
                left = Shift(left, dx, Math.Max(area.Left, right - maxW), right - minW);
            else if ((edges & 2) != 0)
                right = Shift(right, dx, left + minW, Math.Min(area.Right, left + maxW));
            if ((edges & 4) != 0)
                top = Shift(top, dy, Math.Max(area.Top, bottom - maxH), bottom - minH);
            else if ((edges & 8) != 0)
                bottom = Shift(bottom, dy, top + minH, Math.Min(area.Bottom, top + maxH));
            return Rectangle.FromLTRB(left, top, right, bottom);
        }

        public static float TextOpacity(float background) =>
            .60f + .40f * Math.Clamp((background - .15f) / .85f, 0, 1);

        public static float Enter(long age) => Math.Clamp(age / (float)Entrance, 0, 1);

        public static float Opacity(long age, bool temporary)
        {
            if (age < Entrance) return Enter(age);
            if (!temporary || age <= Life) return 1;
            if (age >= Life + Exit) return 0;
            return 1 - (age - Life) / (float)Exit;
        }

        public static bool Expired(long age, bool stay, bool note) =>
            (!stay || note) && age >= Life + Exit;

        public static bool NeedsFrame(long age, bool temporary) =>
            age >= 0 && (age < Entrance || temporary && age >= Life && age < Life + Exit);

        public static bool NeedsFrame(ReadOnlySpan<Row> rows, bool stay, bool writing)
        {
            if (writing) return true;
            foreach (var row in rows)
                if (NeedsFrame(row.Age, !stay || row.Who.Length == 0)) return true;
            return false;
        }

        public static int IdleDelay(long untilFade)
        {
            // Align a quiet timer with the next fade without polling at animation speed.
            if (untilFade >= 250 && untilFade < 500) return (int)untilFade;
            return 250;
        }

        public static float Offset(long age)
        {
            float t = Enter(age) - 1;
            return -12 * (2.35f * t * t * t + 1.35f * t * t);
        }

        public static float Dot(long age, int index)
        {
            float phase = (age % 1050) / 1050f - index * .15f;
            return .5f + .5f * MathF.Sin(phase * 2 * MathF.PI);
        }

        static float Smooth(float t) => t * t * (3 - 2 * t);

        static float Space(Row row, bool stay)
        {
            float enter = Enter(row.Age);
            if (enter < 1) return 1 - MathF.Pow(1 - enter, 3);
            return Smooth(Opacity(row.Age, !stay || row.Who.Length == 0));
        }

        public static bool Grouped(Row older, Row newer) =>
            older.Who.Length != 0 && older.Who == newer.Who && older.Mine == newer.Mine;

        static float Body(Row row) =>
            row.Who.Length == 0 ? Math.Max(18, row.TextHeight) + 10 : Math.Max(22, row.TextHeight) + 12;

        // Rows are chronological. Coordinates and text heights are in 1080p design pixels.
        // The first visible row of a group always owns its portrait, even when history is clipped.
        public static int Layout(ReadOnlySpan<Row> rows, Span<Slot> slots, float height, bool stay)
        {
            if (slots.Length < rows.Length) throw new ArgumentException("Too few slots.", nameof(slots));
            slots[..rows.Length].Clear();
            if (height <= 0 || rows.Length == 0) return rows.Length;

            int first = rows.Length;
            float used = 0;
            for (int i = rows.Length - 1; i >= 0; i--)
            {
                Row row = rows[i];
                float space = Space(row, stay);
                bool join = i + 1 < rows.Length && Grouped(row, rows[i + 1]);
                float gap = i == rows.Length - 1 ? 0 : join ? 3 : 7;
                float header = row.Who.Length == 0 ? 0 : 19;
                float extra = (Body(row) + header + gap) * space;
                if (join) extra -= 19 * Space(rows[i + 1], stay);

                if (first != rows.Length && used + extra > height + .01f) break;
                first = i;
                used += extra;
                if (used >= height) break;
            }

            float cursor = height;
            for (int i = rows.Length - 1; i >= first; i--)
            {
                Row row = rows[i];
                bool header = row.Who.Length != 0 && (i == first || !Grouped(rows[i - 1], row));
                float full = Body(row) + (header ? 19 : 0);
                float space = Space(row, stay);
                float gap = i == rows.Length - 1 ? 0 : Grouped(row, rows[i + 1]) ? 3 : 7;

                // A single oversized message keeps its heading and the start of its text visible.
                if (i == first) full = Math.Min(full, Math.Max(0, cursor - gap * space));
                cursor -= gap * space;
                float y = cursor - full * space;
                slots[i] = new Slot(y, full, header,
                    Opacity(row.Age, !stay || row.Who.Length == 0), Offset(row.Age));
                cursor = y;
            }
            return first;
        }
    }
}
