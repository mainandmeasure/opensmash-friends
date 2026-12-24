// SPDX-License-Identifier: GPL-3.0-or-later
// What friends do, in a color and in words, and the pictures of their games.
#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    static class Mood
    {
        static readonly Color Blue = Color.FromArgb(255, 98, 196, 240);
        public static Color Of(int place) => place switch { 0 => Theme.Ready, 1 => Blue, 2 => Mix(Blue, Theme.Dim, .45f), _ => Theme.Dim };
        public static Color Mix(Color a, Color b, float t) => Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        public static readonly string[] Parts = { "IN GAME", "ONLINE", "ONLINE", "OFFLINE" };

        /// <summary>the line under a name</summary>
        public static string Line(FriendRow r)
        {
            string text = r.Game.Length > 0 ? r.Doing.Length > 0 ? r.Game + "  ·  " + r.Doing : r.Game : r.Place == 3 ? r.LastOnline.Length > 0 ? r.LastOnline : "Offline" : r.Doing;
            if (r.Place != 0 || r.Since == default) return text;
            var d = DateTime.UtcNow - r.Since.ToUniversalTime();
            return d.TotalMinutes < 1 ? text + "  ·  just started" : text + "  ·  " + (d.TotalHours < 1 ? (int)d.TotalMinutes + " min" : (int)d.TotalHours + " h " + d.Minutes + " min");
        }
    }

    /// <summary>pictures of games, made small once</summary>
    static class GameArt
    {
        static readonly Dictionary<string, Bitmap?> _all = new();
        public static Bitmap? Get(string file)
        {
            if (file.Length == 0) return null;
            if (_all.TryGetValue(file, out var known)) return known;
            Bitmap? image = null;
            try
            {
                if (new FileInfo(file).Length < 4 << 20)
                {
                    using var stream = new MemoryStream(File.ReadAllBytes(file));
                    using var whole = Image.FromStream(stream);
                    if (whole.Width is > 40 and <= 4096 && whole.Height is > 20 and <= 4096)
                    {
                        image = new Bitmap(460, Math.Clamp(460 * whole.Height / whole.Width, 100, 460), PixelFormat.Format32bppPArgb);
                        using var g = Graphics.FromImage(image);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(whole, 0, 0, image.Width, image.Height);
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException) { }
            if (_all.Count > 60) { foreach (var b in _all.Values) b?.Dispose(); _all.Clear(); }
            return _all[file] = image;
        }
    }
}
