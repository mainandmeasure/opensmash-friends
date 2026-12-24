// SPDX-License-Identifier: GPL-3.0-or-later
// HOW IT WORKS: four short pages, shown once by themselves and whenever the button is pressed. Everything is on already; the last
// page says what runs by itself, how it stands on this PC, and has a switch for each. And the SETTINGS tab with all the switches.
#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    sealed partial class FriendsPage
    {
        int _guide;   // the page of the guide that is open: 1 to 4, 0 none
        const int Pages = 4;

        static string RouterStatus(FriendsView v) => !v.Ports ? "Automatic port forwarding is off" : v.Router switch
        {
            "Open" => "Both router ports are open",
            "ByHand" => "Check that your router forwards both ports to this PC",
            "Taken" => "Another device has a port. Let a friend host.",
            "Shared" => "Your internet address is shared. Let a friend host.",
            "None" => "Could not open ports. Turn on UPnP or let a friend host.",
            _ => "Checking your router..."
        };

        /// <summary>BACK and ESC: out of the guide to the list, and from the list out of the page</summary>
        void Leave()
        {
            bool seen = _link.View.GuideSeen;
            if (seen && _guide > 0) _guide = 0;
            else if (!seen && _guide > 1) _guide--;
            else { _h.Back(); return; }
            _h.Redraw();
        }

        void Guide(Graphics g, FriendsView v, float x, float w)
        {
            float s = _s, y = 178 * s, high = 430 * s;
            int step = Math.Clamp(_guide, 1, Pages);
            var (title, text) = step switch
            {
                1 => ("ADD YOUR FRIENDS", "Press COPY MY CODE and paste it to a friend. When they add you, you are on each other's list: one of you is enough.\n\nFrom then on nobody types a code or an address again. INVITE opens a lobby and tells them, JOIN LOBBY takes you into theirs.\n\nYour code holds your IP address: give it to friends only."),
                2 => (v.AutoVoice ? "VOICE CHAT IS ON" : "VOICE CHAT", "It starts by itself with friends in your lobby or arena, and your microphone closes when you leave. Only friends on your list hear you.\n\nIn a fight you hear them from where they are: quieter far away, left or right of you, and higher the closer they get to the edge."),
                3 => ("NEVER LEAVE THE GAME", "Your friends, invites, messages, voice and all settings open over Smash.\n\nWhen a friend invites you, press JOIN on the notification: the game goes there by itself."),
                _ => ("THE REST RUNS BY ITSELF", ""),
            };
            using (var p = Theme.Para(x, y, w, high, 14 * s))
            {
                using (var b = new SolidBrush(_h.A(Theme.Bg2))) g.FillPath(b, p);
                var keep = g.Save();
                g.SetClip(p, CombineMode.Intersect);
                using (var light = new LinearGradientBrush(new RectangleF(x + w * .45f - 1, y, w * .55f + 2, high), Color.FromArgb(0, Theme.Accent), _h.A(Color.FromArgb(46, Theme.Accent)), LinearGradientMode.Horizontal)) g.FillRectangle(light, x + w * .45f, y, w * .55f, high);
                g.Restore(keep);
                using var pen = new Pen(_h.A(Theme.Accent), Math.Max(1, 2 * s));
                g.DrawPath(pen, p);
            }
            float tx = x + 48 * s, tw = step == Pages ? w - 96 * s : w * .5f - 60 * s;
            for (int i = 1; i <= Pages; i++)   // (where one is, and a way to each page)
            {
                float dx = tx + (i - 1) * 46 * s;
                using var b = new SolidBrush(_h.A(i == step ? Theme.Accent : i < step ? Theme.Muted : Theme.Line));
                g.FillRectangle(b, dx, y + 32 * s, 38 * s, 5 * s);
                Hit("fr:guide:" + i, dx, y + 24 * s, 42 * s, 22 * s);
            }
            Theme.Label(g, title, _h.FD(40 * s), _h.A(Theme.Text), tx, y + 50 * s, 48 * s, 0.6f * s);
            if (text.Length > 0) Theme.DrawWrapped(g, text, _h.FB(17 * s), _h.A(Theme.Text), tx, y + 112 * s, tw, 214 * s);
            float by = y + 340 * s, bh = 46 * s, bw = 210 * s, bx = tx;
            void One(string id, string label, bool primary) { FriendButton(g, id, label, bx, by, bw, bh, primary); bx += bw + 14 * s; }
            float px = x + w * .54f, pw = w * .46f - 48 * s, py = y + 40 * s, ph = high - 80 * s;
            if (step == 1) { One("fr:mine", "COPY MY CODE", true); One("fr:add", "ADD FRIEND", false); PictureOfFriends(g, v, px, py, pw, ph); }
            else if (step == 2) { One("fr:voice", "MICROPHONE + SPEAKERS", true); One("fr:voiceauto:" + (v.AutoVoice ? "off" : "on"), v.AutoVoice ? "VOICE CHAT: ON" : "VOICE CHAT: OFF", false); PictureOfVoice(g, v, px, py, pw, ph); }
            else if (step == 3) PictureOfKeys(g, px, py, pw, ph);
            else
            {
                var all = new List<Switch>
                {
                    new("fr:voiceauto:" + (v.AutoVoice ? "off" : "on"), "VOICE CHAT", "Starts with friends, ends when you leave", v.AutoVoice),
                    new("fr:ports", "CONNECTION", RouterStatus(v), v.Ports),
                    new("fr:clip", "COPIED INVITES", "Copy one, and JOIN shows. Looked at on this PC only", v.Clip),
                    new("fr:autoupdate", "UPDATES", "Looked for every hour, never during a match", v.AutoUpdate),
                    new("fr:logs", "SESSION LOGS", "A short log of each game goes to the maker of Friends, to repair what goes wrong. Never messages, voice, names or addresses", v.Logs),
                };
                bool steam = v.SteamAsked ? v.SteamFind : !_noSteam;
                if (v.Steam.Count > 0) all.Insert(3, new("fr:guidesteam", "STEAM FRIENDS", "Who has Friends too is added. Friends on your Steam list are told which accounts are on it", steam));
                float rh = 43 * s;
                for (int i = 0; i < all.Count; i++) Line(g, all[i], tx, y + 108 * s + i * rh, tw, rh - 5 * s);
            }
            string said = _note.Length > 0 ? _note : v.Message;
            if (said.Length > 0) Theme.DrawWrapped(g, said, _h.FB(15 * s), _h.A(Theme.Warn), x + 170 * s, y + 442 * s, w - 340 * s, 40 * s);
            by = y + 442 * s; bw = 150 * s; bh = 40 * s; bx = x;
            if (step > 1) One("fr:guide:" + (step - 1), "BACK A STEP", false);
            bx = x + w - bw;
            One(step < Pages ? "fr:guide:" + (step + 1) : "fr:guide:0", step < Pages ? "NEXT" : v.GuideSeen ? "DONE" : "START PLAYING", true);
        }
        bool _noSteam;   // (switched off on the guide's last page, before it was finished)

        // ---- the pictures

        void PictureOfFriends(Graphics g, FriendsView v, float x, float y, float w, float h)
        {
            float s = _s;
            var rows = new[]
            {
                new FriendRow { Name = "Your friend", Picture = "mario", Place = 0, Game = "Super Smash Bros. Ultimate", Doing = "Hosting a lobby", Up = true },
                new FriendRow { Name = "Another one", Picture = "kirby", Place = 1, Doing = "Online", Up = true },
                new FriendRow { Name = "And another", Picture = "link", Place = 3, LastOnline = "Last online 2 h ago" },
            };
            int tab = _tab; _tab = 0;
            float at = y + 6 * s;
            foreach (var r in rows)
            {
                float tall = (High(r) - Gap) * s;
                Row(g, v, r, new Card { Alpha = 1, Place = r.Place }, x, at, w, tall, 0, 0);   // (from 0 to 0: nothing here can be pressed)
                at += tall + 12 * s;
            }
            _tab = tab;
        }

        void PictureOfVoice(Graphics g, FriendsView v, float x, float y, float w, float h)
        {
            float s = _s, cx = x + w * .5f, cy = y + h * .52f;
            var smooth = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            for (int i = 4; i >= 1; i--)
            {
                float r = i * 44 * s;
                using var ring = new Pen(_h.A(Color.FromArgb(200 / i, Theme.Ready)), 2 * s) { DashStyle = i == 4 ? DashStyle.Dash : DashStyle.Solid };
                g.DrawEllipse(ring, cx - r, cy - r * .62f, 2 * r, 2 * r * .62f);
            }
            g.SmoothingMode = smooth;
            void Who(string picture, string name, float px, float py, float size, bool there, string says, Color ink)
            {
                Avatar.Draw(g, picture, name, v.Root, px - size / 2, py - size / 2, size, there, ink, _h.FB(size / 2, true), _h.A);
                var font = _h.FM(12 * s, true);
                Theme.Label(g, says, font, _h.A(ink), px - 90 * s, py + size / 2 + 3 * s, 16 * s, 0.6f * s, StringAlignment.Center, 180 * s);
            }
            Who(v.MyPicture.Length > 0 ? v.MyPicture : "mario", v.MyName, cx, cy, 78 * s, true, "YOU", Theme.Text);
            Who("kirby", "K", cx + 118 * s, cy - 40 * s, 62 * s, true, "CLOSE: LOUD", Theme.Ready);
            Who("link", "L", cx - 176 * s, cy + 62 * s, 48 * s, true, "FAR: QUIET", Mood.Of(2));
            Who("pikachu", "P", cx - 150 * s, cy - 104 * s, 48 * s, true, "AT THE EDGE: HIGH", Theme.Warn);
        }

        void PictureOfKeys(Graphics g, float x, float y, float w, float h)
        {
            float s = _s, at = y + 4 * s, row = 66 * s;
            void Keys(string what, params string[] keys)
            {
                float kx = x;
                foreach (string k in keys)
                {
                    var font = _h.FB(16 * s, true);
                    if (k is "or" or "+" or ">") { Theme.Label(g, k.ToUpperInvariant(), _h.FB(13 * s), _h.A(Theme.Muted), kx, at + 11 * s, 22 * s); kx += Theme.TextWidth(g, k.ToUpperInvariant(), _h.FB(13 * s)) + 9 * s; continue; }
                    float kw = Math.Max(44 * s, Theme.TextWidth(g, k, font) + 24 * s);
                    using (var under = Round(kx, at + 4 * s, kw, 40 * s, 8 * s)) using (var b = new SolidBrush(_h.A(Theme.Line))) g.FillPath(b, under);
                    using (var cap = Round(kx, at, kw, 40 * s, 8 * s))
                    {
                        using (var b = new SolidBrush(_h.A(Theme.Bg3))) g.FillPath(b, cap);
                        using var pen = new Pen(_h.A(Theme.Muted), Math.Max(1, 1.4f * s));
                        g.DrawPath(pen, cap);
                    }
                    Theme.Label(g, k, font, _h.A(Theme.Text), kx, at, 40 * s, 0, StringAlignment.Center, kw);
                    kx += kw + 9 * s;
                }
                Theme.Label(g, what, _h.FB(15 * s), _h.A(Theme.Muted), x + 262 * s, at + 9 * s, 24 * s);
                at += row;
            }
            Keys("Friends, in the game", "ONLINE", ">", "FRIENDS");
            Keys("Write a message", "ENTER");
            Keys("Mute yourself, take a call", "CTRL", "+", "ALT", "+", "V");
            Keys("Join a copied invite", "CTRL", "+", "ALT", "+", "J");
            Keys("Write from any window", "CTRL", "+", "ALT", "+", "M");
        }

        static GraphicsPath Round(float x, float y, float w, float h, float r)
        {
            var p = new GraphicsPath();
            p.AddArc(x, y, r, r, 180, 90); p.AddArc(x + w - r, y, r, r, 270, 90); p.AddArc(x + w - r, y + h - r, r, r, 0, 90); p.AddArc(x, y + h - r, r, r, 90, 90);
            p.CloseFigure();
            return p;
        }

        // ---- the switches

        /// <summary>Says: in place of ON and OFF</summary>
        readonly record struct Switch(string Id, string Title, string Why, bool On, string Says = "");

        void Line(Graphics g, Switch it, float x, float y, float w, float h)
        {
            float s = _s;
            bool hot = _h.Hover == it.Id;
            using (var p = Theme.Para(x, y, w, h, 5 * s))
            {
                using (var b = new SolidBrush(_h.A(hot ? Theme.Bg3 : Mood.Mix(Theme.Bg2, Theme.Bg3, .5f)))) g.FillPath(b, p);
                using var pen = new Pen(_h.A(hot ? Theme.Accent : Theme.Line), Math.Max(1, s));
                g.DrawPath(pen, p);
            }
            float kw = 34 * s, kh = 18 * s, kx = x + w - kw - 16 * s, ky = y + (h - kh) / 2, room = w - kw - 46 * s;
            if (it.Says.Length > 0) { float sw = Theme.TextWidth(g, it.Says, _h.FM(12 * s, true)); Theme.Label(g, it.Says, _h.FM(12 * s, true), _h.A(it.On ? Theme.Ready : Theme.Dim), x, y, h, 0, StringAlignment.Far, w - 16 * s); room = w - sw - 46 * s; }
            else
            {
                var smooth = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var track = Round(kx, ky, kw, kh, kh)) using (var b = new SolidBrush(_h.A(it.On ? Theme.Ready : Theme.Line))) g.FillPath(b, track);
                using (var knob = new SolidBrush(_h.A(it.On ? Theme.Bg : Theme.Muted))) g.FillEllipse(knob, it.On ? kx + kw - kh + 2 * s : kx + 2 * s, ky + 2 * s, kh - 4 * s, kh - 4 * s);
                g.SmoothingMode = smooth;
            }
            FriendWords.Label(g, it.Title, _h.FM(12 * s, true), _h.A(Theme.Text), x + 14 * s, y + h / 2 - 16 * s, 16 * s, room);
            var small = _h.FB(11 * s);
            FriendWords.Label(g, FriendWords.Fit(g, it.Why, small, room), small, _h.A(Theme.Muted), x + 14 * s, y + h / 2 + 1 * s, 15 * s, room);
            Hit(it.Id, x, y, w, h);
        }

        List<Switch> Switches(FriendsView v)
        {
            var all = new List<Switch>
            {
                new("fr:voiceauto:" + (v.AutoVoice ? "off" : "on"), "VOICE CHAT", "Starts by itself with friends in a lobby or arena", v.AutoVoice),
                new("fr:funny", "VOICE EFFECTS", "What happens to fighters is heard in their voices", v.Funny > 0, v.Funny switch { 0 => "OFF", 1 => "ON", _ => "ALL" }),
                new("fr:online", "SHOW ME ONLINE", "Friends see you, and can invite and message you", v.Online),
                new("fr:tellgame", "SHOW MY GAME", "Friends see which other game you play on Steam", v.TellGame),
                new("fr:openlobby", "FRIENDS CAN JOIN", "They get into your private lobby without an invite", v.OpenLobby),
                new("fr:clip", "COPIED INVITES", "Copy one, and JOIN shows. Looked at on this PC only", v.Clip),
                new("fr:gamechat", "MESSAGES IN THE GAME", "They show over the match. ENTER writes one", v.GameChat),
                new("fr:sound", "SOUNDS", "For messages, invites and calls", v.Sound),
                new("fr:onlinenotes", "WHO COMES ONLINE", "A notification when a friend comes online", v.OnlineNotes),
                new("fr:kartnotes", "Mario Kart notices", "When a friend opens a private room", v.KartNotes),
                new("fr:ports", "ROUTER PORTS", RouterStatus(v), v.Ports),
                new("fr:tray", "KEEP RUNNING", "Friends stays by the clock when the launcher closes", v.Tray),
                new("fr:mods", "MOD FIGHTERS", "HewDraw Remix in the private lobbies you host", v.Mods),
                new("fr:autoupdate", "UPDATE BY ITSELF", "Looked for every hour, never during a match", v.AutoUpdate),
                new("fr:logs", "SESSION LOGS", "A short log of each game, to repair what goes wrong", v.Logs),
                new("fr:collect", "FRIENDS' REPORTS", "You get reports when something breaks for a friend", v.Collect),
            };
            if (v.Steam.Count > 0) all.Insert(6, new("fr:steamfind", "STEAM FRIENDS", "Who has Friends too is added by itself", v.SteamFind));
            return all;
        }

        void AllSwitches(Graphics g, FriendsView v, float x, float y, float w)
        {
            float s = _s, half = (w - 12 * s) / 2, h = ListH * s;
            var all = Switches(v);
            int rows = Math.Max(8, (all.Count + 1) / 2);
            h /= rows;
            for (int i = 0; i < all.Count; i++) Line(g, all[i], x + (i / rows) * (half + 12 * s), y + (i % rows) * h, half, h - 5 * s);
            y += ListH * s + 6 * s;
            var acts = new[] { ("fr:update", v.UpdateTo.Length > 0 ? "UPDATE TO " + v.UpdateTo : "CHECK UPDATES"), ("fr:test", "TEST PORTS"), ("fr:soundtest", "TEST SOUNDS"), ("fr:export", "COPY LIST"), ("fr:import", "PASTE LIST"), ("fr:refresh", "REFRESH"), ("fr:reportcopy", "COPY REPORT"), ("fr:bugform", "REPORT A BUG") };
            float bw = (w - 10 * s * (acts.Length - 1)) / acts.Length;
            for (int i = 0; i < acts.Length; i++) FriendButton(g, acts[i].Item1, acts[i].Item2, x + i * (bw + 10 * s), y, bw, 34 * s, false);
        }
    }
}
