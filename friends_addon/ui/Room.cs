// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace OpenSmash.Launcher
{
    /// <summary>How large the launcher is and where: small at first, then as the player left it. The launcher and Friends' own window share it.</summary>
    static class Room
    {
        static string File => Path.Combine(Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_DIR") is { Length: > 0 } d ? d : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenSmashFriends"), "window.txt");

        /// <summary>16:9, in a screen's free part: 960 x 540 of its units, never more than three fifths of it</summary>
        public static Size First(Rectangle free, float scale)
        {
            double w = Math.Min(960 * scale, Math.Min(free.Width * .6, free.Height * .6 * 16 / 9));
            return new Size((int)Math.Round(w), (int)Math.Round(w * 9 / 16));
        }

        /// <summary>the place that was kept, if it still is on a screen; else the first size in the middle</summary>
        public static Rectangle Find(string kept, Rectangle[] screens, Rectangle main, float scale, Size least)
        {
            var n = kept.Split(' ').Select(x => int.TryParse(x, out int v) ? v : int.MinValue).ToArray();
            if (n.Length >= 4 && n.Take(4).All(v => v is > -40000 and < 40000) && n[2] >= least.Width && n[3] >= least.Height)
            {
                var r = new Rectangle(n[0], n[1], n[2], n[3]);
                if (screens.FirstOrDefault(s => { var i = Rectangle.Intersect(s, r); return i.Width >= r.Width * .6 && i.Height >= r.Height * .6; }) is { Width: > 0 } on)
                    if (r.Width <= on.Width && r.Height <= on.Height) return new Rectangle(Math.Clamp(r.X, on.X, on.Right - r.Width), Math.Clamp(r.Y, on.Y, on.Bottom - r.Height), r.Width, r.Height);
            }
            var size = First(main, scale);
            return new Rectangle(main.X + (main.Width - size.Width) / 2, main.Y + (main.Height - size.Height) / 2, size.Width, size.Height);
        }

        public static void Take(Form form)
        {
            string kept = "";
            try { kept = System.IO.File.ReadAllText(File).Trim(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            var main = Screen.PrimaryScreen!;
            form.StartPosition = FormStartPosition.Manual;
            form.Bounds = Find(kept, Screen.AllScreens.Select(s => s.WorkingArea).ToArray(), main.WorkingArea, Theme.MonitorScale(main), form.MinimumSize);
            form.ResizeEnd += (_, _) => Keep(form);
            form.FormClosing += (_, _) => Keep(form);
        }

        // (snapped, maximized or minimized is not a size to come back to)
        static void Keep(Form form)
        {
            if (form.WindowState != FormWindowState.Normal || Math.Abs(form.Width * 9 - form.Height * 16) > 32) return;
            try { Directory.CreateDirectory(Path.GetDirectoryName(File)!); System.IO.File.WriteAllText(File, $"{form.Left} {form.Top} {form.Width} {form.Height}"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
