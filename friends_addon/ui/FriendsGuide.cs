// SPDX-License-Identifier: GPL-3.0-or-later
// HOW IT WORKS: three short pages, shown once by themselves and whenever the button is pressed. Everything is on already; the last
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
        bool _noSteam;   // (switched off before the guide was finished)
        int _guide;   // the page of the guide that is open: 1 to 3, 0 none. The first start shows only the last one; "How It Works" has all
        const int Pages = 3;

        static string RouterStatus(FriendsView v) => !v.Ports ? "Automatic port forwarding is off" : v.Router switch
        {
            "Open" => "Both router ports are open",
            "ByHand" => "Already configured (manual port forward)",
            "Taken" => "Another device has a port. Let a friend host.",
            "Shared" => "Your internet address is shared. Let a friend host.",
            "None" => "Could not open ports. Turn on UPnP or let a friend host.",
            _ => "Checking your router..."
        };

        /// <summary>B, BACK and ESC: one step out, and from the home out of the page</summary>
        void Leave()
        {
            bool seen = _link.View.GuideSeen;
            _note = "";
            if (_gate) { _h.Back(); return; }
            if (seen && _guide > 0) _guide = 0;
            else if (_more) _more = false;
            else if (_card.Length > 0) _card = "";
            else if (_screen=="details") ReturnDetails();
            else if (_screen.Length == 0 && _tab == 0) { _h.Back(); return; }
            else
            {
                string was = _screen;
                int tab = _tab;
                Tab(0);
                if (was is "options" or "steamguide" or "updates" || tab is 2 or 4 or 5) _screen = "menu"; else if (tab is 1 or 3) _screen = "add"; else if (was is "more" or "catalog" or "downloads") _screen = "games";
            }
            Tap("back");
            _h.Redraw();
        }

        /// <summary>the first thing of all, and the only one without a way around it: playing online needs OpenSmash's account</summary>
        void SignIn(Graphics g, bool waits, string trouble)
        {
            float pop = Sway("signin", 1, .86f, 320, 18), x = X(400), y = Y(130), w = 800 * _u, h = 620 * _u;
            Scaled(g, x, y, w, h, pop, () =>
            {
                Lifted(g, x, y, w, h, 26 * _u, .6f);
                Glyph(g, "people", X(800), Y(250) - 5 * _breath * _u, 120 * _u, Look.Red);
                Words(g, waits ? "Finish in Your Browser" : "Sign In to OpenSmash", 50, Look.Ink, X(430), Y(336), 740 * _u, 70 * _u);
                float ty = Y(424);
                foreach (string part in (waits ? "Sign in on the page that just opened.\nThen come back here." : trouble.Length > 0 ? trouble : "You do this only once.\nIt is free.").Split('\n'))
                { FriendWords.Middle(g, part, F(28, false), _h.A(trouble.Length > 0 && !waits ? Look.Red : Look.Soft), X(450), ref ty, 42 * _u, 700 * _u); }
                if (waits) for (int i = 0; i < 3; i++)
                {
                    float lift = Still ? 0 : Math.Max(0, MathF.Sin(Environment.TickCount64 % 1200 / 1200f * MathF.Tau - i * .8f)), d = 16 * _u;
                    Fill(g, Look.Mark, X(766 + i * 34) - d / 2, Y(560) - lift * 14 * _u, d, d, d / 2);
                }
            });
            _spots.Clear();
            const string id = "fr:signin";
            float bw = 420 * _u, bh = 84 * _u, bx = X(800) - bw / 2, by = Y(622);
            Scaled(g, bx, by, bw, bh, pop * Size(id, 0, .03f), () => { Fill(g, waits ? Color.FromArgb(238, 238, 240) : Look.Mark, bx, by, bw, bh, bh / 2); Words(g, waits ? "Open the Page Again" : trouble.Length > 0 ? "Try Again" : "Sign In", 32, waits ? Look.Ink : Color.White, bx, by, bw, bh); });
            _rounds[id] = bh / 2;
            Place(id, bx, by, bw, bh);
        }

        void Guide(Graphics g, FriendsView v)
        {
            bool first = !v.GuideSeen;
            int step = first ? Pages : Math.Clamp(_guide, 1, Pages);
            var (sign, ink, title, text, id, label) = step switch
            {
                1 => ("add", Color.FromArgb(240, 120, 0), "Add Your Friends", "Copy your code and send it to a friend. When they add you, you are on each other's list.\n\nYour code holds your internet address: give it to friends only.", "fr:mine", "Copy My Code"),
                2 => ("play", Look.Red, "Play Together", "One of you makes an arena. The others find it under Friends' Arenas.\n\nVoice chat starts there by itself. Only friends hear you.\n\nHold + (or Start) in the game for your mic, the volume and your friends.", "fr:voice", "Choose My Mic"),
                _ => ("check", Look.Green, "All Set", "Everything runs by itself: your connection, updates and copied invites. A short log of each game goes to the maker of Friends, to repair what goes wrong. Never messages, voice, names or addresses.\n\nChange any of it in Settings.", "fr:logs", v.Logs ? "Session Logs: On" : "Session Logs: Off"),
            };
            float pop = Sway("guide" + step, 1, .86f, 320, 18), x = X(300), y = Y(90), w = 1000 * _u, h = 700 * _u;
            var keep = g.Save();
            g.TranslateTransform(X(800), Y(440)); g.ScaleTransform(pop, pop); g.TranslateTransform(-X(800), -Y(440));
            Lifted(g, x, y, w, h, 26 * _u, .6f);
            Glyph(g, sign, X(800), Y(190) - 5 * _breath * _u, 110 * _u, ink);
            Words(g, title, 50, Look.Ink, X(340), Y(270), 920 * _u, 70 * _u);
            float ty = Y(356);
            foreach (string part in text.Split("\n\n"))
            {
                FriendWords.Middle(g, part, F(27, false), _h.A(Look.Soft), X(400), ref ty, 40 * _u, 800 * _u);
                ty += 14 * _u;
            }
            for (int i = 1; i <= Pages && !first; i++)
            {
                float d = (i == step ? 18 + 2 * _breath : 14) * _u, dx = X(800 + (i - (Pages + 1) / 2f) * 40);
                Fill(g, i == step ? Look.Mark : Look.Line, dx - d / 2, Y(756) - d / 2, d, d, d / 2);
                _h.AddHit("fr:guide:" + i, dx - 18 * _u, Y(738), 36 * _u, 36 * _u);
            }
            void One(string what, string say, float bx, float bw, bool first)
            {
                float by = Y(656), bh = 68 * _u, px = X(bx), pw = bw * _u;
                Scaled(g, px, by, pw, bh, Size(what, 0, .03f), () => { Fill(g, first ? Look.Mark : Color.FromArgb(238, 238, 240), px, by, pw, bh, bh / 2); Words(g, say, 28, first ? Color.White : Look.Ink, px + 16 * _u, by, pw - 32 * _u, bh); });
                _rounds[what] = bh / 2;
                Place(what, px, by, pw, bh);
            }
            string next = step < Pages ? "fr:guide:" + (step + 1) : "fr:guide:0", go = step < Pages ? "Next" : !first ? "Done" : "Start Playing";
            _spots.Clear();
            One(next, go, id.Length > 0 ? 820 : 640, 320, true);
            if (id.Length > 0) One(id, label, 460, 320, false);
            g.Restore(keep);
        }

        // ---- the switches

        /// <summary>Says: in place of ON and OFF</summary>
        readonly record struct Switch(string Id, string Title, string Why, bool On, string Says = "");

        List<Switch> Switches(FriendsView v)
        {
            var all = new List<Switch>
            {
                new("fr:voiceauto:" + (v.AutoVoice ? "off" : "on"), "VOICE CHAT", "Starts by itself with friends in a lobby or arena", v.AutoVoice),
                new("fr:funny", "VOICE EFFECTS", "What happens to fighters is heard in their voices", v.Funny > 0, v.Funny switch { 0 => "OFF", 1 => "ON", _ => "ALL" }),
                new("fr:online", "SHOW ME ONLINE", "Friends see you, and can invite and message you", v.Online),
                new("fr:tellgame", "SHOW MY GAME", "Friends see which other game you play on Steam", v.TellGame),
                new("fr:clip", "COPIED INVITES", "Copy one, and JOIN shows. Looked at on this PC only", v.Clip),
                new("fr:gamechat", "MESSAGES IN THE GAME", "They show over the match. ENTER writes one", v.GameChat),
                new("fr:sound", "SOUNDS", "For messages, invites and calls", v.Sound),
                new("fr:onlinenotes", "WHO COMES ONLINE", "A notification when a friend comes online", v.OnlineNotes),
                new("fr:kartnotes", "Mario Kart notices", "When a friend opens a private room", v.KartNotes),
                new("fr:ports", "ROUTER PORTS", RouterStatus(v), v.Ports),
                new("fr:tray", "KEEP RUNNING", "Friends stays by the clock when the launcher closes", v.Tray),
                new("fr:mods", "MOD FIGHTERS", "HewDraw Remix in the private lobbies you host", v.Mods),
                new("fr:autoupdate", "UPDATE BY ITSELF", "Looked for every hour, never during a match", v.AutoUpdate),
                new("fr:autocovers", "GAME COVERS", "Find missing game covers online, by title only", v.AutoCovers),
                new("fr:logs", "SESSION LOGS", "A short log of each game, to repair what goes wrong", v.Logs),
                new("fr:collect", "FRIENDS' REPORTS", "You get reports when something breaks for a friend", v.Collect),
            };
            if (v.Steam.Count > 0) all.Insert(6, new("fr:steamfind", "STEAM FRIENDS", "Who has Friends too is added by itself", v.SteamFind));
            return all;
        }
    }
}
