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
    static class LauncherBrand
    {
        public const string Name = "Lumina Play";
    }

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
        /// <summary>the last key was a controller's button</summary>
        bool FromPad { get; }
        /// <summary>the launcher's own pages, as ALL OPTIONS shows them</summary>
        IReadOnlyList<(string Id, string Name, string Why)> Pages { get; }
        void OpenPage(string id);
        /// <summary>OpenSmash's folder, and its game started as the launcher does it</summary>
        string Root { get; }
        void PlaySmash();
        /// <summary>OpenSmash's account, which its own site signs in. Wanted: nobody is signed in here yet; Waits: the browser is open</summary>
        (bool Wanted, bool Waits, string Trouble) Account => default;
        void SignIn() { }
        /// <summary>whose account that is, "" when none is signed in or the launcher has no accounts; and the way to another one</summary>
        string SignedInAs => "";
        /// <summary>the launcher is not ready yet, or starts the game: what it says about that. Done: 0 to 1, less when it is not known; Ask: it did not work, boot:retry and boot:continue</summary>
        (string Title, string Text, float Done, bool Ask)? Waits => null;
        void SignOut() { }
    }

    sealed partial class FriendsPage
    {
        readonly IFriendsHost _h;
        readonly IFriendsLink _link;
        readonly BackgroundMusic _bgm = new();
        readonly PcHardwareProfile _pcProfile;
        int _tab;   // tab: 0 friends, 1 recent, 2 blocked, 3 Steam, 4 the game's settings, 5 the switches
        string _chosen = "", _note = "";   // _chosen: who the row on the screen is, whatever place it has now
        int _answered;
        bool _steamShown;

        public FriendsPage(IFriendsHost host, IFriendsLink link)
        {
            _h = host; _link = link; _press = Click; _motion = new Beat(host.Window, Moved);
            _pcProfile = PcProfile.Current(FriendsPlace.Folder);
            try
            {
                // This is a reuse limit, not an allocation. A window larger than the primary
                // display otherwise allocates a temporary back buffer for every paint.
                BufferedGraphicsManager.Current.MaximumBuffer = _pcProfile.PerformanceTier == "Compatibility"
                    ? new Size(1920, 1080) : new Size(3840, 2160);
            }
            catch { } // safe on low-memory / varied GPU PCs
            host.Window.MouseDown += (_, e) => { if (!_disposed && e.Button == MouseButtons.Left) TryDragBgmVolume(e.Location, true); };
            host.Window.MouseUp += (_, _) => EndBgmVolumeDrag();
            host.Window.MouseCaptureChanged += (_, _) => { if (_draggingBgmVol && !_h.Window.IsDisposed && !_h.Window.Capture) EndBgmVolumeDrag(); };
            host.Window.MouseMove += (_, e) => { if (!_disposed) { if (!TryDragBgmVolume(e.Location, false)) SyncPointerImmediate(e.Location); } };
            host.Window.KeyPress += (_, e) => { if (!_disposed) HandleCharInput(e); };
            host.Window.Activated += (_, _) => { if (!_disposed) UpdateBgmState(); };
            host.Window.Deactivate += (_, _) => { if (!_disposed) { EndBgmVolumeDrag(); ClosePreview(); _pointerActive = false; _bgm.SetFocusState(false); } };
            host.Window.MouseLeave += (_, _) => { if (!_disposed && !InsideClip()) { ClosePreview(); _pointerActive = false; _hovered = ""; _h.Redraw(); } };
            host.Window.Resize += (_, _) => { if (!_disposed) { UpdateIntroBounds(); UpdateBgmState(); if (!InsideClip()) { ClosePreview(); _pointerActive = false; _h.Redraw(); } } };
            RefreshMotionPreference();
            Look.RefreshSystemTheme();
            InitCatalog();
            Microsoft.Win32.UserPreferenceChangedEventHandler onPref = (_, _) =>
            {
                RefreshMotionPreference();
                Look.RefreshSystemTheme();
                _airA = -1;
                try { if (!host.Window.IsDisposed && host.Window.IsHandleCreated) host.Window.BeginInvoke(new Action(() => { if (!host.Window.IsDisposed) _h.Redraw(); })); }
                catch (InvalidOperationException) { }
            };
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += onPref;
            host.Window.Disposed += (s, e) =>
            {
                Microsoft.Win32.SystemEvents.UserPreferenceChanged -= onPref;
                DisposeIntroView();
                _bgm.Dispose();
                _motion.Dispose();
                _air?.Dispose(); _airBig?.Dispose();
                foreach (var f in _fonts.Values) f.Dispose(); _fonts.Clear();
                DisposeGamesResources();
                DisposeShelvesResources();
                DisposeCatalogResources();
            };
        }

        void StartBgmAfterIntro()
        {
            if (_disposed) return;
            bool focused = !_h.Window.IsDisposed && _h.Window.Visible && _h.Window.WindowState != FormWindowState.Minimized && Form.ActiveForm == _h.Window;
            bool suppressed = _link.View.Playing || !_link.View.Sound || InsideClip();
            _bgm.Start(_h.Root, focused, suppressed);
        }

        RectangleF _bgmSliderRect;
        bool _draggingBgmVol;
        internal bool IsDraggingBgmVol => _draggingBgmVol;

        void EndBgmVolumeDrag()
        {
            if (!_draggingBgmVol) return;
            _draggingBgmVol = false;
            if (!_h.Window.IsDisposed && _h.Window.Capture) _h.Window.Capture = false;
            _bgm.FlushVolume();
            _h.Redraw();
        }

        bool TryDragBgmVolume(Point pt, bool start)
        {
            if (_bgmSliderRect.Width <= 10)
            {
                if (_draggingBgmVol) EndBgmVolumeDrag();
                return false;
            }
            if (start)
            {
                if (!RectangleF.Inflate(_bgmSliderRect, 14, 10).Contains(pt)) return false;
                _draggingBgmVol = true;
                if (!_h.Window.IsDisposed) _h.Window.Capture = true;
            }
            if (!_draggingBgmVol) return false;
            if (!start && (Control.MouseButtons & MouseButtons.Left) == 0)
            {
                EndBgmVolumeDrag();
                return false;
            }
            float frac = Math.Clamp((pt.X - _bgmSliderRect.X) / _bgmSliderRect.Width, 0f, 1f);
            _bgm.SetVolume(frac, persist: false);
            _movedAt = _clock.Elapsed.TotalSeconds;
            _h.Redraw();
            return true;
        }

        void OpenMusicPicker()
        {
            float scale = _h.Window.DeviceDpi / 96f;
            using var sheet = new Sheet("Background Music", 540, scale);
            sheet.Title("Choose launcher soundtrack");
            sheet.Words("Loops smoothly at half volume after the opening animation, and fades out when minimized.", 14, Modern.MutedInk);
            void Pick(string modeId, string label)
            {
                bool active = _bgm.Mode == modeId;
                sheet.Pill("bgm-" + modeId, active ? "✓  " + label : label, active, () =>
                {
                    _bgm.SelectMode(modeId);
                    UpdateBgmState();
                    _note = modeId == "rotate" ? $"Music: Rotate each launch (now playing {_bgm.CurrentTitle})" : $"Music: {_bgm.CurrentTitle}";
                    sheet.Close();
                });
            }
            Pick("rotate", $"Rotate on Every Launch  (Playing: {_bgm.CurrentTitle})");
            foreach (var track in BackgroundMusic.Catalog)
            {
                if (FindMediaAsset(_h.Root, track.FileName).Length > 0)
                    Pick(track.Id, track.Title);
            }
            sheet.Row((_bgm.Muted ? "Unmute Music" : "Mute Music", false, () =>
            {
                _bgm.ToggleMute();
                UpdateBgmState();
                sheet.Close();
            }), ("Close", true, () => sheet.Close()));
            sheet.ShowDialog(_h.Window);
            _h.Redraw();
        }

        void UpdateBgmState()
        {
            if (_disposed || _h.Window.IsDisposed) return;
            bool focused = _h.Window.Visible && _h.Window.WindowState != FormWindowState.Minimized && Form.ActiveForm == _h.Window;
            _bgm.SetFocusState(focused);
            _bgm.SetSuppressed(_link.View.Playing || !_link.View.Sound || InsideClip());
        }


        // (the view can be replaced by a newer one at any moment, from another thread: whoever needs two things of it takes it once)
        List<FriendRow> Rows(FriendsView? v = null) { v ??= _link.View; return _tab switch { 0 => v.Friends, 1 => v.Recent, 3 => v.Steam, 4 or 5 => new(), _ => v.Blocked }; }
        const char Mark = '\u001f';
        string Who(FriendRow r) => _tab == 3 ? r.SteamId.ToString() : r.Name;
        // A button's or row's id holds whom it was drawn for: when the list changes between the press and the release, the
        // id under the mouse is another one and nothing is done.
        string For(string id, FriendRow r) => id + Mark + Who(r) + Mark + r.Code;
        void Send(string op, string name = "", bool yes = false, string code = "", string note = "") => _link.Send(new FriendsCommand { Op = op, Name = name, Yes = yes, Code = code, Note = note });
        bool Sure(string text) => Modern.Ask(_h.Window, "Are you sure?", text, "YES", "NO") == 0;

        /// <summary>null: closed without an answer, so it is asked again later</summary>
        bool? Ask3(string text) => Modern.Ask(_h.Window, LauncherBrand.Name, text, "YES", "NO") switch { 0 => true, 1 => false, _ => null };

        public void Enter()
        {
            Tab(0);
            _guide = 0;
            _note = "";
            Send("enter");
        }

        /// <summary>a new view came: the chosen row stays chosen when the order changed; a question is asked</summary>
        public void Changed(bool shown)
        {
            SyncAutoCoversPreference();
            UpdateBgmState();
            if (_link.View.Ask is { } ask && ask.Id != _answered)
            {
                _answered = ask.Id;
                var (yes, silence) = FriendsQuestion.Show(_h.Window, ask);
                _link.Send(new FriendsCommand { Op = "answer", Id = ask.Id.ToString(), Yes = yes, Silence = silence });
            }
            if (shown) { if (_link.View.GuideSeen && !_gate) { AskSteam(); AskReport(); } _h.Redraw(); }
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

        /// <summary>what can be done with a row: its buttons, and the first part of its menu</summary>
        (string Id, string Label)[] Acts(FriendsView v, FriendRow row) => _tab switch
        {
            0 => new[] { ("fr:join", "JOIN LOBBY"), ("fr:invite", "INVITE"), ("fr:chat", row.Unread > 0 ? $"MESSAGE ({row.Unread})" : "MESSAGE"),
                v.Call.Length == 0 || v.CallWith != row.Name ? ("fr:call", "CALL") : v.Call == "Ringing" ? ("fr:answer:" + v.CallId, "ANSWER") : ("fr:hang:" + v.CallId, "HANG UP"), ("fr:edit", "EDIT"), ("fr:fav", row.Favorite ? "UNSTAR" : "STAR"), ("fr:remove", "REMOVE") },
            1 when row.Ask.Length > 0 && row.Detail.StartsWith("wants to be your friend") => new[] { ("fr:addrecent", "APPROVE"), ("fr:block", "BLOCK"), ("fr:decline", "DECLINE") },
            1 => new[] { ("fr:addrecent", "ADD FRIEND"), ("fr:block", "BLOCK"), ("fr:forget", "REMOVE") },
            3 => new[] { row.State.Length == 0 ? ("fr:sadd", "ADD FRIEND") : ("fr:steamcard", "SEND AGAIN"), ("fr:sinvite", "INVITE"), ("fr:steamfind", v.SteamFind ? "AUTO-ADD: ON" : "AUTO-ADD: OFF") },
            _ => new[] { ("fr:unblock", "UNBLOCK") },
        };

        // ---- right click on a name: everything that can be done with them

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
            if (row.Sends.Length > 0) all.Add(("fr:reports:" + row.Sends, row.Sends == "yes" ? "STOP SENDING THEM REPORTS" : "SEND THEM REPORTS"));
            all.Add(("", ""));
            all.Add(("fr:remove", "REMOVE FRIEND"));
            all.Add(("fr:block", "BLOCK"));
            return all;
        }

        bool SpotHiddenByScroll(Spot spot) =>
            _card.Length == 0 && _markerClip is { } clip && (spot.R.Bottom <= clip.Top || spot.R.Top >= clip.Bottom);

        /// <summary>id: what is under the mouse. False: no name is there</summary>
        public bool Menu(string id, Point screen)
        {
            if (_spots.FirstOrDefault(p => Marked(p.Id)) is { Id: not null } on && Same(on.Id) == Same(id) && SpotHiddenByScroll(on))
            { _steer = true; _h.Redraw(); return true; }
            if (id.StartsWith("fr:game:"))
            {
                _card = "game:" + id[(id.IndexOf(':', 8) + 1)..]; Tap("select"); _h.Redraw(); return true;
            }
            if (id.StartsWith("fr:catopen:"))
            {
                return Click(id);
            }
            var drawn = id.Split(Mark);   // (also on the words at a row's right end)
            if (!id.StartsWith("fr:") || drawn.Length != 3 || Rows().FirstOrDefault(r => Who(r) == drawn[1] && r.Code == drawn[2]) is not { } row) return false;
            if (_tab == 0 && _screen is "" or "messages") (_screen, _slide) = ("", 0);
            (_chosen, _card, _more) = (Who(row), Who(row), true);
            Tap("select");
            _h.Redraw();
            return true;
        }
        /// <summary>the launcher does something of its own before a click</summary>
        public Func<string, bool> Press { set => _press = value; }
        Func<string, bool> _press;

        public void Key(KeyEventArgs e)
        {
            if (IntroActive) { SkipIntro(); e.Handled = true; return; }
            _pad = _h.FromPad;
            _pointerActive = false;
            if (e.KeyCode == Keys.F11 || (_cinema && e.KeyCode == Keys.Escape && _card.Length == 0 && !_searchEditing))
            { ToggleCinema(); e.Handled = true; return; }

            // Inline catalog search editing (no pop-out modal!)
            if (_screen == "catalog" && _card.Length == 0 && _searchEditing)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    if (_catalogSearch.Length > 0) { SetCatalogSearch(""); }
                    else { _searchEditing = false; _h.Redraw(); }
                    e.Handled = e.SuppressKeyPress = true;
                    return;
                }
                if (e.KeyCode == Keys.Enter)
                {
                    _searchEditing = false;
                    _h.Redraw();
                    e.Handled = e.SuppressKeyPress = true;
                    return;
                }
                if (e.KeyCode == Keys.Back || (_searchSelected && e.KeyCode == Keys.Delete))
                {
                    if (_catalogSearch.Length > 0)
                    {
                        if (_searchSelected) SetCatalogSearch("");
                        else if (e.Control)
                        {
                            string t = _catalogSearch.TrimEnd();
                            int sp = t.LastIndexOf(' ');
                            SetCatalogSearch(sp > 0 ? t[..sp] : "");
                        }
                        else SetCatalogSearch(_catalogSearch[..^1]);
                    }
                    e.Handled = e.SuppressKeyPress = true;
                    return;
                }
                if (e.Control && e.KeyCode == Keys.V)
                {
                    try
                    {
                        if (Clipboard.ContainsText())
                        {
                            string clip = Clipboard.GetText().Replace("\r", " ").Replace("\n", " ").Trim();
                            var prefix = _searchSelected ? "" : _catalogSearch;
                            if (clip.Length > 0) SetCatalogSearch((prefix + clip)[..Math.Min(80, prefix.Length + clip.Length)]);
                        }
                    }
                    catch { }
                    e.Handled = e.SuppressKeyPress = true;
                    return;
                }
                if (e.Control && e.KeyCode == Keys.A)
                {
                    _searchSelected = _catalogSearch.Length > 0;
                    _h.Redraw();
                    e.Handled = e.SuppressKeyPress = true;
                    return;
                }
                if (e.KeyCode is Keys.Down or Keys.Up)
                {
                    _searchEditing = false;
                    _steer = true;
                    Go(e.KeyCode);
                    e.Handled = true;
                    return;
                }
                // Let normal typing keys flow through to HandleCharInput
                return;
            }

            if (_screen == "catalog" && _card.Length == 0 && e.KeyCode == Keys.OemQuestion && !e.Control && !e.Alt)
            {
                _searchEditing = true;
                _focus = "fr:catsearch";
                _h.Redraw();
                e.Handled = e.SuppressKeyPress = true;
                return;
            }

            if (e.KeyCode is Keys.Escape or Keys.Back) Leave();
            else if (e.KeyCode is Keys.Up or Keys.Down or Keys.Left or Keys.Right) { _steer = true; Go(e.KeyCode); }
            else if ((e.KeyCode is Keys.OemOpenBrackets or Keys.OemCloseBrackets || (_pad && e.KeyCode is Keys.PageUp or Keys.PageDown)) && _card.Length == 0 && _screen is "games" or "catalog" or "downloads" or "gta")
            {
                var tabs = new[] { "home", "games", "catalog", "downloads", "gta" };
                int idx = Array.IndexOf(tabs, _screen);
                bool prev = e.KeyCode is Keys.OemOpenBrackets or Keys.PageUp;
                string next = tabs[(idx + (prev ? tabs.Length - 1 : 1)) % tabs.Length];
                Click("fr:gtab:" + next);
            }
            else if (e.KeyCode is Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End)
            {
                if (_spots.Count == 0) return;
                int at = Math.Max(0, _spots.FindIndex(p => Marked(p.Id))), to = Math.Clamp(e.KeyCode switch { Keys.PageUp => at - 5, Keys.PageDown => at + 5, Keys.Home => 0, _ => _spots.Count - 1 }, 0, _spots.Count - 1);
                if (to == at) return;
                (_focus, _steer) = (_spots[to].Id, true);
                Tap("move");
                _h.Redraw();
                _h.Window.Update();
            }
            else if (e.KeyCode is Keys.Apps or Keys.Delete or Keys.X) Menu(_focus, Cursor.Position);
            else if (e.KeyCode is Keys.Enter or Keys.Space) Click("fr:ok");
        }

        public void Wheel(int delta)
        {
            if (_card.Length > 0 || delta == 0) return;
            if (_screen.Length > 0 || _tab != 0)
            {
                _steer = false;
                _wheelAt = _clock.Elapsed.TotalSeconds;
                float step = (delta / 120f) * 165f;
                if (Math.Abs(step) < 42f) step = Math.Sign(delta) * 42f;
                _slide -= step;
                _h.Redraw();
            }
            else Go(delta > 0 ? Keys.Left : Keys.Right);
        }

        void Tab(int tab) { _tab = tab; _screen = _card = _chosen = ""; _more = false; _slide = 0; _hovered = _h.Hover; }

        // claim: the Steam account comes from a friend code. Nobody has said that it is theirs, and it goes with the code's address only
        void Edit(string title, FriendRow row, bool add, bool claim = false)
        {
            using var dialog = new FriendForm(title, row.Name, row.Code, row.Note, row.Room, _h.Window.DeviceDpi / 96f);
            if (dialog.ShowDialog(_h.Window) != DialogResult.OK) return;
            string old = add ? "" : row.Name;
            var others = _link.View.Friends.Where(f => f.Name != old).ToList();
            if (others.Any(f => string.Equals(f.Name, dialog.FriendName, StringComparison.OrdinalIgnoreCase)))
            {
                Modern.Tell(_h.Window, "You already have a friend with that name.");
                return;
            }
            if (dialog.Code.Length > 0 && others.FirstOrDefault(f => f.Code == dialog.Code) is { } same && !Sure($"{same.Name} already has that address. Save anyway?")) return;
            _link.Send(new FriendsCommand { Op = "save", Old = old, Name = dialog.FriendName, Code = dialog.Code, Note = dialog.Note, Room = dialog.Room,
                SteamId = !add || claim && dialog.Code != row.Code ? 0 : row.SteamId, Claim = claim, Id = row.Ask });
            _chosen = dialog.FriendName;
        }

        /// <summary>one press on somebody of the Steam list: the request is copied and their Steam chat opens. Sending it is the player's own step</summary>
        void AddSteam(FriendRow them)
        {
            var friends = _link.View.Friends;
            var ask = new FriendsCommand { Op = "steamcard", Name = them.Name, SteamId = them.SteamId };
            if (friends.FirstOrDefault(f => f.SteamId == them.SteamId) is { } there)
            {
                if (there.Code.Length > 0) _note = there.Name + " is already your friend."; else _link.Send(ask);
                return;
            }
            var typed = friends.FirstOrDefault(f => string.Equals(f.Name, them.Name, StringComparison.OrdinalIgnoreCase));
            if (typed == null) _link.Send(new FriendsCommand { Op = "save", Name = them.Name, SteamId = them.SteamId });
            else if (typed.SteamId != 0) { _note = "You already have a friend with that name."; return; }
            else if (!Sure($"{typed.Name} is already in your friends. Is that this Steam friend?")) return;
            else _link.Send(new FriendsCommand { Op = "save", Old = typed.Name, Name = them.Name, Code = typed.Code, Note = typed.Note, Room = typed.Room, SteamId = them.SteamId });
            if (typed is not { Code.Length: > 0 }) _link.Send(ask);
        }

        /// <summary>true when the id was one of the page's</summary>
        public bool Click(string id)
        {
            if (IntroActive) { SkipIntro(); return true; }
            if (!id.StartsWith("fr:")) return false;
            if (_spots.FirstOrDefault(p => p.Id == id) is { Id: not null } clickedSpot)
                _lastClickOrigin = new PointF(clickedSpot.R.X + clickedSpot.R.Width / 2f, clickedSpot.R.Y + clickedSpot.R.Height / 2f);
            else if (!_h.Window.IsDisposed)
                _lastClickOrigin = _h.Window.PointToClient(Cursor.Position);
            if (id is not ("fr:catsearch" or "fr:catsearchclear")) _searchEditing = false;
            if (id is "fr:leave" or "fr:backdrop" or "fr:closecard") { Leave(); return true; }
            if (id=="fr:panel") return true;
            if (id == "fr:bgm") { _bgm.ToggleMute(); UpdateBgmState(); _h.Redraw(); return true; }
            if (id == "fr:bgmvol") { if (TryDragBgmVolume(_h.Window.PointToClient(Cursor.Position), true)) { _draggingBgmVol = false; if (!_h.Window.IsDisposed) _h.Window.Capture = false; _bgm.FlushVolume(); _h.Redraw(); } return true; }
            if (id == "fr:bgmsong") { OpenMusicPicker(); return true; }
            if (id=="fr:cinema") { ToggleCinema(); return true; }
            if (id=="fr:max") { ToggleMaximizeAnimated(); return true; }
            if (id == "fr:options") { Menu(_focus, default); return true; }
            if (id == "fr:ok")
            {
                if (_spots.FirstOrDefault(p => Marked(p.Id)) is not { Id: not null } on) return true;
                if (SpotHiddenByScroll(on)) { _steer = true; _h.Redraw(); return true; }   // reveal an offscreen item before activating it
                Kick("size:" + Same(on.Id), -3.2f);
                return _press(on.Id);
            }
            Tap("select");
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
            else if (id.StartsWith("fr:guide:")) { _guide = id[9] - '0'; if (_guide == 0) { if (!_link.View.GuideSeen) Send("guide", yes: !_noSteam); } }
            else if (id.StartsWith("fr:voiceauto:")) Send("voiceauto", "", id.EndsWith(":on"));
            else if (id is "fr:row" or "fr:tile") { _chosen = _card = Who(row!); _more = false; }
            else if (id == "fr:signin") { _h.SignIn(); }
            else if (id == "fr:fixsteam") Send("fixsteam");
            else if (id == "fr:goback") Send("goback");
            else if (id == "fr:steamguide") _screen = "steamguide";
            else if (id == "fr:steamfile")
            {   // (the folder opens with the right file marked)
                string file = System.IO.Path.Combine(_link.View.Root, "friends_addon", "steam", "OpenSmash-Steam.exe");
                if (!System.IO.File.Exists(file)) file = System.IO.Path.Combine(_link.View.Root, "OpenSmash.exe");
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "/select,\"" + file + "\"") { UseShellExecute = true })?.Dispose(); } catch (System.ComponentModel.Win32Exception) { _note = "It is here: " + file; }
            }
            else if (id == "fr:signout")
            {   // (the page to sign in is there right after it: with the same account or another one)
                if (_link.View.Playing) _note = "Close your game first, then sign out.";
                else if (Sure("Sign out of OpenSmash? Then sign in with any account you like. Your friends and settings stay.")) { _screen = ""; _h.SignOut(); }
            }
            else if (id == "fr:more") _more = true;
            else if (id.StartsWith("fr:go:"))
            {
                string dest = id[6..];
                if (dest is "games" or "catalog" or "downloads" or "gta") SwitchTab(dest);
                else { Tab(0); _screen = dest; if (_screen == "add") Send("enter"); else if (_screen is "menu" or "updates") LookForGames(); }
            }
            else if (id == "fr:updatelook") { Send("update"); LookForGames(true); }
            else if (id.StartsWith("fr:page:")) _h.OpenPage(id[8..]);
            else if (id == "fr:tennis" && Tennis.Executable(_link.View.TennisExe)) PlayTennis();
            else if (id == "fr:kartmod") _note = _kartMod is { } kart ? kart.Words().Why : "";
            else if (id == "fr:kartback") KartBack();
            else if (id.StartsWith("fr:kart") && id != "fr:kartnotes") PlayKart(row?.Name ?? "");
            else if (CatalogClick(id)) { }
            else if (GtaClick(id)) { }
            else if (id.StartsWith("fr:game")) GameClick(id);
            else if (id.StartsWith("fr:web:") && GameLibrary.More.Any(m => m.Repo == id[7..]))
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://github.com/" + id[7..] + "/releases/latest") { UseShellExecute = true })?.Dispose(); _note = "Opened in your browser. When it is set up, press Look Again."; }
                catch (System.ComponentModel.Win32Exception) { _note = "Your browser did not open"; }
            else if (id.Split(':') is [_, "answer" or "hang", var call]) { if (row != null) _link.Send(new FriendsCommand { Op = id.Split(':')[1] == "answer" ? "answercall" : "hang", Name = name, Id = call }); }
            else if (id.StartsWith("fr:steamis:"))
            {
                if (row == null || row.SteamAsk != id[11..]) _note = "That changed just now: look again.";
                else if (Ask3($"Is {row.SteamName} on Steam the same person as {name}?\n\n{name}'s PC says so. YES only if you know it: then your friends and theirs, who are on both your Steam lists, are added by themselves.") is { } sure)
                    _link.Send(new FriendsCommand { Op = sure ? "befriend" : "refuse", Name = name, Code = code, Id = row.SteamAsk });
            }
            else if (id.StartsWith("fr:reports:")) { if (row != null) Send("reports", name, id != "fr:reports:yes", code); }
            else if (id.StartsWith("fr:approve:"))
            {
                if (_link.View.Recent.FirstOrDefault(r => r.Ask == id[11..]) is { } who) _link.Send(new FriendsCommand { Op = "befriend", Name = who.Name, Code = who.Code, Id = who.Ask });
                else _note = "That changed just now: look again.";
            }
            else if (id.StartsWith("fr:addsteam:")) { if (_link.View.Steam.FirstOrDefault(r => r.SteamId.ToString() == id[12..]) is { } them) AddSteam(them); }
            else if (id.StartsWith("fr:notnow:")) _link.Send(new FriendsCommand { Op = "notnow", Id = id[10..] });
            else if (id.StartsWith("fr:accept:")) _link.Send(new FriendsCommand { Op = "accept", Id = id[10..] });
            else if (id.Split(':') is [_, "host" or "rehost" or "vis" or "again", var shown]) Send(id.Split(':')[1] is "vis" ? "visibility" : id.Split(':')[1], note: shown);
            else switch (id)
            {
                case "fr:theme":
                    Look.CycleMode();
                    _airA = -1;
                    break;
                case "fr:back": Leave(); break;
                case "fr:guidesteam": if (_link.View.SteamAsked) goto case "fr:steamfind"; _noSteam = !_noSteam; break;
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
                case "fr:update": _link.Send(new FriendsCommand { Op = "update", Note = _link.View.UpdateTo.Length > 0 ? "now" : "" }); break;
                case "fr:mods": case "fr:autoupdate": Send(id[3..]); break;
                case "fr:autocovers":
                    if (_link.View.AutoCovers && !_coverOptOutPending) { _coverOptOutPending = true; CancelAutoCovers(); }
                    else { _coverOptOutPending = false; _coverRetryAfter.Clear(); }
                    Send(id[3..]);
                    break;
                case "fr:sadd":   // (one press: Steam has the name, and the address comes by itself or with a code)
                    if (row != null) AddSteam(row);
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
                    else if (row.Ask.Length > 0) _link.Send(new FriendsCommand { Op = "befriend", Name = name, Code = row.Code, Id = row.Ask });   // (APPROVE is one press)
                    else Edit("Add friend", new FriendRow { Name = name, Code = row.Code, SteamId = row.SteamId }, true);
                    break;
                case "fr:remove": if (row != null && Sure($"Remove {name} from your friends?")) Send("remove", name); break;
                case "fr:block": if (row != null && Sure($"Block {name}? They leave your friends and recent players. This does not stop them joining with your room code.")) Send("block", name, code: code); break;
                case "fr:sinvite":
                    if (row != null && Sure($"Copy an invite and open the Steam chat with {name}? You send it yourself."))
                        _link.Send(new FriendsCommand { Op = "steam", Name = name, SteamId = row.SteamId });
                    break;
                case "fr:steam": Tab(3); _note = "Pick a friend. INVITE is for the lobby, ADD FRIEND for becoming friends here."; break;
                case "fr:export":
                    int include = Modern.Ask(_h.Window, "Copy my list", "Include IP addresses and private notes?", "INCLUDE THEM", "NAMES ONLY");
                    if (include >= 0) Send("export", "", include == 0);
                    break;
                case "fr:refresh": Send("enter", "", true); break;
                case "fr:fav": Send("favorite", name); break;
                case "fr:collect": if (!_link.View.Collect || Sure("Stop collecting reports? Those that are here are deleted.")) Send("collect"); break;
                case "fr:report": case "fr:chat": case "fr:call": if (row != null) Send(id[3..], name); break;
                case "fr:decline": if (row != null) _link.Send(new FriendsCommand { Op = "refuse", Name = name, Code = row.Code, Id = row.Ask }); break;
                case "fr:join": case "fr:invite": case "fr:forget": case "fr:unblock": if (row != null) Send(id[3..], name, code: code.Length > 0 ? code : FriendsCommand.NoCode); break;
                case "fr:soundtest": case "fr:kartnotes": case "fr:onlinenotes": case "fr:tellgame": case "fr:funny": case "fr:openlobby": case "fr:logs": case "fr:voice": case "fr:reportcopy": case "fr:bugform": case "fr:mine": case "fr:online": case "fr:tray": case "fr:clip": case "fr:paste": case "fr:test": case "fr:discord": case "fr:import": case "fr:ports": case "fr:sound": case "fr:gamechat": case "fr:groupchat":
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
            var parts = ask.Text.Split("\n\n", 2);
            var (said, silent) = Modern.Question(owner, parts.Length > 1 ? parts[0] : LauncherBrand.Name, parts[^1], ask.CanSilence ? ask.Silence : "", ask.Yes, ask.No);
            return (said == 0, said == 0 && silent);
        }
    }
}
