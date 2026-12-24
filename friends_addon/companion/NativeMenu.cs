// SPDX-License-Identifier: GPL-3.0-or-later
// FRIENDS in Smash's own menus: what its pages say and what a press there does. The game shows them (menu\menu.c, menu.lua) on its
// own Options screen; both talk through shared memory. Six tiles are on a page, each a name, a short line, a picture and a help text.
#nullable enable
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;
using System.Text;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    interface IGameMenuHost
    {
        FriendsView View { get; }
        void Do(FriendsCommand c);
        /// <summary>null: no call and no voice chat</summary>
        bool? Muted { get; }
        (string Microphone, string Speakers) Devices { get; }
        void Choose(string microphone, string speakers);   // (and what Voice.Tuned says)
        string Root { get; }
        (string Name, string Code, ulong Steam) CopiedCard();
        /// <summary>the last messages with them, which are read by this</summary>
        List<(string From, string Text)> Lines(string friend);
        /// <summary>the game starts anew: a card says so until it is there again</summary>
        void Leaving(string what);
        /// <summary>"come and play"; true: their PC has it</summary>
        Task<bool> Invite(string friend);
    }

    /// <summary>the memory shared with the game that runs</summary>
    sealed class PageLink : IDisposable
    {
        const int Events = 32, Event = 1024, Page = 48 * 1024, At = 64;
        MemoryMappedFile? _file;
        MemoryMappedViewAccessor? _view;
        int _process, _seen, _turn;
        long _again;

        public bool On => _view != null;
        public int Process => _view != null ? _process : 0;

        public bool Attach()
        {
            if (_view != null)
            {
                if (Environment.TickCount64 < _again) return true;
                _again = Environment.TickCount64 + 2000;
                try { using var p = System.Diagnostics.Process.GetProcessById(_process); if (!p.HasExited) return true; } catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
                Dispose();
                return false;
            }
            if (Environment.TickCount64 < _again) return false;
            _again = Environment.TickCount64 + 2000;
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(GameId.ProcessName))
                using (p)
                {
                    if (_view != null) continue;
                    try
                    {
                        _file = MemoryMappedFile.OpenExisting("Local\\osf_page_" + p.Id, MemoryMappedFileRights.ReadWrite);
                        _view = _file.CreateViewAccessor(0, At + Events * Event + Page);
                        if (_view.ReadInt32(0) != 0x3150534F) { Dispose(); continue; }   // "OSP1"
                        _process = p.Id;
                        _seen = _view.ReadInt32(12);
                        _turn = _view.ReadInt32(4) & ~1;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Dispose(); }
                }
            return _view != null;
        }

        /// <summary>what was pressed since this was asked last, in order</summary>
        public List<string[]> Pressed()
        {
            var all = new List<string[]>();
            if (_view == null) return all;
            _view.Write(20, Math.Max(1, (uint)Environment.TickCount));
            int now = _view.ReadInt32(12);
            if (now - _seen > Events) _seen = now - Events;
            var bytes = new byte[Event];
            for (; _seen < now; _seen++)
            {
                _view.ReadArray(At + _seen % Events * Event, bytes, 0, Event);
                int end = Array.IndexOf(bytes, (byte)0);
                all.Add(Encoding.UTF8.GetString(bytes, 0, end < 0 ? Event : end).Split('\x1f'));
            }
            return all;
        }

        public bool Open => _view != null && _view.ReadInt32(16) is not 0 and var at && unchecked(Environment.TickCount - at) < 1500;   // (it can be a moment ahead)
        /// <summary>0 another scene, 1 the main menu, 2 a page of ours</summary>
        public int Scene => _view?.ReadInt32(24) ?? 0;

        public void Show(string page)
        {
            if (_view == null) return;
            var bytes = Encoding.UTF8.GetBytes(page);
            if (bytes.Length >= Page) return;
            _view.Write(4, _turn + 1);
            Thread.MemoryBarrier();
            _view.WriteArray(At + Events * Event, bytes, 0, bytes.Length);
            _view.Write(8, bytes.Length);
            Thread.MemoryBarrier();
            _view.Write(4, _turn += 2);
        }

        public void Dispose() { _view?.Dispose(); _file?.Dispose(); _view = null; _file = null; _process = 0; }
    }

    sealed class NativeMenu : IDisposable
    {
        internal sealed class Tile
        {
            public string Key = "", Name = "", Line = "", Help = "", Picture = "", Types = "", Typed = "", Write = "";
            public Action? Do;                  // A
            public Action<string>? Text;
            internal object? Binding;        // what was typed
        }

        const string Arena = "go:SEQUENCE_ONLINE_MELEE_ROOM";   // (route\\menu.lua: "go:" and the name of one of the game's own menus)

        long _nextBinding;

        readonly IGameMenuHost _host;
        readonly PageLink _link = new();
        /// <summary>the process of the game whose menus these are, 0: none</summary>
        public int Game => _link.Process;
        readonly TilePictures _pictures;
        readonly System.Windows.Forms.Timer _poll = new() { Interval = 200 };
        List<(string Page, string Key)> _path = new();
        List<Tile> _tiles = new();
        long _opened;
        int _game;
        string _sub = "", _said = "", _before = "", _shown = "", _want = "";
        (FriendsAsk Ask, TaskCompletionSource<(bool, bool)> Answer, DateTime Until)? _ask;

        public NativeMenu(IGameMenuHost host, string data)
        {
            _host = host;
            _pictures = new TilePictures(data);
            _poll.Tick += (_, _) => Poll();
            _poll.Start();
        }

        /// <summary>a page of ours is on the game's screen</summary>
        public bool Open => _path.Count > 0 && _link.Open;
        public int Scene => _link.Scene;
        public void News() { if (Open) Show(); }

        string _online = "";
        long _onlineUntil;
        public void Online(string name)
        {
            if (!Open || _ask != null) return;
            _online = name + " is online";
            _onlineUntil = Environment.TickCount64 + 4500;
            Show();
        }

        /// <summary>a question of the engine's, on the page that is open</summary>
        public Task<(bool Yes, bool Silence)> Ask(FriendsAsk ask)
        {
            _ask?.Answer.TrySetResult((false, false));
            var answer = new TaskCompletionSource<(bool, bool)>();
            _ask = (ask, answer, DateTime.UtcNow.AddMinutes(2));
            _want = "";
            Show();
            return answer.Task;
        }

        void Answer(bool yes, bool silence = false)
        {
            if (_ask is not { } q) return;
            _ask = null;
            q.Answer.TrySetResult((yes, silence));
        }

        void Poll()
        {
            if (!_link.Attach()) { _path.Clear(); Answer(false); _poll.Interval = 1000; return; }
            if (_link.Process != _game) { _game = _link.Process; if (_link.Open) Pressed(new[] { "open", "friends" }); }   // (this program was started anew under an open page)
            foreach (var e in _link.Pressed()) Pressed(e);
            if (_online.Length > 0 && Environment.TickCount64 >= _onlineUntil) { _online = ""; Show(); }
            if (_ask is { } q && DateTime.UtcNow > q.Until) { Answer(false); Show(); }
            if (_path.Count > 0 && !_link.Open && Environment.TickCount64 - _opened > 4000) { _path.Clear(); Answer(false); }
            _poll.Interval = _path.Count > 0 ? 30 : 200;
        }

        internal void Pressed(string[] e)
        {
            if (e.Length == 0) return;

            if (e[0] == "typed" && e.Length < 3) return;
            if (e[0] == "choose" && e.Length < 2) return;
            if (e[0] == "key" && e.Length < 3) return;

            if (e[0] is not
                ("open" or "close" or "back" or "choose" or "typed" or "key"))
                return;
            string a = e.Length > 1 ? e[1] : "", b = e.Length > 2 ? e[2] : "";
            if (e[0] == "open")
            {
                Answer(false);
                _tiles.Clear();
                _path = new() { (a, "") };
                _opened = Environment.TickCount64;   // (the game says each frame that the page is there, but not yet)
                _online = _shown = _said = ""; _before = _host.View.Message; _want = "";
                _host.Do(new FriendsCommand { Op = "enter" });
            }
            else if (_path.Count == 0) return;
            else if (e[0] == "close")
            {
                _tiles.Clear();
                _path.Clear();
                Answer(false);
                return;
            }
            else if (e[0] == "back") Back();
            else
            {
                string key = e[0] == "key" ? b : a;
                var t = _tiles.FirstOrDefault(x => x.Key == key);
                if (t == null) return;
                _said = "";
                _before = _host.View.Message;   // (what the engine says after this is about it)
                _path[^1] = (Page, key);
                if (e[0] == "choose") t.Do?.Invoke();
                else if (e[0] == "typed") t.Text?.Invoke(b);
            }
            Show();
        }

        string Page => _path[^1].Page;
        void Go(string page) { _path.Add((page, "")); _want = ""; }
        void Back()
        {
            if (_ask != null) { Answer(false); return; }
            if (_path.Count > 1) _path.RemoveAt(_path.Count - 1);
            _want = _path[^1].Key;
        }

        /// <summary>the page as the game reads it; written only when something of it is another</summary>
        void Show()
        {
            if (_path.Count == 0) return;
            string text = Text();
            _want = "";
            if (text == _shown) return;
            _shown = text;
            _link.Show(text);
        }

        internal string Text()
        {
            _sub = "";
            _tiles = Tiles();
            if (_want.Length > 0 &&
                !_tiles.Any(t => t.Key == _want))
                _want = "";
            string title = _ask != null ? "Friends" : Page.Split(':')[0] switch
            {
                "friend" or "player" => Page[(Page.IndexOf(':') + 1)..],
                "add" => "Add a Friend", "steam" => "Steam Friends", "settings" => "Settings", "blocked" => "Blocked", _ => "Friends",
            };
            static string One(string s) => FriendWords.Plain(s.Replace('\x1f', ' ').Replace('\n', ' ').Replace('\r', ' '));
            static string Cut(string s, int most) => s.Length <= most ? s : s[..(most - 1)].TrimEnd() + "…";
            var b = new StringBuilder();
            b.Append(string.Join('\x1f', "P", _path.Count + (_ask != null ? 1 : 0), Cut(One(title), 28), Cut(One(_sub), 60), Cut(One(_ask is { } q ? q.Ask.Text : _said.Length > 0 ? _said : _host.View.Message != _before ? _host.View.Message : _online), 150), _want));
            foreach (var t in _tiles)
                b.Append('\n').Append(string.Join('\x1f', "R", t.Key, Cut(One(t.Name), 24), Cut(One(t.Line), 28), Cut(One(t.Help), 140), t.Picture, "", One(t.Types), One(t.Typed), One(t.Write)));
            return b.ToString();
        }

        // ---- the pages

        void Bind(Tile tile, object binding)
        {
            tile.Binding = binding;

            tile.Key = _tiles.FirstOrDefault(
                t => Equals(t.Binding, binding))?.Key
                ?? "ho" + (++_nextBinding);
        }

        void Say(string op, string note = "") => _host.Do(new FriendsCommand { Op = op, Note = note });

        void Friend(string op, string name, string note = "")
        {
            var v = _host.View;
            if (v.Friends.FirstOrDefault(f => f.Name == name) is not { } f) return;
            _host.Do(new FriendsCommand { Op = op, Name = name, Note = note, Code = op == "join" ? f.Code.Length > 0 ? f.Code : FriendsCommand.NoCode : f.Code, SteamId = op == "steamadd" ? f.SteamId : 0 });
        }

        async void Invite(string friend)
        {
            _said = "Inviting " + friend + "...";
            bool there = await _host.Invite(friend);
            _said = there ? friend + " is invited." : friend + " did not get the invite. Try again.";
            Show();
        }

        async void Sure(string text, Action yes) { if ((await Ask(new FriendsAsk { Text = text })).Yes) { yes(); Show(); } }

        internal static string Short(FriendRow f) => f.Pending ? "Request sent" : f.Unread > 0 ? f.Unread + (f.Unread == 1 ? " new message" : " new messages")
            : f.State.StartsWith("HOST") ? "In a lobby" : f.State == "IN AN ARENA" ? "In a Battle Arena" : f.Doing == "In Mario Kart" ? f.Doing : f.Game.Length > 0 ? f.Game : f.Place == 3 ? "Offline" : f.Place == 2 ? "Away" : "Online";

        List<Tile> Tiles()
        {
            var v = _host.View;
            var tiles = new List<Tile>();
            Tile Add(string key, string name, string line = "", string help = "", string icon = "", Action? go = null)
            {
                var t = new Tile { Key = key, Name = name, Line = line, Help = help, Picture = icon.Length > 0 ? _pictures.Icon(icon) : "", Do = go };
                tiles.Add(t);
                return t;
            }
            Tile Person(string key, FriendRow f, string line, string help, Action go) { var t = Add(key, f.Name, line, help, "", go); t.Picture = _pictures.Face(f.Picture, f.Name, v.Root.Length > 0 ? v.Root : _host.Root, f.Place); return t; }
            void Switch(string op, string name, string help, bool on, string icon) => Add(op, name, on ? "On" : "Off", help, icon, () => Say(op));

            if (_ask is { } q)
            {
                var accept = Add("", q.Ask.Yes, "", q.Ask.Text, "\uE73E", () => Answer(true));
                Bind(accept, ("yes", q.Answer));
                _want = accept.Key;
                Bind(Add("", q.Ask.No, "", q.Ask.Text, "\uE711", () => Answer(false)), ("no", q.Answer));
                if (q.Ask.CanSilence)
                    Bind(Add("", q.Ask.Yes, "and never ask again", q.Ask.Text, "\uE8FB", () => Answer(true, true)), ("never", q.Answer));
                return tiles;
            }

            string page = Page, who = page.Contains(':') ? page[(page.IndexOf(':') + 1)..] : "";
            void CallButton(string op, string title, string subtitle)
            {
                var displayed = (v.CallId, v.CallWith, v.Call);
                var button = Add("", title, subtitle, "", op == "hang" ? "\uE778" : "\uE717", () =>
                {
                    var current = _host.View;
                    if ((current.CallId, current.CallWith, current.Call) != displayed) { _said = "The call changed."; return; }
                    _host.Do(new FriendsCommand { Op = op, Name = displayed.CallWith, Id = displayed.CallId });
                });
                Bind(button, (op, displayed));
            }

            switch (page.Split(':')[0])
            {
                case "friends":
                {
                    _sub = v.Friends.Count == 0 ? "" : v.Friends.Count(f => f.Place < 3) + " of " + v.Friends.Count + " online";
                    if (v.InviteId.Length > 0) Add("invite", v.InviteFrom, "invites you: JOIN", "Your game changes over to their lobby", "\uE8FA", () => { _host.Leaving("Joining " + v.InviteFrom); _host.Do(new FriendsCommand { Op = "accept", Id = v.InviteId }); });
                    if (v.InviteId.Length > 0) { string old = v.InviteId; Bind(Add("notnow", "Not Now", "", "The invite goes away", "\uE711", () => _host.Do(new FriendsCommand { Op = "notnow", Id = old })), ("notnow", old)); }
                    if (v.Call == "Ringing") { CallButton("answercall", v.CallWith, "is calling: ANSWER"); CallButton("hang", "Don't Answer", ""); }
                    foreach (var r in v.Recent.Where(r => r.Ask.Length > 0)) Add("ask" + r.Name, r.Name, "wants to be friends", r.Detail, "\uE8FA", () => Go("player:" + r.Name));
                    int own = 0;
                    foreach (var f in v.Friends)
                    {
                        Person("f" + f.Name, f, Short(f), Mood.Line(f), () => Go("friend:" + f.Name));
                        if (tiles.Count == 4 && own++ == 0) Always();   // (on the first page, however many friends there are)
                    }
                    if (own == 0) Always();
                    break;

                    void Always()
                    {
                        Add("add", "Add a Friend", "", "People you played with, or a friend's code", "\uE8FA", () => Go("add"));
                        Add("settings", "Settings", v.UpdateTo.Length > 0 ? "an update is there" : "", "Voice, sounds and a bug report", "\uE713", () => Go("settings"));
                    }
                }

                case "friend":
                {
                    if (v.Friends.FirstOrDefault(f => f.Name == who) is not { } it) { _sub = "not in your friends any more"; break; }
                    _sub = Short(it);
                    if (v.CallWith == who && v.Call.Length > 0) { if (v.Call == "Ringing") { CallButton("answercall", "Answer", "their call"); CallButton("hang", "Don't Answer", ""); } else CallButton("hang", "Hang Up", v.Call); }
                    if (it.State.StartsWith("HOST")) Person("join", it, "their lobby", "Your game changes over to it", () => Friend("join", who)).Name = "Join";
                    else if (it.State == "IN AN ARENA") Add(Arena, "Join", "their arena", "Choose Join Arena, then Friends' Arenas", "\uE8AF");
                    else if (it.Up && !it.Pending) Add("invite", "Invite", "to play with you", "Tells them to come and play. Make an arena in Battle Arenas: they find it under Friends' Arenas", "\uE8FA", () => Invite(who));
                    if (it.Up && !it.Pending && v.Call.Length == 0) Add("call", "Call", "", "Talk to them, wherever they are", "\uE717", () => Friend("call", who));
                    if (!it.Pending)
                    {
                        var last = _host.Lines(who).LastOrDefault();
                        var m = Add("message", "Message", "", last.Text is { Length: > 0 } ? (last.From.Length > 0 ? last.From : "You") + ": " + last.Text : "Write them something", "\uE8BD");
                        m.Types = "Message to " + who; m.Text = text => Friend("say", who, text);
                    }
                    Add("remove", "Remove", "", "You leave each other's list", "\uE74D", () => Sure("Remove " + who + " from your friends?", () => { Friend("remove", who); Back(); }));
                    Add("block", "Block", "", "They cannot write or invite you any more", "\uE8F8", () => Sure("Block " + who + "? They leave your friends, and cannot write or invite you.", () => { _host.Do(new FriendsCommand { Op = "block", Name = who }); Back(); }));
                    break;
                }

                case "add":
                {
                    _sub = "People you played with, or a friend's code";
                    foreach (var r in v.Recent.Where(r => r.Code.Length > 0 && Stranger(r.Name)).Take(3)) Player(r);
                    Add("copied", "Use Copied Code", "", "Copy the code your friend sent you, then press this", "\uE77F", () => { var (n, c, s) = _host.CopiedCard(); Take(n, c, s); });
                    Add("mine", "Copy My Code", "", "Send it to a friend. It holds your IP address: to friends only", "\uE8C8", () => { Say("mine"); });
                    if (v.Steam.Count > 0) Add("steam", "Steam Friends", v.Steam.Count.ToString(), "Add them by their name", "\uE8FA", () => Go("steam"));
                    break;
                }

                case "player":
                {
                    if (v.Recent.FirstOrDefault(r => r.Name == who) is not { } p) { _sub = "not on this list any more"; break; }
                    if (p.Ask.Length > 0)
                    {
                        _sub = "wants to be your friend";
                        Add("yes", "Approve", "", "You are then on each other's friends list", "\uE73E", () => { _host.Do(new FriendsCommand { Op = "befriend", Name = who, Code = p.Code, Id = p.Ask }); Back(); });
                        Add("no", "No", "", "", "\uE711", () => { _host.Do(new FriendsCommand { Op = "refuse", Name = who, Code = p.Code, Id = p.Ask }); Back(); });
                    }
                    else _sub = Pending(who) ? "Request sent" : Stranger(who) ? "" : "is your friend";
                    Add("block", "Block", "", "", "\uE8F8", () => Sure("Block " + who + "?", () => { _host.Do(new FriendsCommand { Op = "block", Name = who, Code = p.Code }); Back(); }));
                    break;
                }

                case "steam":
                    Switch("steamfind", "Add by Itself", "Steam friends who have Friends too, once a friend of both of you is online", v.SteamFind, "\uE895");
                    foreach (var f in v.Steam) Add("s" + f.SteamId, f.Name, Pending(f.Name) ? "Request sent" : Stranger(f.Name) ? f.State.Length > 0 ? f.State : "Add" : "Friend ✓", f.Detail, "\uE8FA", f.State.Length > 0 || !Stranger(f.Name) ? null : () => _host.Do(new FriendsCommand { Op = "save", Name = f.Name, SteamId = f.SteamId }));
                    break;

                case "blocked":
                    foreach (var b in v.Blocked) Add(b.Name, b.Name, "Unblock", "", "\uE785", () => _host.Do(new FriendsCommand { Op = "unblock", Name = b.Name }));
                    if (v.Blocked.Count == 0) _sub = "Nobody is blocked";
                    break;

                case "settings":
                {
                    if (v.UpdateTo.Length > 0) Add("update", "Update", "to " + v.UpdateTo, "It installs by itself when the game is closed. Now: closes the game for a minute or two", "\uE895", () => Say("update"));
                    bool voice = v.GroupOn || v.AutoVoice;
                    var (shown, room) = (voice, v.VoiceRoom);
                    var talk = Add("voice", "Voice Chat", voice ? "On" : "Off", "Starts by itself in arenas with friends", "\uE720", () =>
                    {
                        var now = _host.View;
                        if ((now.GroupOn || now.AutoVoice, now.VoiceRoom) != (shown, room)) { _said = "Voice chat changed. Check it again."; return; }
                        string op = shown ? now.GroupOn ? "groupleave" : "voiceauto" : room.Length > 0 && now.Online && now.Call.Length == 0 ? "groupjoin" : "voiceauto";
                        _host.Do(new FriendsCommand { Op = op, Yes = op == "voiceauto" && !shown, Id = room, Note = FriendsView.HangoutState(now.AutoVoice, now.GroupMuteState) });
                    });
                    Bind(talk, ("voice", shown, room));
                    Device("mic", "Microphone", true);
                    Device("speakers", "Headset", false);
                    Add("near", "Hear Friends", Voice.Tuned.Near != 0 ? "Near me" : "Always", "Near me: quieter when their fighter is far away. Always: as loud everywhere", "\uE8D6", () => Say("near"));
                    Switch("sound", "Sounds", "For messages and invites, never in a match", v.Sound, "\uE767");
                    Switch("online", "Show Me Online", "Off: nobody sees you, or can write to you", v.Online, "\uE774");
                    var report = Add("bug", "Report a Bug", "", "Write what went wrong. It goes to the maker of Friends with the logs of the last game", "\uEBE8");
                    report.Types = "What went wrong?";
                    report.Text = text =>
                    {
                        text = text.Trim();
                        if (text.Length is 0 or > 170) { _said = "Use 1 to 170 characters."; return; }
                        Sure("Send this with the logs of your last game to the maker of Friends? No names, addresses or messages are in the logs.", () => Say("bug", text));
                    };
                    Switch("logs", "Session Logs", "A short log of each game goes to the maker of Friends. No messages, voice, names or addresses", v.Logs, "\uE9F9");
                    if (v.Blocked.Count > 0) Add("blocked", "Blocked", v.Blocked.Count.ToString(), "", "\uE8F8", () => Go("blocked"));
                    break;
                }
            }
            return tiles;

            bool Pending(string name) => v.Friends.Any(f => f.Pending && f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            bool Stranger(string name) => v.Friends.All(f => !f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            void Player(FriendRow r)
            {
                string name = r.Name, code = r.Code, ask = r.Ask;
                ulong steam = r.SteamId;
                var known = v.Friends.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                bool canAdd = known == null && ask.Length == 0 && code.Length > 0 &&
                    !v.Friends.Any(f => f.Code == code) && !v.Blocked.Any(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || f.Code == code);
                void QuickAdd()
                {
                    var now = _host.View;
                    if (!now.Recent.Any(f => f.Name == name && f.Code == code && f.SteamId == steam && f.Ask.Length == 0) ||
                        now.Friends.Concat(now.Blocked).Any(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || f.Code == code))
                    { _said = "That player changed. Check again."; return; }
                    Take(name, code, steam, true);
                }
                if (canAdd) Bind(Person("", r, "Add", r.Detail, QuickAdd), ("recent", name, code, steam));
            }
            void Take(string name, string code, ulong steam, bool met = false)
            {
                if (code.Length == 0 && !met) { _said = "No friend code is copied. Your friend presses My Code and sends it to you."; return; }
                if (code.Length > 0 && v.Friends.Any(f => f.Code == code)) { _said = "They are in your friends already."; return; }
                if (!Stranger(name)) { _said = "You have a friend with that name already."; return; }
                _host.Do(new FriendsCommand { Op = "save", Name = name, Code = code, SteamId = steam, Claim = !met });
                _said = "";   // let the engine report rejection or success
            }
            void Device(string key, string name, bool mic)
            {
                var all = SoundDevice.All(mic);
                var (m, s) = _host.Devices;
                string now = mic ? m : s;
                int at = now.Length == 0 ? 0 : all.FindIndex(d => d.Id == now) + 1;
                string shown = all.Count == 0 ? "None was found" : at == 0 ? mic ? "Automatic: " + SoundDevice.Short(SoundDevice.Auto()?.Name ?? "") : now.Length == 0 ? "Windows' default" : "Not plugged in" : all[at - 1].Name;
                if (mic && SoundDevice.Blocked()) shown = "Blocked in Windows' settings";
                Add(key, name, shown, shown + ". A: the next one", mic ? "\uE720" : "\uE7F6", () =>
                {
                    int next = (at + 1) % (all.Count + 1);
                    string id = next == 0 ? "" : all[next - 1].Id;
                    if (mic) _host.Choose(id, s); else _host.Choose(m, id);
                });
            }
        }

        public void Dispose() { Answer(false); _poll.Dispose(); _link.Dispose(); }
    }

    /// <summary>the tiles' pictures, as small JPEG files for the game: faces with how they are, and signs. Made once each.</summary>
    sealed class TilePictures
    {
        const int Side = 136;
        readonly string _folder;
        readonly Dictionary<string, string> _made = new();
        static readonly string Signs = new InstalledFontCollection().Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

        public TilePictures(string data) { _folder = Path.Combine(data, "menu"); }

        public string Icon(string sign) => Make("i|" + sign, g =>
        {
            using var back = new LinearGradientBrush(new Rectangle(0, 0, Side, Side), Color.FromArgb(112, 40, 214), Color.FromArgb(58, 12, 130), 60f);
            g.FillRectangle(back, 0, 0, Side, Side);
            using var font = new Font(Signs, 72, FontStyle.Regular, GraphicsUnit.Pixel);
            using var middle = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(sign, font, Brushes.White, new RectangleF(0, 4, Side, Side), middle);
        });

        public string Face(string picture, string name, string root, int place) => Make("f|" + picture + "|" + (picture.Length == 0 ? name.FirstOrDefault(char.IsLetterOrDigit).ToString() : "") + "|" + place, g =>
        {
            var line = Mood.Of(place);
            using var back = new LinearGradientBrush(new Rectangle(0, 0, Side, Side), Color.FromArgb(44, 44, 58), Color.FromArgb(20, 20, 28), 60f);
            g.FillRectangle(back, 0, 0, Side, Side);
            using var letter = Theme.Body(66, true);
            Avatar.Draw(g, picture, name, root, 9, 9, Side - 18, true, Color.FromArgb(255, line), letter, c => c);
            if (place == 3) { using var dim = new SolidBrush(Color.FromArgb(120, 24, 24, 32)); g.FillRectangle(dim, 0, 0, Side, Side); }
            using var dot = new SolidBrush(Color.FromArgb(255, line));
            g.FillEllipse(Brushes.Black, Side - 43, Side - 43, 38, 38);
            g.FillEllipse(dot, Side - 38, Side - 38, 28, 28);
        });

        string Make(string what, Action<Graphics> draw)
        {
            if (_made.TryGetValue(what, out var known) && (known.Length == 0 || File.Exists(known))) return known;
            string file = Path.Combine(_folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("3|" + what)).AsSpan(0, 10)) + ".jpg");
            try
            {
                if (!File.Exists(file))
                {
                    Directory.CreateDirectory(_folder);
                    using var image = new Bitmap(Side, Side, PixelFormat.Format24bppRgb);
                    using (var g = Graphics.FromImage(image)) { g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; draw(g); }
                    var jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
                    using var how = new EncoderParameters(1) { Param = { [0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L) } };
                    image.Save(file + ".new", jpeg, how);
                    File.Move(file + ".new", file, true);
                }
                file = file.Replace('\\', '/');
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException) { file = ""; }
            return _made[what] = file;
        }
    }
}
