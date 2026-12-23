// SPDX-License-Identifier: GPL-3.0-or-later
// The list on the FRIENDS page: who is in a game, online and offline, each part under its name, as on Steam. A friend whose
// status changes slides to the new place and lights up for a moment; a game shows its picture. It moves only while it is seen.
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

    sealed partial class FriendsPage
    {
        // a row, or the name of a part, and where it belongs in the whole list (in the page's units)
        readonly record struct Slot(FriendRow? Row, string Head, int Place, float Y, float H);
        sealed class Card { public float Y, H, Alpha, Glow; public int Place; }

        const float Gap = 6;
        readonly Dictionary<string, Card> _cards = new();
        readonly System.Windows.Forms.Timer _motion = new();
        long _painted, _stepped;
        bool _settled = true;
        Rectangle _area;   // of the list, in the window's pixels
        static bool Still => !SystemInformation.UIEffectsEnabled;   // (Windows is set to show no animations)

        float High(FriendRow r) => _tab != 0 ? 52 : r.Place switch { 0 => 82, 3 => 52, _ => 64 };

        List<Slot> Lay(List<FriendRow> rows)
        {
            var all = new List<Slot>();
            float y = 0;
            string part = "";
            foreach (var r in rows)
            {
                string head = Mood.Parts[Math.Clamp(r.Place, 0, 3)];
                if (_tab == 0 && head != part)
                {
                    all.Add(new(null, head + "  " + rows.Count(o => Mood.Parts[Math.Clamp(o.Place, 0, 3)] == head), r.Place, y, 26));
                    y += 26;
                    part = head;
                }
                float h = High(r);
                all.Add(new(r, "", r.Place, y, h));
                y += h;
            }
            return all;
        }

        static Slot Of(List<Slot> all, FriendRow row) => all.FirstOrDefault(a => ReferenceEquals(a.Row, row));
        bool Shown(Slot a) => a.Row != null && a.Y >= _scroll - 1 && a.Y + a.H - Gap <= _scroll + ListH + 1;

        /// <summary>the least scrolling that shows a row whole, and the part's name above the first one of it</summary>
        void Reveal(List<Slot> all, FriendRow row)
        {
            var a = Of(all, row);
            if (a.Row == null) return;
            int i = all.IndexOf(a);
            float top = i > 0 && all[i - 1].Row == null ? all[i - 1].Y : a.Y;
            if (top < _scroll) _scroll = top;
            else if (a.Y + a.H - Gap > _scroll + ListH) _scroll = a.Y + a.H - Gap - ListH;
        }

        /// <summary>one step of the movement; true while something still moves</summary>
        bool Step(List<Slot> all)
        {
            long now = Environment.TickCount64;
            float dt = Math.Clamp((now - _stepped) / 1000f, 0, .05f);
            _stepped = now;
            bool first = _cards.Count == 0 || now - _painted > 1500 || Still;   // (the page was not on the screen: it does not catch up)
            _painted = now;
            bool moving = false;
            var here = new HashSet<string>();
            foreach (var a in all)
            {
                string key = a.Row is { } r ? "r" + Who(r) : "h" + Mood.Parts[Math.Clamp(a.Place, 0, 3)];
                here.Add(key);
                if (!_cards.TryGetValue(key, out var c)) _cards[key] = c = new Card { Y = a.Y, H = a.H, Alpha = first ? 1 : 0, Place = a.Place, Glow = 0 };
                if (first) { (c.Y, c.H, c.Alpha, c.Glow, c.Place) = (a.Y, a.H, 1, 0, a.Place); continue; }
                if (c.Place != a.Place) { if (a.Place < c.Place && a.Row != null) c.Glow = 1; c.Place = a.Place; }
                float ease = 1 - MathF.Exp(-dt * 9);
                c.Y += (a.Y - c.Y) * ease; c.H += (a.H - c.H) * ease; c.Alpha += (1 - c.Alpha) * ease;
                if (Math.Abs(a.Y - c.Y) < .3f && Math.Abs(a.H - c.H) < .3f) (c.Y, c.H) = (a.Y, a.H); else moving = true;
                if (c.Alpha > .99f) c.Alpha = 1; else moving = true;
                if (c.Glow > 0) { c.Glow = Math.Max(0, c.Glow - dt / 1.8f); moving = true; }
            }
            foreach (var gone in _cards.Keys.Where(k => !here.Contains(k)).ToList()) _cards.Remove(gone);
            return moving;
        }

        // While something moves: about 60 pictures a second of the list alone. When only the light of those in a game breathes: 12.
        void Move(bool moving, bool lively)
        {
            _settled = !moving;
            bool run = moving || lively && !Still && Form.ActiveForm == _h.Window && !_link.View.Playing;
            if (!run) { _motion.Stop(); return; }
            int every = moving ? 15 : 80;
            if (_motion.Interval != every) _motion.Interval = every;
            if (!_motion.Enabled) _motion.Start();
        }
        void Moved()
        {
            if (Environment.TickCount64 - _painted > 1000 || _h.Window.IsDisposed || _h.Window.WindowState == FormWindowState.Minimized) { _motion.Stop(); return; }
            _h.Window.Invalidate(_area);
        }

        void PaintList(Graphics g, FriendsView v, List<Slot> all, float x, float y, float w)
        {
            float s = _s, high = ListH * s;
            bool moving = Step(all), lively = false;
            _area = Rectangle.Ceiling(new RectangleF(x - 4 * s, y + _dy - 4 * s, w + 20 * s, high + 8 * s));
            var state = g.Save();
            g.SetClip(new RectangleF(x - 3 * s, y - 2 * s, w + 6 * s, high + 2 * s), CombineMode.Intersect);
            // (those on their way to another part are drawn over the others)
            foreach (var a in all.OrderBy(a => a.Row != null && _cards.TryGetValue("r" + Who(a.Row), out var c) && c.Glow > 0 ? 1 : 0))
            {
                var c = _cards[a.Row is { } r ? "r" + Who(r) : "h" + Mood.Parts[Math.Clamp(a.Place, 0, 3)]];
                float top = y + (c.Y - _scroll) * s, tall = (c.H - (a.Row == null ? 0 : Gap)) * s;
                if (top + tall < y - 2 * s || top > y + high) continue;
                if (a.Row == null) PartName(g, a, c, x, top, w, tall);
                else { Row(g, v, a.Row, c, x, top, w, tall, y, y + high); lively |= a.Place == 0 && _tab == 0; }
            }
            g.Restore(state);
            Move(moving, lively);
        }

        void PartName(Graphics g, Slot a, Card c, float x, float y, float w, float h)
        {
            float s = _s;
            Color ink = Fade(Mood.Of(a.Place == 2 ? 1 : a.Place), c.Alpha);
            float used = Theme.Label(g, a.Head, _h.FM(12 * s, true), ink, x + 2 * s, y, h - 4 * s, 1 * s);
            using var line = new Pen(Fade(Theme.Line, c.Alpha), Math.Max(1, s));
            g.DrawLine(line, x + used + 16 * s, y + h / 2 - 2 * s, x + w, y + h / 2 - 2 * s);
        }

        Color Fade(Color c, float alpha) => _h.A(Color.FromArgb((int)(c.A * Math.Clamp(alpha, 0, 1)), c));

        void Row(Graphics g, FriendsView v, FriendRow r, Card c, float x, float y, float w, float tall, float from, float to)
        {
            float s = _s, mid = y + tall / 2;
            string id = For("fr:row", r);
            bool sel = Who(r) == _chosen, hot = _h.Hover == id, big = _tab == 0;
            Color A(Color ink) => Fade(ink, c.Alpha);
            void Press(string what, float px, float py, float pw, float ph) { float t = Math.Max(py, from), b = Math.Min(py + ph, to); if (b > t) Hit(what, px, t, pw, b - t); }
            Color mood = big ? Mood.Of(r.Place) : r.Away ? Theme.Warn : r.Up ? Theme.Ready : Theme.Dim, plate = sel ? Theme.Bg3 : Theme.Bg2;
            float breath = big && r.Place == 0 && !Still ? .5f + .5f * MathF.Sin(Environment.TickCount64 % 100000 / 1000f * 2.2f) : .5f;
            using (var p = Theme.Para(x, y, w, tall, 8 * s))
            {
                using (var b = new SolidBrush(A(plate))) g.FillPath(b, p);
                if (big && r.Place < 3)
                {
                    var keep = g.Save();
                    g.SetClip(p, CombineMode.Intersect);
                    if (r.Place == 0 && GameArt.Get(r.Art) is { } art) Picture(g, art, plate, x, y, w, tall, c.Alpha, sel || hot);
                    // the light that comes from their picture
                    float reach = w * (r.Place == 0 ? .62f : .38f);
                    using var light = new LinearGradientBrush(new RectangleF(x - 1, y, reach + 2, tall), A(Color.FromArgb(r.Place == 0 ? 46 + (int)(22 * breath) : r.Place == 1 ? 30 : 14, mood)), A(Color.FromArgb(0, mood)), LinearGradientMode.Horizontal);
                    g.FillRectangle(light, x, y, reach, tall);
                    g.Restore(keep);
                }
                if (c.Glow > 0) using (var flash = new SolidBrush(A(Color.FromArgb((int)(110 * c.Glow * c.Glow), mood)))) g.FillPath(flash, p);
                using var pen = new Pen(A(sel || hot ? Theme.Accent : c.Glow > 0 ? Mood.Mix(Theme.Line, mood, c.Glow) : big && r.Place == 0 ? Mood.Mix(Theme.Line, mood, .45f) : Theme.Line), Math.Max(1, s));
                g.DrawPath(pen, p);
            }
            float face = tall - 10 * s, nameX = x + (big ? 34 * s + face : 20 * s);
            if (big)
            {
                float fx = x + 14 * s, fy = y + 5 * s;
                Avatar.Draw(g, r.Picture, r.Name, v.Root, fx, fy, face, r.Place < 3, r.Place == 0 ? Mood.Mix(Theme.Ready, Color.White, .25f * breath) : r.Place < 3 ? mood : Theme.Line, _h.FB(face * 0.5f, true), A);
                using var bar = new SolidBrush(A(r.Place < 3 ? mood : Theme.Line));   // (Steam's bar beside the picture)
                g.FillRectangle(bar, fx + face + 5 * s, fy + 3 * s, 4 * s, face - 6 * s);
            }
            Press(id, x, y, w, tall);

            // the right end, one under the other: what waits for an answer, their reports, their Steam account
            var ends = new List<(string Text, Color Ink, string Id)>();
            if (_tab == 3 && r.State.Length > 0) ends.Add((r.State, mood, ""));
            if (big && r.State == "CHECKING") ends.Add(("CHECKING", Theme.Dim, ""));
            if (big && r.Unread > 0) ends.Add((r.Unread == 1 ? "1 NEW MESSAGE" : r.Unread + " NEW MESSAGES", Theme.Accent, For("fr:chat", r)));
            if (big && r.Report.Length > 0 && (sel || r.ReportBad)) ends.Add((r.Report, r.ReportBad ? Theme.Warn : r.ReportOpens ? Theme.Ready : Theme.Dim, r.ReportOpens ? For("fr:report", r) : ""));
            if (big && r.SteamAsk.Length > 0) ends.Add(("CONFIRM STEAM ACCOUNT", Theme.Accent, For("fr:steamis:" + r.SteamAsk, r)));
            else if (big && r.AddSteam && (sel || hot)) ends.Add(("ADD ON STEAM", Theme.Accent, For("fr:steamadd", r)));
            float line = 22 * s;
            int fit = Math.Max(1, (int)((tall + 4 * s) / line));
            if (ends.Count > fit) ends.RemoveRange(fit, ends.Count - fit);
            float right = ends.Count == 0 ? 0 : ends.Max(e => Theme.TextWidth(g, e.Text, _h.FM(12 * s, true), 1 * s)) + 16 * s;

            var nameFont = _h.FB((!big ? 16 : r.Place == 0 ? 22 : r.Place == 3 ? 17 : 20) * s, true);
            float room = x + w - 20 * s - right - nameX;
            string name = FriendWords.Fit(g, (r.Favorite ? "★ " : "") + r.Name, nameFont, room);
            if (!big)
            {
                FriendWords.Label(g, name, nameFont, A(Theme.Text), nameX, mid - 19 * s, 20 * s, room);
                FriendWords.Label(g, r.Detail, _h.FM(11 * s), A(Theme.Dim), nameX, mid + 3 * s, 16 * s, room);
            }
            else
            {
                bool three = sel && r.Place < 3;   // (the address and the days together: where there is room)
                float ty = mid - (three ? r.Place == 0 ? 34 : 29 : r.Place == 0 ? 25 : r.Place == 3 ? 21 : 23) * s;
                float nh = (r.Place == 0 ? 28 : r.Place == 3 ? 21 : 24) * s;
                FriendWords.Label(g, name, nameFont, A(r.Place == 0 ? Mood.Mix(Theme.Ready, Color.White, .55f) : r.Place == 3 ? Theme.Muted : Theme.Text), nameX, ty, nh, room);
                var under = _h.FB((r.Place == 0 ? 15 : 13) * s, r.Place == 0);
                FriendWords.Label(g, FriendWords.Fit(g, r.Place == 3 && sel ? r.Detail : Mood.Line(r), under, room), under, A(r.Place == 3 ? Theme.Dim : mood), nameX, ty + nh, 20 * s, room);
                if (three) FriendWords.Label(g, r.Detail, _h.FM(11 * s), A(Theme.Muted), nameX, ty + nh + (r.Place == 0 ? 20 : 18) * s, 14 * s, room);
            }
            float ey = mid - ends.Count * line / 2;
            foreach (var (text, ink, press) in ends)
            {
                if (big)   // (readable over a game's picture; a new message stands out)
                {
                    bool news = press.StartsWith("fr:chat");
                    float tw = Theme.TextWidth(g, text, _h.FM(12 * s, true), 1 * s);
                    using var back = Round(x + w - 28 * s - tw, ey + 1 * s, tw + 16 * s, line - 2 * s, 8 * s);
                    using var under = new SolidBrush(A(news ? Theme.Accent : Color.FromArgb(200, Theme.Bg)));
                    var smooth = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias; g.FillPath(under, back); g.SmoothingMode = smooth;
                    if (news) { Theme.Label(g, text, _h.FM(12 * s, true), A(Theme.Text), x, ey, line, 1 * s, StringAlignment.Far, w - 20 * s); Press(press, x + w - 28 * s - tw, ey, tw + 16 * s, line); ey += line; continue; }
                }
                Theme.Label(g, text, _h.FM(12 * s, true), A(press.Length > 0 && _h.Hover == press ? Theme.Text : ink), x, ey, line, 1 * s, StringAlignment.Far, w - 20 * s);
                if (press.Length > 0) Press(press, x + w - 220 * s, ey, 208 * s, line);
                ey += line;
            }
        }

        // the game's picture at the right end of the card, melting into it; it drifts a little
        void Picture(Graphics g, Bitmap art, Color plate, float x, float y, float w, float tall, float alpha, bool lit)
        {
            float aw = Math.Min(w * .55f, tall * 3.6f), ah = aw * art.Height / art.Width, slack = Math.Max(0, ah - tall);
            float drift = Still ? .4f : .4f + .3f * MathF.Sin(Environment.TickCount64 % 1000000 / 1000f * .35f);
            var at = new RectangleF(x + w - aw, y - slack * drift, aw, ah);
            using var how = new ImageAttributes();
            how.SetColorMatrix(new ColorMatrix { Matrix33 = _h.A(Color.White).A / 255f * alpha * (lit ? .85f : .62f) });
            g.DrawImage(art, new[] { at.Location, new PointF(at.Right, at.Y), new PointF(at.X, at.Bottom) }, new RectangleF(0, 0, art.Width, art.Height), GraphicsUnit.Pixel, how);
            using var melt = new LinearGradientBrush(new RectangleF(at.X - 1, y, aw + 2, tall), Fade(plate, alpha), Fade(Color.FromArgb(0, plate), alpha), LinearGradientMode.Horizontal);
            g.FillRectangle(melt, at.X, y, aw, tall);
        }
    }
}
