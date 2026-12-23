// SPDX-License-Identifier: GPL-3.0-or-later
// The FRIENDS page. The same file is built into the launcher's tab and into the companion's own window, so both look and
// work alike: it draws with the Theme of the program it is in, shows the companion's View and sends it commands.
#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    /// <summary>the window a page is drawn in</summary>
    interface IFriendsHost
    {
        float S { get; }          // pixels for one unit of the design
        float Alpha { get; }
        string Hover { get; }
        float GutterPx { get; }
        float HeaderPx { get; }
        bool CanGoBack { get; }
        Form Window { get; }
        float Hov(string id, bool on);
        float Press(string id);
        void AddHit(string id, float x, float y, float w, float h);
        Font FD(float px);
        Font FB(float px, bool bold = false);
        Font FM(float px, bool bold = false);
        Color A(Color c);
        void Redraw();
        void Back();
    }

    sealed class FriendsPage
    {
        // (friends have large rows with their pictures; the other lists are lists)
        // and a higher window shows more of them
        int RowsShown => (_tab != 0 ? 7 : 4) + (int)(_more / RowH);
        float RowH => _tab != 0 ? 52 : 91;
        float ListH => RowsShown * RowH;
        float _more;   // how much higher than 16:9 the window is, in the page's units
        readonly IFriendsHost _h;
        readonly IFriendsLink _link;
        int _tab, _sel, _scroll;   // tab: 0 friends, 1 recent, 2 blocked, 3 Steam, 4 the game's settings
        string _chosen = "", _note = "";   // _chosen: who the row on the screen is, whatever place it has now
        int _answered;
        bool _clipShown, _steamShown;

        public FriendsPage(IFriendsHost host, IFriendsLink link) { _h = host; _link = link; _press = Click; }

        FriendRow? _drawn;   // the chosen row as it was last on the screen: what ENTER is for. null: it was not on it
        int _scrolled;       // how far the list was scrolled then

        // (the view can be replaced by a newer one at any moment, from another thread: whoever needs two things of it takes it once)
        List<FriendRow> Rows(FriendsView? v = null) { v ??= _link.View; return _tab switch { 0 => v.Friends, 1 => v.Recent, 3 => v.Steam, 4 => new(), _ => v.Blocked }; }
        const char Mark = '\u001f';
        string Who(FriendRow r) => _tab == 3 ? r.SteamId.ToString() : r.Name;
        // A button's or row's id holds whom it was drawn for: when the list changes between the press and the release, the
        // id under the mouse is another one and nothing is done.
        string For(string id, FriendRow r) => id + Mark + Who(r) + Mark + r.Code;
        static bool OtherRuns(FriendsView v) => v.Playing && v.Running.Length > 0 && (v.Running == "public") != v.Public;
        void Send(string op, string name = "", bool yes = false, string code = "", string note = "") => _link.Send(new FriendsCommand { Op = op, Name = name, Yes = yes, Code = code, Note = note });
        bool Sure(string text) => MessageBox.Show(_h.Window, text, "OpenSmash", MessageBoxButtons.YesNo) == DialogResult.Yes;

        /// <summary>null: closed without an answer, so it is asked again later</summary>
        bool? Ask3(string text) => MessageBox.Show(_h.Window, text, "OpenSmash", MessageBoxButtons.YesNoCancel) switch { DialogResult.Yes => true, DialogResult.No => false, _ => null };

        public void Enter()
        {
            _sel = _scroll = 0;
            _chosen = _note = "";
            Send("enter");
        }

        /// <summary>a new view came: the chosen row stays chosen when the order changed; a question is asked</summary>
        public void Changed(bool shown)
        {
            int at = Rows().FindIndex(r => Who(r) == _chosen);
            if (at >= 0) _sel = at;
            if (_link.View.Ask is { } ask && ask.Id != _answered)
            {
                _answered = ask.Id;
                var (yes, silence) = FriendsQuestion.Show(_h.Window, ask);
                _link.Send(new FriendsCommand { Op = "answer", Id = ask.Id.ToString(), Yes = yes, Silence = silence });
            }
            if (shown) { if (_link.View.GuideSeen) { AskClip(); AskSteam(); AskReport(); } _h.Redraw(); }
        }

        // Asked once, after that: nothing of the player's Steam list goes to anybody before.
        void AskSteam()
        {
            if (_link.View.SteamAsked) _steamShown = false;
            if (_steamShown || !_link.Connected || !_link.View.ClipAsked || _link.View.SteamAsked || _link.View.State.Length == 0 || _link.View.Steam.Count == 0) return;
            ulong me = _link.View.SteamMe;   // (the answer is for this account's list only)
            _steamShown = true;   // (again when another Steam account is signed in: AskSteam sees an answered one in between)
            _h.Window.BeginInvoke(new Action(() => _link.Send(new FriendsCommand { Op = "steamasked", SteamId = me, Yes = Sure("Add Steam friends who have this add-on by themselves?\n\nFor that, your friends here who are on your Steam list are told which Steam accounts are on it "
                + "(the account numbers), and friends of both of you get each other's address. Nobody else is told, and nothing goes to a server.\n\nYou can switch it on or off on the STEAM tab.") })));
        }

        // A friend looks after this and asks for reports: once for each. The notification asks the same; whichever is answered.
        string _reportShown = "";
        void AskReport()
        {
            string who = _link.View.ReportAsk, code = _link.View.ReportCode;
            if (who.Length == 0) _reportShown = "";
            if (who.Length == 0 || who + "|" + code == _reportShown || !_link.Connected || !_link.View.ClipAsked || _link.View.Playing) return;
            _reportShown = who + "|" + code;
            _h.Window.BeginInvoke(new Action(() =>
            {
                bool yes = Sure($"Send reports to {who} when something goes wrong?\n\nA short report goes from this PC straight to {who}'s: versions, whether the setup worked, settings, ports, the last match's rollback and ping, and error lines of Friends and the game. "
                    + "Never in it: messages, voice, names, IP addresses, codes or account files.\n\nIt is automatic after a yes. REPORTS on their row turns it off, COPY REPORT shows you what is in it.");
                if (_link.View.ReportAsk == who) Send("reports", who, yes, code);
            }));
        }

        // Asked once, the first time the page is opened.
        void AskClip()
        {
            if (_clipShown || !_link.Connected || _link.View.ClipAsked || _link.View.State.Length == 0) return;
            _clipShown = true;
            _h.Window.BeginInvoke(new Action(() => Send("clipasked", "", Sure("Enable Smart Invites?\n\nWhile Friends is running, copying an OpenSmash invite shows a Join notification. "
                + "The clipboard is checked on this PC only; other text is not saved or sent.\n\nWithout it you can still press Ctrl+Alt+J after copying an invite."))));
        }

        float _s, _dy;   // the page's scale and how far down it starts: smaller than the window's where that is too narrow

        public void Paint(Graphics g, int W, int H)
        {
            _s = W / 1280f < _h.S * 0.99f ? W / 1280f : _h.S;
            _dy = _h.HeaderPx * (_h.S - _s);
            _more = Math.Max(0, (H - _dy) / _s - 722);
            var whole = g.Save();
            g.TranslateTransform(0, _dy);
            Page(g, W);
            g.Restore(whole);
        }

        void Hit(string id, float x, float y, float w, float h) => _h.AddHit(id, x, y + _dy, w, h);

        void Page(Graphics g, int W)
        {
            var v = _link.View;
            float s = _s, x = _h.GutterPx * s;
            float bw = 96 * s, bh = 32 * s, by = (_h.HeaderPx + 6) * s;
            
            if (_h.CanGoBack) FriendButton(g, "fr:back", "BACK", x, by, bw, bh, false);
            Theme.Label(g, "FRIENDS", _h.FD(34 * s), _h.A(Theme.Text), x, 112 * s, 40 * s, 0.6f * s);

            {   // my own picture, beside the title: a click changes it
                float px = x + 132 * s, size = 70 * s, top = 84 * s;
                bool on = _h.Hover == "fr:picture";
                Avatar.Draw(g, v.MyPicture, v.MyName, v.Root, px, top, size, true, on ? Theme.Accent : Theme.Text, _h.FB(32 * s, true), _h.A);
                FriendWords.Label(g, v.MyName.Length > 0 ? v.MyName : "You", _h.FB(19 * s, true), _h.A(Theme.Text), px + size + 12 * s, 100 * s, 24 * s, 240 * s);
                Theme.Label(g, "CHANGE PICTURE", _h.FM(11 * s), _h.A(on ? Theme.Accent : Theme.Dim), px + size + 12 * s, 126 * s, 14 * s);
                Hit("fr:picture", px, top, size + 170 * s, size);
            }

            if (_link.Connected && v.State.Length > 0 && (!v.GuideSeen || _guide > 0)) { Guide(g, v, x, W - 2 * x); return; }
            float panelW = 320 * s, panelX = W - x - panelW, listW = panelX - x - 24 * s;
            float y = 164 * s, tx = x;
            {   // the microphone and speakers: where nobody can miss them
                float vy = 108 * s, vh = 42 * s;
                FriendButton(g, "fr:voice", "MICROPHONE + SPEAKERS", panelX, vy, panelW, vh, false);
                using var edge = Theme.Para(panelX, vy - (_h.Hover == "fr:voice" ? 2 * s : 0), panelW, vh, Math.Min(12 * s, vh * 0.24f));
                using var red = new Pen(_h.A(Theme.Accent), Math.Max(1, 2 * s));
                g.DrawPath(red, edge);
            }
            string[] tabs = { $"FRIENDS ({v.Friends.Count})", "RECENT PLAYERS", "BLOCKED", "STEAM FRIENDS", "BEST SETUP" };
            for (int i = 0; i < tabs.Length; i++)
            {
                float tw = (listW - 40 * s) / tabs.Length;
                FriendButton(g, "fr:tab:" + i, tabs[i], tx, y, tw, 32 * s, _tab == i);
                tx += tw + 10 * s;
            }
            FriendButton(g, "fr:guide:1", "HOW IT WORKS", x + listW - 130 * s, 96 * s, 130 * s, 30 * s, false);
            if (v.Version.Length > 0) Theme.Label(g, "VERSION " + v.Version, _h.FM(11 * s, true), _h.A(Theme.Dim), x + listW - 98 * s, 134 * s, 14 * s, 0.6f * s);

            var rows = Rows(v);
            int at = rows.FindIndex(r => Who(r) == _chosen);
            _sel = at >= 0 ? at : Math.Clamp(_sel, 0, Math.Max(0, rows.Count - 1));
            _chosen = rows.Count > 0 ? Who(rows[_sel]) : "";   // (the one shown first is chosen as if it had been clicked)
            bool Seen() => rows.Count > 0 && _sel >= _scroll && _sel < _scroll + RowsShown;
            if (_drawn != null && _scroll == _scrolled && !Seen()) _scroll = _sel < _scroll ? _sel : _sel - RowsShown + 1;   // (the list was sorted anew: the page goes along)
            _scrolled = _scroll = Math.Clamp(_scroll, 0, Math.Max(0, rows.Count - RowsShown));
            _drawn = Seen() ? rows[_sel] : null;   // (scrolled away: nothing can be done with a row that is not on the screen)
            y = 208 * s;
            float rh = ListH / RowsShown * s;
            if (_tab == 4) Settings(g, v, x, y, listW);
            else if (rows.Count == 0)
                Theme.DrawWrapped(g, _tab == 0 ? "No friends yet. Press ADD FRIEND and paste their code, or press COPY MY CODE and send them yours."
                    : _tab == 1 ? "People who join a private lobby you host, and matchmaking opponents, appear here after you play."
                    : _tab == 3 ? "No Steam friends found on this PC. Sign in to Steam, then press REFRESH."
                    : "Nobody is blocked.", _h.FB(15 * s), _h.A(Theme.Muted), x, y + 12 * s, listW, 60 * s);
            for (int i = _scroll; i < rows.Count && i < _scroll + RowsShown; i++, y += rh)
            {
                var r = rows[i];
                string id = For("fr:row", r);
                bool sel = i == _sel;
                using (var p = Theme.Para(x, y, listW, rh - 6 * s, 8 * s))
                {
                    using (var b = new SolidBrush(_h.A(sel ? Theme.Bg3 : Theme.Bg2))) g.FillPath(b, p);
                    using var pen = new Pen(_h.A(sel || _h.Hover == id ? Theme.Accent : Theme.Line), Math.Max(1, s));
                    g.DrawPath(pen, p);
                }
                bool big = _tab == 0;
                float tall = rh - 6 * s, face = tall - 8 * s, mid = y + tall / 2;
                float nameX = x + (big ? 28 * s + face : 20 * s), under = nameX;
                if (big) Avatar.Draw(g, r.Picture, r.Name, v.Root, x + 14 * s, y + 4 * s, face, r.Up, r.Away ? Theme.Warn : r.Up ? Theme.Ready : Theme.Line, _h.FB(face * 0.5f, true), _h.A);
                if (big && r.Up)
                {
                    var smooth = g.SmoothingMode;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var dot = new SolidBrush(_h.A(r.Away ? Theme.Warn : Theme.Ready))) g.FillEllipse(dot, nameX, mid - 17 * s, 11 * s, 11 * s);
                    g.SmoothingMode = smooth;
                    nameX += 18 * s;
                }
                Hit(id, x, y, listW, tall);

                // the right end, one under the other: how they are, their reports, their Steam account
                var ends = new List<(string Text, Color Ink, string Id)>();
                if (big && r.Code.Length > 0 || _tab == 3 && r.State.Length > 0) ends.Add((r.State, r.Away ? Theme.Warn : r.Up ? Theme.Ready : Theme.Dim, ""));
                if (big && r.Report.Length > 0) ends.Add((r.Report, r.ReportBad ? Theme.Warn : r.ReportOpens ? Theme.Ready : Theme.Dim, r.ReportOpens ? For("fr:report", r) : ""));
                if (big && r.SteamAsk.Length > 0) ends.Add(("CONFIRM STEAM ACCOUNT", Theme.Accent, For("fr:steamis:" + r.SteamAsk, r)));
                else if (big && r.AddSteam) ends.Add(("ADD ON STEAM", Theme.Accent, For("fr:steamadd", r)));
                float right = ends.Count == 0 ? 0 : ends.Max(e => Theme.TextWidth(g, e.Text, _h.FM(12 * s, true), 1 * s)) + 16 * s;
                string unread = r.Unread > 0 ? $"  ({r.Unread} new)" : "";
                var nameFont = _h.FB((big ? 22 : 16) * s, true);
                float room = x + listW - 20 * s - right - nameX;
                FriendWords.Label(g, FriendWords.Fit(g, (r.Favorite ? "★ " : "") + r.Name, nameFont, room - FriendWords.Width(g, unread, nameFont)) + unread, nameFont, _h.A(Theme.Text), nameX, mid - (big ? 26 : 19) * s, (big ? 28 : 20) * s, room);
                FriendWords.Label(g, r.Detail, _h.FM((big ? 12 : 11) * s), _h.A(big ? Theme.Muted : Theme.Dim), under, mid + (big ? 8 : 3) * s, 16 * s, x + listW - 20 * s - right - under);
                float line = 20 * s, ey = mid - ends.Count * line / 2;
                foreach (var (text, ink, press) in ends)
                {
                    Theme.Label(g, text, _h.FM(12 * s, true), _h.A(press.Length > 0 && _h.Hover == press ? Theme.Text : ink), x, ey, line, 1 * s, StringAlignment.Far, listW - 20 * s);
                    if (press.Length > 0) Hit(press, x + listW - 220 * s, ey, 208 * s, line);
                    ey += line;
                }
            }

            if (rows.Count > RowsShown && _tab != 4)   // (there are more: how many, and where one is)
            {
                float top = 208 * s, all = ListH * s - 6 * s, thumb = Math.Max(28 * s, all * RowsShown / rows.Count), at2 = top + (all - thumb) * _scroll / (rows.Count - RowsShown);
                using (var track = new SolidBrush(_h.A(Theme.Line))) g.FillRectangle(track, x + listW + 8 * s, top, 6 * s, all);
                using (var mark = new SolidBrush(_h.A(Theme.Muted))) g.FillRectangle(mark, x + listW + 8 * s, at2, 6 * s, thumb);
                Theme.Label(g, $"{_scroll + 1}-{Math.Min(rows.Count, _scroll + RowsShown)} OF {rows.Count}", _h.FM(11 * s, true), _h.A(Theme.Muted), x, 208 * s + ListH * s + 44 * s, 14 * s, 0.6f * s, StringAlignment.Far, listW);
            }

            // what to do with the chosen row
            y = 208 * s + ListH * s + 4 * s;
            if (rows.Count > 0 && _drawn == null) FriendWords.Label(g, FriendWords.Fit(g, rows[_sel].Name, _h.FB(13 * s), 240 * s) + " is chosen but not on the screen: scroll back, or click another row.", _h.FB(13 * s), _h.A(Theme.Muted), x, y + 8 * s, 20 * s, listW);
            if (_drawn is { } row)
            {
                var acts = Acts(v, row);
                float ax = x;
                foreach (var a in acts)
                {
                    float aw = Math.Min(122 * s, (listW - 10 * s * (acts.Length - 1)) / acts.Length);
                    FriendButton(g, For(a.Id, row), a.Label, ax, y, aw, 34 * s, a.Id is "fr:join" or "fr:sadd" || a.Id == "fr:steamcard" && row.State == "WAITING" || a.Id == "fr:sinvite" && row.State == "FRIEND" || a.Id == "fr:chat" && row.Unread > 0 || a.Id.StartsWith("fr:answer") || a.Id.StartsWith("fr:hang") || (a.Id == "fr:addrecent" && _tab == 1));
                    ax += aw + 10 * s;
                }
            }

            if (_tab == 3 && v.SteamHow.Length > 0) Theme.DrawWrapped(g, v.SteamHow, _h.FB(14 * s), _h.A(Theme.Warn), x, 208 * s + ListH * s + 46 * s, listW, 44 * s);
            else if (v.LastMatch.Length > 0 && _tab != 4) Theme.Label(g, v.LastMatch, _h.FM(11 * s), _h.A(Theme.Dim), x, 208 * s + ListH * s + 44 * s, 14 * s);

            if (_tab == 0 && v.Version.Length > 0)
            {
                FriendButton(g, "fr:reportcopy", "COPY REPORT", x, 208 * s + ListH * s + 66 * s, 122 * s, 28 * s, false);
                FriendButton(g, "fr:logs", v.Logs ? "SESSION LOGS: ON" : "SESSION LOGS: OFF", x + 552 * s, 208 * s + ListH * s + 66 * s, 160 * s, 28 * s, false);
                FriendButton(g, "fr:collect", v.Collect ? "FRIENDS' REPORTS: ON" : "FRIENDS' REPORTS: OFF", x + 132 * s, 208 * s + ListH * s + 66 * s, 190 * s, 28 * s, false);
                if (_drawn is { Sends.Length: > 0 } them) FriendButton(g, For("fr:reports:" + them.Sends, them), them.Sends == "yes" ? "SEND THEM REPORTS: ON" : "SEND THEM REPORTS: OFF", x + 332 * s, 208 * s + ListH * s + 66 * s, 210 * s, 28 * s, false);
            }

            // the right column: the private lobby and invites
            bool full = OtherRuns(v) && v.InviteId.Length > 0 && v.CanAgain;   // (every button at once: closer together, so the note stays on the page)
            float py = 160 * s, ph = (full ? 25 : 29) * s, step = (full ? 28 : 33) * s;
            void Head(string t) { FriendWords.Label(g, t, _h.FM(12 * s, true), _h.A(Theme.Accent), panelX, py, 16 * s, panelW); py += (full ? 18 : 20) * s; }
            void Button(string id, string label, bool primary = false) { FriendButton(g, id, label, panelX, py, panelW, ph, primary); py += step; }
            void Pair(string id1, string label1, string id2, string label2, bool first = false)
            {
                float half = (panelW - 8 * s) / 2;
                FriendButton(g, id1, label1, panelX, py, half, ph, first);
                FriendButton(g, id2, label2, panelX + half + 8 * s, py, half, ph, false);
                py += step;
            }
            Head(!v.AutoVoice ? "VOICE CHAT IN LOBBIES AND ARENAS" : !v.GroupOn ? "VOICE CHAT: STARTS BY ITSELF" : "VOICE CHAT: " + (v.GroupMuted ? "MUTED" : v.GroupNames.Length > 0 ? "WITH " + v.GroupNames : "WAITING FOR FRIENDS"));
            {
                string funny = v.Funny switch { 0 => "FUNNY: OFF", 1 => "FUNNY: ON", _ => "FUNNY: ALL" };
                float third = (panelW - 16 * s) / 3, wide = v.GroupOn ? third : panelW - third - 8 * s;
                FriendButton(g, "fr:voiceauto:" + (v.AutoVoice ? "off" : "on"), v.GroupOn ? "VOICE: ON" : v.AutoVoice ? "VOICE CHAT: ON" : "TURN VOICE CHAT ON", panelX, py, wide, ph, !v.AutoVoice);
                if (v.GroupOn) FriendButton(g, "fr:groupmute" + Mark + v.VoiceRoom + Mark + (v.GroupMuted ? "muted" : "live"), v.GroupMuted ? "UNMUTE" : "MUTE", panelX + third + 8 * s, py, third, ph, v.GroupMuted);
                FriendButton(g, "fr:funny", funny, panelX + panelW - third, py, third, ph, false);
                py += step;
            }
            Head(v.Public ? "LOBBY: PUBLIC (ONLINE SERVER, LISTED)" : "LOBBY: PRIVATE (DIRECT + ROLLBACK)");
            string mode = v.Public ? "public" : "private";
            Button("fr:host:" + mode, v.Public ? "HOST PUBLIC LOBBY" : "HOST PRIVATE LOBBY", true);
            if (OtherRuns(v)) Button("fr:rehost:" + mode, "CLOSE + REHOST AS " + (v.Public ? "PUBLIC" : "PRIVATE"));
            if (v.InviteId.Length > 0) Button("fr:accept:" + v.InviteId, "JOIN " + FriendWords.Fit(g, FriendWords.Plain(v.InviteFrom).ToUpperInvariant(), _h.FB(12 * s, true), 150 * s, 1.2f * s) + "'S LOBBY", true);
            Pair("fr:paste", "JOIN COPIED INVITE", "fr:openlobby", v.OpenLobby ? "FRIENDS CAN JOIN: ON" : "FRIENDS CAN JOIN: OFF");
            if (v.CanAgain) Button(v.LastHost ? "fr:again:" + mode : "fr:again:rejoin", v.LastHost ? "HOST AGAIN" : "REJOIN LAST LOBBY");
            if (v.Public) Button("fr:vis:" + mode, "MAKE PRIVATE");
            else Pair("fr:vis:" + mode, "MAKE PUBLIC", "fr:mods", v.Mods ? "MOD FIGHTERS: ON" : "MOD FIGHTERS: OFF");
            Head("INVITE");
            {
                float third = (panelW - 16 * s) / 3;
                FriendButton(g, "fr:discord", "DISCORD", panelX, py, third, ph, false);
                FriendButton(g, "fr:steam", "STEAM", panelX + third + 8 * s, py, third, ph, false);
                FriendButton(g, "fr:test", "TEST PORTS", panelX + 2 * (third + 8 * s), py, third, ph, false);
                py += step;
            }
            Head("LIST");
            Pair("fr:add", "ADD FRIEND", "fr:mine", "COPY MY CODE");
            {
                float third = (panelW - 16 * s) / 3;
                FriendButton(g, "fr:export", "COPY LIST", panelX, py, third, ph, false);
                FriendButton(g, "fr:import", "PASTE LIST", panelX + third + 8 * s, py, third, ph, false);
                FriendButton(g, "fr:refresh", "REFRESH", panelX + 2 * (third + 8 * s), py, third, ph, false);
                py += step;
                FriendButton(g, "fr:online", v.Online ? "ONLINE: ON" : "ONLINE: OFF", panelX, py, third, ph, false);
                FriendButton(g, "fr:tray", v.Tray ? "TRAY: ON" : "TRAY: OFF", panelX + third + 8 * s, py, third, ph, false);
                FriendButton(g, "fr:clip", v.Clip ? "CLIP: ON" : "CLIP: OFF", panelX + 2 * (third + 8 * s), py, third, ph, false);
                py += step;
                FriendButton(g, "fr:ports", v.Ports ? "PORTS: ON" : "PORTS: OFF", panelX, py, third, ph, false);
                FriendButton(g, "fr:sound", v.Sound ? "SOUND: ON" : "SOUND: OFF", panelX + third + 8 * s, py, third, ph, false);
                FriendButton(g, "fr:gamechat", v.GameChat ? "CHAT: ON" : "CHAT: OFF", panelX + 2 * (third + 8 * s), py, third, ph, false);
                py += step;
            }

            if (v.Version.Length > 0) Pair("fr:update", v.Update switch { "checking" => "CHECKING...", "loading" => "LOADING " + v.UpdatePercent + "%", "installing" => "INSTALLING...", _ => v.UpdateTo.Length > 0 ? "UPDATE TO " + v.UpdateTo : "CHECK FOR UPDATES" },
                "fr:autoupdate", v.AutoUpdate ? "AUTO UPDATE: ON" : "AUTO UPDATE: OFF", v.UpdateTo.Length > 0 && v.Update.Length == 0);

            string says = _note.Length > 0 ? _note : v.Message;
            string Why(string what, string why) => what + (why.Length > 0 ? ": " + why : "") + ". ";
            string doubts = (v.State == FriendsState.Standalone ? Why(v.State, v.StateWhy) : "") + (v.NetState is FriendsState.Unverified or FriendsState.Incompatible ? Why(v.NetState, v.NetWhy) : "");
            bool doubt = doubts.Length > 0;
            string note = !_link.Connected ? "Starting Friends..."
                : says.Length > 0 ? says
                : v.RollbackOff ? "Rollback is OFF: BEST SETUP turns it on."
                : OtherRuns(v) ? "The lobby running now is " + v.Running.ToUpperInvariant() + ". Close the game to change it."
                : doubt ? doubts.Trim()
                : v.NetState == FriendsState.Checking ? v.NetState + "..."
                : v.Public ? "Public: anyone in the online lobby can see and join your room. Relayed by the server, so it can lag more."
                : v.Mods ? "Private, with HewDraw Remix: every fighter is changed. Whoever joins gets the same mods by themselves."
                : "Private: only people with your invite can join. " + (v.MyCode.Length > 0 ? "Code " + v.MyCode + " holds your IP address." : "");
            string hint = Hint(_h.Hover);   // (what a short button does, while the mouse is on it)
            Theme.DrawWrapped(g, hint.Length > 0 ? hint : note, _h.FB(12 * s), _h.A(hint.Length > 0 ? Theme.Text : says.Length > 0 || v.RollbackOff || doubt ? Theme.Warn : Theme.Dim), panelX, py + 2 * s, panelW, 40 * s);
        }

        static string Hint(string id) => id.Split(Mark)[0] switch
        {
            "fr:voice" => "Choose your microphone and speakers, and how loud they are.",
            "fr:online" => "ONLINE: friends see that you are there.",
            "fr:tray" => "TRAY: Friends stays by the clock when its window is closed.",
            "fr:clip" => "CLIP: a copied invite shows a JOIN notification.",
            "fr:ports" => "PORTS: Friends opens the ports on your router.",
            "fr:sound" => "SOUND: a sound for messages and invites.",
            "fr:gamechat" => "CHAT: messages show over the game.",
            "fr:test" => "Checks whether friends can reach you.",
            "fr:mine" => "Send your code to a friend. It holds your IP address.",
            "fr:export" => "Copies your friends list.",
            "fr:import" => "Adds friends from a copied list.",
            "fr:paste" => "Copy an invite first, then press this.",
            "fr:refresh" => "Looks again who is there.",
            "fr:picture" => "Change the picture your friends see.",
            "fr:reportcopy" => "Copies a short report about problems, to read or send.",
            "fr:collect" => "Get reports from friends who have problems.",
            "fr:reports:yes" or "fr:reports:no" or "fr:reports:asked" => "Reports of this PC's problems, for that friend.",
            _ => "",
        };

        // The game's own settings: what each is, a press for the next value, and one button for the best of all.
        void Settings(Graphics g, FriendsView v, float x, float y, float w)
        {
            float s = _s;
            foreach (bool graphics in new[] { false, true })
            {
                var rows = v.Tune.Where(r => r.Graphics == graphics).ToList();
                bool best = rows.All(r => r.Now == r.Best || r.Fine);
                string note = graphics ? v.Pc : "";
                Theme.Label(g, graphics ? "GRAPHICS" : "NETCODE", _h.FM(12 * s, true), _h.A(Theme.Accent), x, y + 6 * s, 16 * s, 0.6f * s);
                if (note.Length > 0) FriendWords.Label(g, note, _h.FB(11 * s), _h.A(Theme.Muted), x + 84 * s, y + 7 * s, 15 * s, w - 310 * s);
                float bw = 104 * s;
                if (graphics) FriendButton(g, "fr:tunescan", "SCAN MY PC", x + w - 2 * bw - 8 * s, y, bw, 28 * s, v.Pc.Length == 0);
                if (rows.Count > 0 && (!graphics || v.Pc.Length > 0)) FriendButton(g, "fr:tunebest:" + (graphics ? "graphics:" : "net:") + Tune.Plan(v.Tune, graphics), best ? "BEST: SET" : "USE BEST", x + w - bw, y, bw, 28 * s, !best);
                y += 34 * s;
                if (rows.Count == 0) Theme.Label(g, graphics ? "Start the game once: it makes its graphics settings then." : "Starting Friends...", _h.FB(13 * s), _h.A(Theme.Muted), x, y + 4 * s, 20 * s);
                foreach (var r in rows)
                {
                    float vw = 190 * s;
                    Theme.Label(g, r.Label, _h.FM(12 * s, true), _h.A(Theme.Text), x, y + 2 * s, 16 * s);
                    FriendWords.Label(g, r.BestShown.Length > 0 && v.Pc.Length > 0 ? "Suggested: " + r.BestShown + ". " + r.Why : r.Why, _h.FB(11 * s), _h.A(r.BestShown.Length > 0 && v.Pc.Length > 0 ? Theme.Warn : Theme.Dim), x, y + 19 * s, 15 * s, w - vw - 10 * s);
                    if (r.Next.Length > 0) FriendButton(g, "fr:tune:" + r.Key + ":" + r.Now, r.Shown, x + w - vw, y + 3 * s, vw, 30 * s, false);
                    else Theme.Label(g, r.Shown, _h.FM(12 * s, true), _h.A(Theme.Muted), x + w - vw, y + 10 * s, 16 * s);
                    y += 40 * s;
                }
                y += 8 * s;
            }
        }

        /// <summary>what can be done with a row: its buttons, and the first part of its menu</summary>
        (string Id, string Label)[] Acts(FriendsView v, FriendRow row) => _tab switch
        {
            0 => new[] { ("fr:join", "JOIN LOBBY"), ("fr:invite", "INVITE"), ("fr:chat", row.Unread > 0 ? $"MESSAGE ({row.Unread})" : "MESSAGE"),
                v.Call.Length == 0 || v.CallWith != row.Name ? ("fr:call", "CALL") : v.Call == "Ringing" ? ("fr:answer:" + v.CallId, "ANSWER") : ("fr:hang:" + v.CallId, "HANG UP"), ("fr:edit", "EDIT"), ("fr:fav", row.Favorite ? "UNSTAR" : "STAR"), ("fr:remove", "REMOVE") },
            1 when row.Ask.Length > 0 && row.Detail.StartsWith("wants to be your friend") => new[] { ("fr:addrecent", "ACCEPT"), ("fr:block", "BLOCK"), ("fr:decline", "DECLINE") },
            1 => new[] { ("fr:addrecent", "ADD FRIEND"), ("fr:block", "BLOCK"), ("fr:forget", "REMOVE") },
            3 => new[] { row.State.Length == 0 ? ("fr:sadd", "ADD FRIEND") : ("fr:steamcard", "SEND MY CODE"), ("fr:sinvite", "INVITE"), ("fr:steamfind", v.SteamFind ? "AUTO-ADD: ON" : "AUTO-ADD: OFF") },
            _ => new[] { ("fr:unblock", "UNBLOCK") },
        };

        // ---- right click on a name: everything that can be done with them

        ContextMenuStrip? _menu;
        /// <summary>the parts of that menu; "" is a line between two groups. (kept apart for the tests)</summary>
        internal List<(string Id, string Label)> Choices(FriendRow row)
        {
            var v = _link.View;
            var all = Acts(v, row).Where(a => a.Id != "fr:steamfind").ToList();
            if (_tab != 0) return all;
            all.RemoveAll(a => a.Id is "fr:remove" or "fr:edit" or "fr:fav");
            all.Add(("", ""));
            all.Add(("fr:fav", row.Favorite ? "UNSTAR" : "STAR"));
            all.Add(("fr:edit", "EDIT"));
            if (row.SteamAsk.Length > 0) all.Add(("fr:steamis:" + row.SteamAsk, "CONFIRM STEAM ACCOUNT"));
            else if (row.AddSteam) all.Add(("fr:steamadd", "ADD ON STEAM"));
            if (row.ReportOpens) all.Add(("fr:report", "LOOK AT THEIR REPORT"));
            all.Add(("", ""));
            all.Add(("fr:remove", "REMOVE FRIEND"));
            all.Add(("fr:block", "BLOCK"));
            return all;
        }

        /// <summary>id: what is under the mouse. False: no name is there</summary>
        public bool Menu(string id, Point screen)
        {
            var drawn = id.Split(Mark);   // (also on the words at a row's right end)
            if (!id.StartsWith("fr:") || drawn.Length != 3 || Rows().FirstOrDefault(r => Who(r) == drawn[1] && r.Code == drawn[2]) is not { } row) return false;
            Click(For("fr:row", row));
            float s = _h.S;
            _menu?.Dispose();
            var menu = _menu = new ContextMenuStrip { ShowImageMargin = false, Renderer = new Dark(), BackColor = Theme.Bg2, ForeColor = Theme.Text, Font = _h.FB(14 * s, true), Padding = new Padding((int)(3 * s)) };
            menu.Items.Add(new ToolStripLabel(row.Name) { ForeColor = Theme.Accent, Padding = new Padding(0, (int)(4 * s), 0, (int)(4 * s)) });
            foreach (var (what, label) in Choices(row))
            {
                if (what.Length == 0) { menu.Items.Add(new ToolStripSeparator()); continue; }
                string press = For(what, row);   // (whom it was opened for: when the list changes meanwhile nothing is done)
                menu.Items.Add(new ToolStripMenuItem(label.Replace("&", "&&"), null, (_, _) => _h.Window.BeginInvoke(new Action(() => _press(press)))) { ForeColor = Theme.Text, Padding = new Padding(0, (int)(4 * s), 0, (int)(4 * s)) });
            }
            menu.Show(screen);
            return true;
        }
        /// <summary>the launcher does something of its own before a click</summary>
        public Func<string, bool> Press { set => _press = value; }
        Func<string, bool> _press;

        sealed class Dark : ToolStripProfessionalRenderer
        {
            sealed class Inks : ProfessionalColorTable
            {
                public override Color ToolStripDropDownBackground => Theme.Bg2;
                public override Color MenuBorder => Theme.Accent;
                public override Color MenuItemBorder => Theme.Accent2;
                public override Color MenuItemSelected => Theme.Accent2;
                public override Color SeparatorDark => Color.FromArgb(60, 60, 64);
                public override Color SeparatorLight => Theme.Bg2;
            }
            public Dark() : base(new Inks()) => RoundedEdges = false;
        }

        // ---- the first start: four short steps, once. HOW IT WORKS shows them again

        int _guide;   // the step, 0: not asked for
        void Guide(Graphics g, FriendsView v, float x, float w)
        {
            float s = _s, y = 178 * s;
            int step = Math.Clamp(_guide, 1, 4);
            var (title, text) = step switch
            {
                1 => ("VOICE CHAT", "Talk with your friends in every private lobby and arena. In a fight you hear them from where they are: quieter far away, and the closer they get to the edge the higher their voice.\n\nTurn it on once. From then on it starts by itself whenever friends are with you, and your microphone is closed again when you leave. Only friends on your list hear you."),
                2 => ("ADD YOUR FRIENDS", "Press COPY MY CODE and send it to a friend, or press ADD FRIEND when you have copied theirs. One of you is enough: both of you are on each other's list then.\n\nThe code holds your IP address, so give it to friends only. After that nobody types an address or a room any more: INVITE opens a lobby and tells them, JOIN LOBBY gets you into theirs."),
                3 => ("IN THE GAME", "You never have to leave Smash:\n\nBoth sticks pressed (or F10) opens your friends in the game: join, invite, message, voice, settings.\nENTER writes a message while you play.\nCtrl+Alt+V mutes you, and answers a call."),
                _ => ("SESSION LOGS", "After each game a short log goes from this PC to the maker of Friends, so that what goes wrong gets repaired. It has versions, settings, ports, how the match ran, and error lines.\n\nNever in it: messages, voice, names, IP addresses, codes or accounts. It goes by itself, straight to their PC when they are on your friends list, and to nobody else. You can turn it off here, or at any time later."),
            };
            using (var p = Theme.Para(x, y, w, 430 * s, 14 * s))
            {
                using (var b = new SolidBrush(_h.A(Theme.Bg2))) g.FillPath(b, p);
                using var pen = new Pen(_h.A(Theme.Accent), Math.Max(1, 2 * s));
                g.DrawPath(pen, p);
            }
            float tx = x + 48 * s, tw = w - 96 * s;
            Theme.Label(g, $"STEP {step} OF 4", _h.FM(13 * s, true), _h.A(Theme.Accent), tx, y + 28 * s, 18 * s, 1 * s);
            Theme.Label(g, title, _h.FD(40 * s), _h.A(Theme.Text), tx, y + 52 * s, 48 * s, 0.6f * s);
            Theme.DrawWrapped(g, text, _h.FB(19 * s), _h.A(Theme.Text), tx, y + 118 * s, tw, 200 * s);
            float by = y + 330 * s, bh = 46 * s, bw = 230 * s, bx = tx;
            void One(string id, string label, bool primary) { FriendButton(g, id, label, bx, by, bw, bh, primary); bx += bw + 14 * s; }
            if (step == 1) { One("fr:voiceauto:" + (v.AutoVoice ? "off" : "on"), v.AutoVoice ? "VOICE CHAT: ON" : "TURN VOICE CHAT ON", !v.AutoVoice); One("fr:voice", "MICROPHONE + SPEAKERS", false); }
            else if (step == 2) { One("fr:mine", "COPY MY CODE", true); One("fr:add", "ADD FRIEND", false); One("fr:clip", v.Clip ? "OFFER COPIED INVITES: ON" : "OFFER COPIED INVITES: OFF", false); if (v.Steam.Count > 0) One("fr:steamfind", v.SteamFind ? "STEAM FRIENDS TOO: ON" : "STEAM FRIENDS TOO: OFF", false); }
            else if (step == 4) One("fr:logs", v.Logs ? "SESSION LOGS: ON" : "SESSION LOGS: OFF", false);
            if (step == 2) Theme.DrawWrapped(g, "OFFER COPIED INVITES looks at the clipboard on this PC for invites only."
                + (v.Steam.Count > 0 ? " STEAM FRIENDS TOO adds Steam friends who have this add-on; friends on your Steam list are told which accounts are on it." : ""), _h.FB(13 * s), _h.A(Theme.Muted), tx, by + 56 * s, tw, 36 * s);
            string said = _note.Length > 0 ? _note : v.Message;
            if (said.Length > 0) Theme.DrawWrapped(g, said, _h.FB(15 * s), _h.A(Theme.Warn), x, y + 494 * s, w, 40 * s);
            by = y + 442 * s; bw = 150 * s; bh = 40 * s; bx = x;
            if (step > 1) One("fr:guide:" + (step - 1), "BACK A STEP", false);
            bx = x + w - bw;
            One(step < 4 ? "fr:guide:" + (step + 1) : "fr:guide:0", step < 4 ? "NEXT" : "DONE", true);
        }

        void FriendButton(Graphics g, string id, string label, float x, float y, float w, float h, bool primary)
        {
            float s = _s, px = 12;
            label = label.ToUpperInvariant();
            while (px > 10 && Theme.TextWidth(g, label, _h.FB(px * s, true), px * s * 0.1f) > w - 14 * s) px -= 0.5f;
            label = FriendWords.Fit(g, label, _h.FB(px * s, true), w - 14 * s, px * s * 0.1f);
            Theme.ButtonAnimated(g, label, x, y, w, h, s, primary, _h.Hov(id, _h.Hover == id), true, px * s, _h.Alpha, press: _h.Press(id));
            Hit(id, x, y, w, h);
        }

        public void Key(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) _h.Back();
            else if (e.KeyCode is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End)
            {
                int far = e.KeyCode switch { Keys.Up => -1, Keys.Down => 1, Keys.PageUp => -RowsShown, Keys.PageDown => RowsShown, Keys.Home => -10000, _ => 10000 };
                Choose(Math.Clamp(_sel + far, 0, Math.Max(0, Rows().Count - 1)));
                if (_sel < _scroll) _scroll = _sel;
                if (_sel >= _scroll + RowsShown) _scroll = _sel - RowsShown + 1;
                _h.Redraw();
                _h.Window.Update();   // (at once: ENTER right after this is for the row now marked)
            }
            else if (e.KeyCode == Keys.Apps && _drawn != null) Menu(For("fr:row", _drawn), Cursor.Position);
            else if (e.KeyCode == Keys.Enter && (_tab == 0 || _tab == 3) && _drawn != null && Who(_drawn) == _chosen) Click(For(_tab == 0 ? "fr:join" : _drawn.State.Length == 0 ? "fr:sadd" : "fr:sinvite", _drawn));
        }

        public void Wheel(int delta) { _scroll -= Math.Sign(delta); _h.Redraw(); }

        void Choose(int row) { var r = Rows(); _sel = row; _chosen = row >= 0 && row < r.Count ? Who(r[row]) : ""; }

        void Tab(int tab) { _tab = tab; _scroll = _sel = 0; _chosen = ""; _drawn = null; }

        // claim: the Steam account comes from a friend code. Nobody has said that it is theirs, and it goes with the code's address only
        void Edit(string title, FriendRow row, bool add, bool claim = false)
        {
            using var dialog = new FriendForm(title, row.Name, row.Code, row.Note, row.Room, _h.Window.DeviceDpi / 96f);
            if (dialog.ShowDialog(_h.Window) != DialogResult.OK) return;
            string old = add ? "" : row.Name;
            var others = _link.View.Friends.Where(f => f.Name != old).ToList();
            if (others.Any(f => string.Equals(f.Name, dialog.FriendName, StringComparison.OrdinalIgnoreCase)))
            {
                UiLocale.Message("You already have a friend with that name.", "OpenSmash");
                return;
            }
            if (dialog.Code.Length > 0 && others.FirstOrDefault(f => f.Code == dialog.Code) is { } same && !Sure($"{same.Name} already has that address. Save anyway?")) return;
            _link.Send(new FriendsCommand { Op = "save", Old = old, Name = dialog.FriendName, Code = dialog.Code, Note = dialog.Note, Room = dialog.Room,
                SteamId = !add || claim && dialog.Code != row.Code ? 0 : row.SteamId, Claim = claim, Id = row.Ask });
            _chosen = dialog.FriendName;
        }

        /// <summary>true when the id was one of the page's</summary>
        public bool Click(string id)
        {
            if (!id.StartsWith("fr:")) return false;
            _note = "";
            var groupButton = id.Split(Mark);
            if (groupButton.Length == 3 && groupButton[0] is "fr:groupjoin" or "fr:groupleave" or "fr:groupmute")
            {
                var v = _link.View;
                string op = groupButton[0][3..];
                if (v.VoiceRoom.Length > 0 && groupButton[1] == v.VoiceRoom
                    && groupButton[2] == (v.GroupMuted ? "muted" : "live")
                    && (op == "groupjoin" ? !v.GroupOn : v.GroupOn))
                    _link.Send(new FriendsCommand { Op = op == "groupmute" && v.GroupMuted ? "groupunmute" : op, Id = groupButton[1] });
                else _note = "Group voice changed just now: look again.";
                _h.Redraw();
                return true;
            }
            FriendRow? row = null;   // (every id that is about a row names it)
            var rows = Rows();
            var drawn = id.Split(Mark);
            if (drawn.Length == 3)
            {
                id = drawn[0];
                row = rows.FirstOrDefault(r => Who(r) == drawn[1] && r.Code == drawn[2]);
                if (row == null) { _note = "The list changed just now: look again."; _h.Redraw(); return true; }
            }
            string name = row?.Name ?? "", code = row?.Code ?? "";
            if (id == "fr:tab:4") { Tab(4); if (_link.View.Pc.Length == 0) Send("tunescan"); else Send("enter"); }
            else if (id.StartsWith("fr:tab:")) Tab(int.Parse(id.AsSpan(7)));
            else if (id.Split(':') is [_, "tune", var key, var had]) Send("tune", key, note: had);
            else if (id.StartsWith("fr:tunebest:")) Send("tunebest", id[12..].Split(':')[0], note: id[(id.IndexOf(':', 12) + 1)..]);   // (the press is for what the page showed)
            else if (id == "fr:tunescan") Send("tunescan");
            else if (id.StartsWith("fr:guide:")) { _guide = id[9] - '0'; if (_guide == 0) { if (!_link.View.GuideSeen) Send("guide"); } }
            else if (id.StartsWith("fr:voiceauto:")) Send("voiceauto", "", id.EndsWith(":on"));
            else if (id == "fr:row") { _sel = rows.IndexOf(row!); _chosen = Who(row!); }
            else if (id.Split(':') is [_, "answer" or "hang", var call]) { if (row != null) _link.Send(new FriendsCommand { Op = id.Split(':')[1] == "answer" ? "answercall" : "hang", Name = name, Id = call }); }
            else if (id.StartsWith("fr:steamis:"))
            {
                if (row == null || row.SteamAsk != id[11..]) _note = "That changed just now: look again.";
                else if (Ask3($"Is {row.SteamName} on Steam the same person as {name}?\n\n{name}'s PC says so. YES only if you know it: then your friends and theirs, who are on both your Steam lists, are added by themselves.") is { } sure)
                    _link.Send(new FriendsCommand { Op = sure ? "befriend" : "refuse", Name = name, Code = code, Id = row.SteamAsk });
            }
            else if (id.StartsWith("fr:reports:")) { if (row != null) Send("reports", name, id != "fr:reports:yes", code); }
            else if (id.StartsWith("fr:accept:")) _link.Send(new FriendsCommand { Op = "accept", Id = id[10..] });
            else if (id.Split(':') is [_, "host" or "rehost" or "vis" or "again", var shown]) Send(id.Split(':')[1] is "vis" ? "visibility" : id.Split(':')[1], note: shown);
            else switch (id)
            {
                case "fr:back": _h.Back(); break;
                case "fr:add":
                    var (theirs, card, steam) = ("", "", 0UL);   // (a friend's code that was copied is filled in)
                    try { if (Clipboard.ContainsText()) (theirs, card, steam) = Friends.ReadCard(Clipboard.GetText()); } catch (System.Runtime.InteropServices.ExternalException) { }
                    bool take = card.Length > 0 && card != _link.View.MyCode && !_link.View.Friends.Any(f => f.Code == card);
                    Edit("Add friend", take ? new FriendRow { Name = theirs, Code = card, SteamId = _link.View.Friends.Any(f => f.SteamId == steam) ? 0 : steam } : new FriendRow(), true, take);
                    break;
                case "fr:picture":
                    using (var picture = new PictureForm(_link.View.MyPicture, _link.View.MyName, _link.View.Root, _h.Window.DeviceDpi / 96f))
                        if (picture.ShowDialog(_h.Window) == DialogResult.OK) _link.Send(new FriendsCommand { Op = "picture", Pixels = picture.Pixels });
                    break;
                case "fr:edit": if (row != null) Edit("Edit friend", row, false); break;
                case "fr:steamadd": case "fr:steamcard": if (row != null) _link.Send(new FriendsCommand { Op = id[3..], Name = name, SteamId = row.SteamId }); break;
                case "fr:steamfind": _link.Send(new FriendsCommand { Op = "steamfind", SteamId = _link.View.SteamMe }); break;
                case "fr:mods": case "fr:update": case "fr:autoupdate": Send(id[3..]); break;
                case "fr:sadd":   // (one press: Steam has the name, and the address comes by itself or with a code)
                    if (row == null) break;
                    if (_link.View.Friends.FirstOrDefault(f => f.SteamId == row.SteamId) is { } there) { _note = there.Name + " is already your friend."; break; }
                    if (_link.View.Friends.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) is { } typed)
                    {
                        if (typed.SteamId != 0) _note = "You already have a friend with that name.";
                        else if (Sure($"{typed.Name} is already in your friends. Is that this Steam friend?")) _link.Send(new FriendsCommand { Op = "save", Old = typed.Name, Name = name, Code = typed.Code, Note = typed.Note, Room = typed.Room, SteamId = row.SteamId });
                        break;
                    }
                    bool send = _link.View.MyCode.Length > 0 && Sure($"Add {name} and send them your friend code?\n\nIt is copied, and your Steam chat with them opens: paste it there (Ctrl+V, Enter). It holds your IP address. When they copy it, their Friends offers to add you, and you are asked here. Nothing else to type.");
                    _link.Send(new FriendsCommand { Op = "save", Name = name, SteamId = row.SteamId });
                    if (send) _link.Send(new FriendsCommand { Op = "steamcard", Name = name, SteamId = row.SteamId });
                    else _note = name + " is in your friends, without an address yet. SEND MY CODE copies your code and opens your Steam chat.";
                    break;
                case "fr:addrecent":
                    if (row == null) break;
                    if (row.Detail.StartsWith("set up anew?")) { if (Sure($"{name}'s PC gives another key than before. Take it? Only if you know that they installed Friends again, or have another PC.")) _link.Send(new FriendsCommand { Op = "befriend", Name = name, Code = row.Code, Id = row.Ask }); break; }
                    if (row.Detail.StartsWith("their Steam account?"))
                    {
                        if (row.Ask.Length == 0) { _note = "Their PC asks again by itself: wait a moment."; break; }
                        bool itIs = Sure($"{name}'s PC says which Steam account is theirs, and it is one of your Steam friends. Is it really {name}'s?\n\nYES only if you know it: then friends of both of you can be added by themselves.");
                        _link.Send(new FriendsCommand { Op = itIs ? "befriend" : "refuse", Name = name, Code = row.Code, Id = row.Ask });
                        break;
                    }
                    if (row.Detail.StartsWith("is it really them?"))
                    {
                        if (row.Ask.Length == 0) { _note = "Their PC asks again by itself: wait a moment."; break; }
                        bool really = Sure($"Something came for you from {row.Code}, the address that another friend's PC gave for {name}. Is it really {name}?\n\nYES only if you know it: then their messages, calls and invites arrive. If you are not sure, ask them on Steam first.");
                        _link.Send(new FriendsCommand { Op = really ? "befriend" : "refuse", Name = name, Code = row.Code, Id = row.Ask });
                        break;
                    }
                    if (_link.View.Friends.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) is { } mine)
                    {
                        if (row.Code.Length == 0 || row.Code == mine.Code) _note = name + " is already your friend.";
                        else if (mine.Code.Length == 0 || Sure($"{name} is in your friends with another address. Use this one? Only if you know that it is them.")) _link.Send(new FriendsCommand { Op = "befriend", Name = name, Code = row.Code, Id = row.Ask });
                    }
                    else Edit("Add friend", new FriendRow { Name = name, Code = row.Code, SteamId = row.SteamId, Ask = row.Ask }, true);
                    break;
                case "fr:remove": if (row != null && Sure($"Remove {name} from your friends?")) Send("remove", name); break;
                case "fr:block": if (row != null && Sure($"Block {name}? They leave your friends and recent players. This does not stop them joining with your room code.")) Send("block", name, code: code); break;
                case "fr:sinvite":
                    if (row != null && Sure($"Copy an invite and open the Steam chat with {name}? You send it yourself."))
                        _link.Send(new FriendsCommand { Op = "steam", Name = name, SteamId = row.SteamId });
                    break;
                case "fr:steam": Tab(3); _note = "Pick a friend. INVITE is for the lobby, ADD FRIEND for becoming friends here."; break;
                case "fr:export":
                    var include = MessageBox.Show(_h.Window, "Include IP addresses and private notes? No copies names only.", "OpenSmash", MessageBoxButtons.YesNoCancel);
                    if (include != DialogResult.Cancel) Send("export", "", include == DialogResult.Yes);
                    break;
                case "fr:refresh": Send("enter", "", true); break;
                case "fr:fav": Send("favorite", name); break;
                case "fr:collect": if (!_link.View.Collect || Sure("Stop collecting reports? Those that are here are deleted.")) Send("collect"); break;
                case "fr:report": case "fr:chat": case "fr:call": if (row != null) Send(id[3..], name); break;
                case "fr:decline": if (row != null) _link.Send(new FriendsCommand { Op = "refuse", Name = name, Code = row.Code, Id = row.Ask }); break;
                case "fr:join": case "fr:invite": case "fr:forget": case "fr:unblock": if (row != null) Send(id[3..], name, code: code.Length > 0 ? code : FriendsCommand.NoCode); break;
                case "fr:funny": case "fr:openlobby": case "fr:logs": case "fr:voice": case "fr:reportcopy": case "fr:mine": case "fr:online": case "fr:tray": case "fr:clip": case "fr:paste": case "fr:test": case "fr:discord": case "fr:import": case "fr:ports": case "fr:sound": case "fr:gamechat":
                    Send(id[3..]); break;
            }
            _h.Redraw();
            return true;
        }
    }

    static class FriendsQuestion
    {
        public static (bool Yes, bool Silence) Show(IWin32Window? owner, FriendsAsk ask)
        {
            var yes = new TaskDialogButton(ask.Yes);
            var no = new TaskDialogButton(ask.No);
            var silence = ask.CanSilence ? new TaskDialogVerificationCheckBox("Don't warn me again") : null;
            var parts = ask.Text.Split("\n\n", 2);
            var page = new TaskDialogPage { Caption = "OpenSmash", Heading = parts[0], Text = parts.Length > 1 ? parts[1] : "", Icon = TaskDialogIcon.Warning, Buttons = { yes, no }, DefaultButton = no, AllowCancel = true };
            if (silence != null) page.Verification = silence;
            bool go = (owner != null ? TaskDialog.ShowDialog(owner, page) : TaskDialog.ShowDialog(page, TaskDialogStartupLocation.CenterScreen)) == yes;
            return (go, go && silence?.Checked == true);
        }
    }
}
