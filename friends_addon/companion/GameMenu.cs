// SPDX-License-Identifier: GPL-3.0-or-later
// FRIENDS inside the game: a panel over Smash with everything that the launcher's page has, for the controller and the keyboard.
// Both sticks pressed (in the game's menus) or F10 opens it. The controller comes from route\route.c, which keeps player 1's
// buttons from the game while the panel is open and leaves them alone in every fight. The game keeps the focus.
#nullable enable
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO.MemoryMappedFiles;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    /// <summary>player 1's buttons, from the game that runs</summary>
    sealed class MenuPad : IDisposable
    {
        MemoryMappedFile? _file;
        MemoryMappedViewAccessor? _view;
        int _process, _opened;
        long _again;

        public bool Attach(int process)
        {
            if (process != _process) { Dispose(); _process = process; _again = 0; }
            if (_view != null) return true;
            if (process == 0 || Environment.TickCount64 < _again) return false;
            _again = Environment.TickCount64 + 3000;
            try
            {
                _file = MemoryMappedFile.OpenExisting("Local\\osf_menu_" + process, MemoryMappedFileRights.ReadWrite);
                _view = _file.CreateViewAccessor(0, 24);
                if (_view.ReadInt32(0) != 0x314D534F) { Dispose(); _process = process; return false; }   // "OSM1"
                _opened = _view.ReadInt32(8);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Dispose(); _process = process; return false; }
        }

        /// <summary>both sticks were pressed since this was asked last</summary>
        public bool Opened() { if (_view == null) return false; int now = _view.ReadInt32(8); bool news = now != _opened; _opened = now; return news; }
        public bool Fight => _view != null && _view.ReadInt32(20) != 0;
        /// <summary>the buttons held now; 0 when the game does not read a controller</summary>
        public uint Held => _view != null && (uint)Environment.TickCount - _view.ReadUInt32(12) < 500 ? _view.ReadUInt32(4) : 0;
        /// <summary>said again and again while the panel is open: without it the buttons are the game's again within a second</summary>
        public void Want(bool open) => _view?.Write(16, open ? Math.Max(1, (uint)Environment.TickCount) : 0u);
        public void Dispose() { try { Want(false); } catch (ObjectDisposedException) { } _view?.Dispose(); _file?.Dispose(); _view = null; _file = null; _process = 0; }
    }

    interface IGameMenuHost
    {
        FriendsView View { get; }
        void Do(FriendsCommand c);
        void Write(string friend);
        bool? Mute();
        /// <summary>null: no call and no voice chat</summary>
        bool? Muted { get; }
        float Level { get; }
        (string Microphone, string Speakers) Devices { get; }
        void Choose(string microphone, string speakers);   // (and what Voice.Tuned says)
        void TestSound();
        string Root { get; }
        (string Name, string Code, ulong Steam) CopiedCard();
        /// <summary>the last messages with them, which are read by this</summary>
        List<(string From, string Text)> Lines(string friend);
    }

    sealed class GameMenu : Overlay
    {
        sealed class Row
        {
            public string Key = "", Title = "", Detail = "", Value = "";
            public Action? Do;
            public Action<int>? Turn;   // left and right
            public FriendRow? Friend;
            public bool Hot, Head, Warn;
            public float Bar = -1;
        }

        const float W = 1120, H = 800, RowH = 66;
        const int Shown = 8;
        static readonly string[] Tabs = { "friends", "lobby", "voice", "more" }, TabNames = { "FRIENDS", "LOBBY", "VOICE CHAT", "OPTIONS" };
        static readonly string[] Quick = { "GG!", "One more?", "Get rekt 😂", "Too easy 😈", "Invite me", "Lag?", "Back in 2 minutes", "Last one" };
        readonly IGameMenuHost _host;
        readonly GameKeys _keys;
        readonly MenuPad _pad = new();
        readonly System.Windows.Forms.Timer _poll = new() { Interval = 150 };
        readonly Dictionary<(int Kind, int Px), Font> _fonts = new();
        List<(string Page, string Row)> _path = new() { ("friends", "") };
        List<Row> _rows = new();
        int _sel, _scroll;
        string _key = "";   // the chosen row, whatever place it has now
        float _s = 1;
        bool _open;
        uint _was;
        long _repeat, _level, _gameMenu;
        (FriendsAsk Ask, TaskCompletionSource<(bool, bool)> Answer, DateTime Until)? _ask;

        public GameMenu(IGameMenuHost host)
        {
            _host = host;
            _keys = new GameKeys(this, Press);
            Text = "OpenSmash friends";
            _ = Handle;
            _poll.Tick += (_, _) => Poll();
            _poll.Start();
        }

        public bool Open => _open;
        /// <summary>the game's own settings menu was opened a moment ago: ENTER is for that one</summary>
        public bool GameMenuOpen => Environment.TickCount64 < _gameMenu;

        // ---- open and close

        public void Toggle() { if (_open) Shut(); else Begin("friends"); }

        void Begin(string page)
        {
            nint game = GameKeys.Smash();
            if (game == 0) return;
            _pad.Attach(GameKeys.Process(game));
            if (_pad.Fight || !_keys.Take(game)) return;   // (in a fight the keys and buttons are the fight's)
            _open = true;
            _path = new() { (page, "") };
            _key = "";
            _was = 0xFFFF;   // (what is held now is not a press)
            _pad.Want(true);
            _poll.Interval = 33;
            _host.Do(new FriendsCommand { Op = "enter" });
            Up();
        }

        public void Shut()
        {
            if (!_open) return;
            _open = false;
            _pad.Want(false);
            _keys.Let();
            _poll.Interval = 150;
            Hide();
            if (_ask is { } q) { _ask = null; q.Answer.TrySetResult((false, false)); }
        }

        /// <summary>a question of the engine's, asked in the game</summary>
        public Task<(bool Yes, bool Silence)> Ask(FriendsAsk ask)
        {
            if (_ask is { } before) before.Answer.TrySetResult((false, false));
            _ask = null;
            if (!_open) Begin("friends");
            if (!_open) return Task.FromResult((false, false));
            var answer = new TaskCompletionSource<(bool, bool)>();
            _ask = (ask, answer, DateTime.UtcNow.AddMinutes(2));
            _sel = 0; _key = "yes";
            Up();
            return answer.Task;
        }

        void Answer(bool yes, bool silence = false)
        {
            if (_ask is not { } q) return;
            _ask = null; _key = "";
            Up();
            q.Answer.TrySetResult((yes, silence));
        }

        /// <summary>something of what it shows is another now</summary>
        public void News() { if (_open) Up(); }

        void Poll()
        {
            nint game = GameKeys.Smash();
            if (OnTheWay(game)) return;
            if (game == 0) { if (_open) Shut(); return; }
            if (!_keys.Look()) { Shut(); return; }
            _pad.Attach(GameKeys.Process(game));
            if (!_open)
            {
                if (GameKeys.Pressed(0x70) || GameKeys.Pressed(0x1B)) _gameMenu = Environment.TickCount64 + 30000;   // (F1, Esc)
                if (_pad.Opened()) Begin("friends");
                return;
            }
            if (_pad.Opened() || _pad.Fight) { Shut(); return; }   // (a fight begins: the controller is the game's)
            _pad.Want(true);
            if (_ask is { } q && DateTime.UtcNow > q.Until) { Answer(false); return; }
            uint held = _pad.Held, news = held & ~_was;
            long now = Environment.TickCount64;
            const uint Arrows = 0xF000;
            if ((held & Arrows) != 0 && (held & Arrows) == (_was & Arrows)) { if (now >= _repeat) { news |= held & Arrows; _repeat = now + 110; } }
            else _repeat = now + 380;
            _was = held;
            if (news != 0) Button(news);
            else if (Page == "voice" && _host.Muted != null && now >= _level) { _level = now + 100; Up(); }
        }

        void Button(uint b)
        {
            bool Is(int bit) => (b & (1u << bit)) != 0;
            if (Typing)
            {
                if (Is(13)) Step(-1, 0); else if (Is(15)) Step(1, 0);
                else if (Is(12)) Step(0, -1); else if (Is(14)) Step(0, 1);
                else if (Is(0)) Put(Board[_kr][_kc]);
                else if (Is(1)) { if (_typed.Length > 0) Put("DELETE"); else Back(); }
                else if (Is(2)) Put("SPACE"); else if (Is(3)) Put("SHIFT");
                else if (Is(10)) Send(); else if (Is(11)) Shut();
                return;
            }
            if (Is(13)) Move(-1); else if (Is(15)) Move(1);
            else if (Is(12)) Turn(-1); else if (Is(14)) Turn(1);
            else if (Is(0)) Choose();
            else if (Is(1)) Back();
            else if (Is(8) && Pointed.Length > 0) Shortcut("join"); else if (Is(9) && Pointed.Length > 0) Shortcut("call");
            else if (Is(6) || Is(8)) Tab(-1); else if (Is(7) || Is(9)) Tab(1);
            else if (Is(3)) Shortcut("quick"); else if (Is(2)) Shortcut("invite");
            else if (Is(10) || Is(11)) Shut();
        }

        void Press(int key, int scan, bool ctrl, bool alt)
        {
            if (!_open) return;
            if (Typing)
            {
                if (key == 0x26) Step(-1, 0); else if (key == 0x28) Step(1, 0); else if (key == 0x25) Step(0, -1); else if (key == 0x27) Step(0, 1);
                else if (key is 0x0D or 0x20) Put(Board[_kr][_kc]); else if (key == 0x08) Put("DELETE"); else if (key == 0x1B) Back(); else if (key == 0x79) Shut();
                return;
            }
            switch (key)
            {
                case 0x26: Move(-1); break;
                case 0x28: Move(1); break;
                case 0x25: Turn(-1); break;
                case 0x27: Turn(1); break;
                case 0x0D: case 0x20: Choose(); break;
                case 0x1B: case 0x08: Back(); break;
                case 0x09: Tab(1); break;
                case 'Q': Tab(-1); break;
                case 'E': Tab(1); break;
                case 'M': Shortcut("chat"); break;
                case 'I': Shortcut("invite"); break;
                case 'J': Shortcut("join"); break;
                case 'C': Shortcut("call"); break;
                case 0x79: Shut(); break;   // F10
            }
        }

        // ---- moving about

        string Page => _path[^1].Page;
        Row? Chosen => _sel >= 0 && _sel < _rows.Count ? _rows[_sel] : null;

        void Move(int by)
        {
            _said = "";
            if (_rows.All(r => r.Head)) return;
            do _sel = (_sel + by + _rows.Count) % _rows.Count; while (_rows[_sel].Head);
            _key = _rows[_sel].Key;
            Up();
        }

        void Turn(int by) { if (Chosen?.Turn is { } turn) { turn(by); Up(); } else if (_path.Count == 1 && _ask == null) Tab(by); }
        void Choose() { _said = ""; if (Chosen is not { } r) return; if (r.Do != null) r.Do(); else r.Turn?.Invoke(1); if (_open) Up(); }
        void Go(string page) { _path[^1] = (Page, _key); _path.Add((page, "")); _key = ""; _sel = 0; }
        void Back()
        {
            if (_ask != null) { Answer(false); return; }
            if (_path.Count == 1) { Shut(); return; }
            _path.RemoveAt(_path.Count - 1);
            _key = _path[^1].Row;
            Up();
        }
        void Tab(int by)
        {
            if (_ask != null) return;
            int at = Array.IndexOf(Tabs, _path[0].Page);
            _path = new() { (Tabs[(at + by + Tabs.Length) % Tabs.Length], "") };
            _key = "";
            Up();
        }

        /// <summary>the friend that the shortcuts are for</summary>
        string Pointed => Chosen?.Friend is { } f && _path.Count == 1 ? f.Name : Page.StartsWith("friend:") ? Page[7..] : "";

        void Shortcut(string what)
        {
            string name = Pointed;
            if (name.Length == 0 || _ask != null || !_host.View.Friends.Any(x => x.Name == name)) return;
            if (what == "quick") { Go("quick:" + name); Up(); }
            else if (what == "chat") Write(name);
            else if (what == "join") MoveTo("join", name, "Going to " + name + "'s lobby");
            else if (what == "call") { var v = _host.View; Friend(v.CallWith != name || v.Call.Length == 0 ? "call" : v.Call == "Ringing" ? "answercall" : "hang", name); }
            else Friend("invite", name);
        }

        void Write(string name) { Shut(); _host.Write(name); }
        void Say(string op, string note = "") => _host.Do(new FriendsCommand { Op = op, Note = note });
        void Friend(string op, string name)
        {
            if (_host.View.Friends.FirstOrDefault(f => f.Name == name) is not { } f) return;
            var v = _host.View;
            if (op == "invite" && v.Running != "private") Leaving("Opening your lobby for " + name);   // (the game starts anew for it)
            _host.Do(new FriendsCommand { Op = op, Name = name, Code = op is "join" or "invite" ? f.Code.Length > 0 ? f.Code : FriendsCommand.NoCode : f.Code, Id = op is "hang" or "answercall" ? v.CallId : "", SteamId = op == "steamadd" ? f.SteamId : 0 });
        }

        // ---- typing with the controller

        static readonly string[][] Board =
        {
            Chars("1234567890"), Chars("qwertyuiop"), Chars("asdfghjkl'"), Chars("zxcvbnm,.?"), Chars("!:;()-@#&/"),
            new[] { "SHIFT", "SPACE", "DELETE", "SEND" },
        };
        static string[] Chars(string s) => s.Select(c => c.ToString()).ToArray();
        internal const int TypedMost = 200;
        string _typed = "";
        int _kr = 1, _kc;
        bool _shift;
        bool Typing => _open && _ask == null && Page.StartsWith("type:");

        void Type(string name) { _typed = ""; _kr = 1; _kc = 0; _shift = false; Go("type:" + name); }

        /// <summary>the arrows on the board; a row of another length keeps about the same place</summary>
        void Step(int down, int right)
        {
            if (down != 0)
            {
                int row = (_kr + down + Board.Length) % Board.Length;
                _kc = _kc * Board[row].Length / Board[_kr].Length;
                _kr = row;
            }
            _kc = (_kc + right + Board[_kr].Length) % Board[_kr].Length;
            Up();
        }

        void Put(string key)
        {
            _said = "";
            if (key == "SHIFT") _shift = !_shift;
            else if (key == "DELETE") { if (_typed.Length > 0) _typed = _typed[..^1]; }
            else if (key == "SEND") { Send(); return; }
            else if (_typed.Length < TypedMost) _typed += key == "SPACE" ? " " : _shift ? key.ToUpperInvariant() : key;
            Up();
        }

        void Send()
        {
            if (_typed.Trim().Length == 0) return;
            _host.Do(new FriendsCommand { Op = "say", Name = Page[5..], Note = _typed.Trim() });
            _typed = "";
            Back();
        }

        // ---- the game starting anew: a card stays on the screen until it is there again

        string _moving = "";
        long _movingSince;
        int _movingFrom;
        bool _gone;

        void Leaving(string what)
        {
            nint game = GameKeys.Smash();
            _moving = what; _movingSince = Environment.TickCount64; _movingFrom = game == 0 ? 0 : GameKeys.Process(game); _gone = false;
        }

        void MoveTo(string op, string name, string what) { Leaving(what); Friend(op, name); }

        /// <summary>true while the card is up</summary>
        bool OnTheWay(nint game)
        {
            if (_moving.Length == 0) return false;
            long age = Environment.TickCount64 - _movingSince;
            bool other = game != 0 && GameKeys.Process(game) != _movingFrom;
            if (game == 0) _gone = true;
            if (age > 90000 || other && _gone || !_gone && age > 8000 && !_host.View.Starting) { _moving = ""; if (!_open) Hide(); return false; }
            if (!_gone) return false;
            if (_open) Shut();
            Card();
            return true;
        }

        void Card()
        {
            var area = _where;
            if (area.Width == 0) return;
            float s = area.Height / 1080f;
            var size = new Size((int)(760 * s), (int)(170 * s));
            Bounds = new Rectangle(area.Left + (area.Width - size.Width) / 2, area.Top + (area.Height - size.Height) / 2, size.Width, size.Height);
            if (!Visible) Show();
            Draw(size, (_, bits) =>
            {
                using var picture = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, bits);
                using var g = Graphics.FromImage(picture);
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.Clear(Color.FromArgb(238, 14, 14, 18));
                using var big = Theme.Body(28 * s, true);
                using var small = Theme.Body(17 * s);
                using var white = new SolidBrush(Color.White);
                using var dim = new SolidBrush(Theme.Muted);
                using var mid = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
                g.DrawString(_moving, big, white, new RectangleF(20 * s, 40 * s, size.Width - 40 * s, 46 * s), mid);
                string note = _host.View.Message;
                g.DrawString(note.Length > 0 ? note : "The game starts again by itself", small, dim, new RectangleF(20 * s, 100 * s, size.Width - 40 * s, 40 * s), mid);
            });
        }
        Rectangle _where;

        // ---- what is on each page

        static string OnOff(bool on) => on ? "ON" : "OFF";

        List<Row> Rows()
        {
            var v = _host.View;
            var rows = new List<Row>();
            Row Add(string key, string title, string detail = "", string value = "", Action? go = null, Action<int>? turn = null, bool hot = false)
            {
                var r = new Row { Key = key, Title = title, Detail = detail, Value = value, Do = go, Turn = turn, Hot = hot };
                rows.Add(r);
                return r;
            }
            void Head(string text) => rows.Add(new Row { Key = "#" + text, Title = text, Head = true });
            void Switch(string op, string title, string detail, bool on) => Add(op, title, detail, OnOff(on), () => Say(op), _ => Say(op));

            if (_ask is { } q)
            {
                Add("yes", q.Ask.Yes, hot: true, go: () => Answer(true));
                Add("no", q.Ask.No, go: () => Answer(false));
                if (q.Ask.CanSilence) Add("never", q.Ask.Yes + ", and don't ask again", go: () => Answer(true, true));
                return rows;
            }

            string page = Page, who = page.Contains(':') ? page[(page.IndexOf(':') + 1)..] : "";
            switch (page.Split(':')[0])
            {
                case "friends":
                    if (v.InviteId.Length > 0) Add("invite", v.InviteFrom + " invites you to their lobby", "Joins it now", "JOIN", () => { Leaving("Joining " + v.InviteFrom); _host.Do(new FriendsCommand { Op = "accept", Id = v.InviteId }); }, hot: true);
                    if (v.Call == "Ringing") Add("call", v.CallWith + " is calling you", "", "ANSWER", () => Friend("answercall", v.CallWith), hot: true);
                    foreach (var r in v.Recent.Where(r => r.Ask.Length > 0)) Add("ask" + r.Name, r.Name, r.Detail, "ANSWER", () => Go("player:" + r.Name), hot: true);
                    foreach (var f in v.Friends)
                    {
                        var row = Add(f.Name, (f.Favorite ? "★ " : "") + f.Name, f.Unread > 0 ? f.Unread + (f.Unread == 1 ? " new message" : " new messages") : f.Place < 3 ? Mood.Line(f) : Known(f), f.Place == 0 && !f.State.StartsWith("HOSTING") ? "IN GAME" : f.Place < 3 && f.State is "OFFLINE" or "" ? f.Place == 2 ? "AWAY" : "ON STEAM" : f.Code.Length > 0 ? f.State : "", () => Go("friend:" + f.Name));
                        row.Friend = f;
                    }
                    if (v.Friends.Count == 0) Head("No friends yet. One of you adds the other, and both have each other.");
                    Add("card", "ADD A FRIEND BY THEIR CODE", "Copy the code they sent you, then press this", "", AddCard);
                    Add("mine", "COPY MY CODE", "Send it to a friend: it holds your IP address, so to friends only", "", () => Say("mine"));
                    Add("recent", "RECENT PLAYERS", "Who you played with lately", v.Recent.Count.ToString(), () => Go("recent"));
                    if (v.Steam.Count > 0) Add("steam", "STEAM FRIENDS", "Add them by their name", v.Steam.Count.ToString(), () => Go("steam"));
                    if (v.Blocked.Count > 0) Add("blocked", "BLOCKED", "", v.Blocked.Count.ToString(), () => Go("blocked"));
                    break;

                case "friend":
                    if (v.Friends.FirstOrDefault(f => f.Name == who) is not { } it) { Head("They are not in your friends any more."); break; }
                    foreach (var (from, text) in _host.Lines(who)) Head((from.Length > 0 ? from : "You") + ":  " + text);
                    Add("join", "JOIN THEIR LOBBY", "Your game changes over to it", "", () => MoveTo("join", who, "Going to " + who + "'s lobby"), hot: it.State.StartsWith("HOST"));
                    Add("invite", "INVITE TO MY LOBBY", v.Running == "private" ? "They are told at once" : "Opens a private lobby first", "", () => Friend("invite", who));
                    Add("chat", "MESSAGE", "With the keyboard", it.Unread > 0 ? it.Unread + " NEW" : "", () => Write(who));
                    Add("quick", "QUICK MESSAGE", "Ready-made ones", "", () => Go("quick:" + who));
                    Add("type", "TYPE A MESSAGE", "With the controller", "", () => Type(who));
                    if (v.CallWith != who || v.Call.Length == 0) Add("call", "CALL", "", "", () => Friend("call", who));
                    else if (v.Call == "Ringing") Add("call", "ANSWER THEIR CALL", "", "", () => Friend("answercall", who), hot: true);
                    else Add("call", "HANG UP", "", v.Call.ToUpperInvariant(), () => Friend("hang", who));
                    Add("fav", it.Favorite ? "NOT A FAVORITE ANY MORE" : "FAVORITE", "Favorites are first on the list", "", () => Friend("favorite", who));
                    if (it.AddSteam) Add("steamadd", "ADD ON STEAM", "Steam asks you in a window of its own", "", () => Friend("steamadd", who));
                    Add("remove", "REMOVE", "", "", () => Sure("Remove " + who + " from your friends?", () => { Friend("remove", who); Back(); }));
                    Add("block", "BLOCK", "", "", () => Sure("Block " + who + "? They leave your friends, and cannot write, call or invite you.", () => { _host.Do(new FriendsCommand { Op = "block", Name = who }); Back(); }));
                    break;

                case "quick":
                    foreach (string text in Quick) Add(text, text, go: () => { _host.Do(new FriendsCommand { Op = "say", Name = who, Note = text }); Back(); });
                    Add("type", "TYPE IT WITH THE CONTROLLER", go: () => Type(who));
                    Add("write", "WRITE IT YOURSELF", "With the keyboard", go: () => Write(who));
                    break;

                case "recent":
                    if (v.Recent.Count == 0) Head("Nobody yet: who you play with appears here.");
                    foreach (var r in v.Recent) Add(r.Name, r.Name, r.Detail, "", () => Go("player:" + r.Name), hot: r.Ask.Length > 0);
                    break;

                case "player":
                    if (v.Recent.FirstOrDefault(r => r.Name == who) is not { } p) { Head("They are not on this list any more."); break; }
                    Head(p.Detail);
                    if (p.Ask.Length > 0)
                    {
                        Add("yes", "YES", "Only if you know that it is them", "", () => { _host.Do(new FriendsCommand { Op = "befriend", Name = who, Code = p.Code, Id = p.Ask }); Back(); }, hot: true);
                        Add("no", "NO", "", "", () => { _host.Do(new FriendsCommand { Op = "refuse", Name = who, Code = p.Code, Id = p.Ask }); Back(); });
                    }
                    else if (v.Friends.All(f => !f.Name.Equals(who, StringComparison.OrdinalIgnoreCase)))
                        Add("add", "ADD FRIEND", p.Code.Length > 0 ? "You are on their list too, by itself" : "Their address is not known yet: it fills in when they add you", "", () => { _host.Do(new FriendsCommand { Op = "save", Name = who, Code = p.Code, SteamId = p.SteamId }); Back(); }, hot: true);
                    Add("forget", "REMOVE FROM THIS LIST", "", "", () => { _host.Do(new FriendsCommand { Op = "forget", Name = who }); Back(); });
                    Add("block", "BLOCK", "", "", () => Sure("Block " + who + "?", () => { _host.Do(new FriendsCommand { Op = "block", Name = who, Code = p.Code }); Back(); }));
                    break;

                case "steam":
                    Switch("steamfind", "ADD THEM BY THEMSELVES", "Steam friends who have Friends, once a friend of both of you is online", v.SteamFind);
                    foreach (var f in v.Steam)
                        Add("s" + f.SteamId, f.Name, f.Detail, f.State.Length > 0 ? f.State : "ADD", f.State.Length > 0 || v.Friends.Any(x => x.Name.Equals(f.Name, StringComparison.OrdinalIgnoreCase)) ? null : () => _host.Do(new FriendsCommand { Op = "save", Name = f.Name, SteamId = f.SteamId }));
                    break;

                case "blocked":
                    foreach (var b in v.Blocked) Add(b.Name, b.Name, "", "UNBLOCK", () => _host.Do(new FriendsCommand { Op = "unblock", Name = b.Name }));
                    if (v.Blocked.Count == 0) Head("Nobody is blocked.");
                    break;

                case "lobby":
                    Head(v.Running switch { "private" => "Your private lobby is open." + (v.GroupNames.Length > 0 ? "  Voice: " + v.GroupNames : ""), "public" => "Your public lobby is open.", _ => "No lobby of yours is open." });
                    if (v.Running.Length > 0) Add("rehost", "CLOSE IT AND OPEN A NEW ONE", "Everyone in it is disconnected", "", () => { Leaving("Opening a new lobby"); Say("rehost"); });
                    else Add("host", "OPEN A PRIVATE LOBBY", "With rollback, for you and your friends", "", () => { Leaving("Opening your lobby"); Say("host"); }, hot: true);
                    if (v.CanAgain && v.Running.Length == 0) Add("again", v.LastHost ? "HOST AGAIN" : "BACK TO THE LAST LOBBY", "", "", () => { Leaving("Back to the lobby"); Say("again"); });
                    Switch("openlobby", "FRIENDS COME IN WITHOUT AN INVITE", "JOIN on their list is enough", v.OpenLobby);
                    Add("copyinvite", "COPY AN INVITE", "To paste in Discord or anywhere else", "", () => Say("copyinvite"));
                    Add("paste", "JOIN A COPIED INVITE", "", "", () => { Leaving("Joining the invite"); Say("paste"); });
                    Add("visibility", "NEXT LOBBY", v.Public ? "A public one opens from the launcher only" : "", v.Public ? "PUBLIC" : "PRIVATE", () => Say("visibility"), _ => Say("visibility"));
                    Switch("mods", "MOD FIGHTERS", "HewDraw Remix, in the next private lobby", v.Mods);
                    Add("test", "TEST MY PORTS", "Whether friends can reach this PC", "", () => Say("test"));
                    break;

                case "voice":
                    var tuned = Voice.Tuned;
                    Add("voiceauto", "VOICE CHAT", v.AutoVoice ? v.GroupOn ? "On with " + (v.GroupNames.Length > 0 ? v.GroupNames : "nobody yet") : "Starts by itself in lobbies and arenas with friends" : "Turn it on once: from then on it starts by itself", OnOff(v.AutoVoice), Auto, _ => Auto(), hot: !v.AutoVoice);
                    void Auto() => _host.Do(new FriendsCommand { Op = "voiceauto", Yes = !v.AutoVoice });
                    if (_host.Muted is { } muted)
                    {
                        Add("mute", "MY MICROPHONE", "Ctrl+Alt+V does the same", muted ? "MUTED" : "ON", () => _host.Mute(), _ => _host.Mute()).Bar = muted ? 0 : _host.Level;
                    }
                    Device("mic", "MICROPHONE", true);
                    Device("speakers", "SPEAKERS OR HEADSET", false);
                    Amount("out", "FRIENDS' VOLUME", tuned.Speakers, 300, 10, n => n + " %", (t, n) => t with { Speakers = n });
                    Amount("in", "MICROPHONE VOLUME", tuned.Microphone, 300, 10, n => n + " %", (t, n) => t with { Microphone = n });
                    Amount("sense", "SENDS MY VOICE", tuned.Sense, 100, 10, n => n >= 100 ? "ALWAYS" : n > 65 ? "QUIET SPEECH TOO" : n >= 35 ? "WHEN I TALK" : "WHEN I TALK LOUDLY", (t, n) => t with { Sense = n });
                    Add("near", "PROXIMITY", "In a fight far away friends are quieter, and left or right of you", OnOff(tuned.Near != 0), Near, _ => Near());
                    void Near() { Voice.Tuned = Voice.Tuned with { Near = Voice.Tuned.Near == 0 ? 1 : 0 }; Keep(); }
                    Add("funny", "FUNNY VOICES", v.Funny switch { 0 => "", 1 => "High near the blast zones, and some surprises", _ => "Everything, also panic and walkie-talkie" }, v.Funny switch { 0 => "OFF", 1 => "ON", _ => "ALL OF IT" }, () => Say("funny"), _ => Say("funny"));
                    Add("test", "PLAY A TEST SOUND", "", "", _host.TestSound);
                    break;

                case "more":
                    if (v.UpdateTo.Length > 0) Add("update", "UPDATE TO " + v.UpdateTo, "Closes the game for a minute or two", v.Update.ToUpperInvariant(), () => Say("update"), hot: true);
                    Add("setup", "BEST SETUP", "Netcode and graphics of the game", "", () => { if (v.Pc.Length == 0) Say("tunescan"); Go("setup"); });
                    Switch("online", "SHOW ME ONLINE", "Off: no green dots, messages or invites", v.Online);
                    Switch("gamechat", "MESSAGES OVER THE GAME", "ENTER writes one", v.GameChat);
                    Switch("sound", "SOUNDS", "For messages, invites and calls", v.Sound);
                    Switch("onlinenotes", "TELL ME WHO COMES ONLINE", "", v.OnlineNotes);
                    Switch("tellgame", "SHOW MY STEAM GAME", "Friends see which other game you play", v.TellGame);
                    Switch("ports", "OPEN THE PORTS BY ITSELF", "UDP 39420 and 39421 in the router", v.Ports);
                    Switch("clip", "OFFER COPIED INVITES", "", v.Clip);
                    Switch("tray", "STAY WHEN THE LAUNCHER CLOSES", "So that invites still arrive", v.Tray);
                    Switch("autoupdate", "UPDATE BY ITSELF", "When OpenSmash is closed", v.AutoUpdate);
                    Switch("logs", "SESSION LOGS", "A short log of each game goes to the maker of Friends. No messages, voice, names or addresses", v.Logs);
                    Add("reportcopy", "COPY A REPORT", "How Friends and the game are doing here", "", () => Say("reportcopy"));
                    Add("help", "HOW IT WORKS", "", "", () => Go("help"));
                    break;

                case "setup":
                    if (v.Tune.Count == 0) Head("Looking at your settings...");
                    foreach (bool graphics in new[] { false, true })
                    {
                        var some = v.Tune.Where(t => t.Graphics == graphics).ToList();
                        if (some.Count == 0) continue;
                        Head(graphics ? "GRAPHICS" + (v.Pc.Length > 0 ? "   " + v.Pc : "") : "NETCODE");
                        if (some.Any(t => t.Now != t.Best && !t.Fine)) Add("best" + graphics, "USE THE BEST FOR THIS PC", "", "", () => _host.Do(new FriendsCommand { Op = "tunebest", Name = graphics ? "graphics" : "net", Note = Tune.Plan(v.Tune, graphics) }), hot: true);
                        foreach (var t in some) Add("t" + t.Key, t.Label, t.BestShown.Length > 0 ? "Suggested: " + t.BestShown + ". " + t.Why : t.Why, t.Shown, t.Next.Length > 0 ? () => _host.Do(new FriendsCommand { Op = "tune", Name = t.Key, Note = t.Now }) : null);
                    }
                    break;

                case "help":
                    foreach (var (a, b) in new[] { ("ADD", "One of you adds the other by their code. Both are on each other's list then."), ("PLAY", "INVITE opens a private lobby and tells them. JOIN gets you into theirs."),
                        ("TALK", "Voice chat starts by itself with friends in your lobby or arena, once you turned it on."), ("WRITE", "ENTER in the game writes a message. TAB is the next friend, :word is an emoji."),
                        ("OPEN THIS", "Both sticks pressed, or F10. In a fight the controller is the game's alone."), ("MUTE", "Ctrl+Alt+V, or here on VOICE CHAT.") }) Add(a, a, b);
                    break;
            }
            return rows;

            void Device(string key, string title, bool mic)
            {
                var all = SoundDevice.All(mic);
                var (m, s) = _host.Devices;
                string now = mic ? m : s;
                int at = now.Length == 0 ? 0 : all.FindIndex(d => d.Id == now) + 1;
                Add(key, title, all.Count == 0 ? "None was found" : at == 0 ? now.Length == 0 ? "Windows' default" : "The chosen one is not plugged in" : all[at - 1].Name, "‹  ›", null, by =>
                {
                    int next = (at + by + all.Count + 1) % (all.Count + 1);
                    string id = next == 0 ? "" : all[next - 1].Id;
                    if (mic) _host.Choose(id, s); else _host.Choose(m, id);
                });
            }
            void Amount(string key, string title, int now, int most, int step, Func<int, string> shown, Func<VoiceTune, int, VoiceTune> set) =>
                Add(key, title, "", shown(now), null, by => { Voice.Tuned = set(Voice.Tuned, Math.Clamp(now + by * step, 0, most)); Keep(); }).Bar = now / (float)most;
            void Keep() { var (m, s) = _host.Devices; _host.Choose(m, s); }
        }

        static string Known(FriendRow f)
        {
            var words = f.Detail.Split("  ·  ").Where(w => w != f.Code).ToList();   // (no address on a screen that is shared or streamed)
            return string.Join("  ·  ", words.Take(3));
        }

        void AddCard()
        {
            var (name, code, steam) = _host.CopiedCard();
            if (code.Length == 0) { _said = "No friend code is copied. They press COPY MY CODE and send it to you."; return; }
            if (_host.View.Friends.Any(f => f.Code == code)) { _said = "They are in your friends already."; return; }
            if (_host.View.Friends.Any(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { _said = "You have a friend with that name already."; return; }
            _host.Do(new FriendsCommand { Op = "save", Name = name, Code = code, SteamId = steam, Claim = true });
            _said = name + " is added.";
        }
        string _said = "";

        async void Sure(string text, Action yes) { if ((await Ask(new FriendsAsk { Text = text })).Yes) yes(); }

        // ---- the picture

        void Up()
        {
            nint game = GameKeys.Smash();
            if (!_open || game == 0) return;
            var area = _where = Screen.FromHandle(game).Bounds;
            Render(area.Height / 1080f * Math.Min(1, area.Width / (area.Height / 1080f * W + 40)), area);
        }

        void Render(float scale, Rectangle area)
        {
            if (scale != _s) { foreach (var f in _fonts.Values) f.Dispose(); _fonts.Clear(); _s = scale; }
            _rows = Rows();
            int at = _rows.FindIndex(r => r.Key == _key);
            _sel = at >= 0 ? at : Math.Clamp(_sel, 0, Math.Max(0, _rows.Count - 1));
            if (_key.Length == 0) _sel = 0;
            if (_rows.Count > 0 && _rows[_sel].Head) { int next = _rows.FindIndex(_sel, r => !r.Head); if (next < 0) next = _rows.FindLastIndex(r => !r.Head); if (next >= 0) _sel = next; }
            _key = _rows.Count > 0 ? _rows[_sel].Key : "";
            int shown = _ask != null ? 3 : Shown;
            _scroll = Math.Clamp(_scroll, Math.Max(0, _sel - shown + 1), _sel);
            if (_sel <= 1) _scroll = 0;
            _scroll = Math.Clamp(_scroll, 0, Math.Max(0, _rows.Count - shown));
            var size = new Size((int)(W * _s), (int)(H * _s));
            Bounds = new Rectangle(area.Left + (area.Width - size.Width) / 2, area.Top + (area.Height - size.Height) / 2, size.Width, size.Height);
            if (!Visible && Copy.Length == 0) Show();
            Draw(size, (_, bits) =>
            {
                using var picture = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, bits);
                using var g = Graphics.FromImage(picture);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;   // (no colored edges: there is a game behind it)
                Picture(g);
            });
        }

        /// <summary>(tests: a page as a picture, without a game)</summary>
        internal void Snap(string file, string page, string row = "", FriendsAsk? ask = null)
        {
            _path = page.Contains(':') || Array.IndexOf(Tabs, page) < 0 ? new() { ("friends", ""), (page, "") } : new() { (page, "") };
            _key = row; _sel = 0; _scroll = 0;
            _ask = ask == null ? null : (ask, new(), DateTime.MaxValue);
            Copy = file;
            Render(1, new Rectangle(0, 0, 1920, 1080));
            Copy = ""; _ask = null;
        }

        Font F(int kind, float px)   // 0 text, 1 bold, 2 title
        {
            var key = (kind, (int)(px * 10));
            if (!_fonts.TryGetValue(key, out var f)) _fonts[key] = f = kind == 2 ? Theme.Display(px * _s) : Theme.Body(px * _s, kind == 1);
            return f;
        }

        // the game's own menus are slanted plates with one bright, chosen one
        static GraphicsPath Plate(float x, float y, float w, float h, float slant)
        {
            var p = new GraphicsPath();
            p.AddPolygon(new[] { new PointF(x + slant, y), new PointF(x + w, y), new PointF(x + w - slant, y + h), new PointF(x, y + h) });
            return p;
        }
        static void Fill(Graphics g, GraphicsPath p, Color c) { using var b = new SolidBrush(c); g.FillPath(b, p); p.Dispose(); }

        void Picture(Graphics g)
        {
            float s = _s;
            var v = _host.View;
            void Text(string t, Font f, Color c, float x, float y, float h, float room, int align = 0)
            {
                t = FriendWords.Fit(g, t, f, room * s);
                float w = align == 0 ? 0 : FriendWords.Width(g, t, f);
                FriendWords.Label(g, t, f, c, x * s + (align == 1 ? room * s - w : align == 2 ? (room * s - w) / 2 : 0), y * s, h * s, room * s + 2);
            }
            Color gold = Color.FromArgb(255, 255, 214, 40), ground = Color.FromArgb(238, 14, 14, 18), plate = Color.FromArgb(235, 38, 39, 46), dark = Color.FromArgb(255, 16, 16, 18);

            g.Clear(Color.FromArgb(0, 0, 0, 0));
            Fill(g, Plate(0, 0, W * s, H * s, 0), ground);
            using (var red = new GraphicsPath()) { red.AddPolygon(new[] { new PointF(0, 0), new PointF(500 * s, 0), new PointF(460 * s, 74 * s), new PointF(0, 74 * s) }); using var b = new SolidBrush(Theme.Accent2); g.FillPath(b, red); }
            string title = _path.Count == 1 ? "FRIENDS" : Page.Contains(':') ? Page[(Page.IndexOf(':') + 1)..] : Page switch { "recent" => "RECENT PLAYERS", "steam" => "STEAM FRIENDS", "blocked" => "BLOCKED", "setup" => "BEST SETUP", _ => "HOW IT WORKS" };
            Text(title, F(2, 34), Color.White, 30, 14, 46, 400);
            Avatar.Draw(g, v.MyPicture, v.MyName, _host.Root, (W - 70) * s, 12 * s, 50 * s, true, Color.White, F(1, 24), c => c);
            Text(v.MyName, F(1, 18), Color.White, W - 380, 24, 26, 298, 1);

            if (_ask is { } q)
            {
                using var f = Theme.Body(24 * s, true);
                using var ink = new SolidBrush(Color.White);
                using var how = new StringFormat { Trimming = StringTrimming.EllipsisWord };
                g.DrawString(q.Ask.Text, f, ink, new RectangleF(60 * s, 130 * s, (W - 120) * s, 330 * s), how);
                List(480);
                Hints("A  Choose      B  No", "ENTER  Choose      ESC  No");
                return;
            }

            int tab = Array.IndexOf(Tabs, _path[0].Page);
            for (int i = 0; i < Tabs.Length; i++)
            {
                float w = (W - 60) / Tabs.Length;
                bool on = i == tab;
                Fill(g, Plate((30 + i * w) * s, 92 * s, (w - 4) * s, 44 * s, 14 * s), on ? gold : plate);
                Text(TabNames[i], F(1, 18), on ? dark : Theme.Text, 30 + i * w, 92, 44, w - 4, 2);
            }
            if (Page.StartsWith("type:")) { Keyboard(); return; }
            List(152);
            string note = _said.Length > 0 ? _said : v.Message;
            if (note.Length > 0)
            {
                using var f = Theme.Body(16 * s);
                using var ink = new SolidBrush(gold);
                using var how = new StringFormat { Trimming = StringTrimming.EllipsisWord };
                g.DrawString(note, f, ink, new RectangleF(34 * s, 690 * s, (W - 68) * s, 46 * s), how);
            }
            bool friend = Chosen?.Friend != null && _path.Count == 1;
            Hints("A  Choose      B  Back      L / R  Page" + (friend ? "      X  Invite      Y  Message      ZL  Join      ZR  Call" : ""), "ENTER  Choose      ESC  Back      TAB  Page" + (friend ? "      I  Invite      M  Message      J  Join      C  Call" : ""));

            void Keyboard()
            {
                Fill(g, Plate(30 * s, 156 * s, (W - 60) * s, 90 * s, 12 * s), plate);
                using (var f = Theme.Body(24 * s))
                using (var ink = new SolidBrush(Color.White))
                using (var how = new StringFormat { Trimming = StringTrimming.EllipsisWord })
                    g.DrawString(_typed + "_", f, ink, new RectangleF(52 * s, 168 * s, (W - 104) * s, 72 * s), how);
                for (int r = 0; r < Board.Length; r++)
                {
                    var line = Board[r];
                    float w = (W - 60) / line.Length, y = 266 + r * 74;
                    for (int c = 0; c < line.Length; c++)
                    {
                        bool on = r == _kr && c == _kc, held = line[c] == "SHIFT" && _shift;
                        Fill(g, Plate((30 + c * w) * s, y * s, (w - 8) * s, 64 * s, 10 * s), on ? gold : held ? Color.FromArgb(245, 92, 24, 22) : plate);
                        Text(line[c].Length == 1 && _shift ? line[c].ToUpperInvariant() : line[c], F(1, 24), on ? dark : Theme.Text, 30 + c * w, y, 64, w - 8, 2);
                    }
                }
                Hints("A  Type      B  Delete      X  Space      Y  Shift      +  Send", "ENTER  Type      BACKSPACE  Delete      ESC  Back");
            }

            void Hints(string pad, string keys)
            {
                Fill(g, Plate(0, 744 * s, W * s, 56 * s, 0), Color.FromArgb(255, 8, 8, 10));
                Text(pad, F(1, 15), Theme.Text, 30, 748, 24, W - 60);
                Text(keys, F(0, 13), Theme.Dim, 30, 772, 20, W - 60);
            }

            void List(float top)
            {
                int most = _ask != null ? 3 : Shown;
                for (int i = _scroll; i < _rows.Count && i < _scroll + most; i++)
                {
                    var r = _rows[i];
                    float y = top + (i - _scroll) * RowH, h = RowH - 8, x = 30, w = W - 78;
                    if (r.Head) { Text(r.Title, F(1, 17), gold, x + 12, y, h, w - 24); continue; }
                    bool on = i == _sel;
                    Fill(g, Plate(x * s, y * s, w * s, h * s, 16 * s), on ? gold : r.Hot ? Color.FromArgb(245, 92, 24, 22) : plate);
                    float tx = x + 34;
                    if (r.Friend is { } f)
                    {
                        Avatar.Draw(g, f.Picture, f.Name, _host.Root, (x + 26) * s, (y + 5) * s, (h - 10) * s, f.Place < 3, Mood.Of(f.Place), F(1, 22), c => c);
                        tx = x + 26 + h + 6;
                    }
                    var ink = on ? dark : Theme.Text;
                    float value = 0;
                    if (r.Value.Length > 0)
                    {
                        value = Math.Min(330, FriendWords.Width(g, r.Value, F(1, 18)) / s + 40);
                        Text(r.Value, F(1, 18), on ? dark : r.Friend is { } z ? Mood.Of(z.Place) : r.Value is "OFF" or "MUTED" ? Theme.Dim : gold, x, y, h, w - 34, 1);
                    }
                    float room = x + w - 40 - value - tx;
                    bool two = r.Detail.Length > 0 || r.Bar >= 0;
                    Text(r.Title, F(1, 20), ink, tx, two ? y + 6 : y, two ? 28 : h, room);
                    if (r.Detail.Length > 0) Text(r.Detail, F(0, 14), on ? Color.FromArgb(255, 60, 52, 10) : Theme.Muted, tx, y + 34, 18, room);
                    if (r.Bar >= 0)
                    {
                        float bw = r.Detail.Length > 0 ? 160 : 420, bx = r.Detail.Length > 0 ? x + w - 60 - value - bw : tx, by = r.Detail.Length > 0 ? y + h / 2 - 4 : y + 40;
                        Fill(g, Plate(bx * s, by * s, bw * s, 8 * s, 2 * s), Color.FromArgb(on ? 90 : 60, on ? dark : Color.White));
                        if (r.Bar > .01f) Fill(g, Plate(bx * s, by * s, Math.Max(6, bw * Math.Min(1, r.Bar)) * s, 8 * s, 2 * s), on ? dark : Theme.Ready);
                    }
                }
                if (_rows.Count > most)
                {
                    float all = most * RowH - 8, thumb = Math.Max(30, all * most / _rows.Count);
                    Fill(g, Plate((W - 32) * s, top * s, 6 * s, all * s, 0), Color.FromArgb(50, 255, 255, 255));
                    Fill(g, Plate((W - 32) * s, (top + (all - thumb) * _scroll / (_rows.Count - most)) * s, 6 * s, thumb * s, 0), gold);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Shut(); _keys.Dispose(); _poll.Dispose(); _pad.Dispose(); foreach (var f in _fonts.Values) f.Dispose(); _fonts.Clear(); }
            base.Dispose(disposing);
        }
    }
}
