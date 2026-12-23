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
        const int RowsShown = 7;
        readonly IFriendsHost _h;
        readonly IFriendsLink _link;
        int _tab, _sel, _scroll;   // tab: 0 friends, 1 recent, 2 blocked, 3 Steam, 4 the game's settings
        string _chosen = "", _note = "";   // _chosen: who the row on the screen is, whatever place it has now
        int _answered;
        bool _clipShown, _steamShown;

        public FriendsPage(IFriendsHost host, IFriendsLink link) { _h = host; _link = link; }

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

        public void Enter()
        {
            _sel = _scroll = 0;
            _chosen = _note = "";
            Send("enter");
            AskClip();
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
            if (shown) { AskClip(); AskSteam(); _h.Redraw(); }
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

        // Asked once, the first time the page is opened.
        void AskClip()
        {
            if (_clipShown || !_link.Connected || _link.View.ClipAsked || _link.View.State.Length == 0) return;
            _clipShown = true;
            _h.Window.BeginInvoke(new Action(() => Send("clipasked", "", Sure("Enable Smart Invites?\n\nWhile Friends is running, copying an OpenSmash invite shows a Join notification. "
                + "The clipboard is checked on this PC only; other text is not saved or sent.\n\nWithout it you can still press Ctrl+Alt+J after copying an invite."))));
        }

        public void Paint(Graphics g, int W, int H)
        {
            var v = _link.View;
            float s = _h.S, x = _h.GutterPx * s;
            float bw = 96 * s, bh = 32 * s, by = (_h.HeaderPx + 6) * s;
            if (_h.CanGoBack) FriendButton(g, "fr:back", "BACK", x, by, bw, bh, false);
            Theme.Label(g, "FRIENDS", _h.FD(34 * s), _h.A(Theme.Text), x, 112 * s, 40 * s, 0.6f * s);

            {   // my own picture, beside the title: a click changes it
                float px = x + 132 * s, size = 42 * s;
                bool on = _h.Hover == "fr:picture";
                Avatar.Draw(g, v.MyPicture, v.MyName, v.Root, px, 110 * s, size, true, on ? Theme.Accent : Theme.Line, _h.FB(20 * s, true), _h.A);
                Theme.Label(g, v.MyName.Length > 0 ? v.MyName : "You", _h.FB(15 * s, true), _h.A(Theme.Text), px + size + 10 * s, 112 * s, 20 * s);
                Theme.Label(g, "CHANGE PICTURE", _h.FM(10 * s), _h.A(on ? Theme.Accent : Theme.Dim), px + size + 10 * s, 133 * s, 14 * s);
                _h.AddHit("fr:picture", px, 110 * s, size + 170 * s, size);
            }

            float panelW = 320 * s, panelX = W - x - panelW, listW = panelX - x - 24 * s;
            float y = 164 * s, tx = x;
            string[] tabs = { $"FRIENDS ({v.Friends.Count})", "RECENT PLAYERS", "BLOCKED", "STEAM FRIENDS", "BEST SETUP" };
            for (int i = 0; i < tabs.Length; i++)
            {
                float tw = (listW - 40 * s) / tabs.Length;
                FriendButton(g, "fr:tab:" + i, tabs[i], tx, y, tw, 32 * s, _tab == i);
                tx += tw + 10 * s;
            }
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
            float rh = 52 * s;
            if (_tab == 4) Settings(g, v, x, y, listW);
            else if (rows.Count == 0)
                Theme.DrawWrapped(g, _tab == 0 ? "No friends yet. Press ADD FRIEND, or add someone from Recent players."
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
                float nameX = x + (_tab == 0 ? 64 : 20) * s;
                if (_tab == 0) Avatar.Draw(g, r.Picture, r.Name, v.Root, x + 16 * s, y + 4 * s, 38 * s, r.Up, Theme.Line, _h.FB(18 * s, true), _h.A);
                float under = nameX;
                if (_tab == 0 && r.Up)
                {
                    var smooth = g.SmoothingMode;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var dot = new SolidBrush(_h.A(r.Away ? Theme.Warn : Theme.Ready))) g.FillEllipse(dot, nameX, y + 10 * s, 9 * s, 9 * s);
                    g.SmoothingMode = smooth;
                    nameX += 16 * s;
                }
                Theme.Label(g, (r.Favorite ? "★ " : "") + r.Name + (r.Unread > 0 ? $"  ({r.Unread} new)" : ""), _h.FB(16 * s, true), _h.A(Theme.Text), nameX, y + 4 * s, 20 * s);
                Theme.Label(g, r.Detail, _h.FM(11 * s), _h.A(Theme.Dim), under, y + 26 * s, 14 * s);
                if (_tab == 0 && r.Code.Length > 0)
                {
                    Theme.Label(g, r.State, _h.FM(11 * s, true), _h.A(r.Away ? Theme.Warn : r.Up ? Theme.Ready : Theme.Dim), x, y, rh - 6 * s, 1 * s, StringAlignment.Far, listW - 20 * s);
                }
                _h.AddHit(id, x, y, listW, rh - 6 * s);
                if (_tab == 0 && r.AddSteam)
                {
                    string add = For("fr:steamadd", r);
                    Theme.Label(g, "ADD ON STEAM", _h.FM(11 * s, true), _h.A(_h.Hover == add ? Theme.Text : Theme.Accent), x, y + 26 * s, 14 * s, 1 * s, StringAlignment.Far, listW - 20 * s);
                    _h.AddHit(add, x + listW - 130 * s, y + 23 * s, 122 * s, 20 * s);
                }
            }

            // what to do with the chosen row
            y = 208 * s + RowsShown * rh + 4 * s;
            if (rows.Count > 0 && _drawn == null) Theme.Label(g, rows[_sel].Name + " is chosen but not on the screen: scroll back, or click another row.", _h.FB(13 * s), _h.A(Theme.Muted), x, y + 8 * s, 20 * s);
            if (_drawn is { } row)
            {
                (string Id, string Label)[] acts = _tab switch
                {
                    0 => new[] { ("fr:join", "JOIN LOBBY"), ("fr:invite", "INVITE"), ("fr:chat", row.Unread > 0 ? $"MESSAGE ({row.Unread})" : "MESSAGE"),
                        v.Call.Length == 0 || v.CallWith != row.Name ? ("fr:call", "CALL") : v.Call == "Ringing" ? ("fr:answer:" + v.CallId, "ANSWER") : ("fr:hang:" + v.CallId, "HANG UP"), ("fr:edit", "EDIT"), ("fr:fav", row.Favorite ? "UNSTAR" : "STAR"), ("fr:remove", "REMOVE") },
                    1 => new[] { ("fr:addrecent", "ADD FRIEND"), ("fr:block", "BLOCK"), ("fr:forget", "REMOVE") },
                    3 => new[] { ("fr:sinvite", "INVITE"), ("fr:sadd", "ADD FRIEND"), ("fr:steamcard", "SEND MY CODE"), ("fr:steamfind", v.SteamFind ? "AUTO-ADD: ON" : "AUTO-ADD: OFF") },
                    _ => new[] { ("fr:unblock", "UNBLOCK") },
                };
                float ax = x;
                foreach (var a in acts)
                {
                    float aw = Math.Min(122 * s, (listW - 10 * s * (acts.Length - 1)) / acts.Length);
                    FriendButton(g, For(a.Id, row), a.Label, ax, y, aw, 34 * s, a.Id is "fr:join" or "fr:sinvite" || a.Id == "fr:chat" && row.Unread > 0 || a.Id.StartsWith("fr:answer") || a.Id.StartsWith("fr:hang") || (a.Id == "fr:addrecent" && _tab == 1));
                    ax += aw + 10 * s;
                }
            }

            if (v.LastMatch.Length > 0 && _tab != 4) Theme.Label(g, v.LastMatch, _h.FM(11 * s), _h.A(Theme.Dim), x, 208 * s + RowsShown * rh + 44 * s, 14 * s);

            // the right column: the private lobby and invites
            float py = 164 * s, ph = 33 * s, step = 39 * s;
            void Head(string t) { Theme.Label(g, t, _h.FM(12 * s, true), _h.A(Theme.Accent), panelX, py, 16 * s, 12 * s * 0.12f); py += 22 * s; }
            void Button(string id, string label, bool primary = false) { FriendButton(g, id, label, panelX, py, panelW, ph, primary); py += step; }
            void Pair(string id1, string label1, string id2, string label2, bool first = false)
            {
                float half = (panelW - 8 * s) / 2;
                FriendButton(g, id1, label1, panelX, py, half, ph, first);
                FriendButton(g, id2, label2, panelX + half + 8 * s, py, half, ph, false);
                py += step;
            }
            Head(v.Public ? "LOBBY: PUBLIC (ONLINE SERVER, LISTED)" : "LOBBY: PRIVATE (DIRECT + ROLLBACK)");
            string mode = v.Public ? "public" : "private";
            Button("fr:host:" + mode, v.Public ? "HOST PUBLIC LOBBY" : "HOST PRIVATE LOBBY", true);
            if (OtherRuns(v)) Button("fr:rehost:" + mode, "CLOSE + REHOST AS " + (v.Public ? "PUBLIC" : "PRIVATE"));
            if (v.InviteId.Length > 0) Button("fr:accept:" + v.InviteId, "JOIN " + v.InviteFrom.ToUpperInvariant() + "'S LOBBY", true);
            Button("fr:paste", "JOIN COPIED INVITE");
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
            Theme.DrawWrapped(g, note, _h.FB(12 * s), _h.A(says.Length > 0 || v.RollbackOff || doubt ? Theme.Warn : Theme.Dim), panelX, py + 2 * s, panelW, 40 * s);
        }

        // The game's own settings: what each is, a press for the next value, and one button for the best of all.
        void Settings(Graphics g, FriendsView v, float x, float y, float w)
        {
            float s = _h.S;
            foreach (bool graphics in new[] { false, true })
            {
                var rows = v.Tune.Where(r => r.Graphics == graphics).ToList();
                bool best = rows.All(r => r.Now == r.Best || r.Fine);
                string note = graphics ? v.Pc : "";
                Theme.Label(g, graphics ? "GRAPHICS" : "NETCODE", _h.FM(12 * s, true), _h.A(Theme.Accent), x, y + 6 * s, 16 * s, 0.6f * s);
                if (note.Length > 0) Theme.Label(g, note, _h.FB(11 * s), _h.A(Theme.Muted), x + 84 * s, y + 7 * s, 15 * s);
                float bw = 104 * s;
                if (graphics) FriendButton(g, "fr:tunescan", "SCAN MY PC", x + w - 2 * bw - 8 * s, y, bw, 28 * s, v.Pc.Length == 0);
                if (rows.Count > 0 && (!graphics || v.Pc.Length > 0)) FriendButton(g, "fr:tunebest:" + (graphics ? "graphics:" : "net:") + Tune.Plan(v.Tune, graphics), best ? "BEST: SET" : "USE BEST", x + w - bw, y, bw, 28 * s, !best);
                y += 34 * s;
                if (rows.Count == 0) Theme.Label(g, graphics ? "Start the game once: it makes its graphics settings then." : "Starting Friends...", _h.FB(13 * s), _h.A(Theme.Muted), x, y + 4 * s, 20 * s);
                foreach (var r in rows)
                {
                    float vw = 190 * s;
                    Theme.Label(g, r.Label, _h.FM(12 * s, true), _h.A(Theme.Text), x, y + 2 * s, 16 * s);
                    Theme.Label(g, r.BestShown.Length > 0 && v.Pc.Length > 0 ? "Suggested: " + r.BestShown + ". " + r.Why : r.Why, _h.FB(11 * s), _h.A(r.BestShown.Length > 0 && v.Pc.Length > 0 ? Theme.Warn : Theme.Dim), x, y + 19 * s, 15 * s);
                    if (r.Next.Length > 0) FriendButton(g, "fr:tune:" + r.Key + ":" + r.Now, r.Shown, x + w - vw, y + 3 * s, vw, 30 * s, false);
                    else Theme.Label(g, r.Shown, _h.FM(12 * s, true), _h.A(Theme.Muted), x + w - vw, y + 10 * s, 16 * s);
                    y += 40 * s;
                }
                y += 8 * s;
            }
        }

        void FriendButton(Graphics g, string id, string label, float x, float y, float w, float h, bool primary)
        {
            float s = _h.S;
            Theme.ButtonAnimated(g, label, x, y, w, h, s, primary, _h.Hov(id, _h.Hover == id), true, 12 * s, _h.Alpha, press: _h.Press(id));
            _h.AddHit(id, x, y, w, h);
        }

        public void Key(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) _h.Back();
            else if (e.KeyCode is Keys.Up or Keys.Down)
            {
                Choose(Math.Clamp(_sel + (e.KeyCode == Keys.Down ? 1 : -1), 0, Math.Max(0, Rows().Count - 1)));
                if (_sel < _scroll) _scroll = _sel;
                if (_sel >= _scroll + RowsShown) _scroll = _sel - RowsShown + 1;
                _h.Redraw();
                _h.Window.Update();   // (at once: ENTER right after this is for the row now marked)
            }
            else if (e.KeyCode == Keys.Enter && (_tab == 0 || _tab == 3) && _drawn != null && Who(_drawn) == _chosen) Click(For(_tab == 0 ? "fr:join" : "fr:sinvite", _drawn));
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
            else if (id == "fr:row") { _sel = rows.IndexOf(row!); _chosen = Who(row!); }
            else if (id.Split(':') is [_, "answer" or "hang", var call]) { if (row != null) _link.Send(new FriendsCommand { Op = id.Split(':')[1] == "answer" ? "answercall" : "hang", Name = name, Id = call }); }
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
                    _link.Send(new FriendsCommand { Op = "save", Name = name, SteamId = row.SteamId });
                    _note = name + " is in your friends. SEND MY CODE copies your code and opens your Steam chat: once they add you, the rest goes by itself.";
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
                case "fr:steam": Tab(3); _note = "Pick a friend. INVITE is for the lobby, SEND MY CODE for becoming friends here."; break;
                case "fr:export":
                    var include = MessageBox.Show(_h.Window, "Include IP addresses and private notes? No copies names only.", "OpenSmash", MessageBoxButtons.YesNoCancel);
                    if (include != DialogResult.Cancel) Send("export", "", include == DialogResult.Yes);
                    break;
                case "fr:refresh": Send("enter", "", true); break;
                case "fr:fav": Send("favorite", name); break;
                case "fr:chat": case "fr:call": if (row != null) Send(id[3..], name); break;
                case "fr:join": case "fr:invite": case "fr:forget": case "fr:unblock": if (row != null) Send(id[3..], name, code: code.Length > 0 ? code : FriendsCommand.NoCode); break;
                case "fr:mine": case "fr:online": case "fr:tray": case "fr:clip": case "fr:paste": case "fr:test": case "fr:discord": case "fr:import": case "fr:ports": case "fr:sound": case "fr:gamechat":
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
