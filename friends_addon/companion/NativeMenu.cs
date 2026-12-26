// SPDX-License-Identifier: GPL-3.0-or-later
// The friends' drop-down in Smash's own menus: what its pages say and what a press there does. Friends, Recents and Inbox are its
// tabs, and in an arena it is the Arena Menu. It is drawn by DropMenu.cs, its controller is route\drop.c's.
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
        Engine? ArenaEngine => null;
        bool ArenaSpeaking => false;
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
        /// <summary>the last one, which stays unread; "": none</summary>
        (string From, string Text, DateTime At) Last(string friend);
        /// <summary>this player's microphone in the friends' voice chat</summary>
        void Mic(bool on);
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

        /// <summary>something that only the game can do: "title\x1f what is there" is written with its keyboard, "walk:join" leads into a friend's arena, "walk:host" into an own one; "": not any more</summary>
        public void Ask(string page)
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

    enum TileLook { Card, Pill, Said }

    sealed partial class NativeMenu : IDisposable
    {
        internal sealed class Tile
        {
            public string Key = "", Name = "", Line = "", Help = "", Types = "", Typed = "";
            public string Button = "";          // the word on its button: what A does; "": the whole of it is one
            public string Face = "";            // whose picture ("": none)
            public int Dot = -1;                // -1 none, 0 green, 1 yellow, 2 grey, 3 red
            public TileLook Look;
            public int Row = -1;                // the ones with the same number are beside each other
            public bool Mine;                   // (a message of this player's)
            public Action? Do, More;            // A, X
            public Action<string>? Text;        // what was typed
            internal object? Binding;
        }

        long _nextBinding;

        readonly IGameMenuHost _host;
        readonly PageLink _link = new();
        /// <summary>the process of the game whose menus these are, 0: none</summary>
        public int Game => _link.Process;
        readonly System.Windows.Forms.Timer _poll = new() { Interval = 200 };
        List<(string Page, string Key)> _path = new();
        List<Tile> _tiles = new();
        long _opened;
        int _game;
        string _sub = "", _said = "", _before = "", _shown = "", _want = "";
        (FriendsAsk Ask, TaskCompletionSource<(bool, bool)> Answer, DateTime Until)? _ask;

        public NativeMenu(IGameMenuHost host)
        {
            _host = host;
            _poll.Tick += (_, _) => Poll();
            _poll.Start();
        }

        /// <summary>it is open in the game</summary>
        public bool Open => _path.Count > 0;
        /// <summary>counts up with everything that is another on it</summary>
        public int Turn { get; private set; }
        public IReadOnlyList<Tile> Tiles => _tiles;
        public string Title { get; private set; } = "";
        public string Under { get; private set; } = "";
        public string Message { get; private set; } = "";
        /// <summary>0 Friends, 1 Recents, 2 Inbox; -1: a page without the tabs</summary>
        public int Tab => _ask != null || _path.Count != 1 ? -1 : Array.IndexOf(Tabs, Page);
        static readonly string[] Tabs = { "friends", "recents", "inbox" };
        /// <summary>the arena's own menu: it is at the right side</summary>
        public bool InArena => _path.Count > 0 && _path[0].Page is "arena" or "invite";
        public int Chosen { get; private set; }
        /// <summary>what waits for this player: messages, requests, an invite, a call</summary>
        public int Waiting => WaitingIn(_host.View);
        internal static int WaitingIn(FriendsView v) => v.Friends.Sum(f => f.Unread) + v.Recent.Count(r => r.Ask.Length > 0) + (v.InviteId.Length > 0 ? 1 : 0) + (v.Call == "Ringing" ? 1 : 0);
        /// <summary>the main menu is there: the way into an arena can be walked from it, and the game's keyboard answers</summary>
        public bool AtMenu { get; set; }
        /// <summary>stage select / select music overlay state reported by route\menu.lua ("select", "bgm", or "")</summary>
        public string StageScreen { get; private set; } = "";
        internal void ClearStageScreen() => StageScreen = "";
        /// <summary>the game's keyboard is asked for: its presses are not the menu's meanwhile</summary>
        public bool Typing => _type != null;
        (string Key, long At, bool There)? _type;
        /// <summary>it is to close: the player goes somewhere else</summary>
        public Action? Leave { get; set; }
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
            _want = "yes";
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
            if (!_link.Attach()) { if (Open) Pressed(new[] { "close" }); _poll.Interval = 1000; return; }
            foreach (var e in _link.Pressed())
            {
                if (e[0] is "typing" or "typed") Pressed(e);
                else if (e[0] == "stage" && e.Length >= 2)
                {
                    StageScreen = e[1] is "select" or "bgm" ? e[1] : "";
                    if (e[1] == "picked") Tv?.StageSelect(true);
                    else if (e[1] is "random" or "cancel") Tv?.StageSelect(false);
                }
            }
            if (_type is { There: false } t && Environment.TickCount64 - t.At > 1500) { _type = null; _link.Ask(""); _said = "Go to the main menu to write."; Show(); }
            if (_online.Length > 0 && Environment.TickCount64 >= _onlineUntil) { _online = ""; Show(); }
            if (_ask is { } q && DateTime.UtcNow > q.Until) { Answer(false); Show(); }
            _poll.Interval = _path.Count > 0 ? 30 : 200;
        }

        /// <summary>a button of the controller; false: it closes</summary>
        public bool Press(DropKey key)
        {
            if (!Open || Typing) return true;
            if (Page == "vote" && key == DropKey.Back) { Room?.Vote(false); return false; }
            if (Page == "side" && key == DropKey.Back) { Plan?.AnswerSide(false); return false; }
            var free = Enumerable.Range(0, _tiles.Count).Where(i => _tiles[i].Look != TileLook.Said).ToList();
            int at = free.IndexOf(Chosen);
            var t = at >= 0 ? _tiles[Chosen] : null;
            bool Beside(int i) => t != null && _tiles[i].Row >= 0 && _tiles[i].Row == t.Row;
            switch (key)
            {
                case DropKey.Up or DropKey.Down when free.Count > 0:
                    int step = key == DropKey.Up ? -1 : 1, to = Math.Max(0, at) + step;
                    while (to >= 0 && to < free.Count && Beside(free[to])) to += step;
                    if (to >= 0 && to < free.Count)
                    {
                        while (to > 0 && _tiles[free[to]].Row >= 0 && _tiles[free[to - 1]].Row == _tiles[free[to]].Row) to--;   // (the first of those beside each other)
                        Choose(free[to]);
                    }
                    break;
                case DropKey.Left or DropKey.Right when at >= 0 && at + (key == DropKey.Left ? -1 : 1) is var next && next >= 0 && next < free.Count && Beside(free[next]): Choose(free[next]); break;
                case DropKey.Left or DropKey.Previous: Turned(-1); break;
                case DropKey.Right or DropKey.Next: Turned(1); break;
                case DropKey.Yes when t != null:
                    Sound(2);
                    if (t.Types.Length > 0) { _type = (t.Key, Environment.TickCount64, false); _link.Ask(t.Types + "\x1f" + t.Typed); Turn++; }
                    else Pressed(new[] { "choose", t.Key });
                    break;
                case DropKey.More when t?.More != null: Sound(2); Pressed(new[] { "more", t.Key }); break;
                case DropKey.Back:
                    Sound(3);
                    if (CancelPlace()) break;
                    if (_path.Count <= 1 && _ask == null) return false;
                    Pressed(new[] { "back" });
                    break;
            }
            return true;
        }
        void Choose(int i) { if (i == Chosen) return; Chosen = i; _path[^1] = (Page, _tiles[i].Key); Sound(1); Turn++; }
        void Turned(int by)
        {
            if (Tab < 0) return;
            _path[0] = (Tabs[(Tab + by + Tabs.Length) % Tabs.Length], "");
            _said = ""; Chosen = 0; Sound(4);
            Show();
        }
        /// <summary>the game's own: 1 another is chosen, 2 yes, 3 back, 4 another page</summary>
        public Action<int> Sound { get; set; } = _ => { };

        internal void Pressed(string[] e)
        {
            if (e.Length == 0) return;

            if (e[0] is "choose" or "more" or "typed" && e.Length < 2) return;
            if (e[0] is not ("open" or "close" or "back" or "choose" or "more" or "typing" or "typed")) return;
            if (e[0] == "typing") { if (_type is { } on) _type = on with { There = true }; return; }
            string a = e.Length > 1 ? e[1] : "";
            if (e[0] == "open")
            {
                Answer(false);
                _tiles.Clear();
                _path = new() { (a, "") };
                (_type, Chosen) = (null, 0);
                _online = _shown = _said = ""; _before = _host.View.Message; _want = "";
                _host.Do(new FriendsCommand { Op = "enter" });
            }
            else if (_path.Count == 0) return;
            else if (e[0] == "close")
            {
                if (Page == "vote") Room?.Vote(false);
                if (Page == "side") Plan?.AnswerSide(false);
                _tiles.Clear();
                _path.Clear();
                if (_type != null) _link.Ask("");
                _type = null;
                Answer(false);
                Turn++;
                return;
            }
            else if (e[0] == "back") Back();
            else
            {
                string key = e[0] == "typed" ? _type?.Key ?? "" : a;
                _type = null;
                var t = _tiles.FirstOrDefault(x => x.Key == key);
                if (t == null) return;
                _said = "";
                _before = _host.View.Message;   // (what the engine says after this is about it)
                _path[^1] = (Page, key);
                if (e[0] == "choose") t.Do?.Invoke();
                else if (e[0] == "more") t.More?.Invoke();
                else if (a.Trim().Length > 0) t.Text?.Invoke(a);
            }
            Show();
        }

        string Page => _path[^1].Page;
        void Go(string page) { _path.Add((page, "")); _want = ""; Chosen = 0; }
        void Back()
        {
            if (_ask != null) { Answer(false); return; }
            if (_path.Count > 1) _path.RemoveAt(_path.Count - 1);
            Chosen = -1;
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
            Turn++;
        }

        internal string Text()
        {
            _sub = "";
            string kept = Chosen >= 0 && Chosen < _tiles.Count ? _tiles[Chosen].Key : "";
            if (_want.Length == 0 && Chosen != 0) _want = kept;   // (the chosen one stays it when others come and go)
            _tiles = Made();
            if (_want.Length > 0 &&
                !_tiles.Any(t => t.Key == _want))
                _want = "";
            int first = _tiles.FindIndex(t => t.Look != TileLook.Said), last = _tiles.FindLastIndex(t => t.Look != TileLook.Said);
            Chosen = _want.Length > 0 ? _tiles.FindIndex(t => t.Key == _want) : Math.Clamp(Chosen, Math.Max(0, first), Math.Max(0, last));
            _want = "";
            string title = _ask != null ? "Are you sure?" : Page.Split(':')[0] switch
            {
                "sounds" => "Soundboard", "song" => "Victory Song",
                "people" => "Player List", "ear" => Page[4..],
                "vote" => "Rematch?", "under" => "Undercard", "side" => "Side Match?", "cup" => "Tournament",
                "setup" => "My Setup",
                "friend" or "player" or "chat" => Page[(Page.IndexOf(':') + 1)..],
                "add" => "Add a Friend", "steam" => "Steam Friends", "settings" => "Settings", "blocked" => "Blocked", "new" => "New Message", "recents" => "Recents", "inbox" => "Inbox", "invite" => "Invite Friends", "myarena" => "My Arena", "join" => "Join Friends", "arena" => "Arena Menu", "tv" => "TV Remote", _ => "Friends",
            };
            static string One(string s) => FriendWords.Plain(s.Replace('\x1f', ' ').Replace('\n', ' ').Replace('\r', ' '));
            static string Cut(string s, int most) => s.Length <= most ? s : s[..(most - 1)].TrimEnd() + "…";
            var b = new StringBuilder();
            (Title, Under) = (Cut(One(title), 28), Cut(One(_sub), 60));
            Message = Cut(One(_ask is { } q ? q.Ask.Text : _said.Length > 0 ? _said : _host.View.Message != _before ? _host.View.Message : _online), 200);
            b.Append(string.Join('\x1f', "P", _path.Count + (_ask != null ? 1 : 0), Title, Under, Message));
            foreach (var t in _tiles)
            {
                (t.Name, t.Line, t.Help) = (Cut(One(t.Name), t.Look == TileLook.Said ? 160 : 24), Cut(One(t.Line), 34), Cut(One(t.Help), 140));
                b.Append('\n').Append(string.Join('\x1f', "R", t.Key, t.Name, t.Line, t.Help, "", t.Button, One(t.Types), One(t.Typed), t.Face + t.Dot + t.Mine));
            }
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
            Show();
            bool there = await _host.Invite(friend);   // (and the own arena opens: Lead)
            if (!there) _said = friend + " did not get the invite. Try again.";
            else if (_said.StartsWith("Inviting")) _said = friend + " is invited.";
            Show();
        }

        void Join(string friend) { if (WaitHere(friend)) return; _said = "Joining " + friend; Friend("join", friend); }

        /// <summary>the running game goes there by itself. False: it is not in its menus (a match, the title screen); the engine asks again</summary>
        public bool Lead(bool host, string says)
        {
            if (!AtMenu || !SafeWalk || Game == 0) return false;
            Walk(host ? "host" : "join", says);
            return true;
        }

        void Walk(string way, string says) { _said = says; _link.Ask("walk:" + way); Leave?.Invoke(); }

        async void Sure(string text, Action yes) { if ((await Ask(new FriendsAsk { Text = text })).Yes) { yes(); Show(); } }

        internal static string Short(FriendRow f) => f.Pending ? "Request sent" : f.Unread > 0 ? f.Unread + (f.Unread == 1 ? " new message" : " new messages")
            : f.State.StartsWith("HOST") ? "In a lobby" : f.State == "IN AN ARENA" ? "In a Battle Arena" : f.Doing == "In Mario Kart" ? f.Doing : f.Game.Length > 0 ? f.Game : f.Place == 3 ? "Offline" : f.Place == 2 ? "Away" : "Online";

        List<Tile> Made()
        {
            var v = _host.View;
            var tiles = new List<Tile>();
            Tile Add(string key, string name, string line = "", string help = "", string button = "", Action? go = null)
            {
                var t = new Tile { Key = key, Name = name, Line = line, Help = help, Button = button, Do = go };
                tiles.Add(t);
                return t;
            }
            Tile Person(string key, FriendRow f, string line, string help, string button, Action go) { var t = Add(key, f.Name, line, help, button, go); (t.Face, t.Dot) = (f.Picture, f.Pending ? 2 : f.Place switch { < 2 => 0, 2 => 1, _ => 2 }); return t; }
            Tile Pill(string key, string name, Action? go = null, int row = -1) { var t = Add(key, name, go: go); (t.Look, t.Row) = (TileLook.Pill, row); return t; }
            // what a friend's button does: the one thing that makes sense now
            Tile Playing(FriendRow f, string line, bool talks = false)
            {
                bool lobby = f.State.StartsWith("HOST"), arena = f.State == "IN AN ARENA";
                var (word, go) = f.Pending ? ("", (Action)(() => Go("friend:" + f.Name))) : lobby || arena ? (JoinLabel(f), () => Join(f.Name)) : f.Up && !talks ? ("Invite", () => Invite(f.Name)) : ("Message", () => Go("chat:" + f.Name));
                var t = PlaceLabel(Person("f" + f.Name, f, line, f.Pending ? "" : "X: more", word, go));
                t.More = () => Go("friend:" + f.Name);
                return t;
            }
            void Switch(string op, string name, string help, bool on, string icon) => Add(op, name, "", help, on ? "On" : "Off", () => Say(op));

            if (_ask is { } q)
            {
                var accept = Pill("", q.Ask.Yes, () => Answer(true));
                Bind(accept, ("yes", q.Answer));
                if (_want == "yes") _want = accept.Key;
                Bind(Pill("", q.Ask.No, () => Answer(false)), ("no", q.Answer));
                if (q.Ask.CanSilence)
                    Bind(Pill("", q.Ask.Yes + ", always", () => Answer(true, true)), ("never", q.Answer));
                return tiles;
            }

            PlaceTile(tiles);
            string page = Page, who = page.Contains(':') ? page[(page.IndexOf(':') + 1)..] : "";
            void CallButton(string op, string title, string subtitle)
            {
                var displayed = (v.CallId, v.CallWith, v.Call);
                var button = Add("", title, subtitle, "", op == "hang" ? "Hang Up" : "Answer", () =>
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
                    if (v.Call == "Ringing") CallButton("answercall", v.CallWith, "is calling you");
                    else if (v.Call.Length > 0) CallButton("hang", v.CallWith, "in a call with you");
                    foreach (var f in v.Friends) Playing(f, Short(f));
                    Pill("add", "+ Add Friend", () => Go("add"), 1);
                    Pill("settings", "Settings", () => Go("settings"), 1);
                    break;
                }

                case "recents":
                {
                    foreach (var r in v.Recent.Where(r => r.Ask.Length == 0))
                    {
                        if (v.Friends.FirstOrDefault(f => f.Name.Equals(r.Name, StringComparison.OrdinalIgnoreCase)) is { } known) Playing(known, r.Detail.Length > 0 ? r.Detail : Short(known));
                        else if (r.Code.Length > 0) Player(r);
                    }
                    if (tiles.Count == 0) Nothing("Nobody yet", "Who you play with is here");
                    break;
                }

                case "inbox":
                {
                    if (v.InviteId.Length > 0)
                    {
                        string id = v.InviteId;
                        var t = Add("invite", v.InviteFrom, "invites you to play", "X: Decline", InviteLabel(v.InviteFrom), () => { _host.Leaving("Joining " + v.InviteFrom); _host.Do(new FriendsCommand { Op = "accept", Id = id }); });
                        PlaceLabel(t).Dot = 3;
                        t.More = () => _host.Do(new FriendsCommand { Op = "notnow", Id = id });
                        Bind(t, ("invite", id));
                        Bind(Add("decline", "Decline", v.InviteFrom + "'s invite", "", "Decline", () => _host.Do(new FriendsCommand { Op = "notnow", Id = id })), ("decline", id));
                    }
                    if (v.Call == "Ringing") { CallButton("answercall", v.CallWith, "is calling you"); CallButton("hang", v.CallWith, "do not answer"); }
                    foreach (var r in v.Recent.Where(r => r.Ask.Length > 0))
                    {
                        void Yes() => _host.Do(new FriendsCommand { Op = "befriend", Name = r.Name, Code = r.Code, Id = r.Ask });
                        var t = Add("ask" + r.Name, r.Name, "wants to be friends", "X: more", "Accept", Yes);
                        (t.Dot, t.More) = (3, () => Go("player:" + r.Name));
                        Bind(t, ("ask", r.Name, r.Ask));
                    }
                    foreach (var (f, last) in v.Friends.Where(f => !f.Pending).Select(f => (f, _host.Last(f.Name))).Where(x => x.Item2.Text.Length > 0).OrderByDescending(x => x.f.Unread > 0).ThenByDescending(x => x.Item2.At))
                    {
                        var t = Add("m" + f.Name, f.Name, (last.From.Length > 0 ? "" : "You: ") + last.Text, "", "Reply", () => Go("chat:" + f.Name));
                        if (f.Unread > 0) t.Dot = 3;
                    }
                    if (tiles.Count == 0) Nothing("No messages", "Messages and invites come here");
                    if (v.Friends.Any(f => !f.Pending)) Pill("new", "New Message", () => Go("new"));
                    break;
                }

                case "new":
                    _sub = "Who to?";
                    foreach (var f in v.Friends.Where(f => !f.Pending)) Person("n" + f.Name, f, Short(f), "", ">", () => { _path.RemoveAt(_path.Count - 1); Go("chat:" + f.Name); });
                    break;

                case "chat":
                {
                    if (v.Friends.FirstOrDefault(f => f.Name == who) is not { } it) { _sub = "not in your friends any more"; break; }
                    int n = 0;
                    foreach (var l in _host.Lines(who)) { var said = Add("said" + n++, l.Text); (said.Look, said.Mine) = (TileLook.Said, l.From.Length == 0); }
                    if (n == 0) { var said = Add("said", "Say hello to " + who + "!"); said.Look = TileLook.Said; }
                    if (Engine.ComePlay == _host.Last(who).Text && _host.Last(who).From.Length > 0) Pill("join", JoinLabel(it), () => Join(who), 1);
                    foreach (string quick in new[] { "Sure!", "One sec" }) Pill(quick, quick, () => Friend("say", who, quick), 1);
                    if (it.Up) Pill("joinme", "Join me", () => Invite(who), 1);
                    if (AtMenu)
                    {
                        var m = Add("message", "Type a message", "", "", "Write");
                        m.Types = "Message to " + who; m.Text = text => Friend("say", who, text);
                    }
                    else foreach (string quick in new[] { "Good game!", "Rematch?", "Be right back" }) Pill(quick, quick, () => Friend("say", who, quick), 2);   // (the game's keyboard is only there in its menus)
                    break;
                }

                case "friend":
                {
                    if (v.Friends.FirstOrDefault(f => f.Name == who) is not { } it) { _sub = "not in your friends any more"; break; }
                    _sub = Short(it);
                    if (v.CallWith == who && v.Call.Length > 0) { if (v.Call == "Ringing") CallButton("answercall", "Call", "their call"); CallButton("hang", "Call", v.Call == "Ringing" ? "do not answer" : v.Call); }
                    if (!it.Pending)
                    {
                        if (it.State.StartsWith("HOST") || it.State == "IN AN ARENA") Pill("join", JoinLabel(it), () => Join(who));
                        else if (it.Up) Pill("invite", "Invite", () => Invite(who));
                        Pill("message", "Message", () => Go("chat:" + who));
                        MessageTile(tiles, who);
                        if (it.Up && v.Call.Length == 0) Pill("call", "Call", () => Friend("call", who));
                    }
                    Pill("remove", "Remove", () => Sure("Remove " + who + " from your friends?", () => { Friend("remove", who); Back(); }), 1);
                    Pill("block", "Block", () => Sure("Block " + who + "? They leave your friends, and cannot write or invite you.", () => { _host.Do(new FriendsCommand { Op = "block", Name = who, Code = v.Friends.FirstOrDefault(f => f.Name == who)?.Code ?? "" }); Back(); }), 1);
                    break;
                }

                case "sounds": case "song": case "people": case "ear": case "vote": ArenaTiles(tiles); break;
                case "under": case "side": case "cup": PlanTiles(tiles); break;
                case "arena":
                {
                    int online = v.Friends.Count(f => f.Up && !f.Pending && !IsHere(f.Name)), unread = v.Friends.Sum(f => f.Unread);
                    Add("friends", "Invite Friends", online > 0 ? online + " online" : v.Friends.Any(f => f.Up && !f.Pending) ? "Everybody online is here" : "nobody is online", "", ">", () => Go("invite"));
                    if (Tv is { } tv) Add("tv", "TV Remote", tv.Place == TvPlace.Off ? "Off" : tv.Channel.Name, "", ">", () => Go("tv"));
                    ArenaTiles(tiles);
                    PlanTiles(tiles);
                    Add("inbox", "Messages", unread == 0 ? "" : unread + " new", "", ">", () => Go("inbox"));
                    if (_host.Muted is { } muted) Add("mic", "My Mic", "", "Your friends in the voice chat hear you", muted ? "Off" : "On", () => _host.Mic(muted));
                    Add("settings", "Settings & Controls", "", "", ">", () => Go("settings"));
                    break;
                }

                case "tv": Remote(Add, Pill); break;

                // the tile that was the Vault: everything of an own arena, friends' arenas, and the Vault itself
                case "setup": tiles.Add(SetupPage()); break;
                case "myarena":
                {
                    int open = v.Friends.Count(f => !f.Pending && (f.State.StartsWith("HOST") || f.State == "IN AN ARENA")), up = v.Friends.Count(f => f.Up && !f.Pending);
                    Add("open", "Open My Arena", "Friends can walk in", "Your arena opens by itself", "Go", () => ManualHost("host", "Opening your arena"));
                    tiles.Add(SetupRow());
                    Add("friends", "Join Friends", open > 0 ? open + (open == 1 ? " is" : " are") + " in an arena" : up > 0 ? up + " online" : "nobody is online", "", ">", () => Go("join"));
                    Add("ask", "Invite Friends", "They get Join, your arena opens", "", ">", () => Go("invite"));
                    tiles.Add(ReplaysRow());
                    Add("cup", "Tournament", "Bracket with your friends", "", ">", () => Go("cup"));
                    Add("vault", "Vault", "Records and music", "The game's own Vault", "Open", () => { _link.Ask("vault"); Leave?.Invoke(); });
                    break;
                }

                case "join":
                    foreach (var f in v.Friends.Where(f => !f.Pending && (f.State.StartsWith("HOST") || f.State == "IN AN ARENA"))) Playing(f, Short(f));
                    if (tiles.Count == 0) { Nothing("No friend is in an arena", "Invite one, and yours opens by itself"); Pill("ask", "Invite Friends", () => Go("invite")); }
                    break;

                case "invite":
                    _sub = AtMenu ? "Your arena opens, and they come in" : "They come into this arena";
                    foreach (var f in v.Friends.Where(f => f.Up && !f.Pending && (AtMenu || !IsHere(f.Name)))) Person("i" + f.Name, f, Short(f), "", "Invite", () => Invite(f.Name));
                    if (tiles.Count == 0) { if (!AtMenu && v.Friends.Any(f => f.Up && !f.Pending)) Nothing("Everybody online is here", ""); else Nothing("Nobody is online", "Try again later"); }
                    break;

                case "add":
                {
                    _sub = "People you played with, or a friend's code";
                    foreach (var r in v.Recent.Where(r => r.Code.Length > 0 && r.Ask.Length == 0 && Stranger(r.Name)).Take(3)) Player(r);
                    Add("copied", "Use Copied Code", "", "Copy the code your friend sent you, then press this", "Use", () => { var (n, c, s) = _host.CopiedCard(); Take(n, c, s); });
                    Add("mine", "Copy My Code", "", "Send it to a friend. It holds your IP address: to friends only", "Copy", () => { Say("mine"); });
                    if (v.Steam.Count > 0) Add("steam", "Steam Friends", v.Steam.Count.ToString(), "Add them by their name", ">", () => Go("steam"));
                    break;
                }

                case "player":
                {
                    if (v.Recent.FirstOrDefault(r => r.Name == who) is not { } p) { _sub = "not on this list any more"; break; }
                    if (p.Ask.Length > 0)
                    {
                        _sub = "wants to be your friend";
                        Pill("yes", "Accept", () => { _host.Do(new FriendsCommand { Op = "befriend", Name = who, Code = p.Code, Id = p.Ask }); Back(); });
                        Pill("no", "No", () => { _host.Do(new FriendsCommand { Op = "refuse", Name = who, Code = p.Code, Id = p.Ask }); Back(); });
                    }
                    else _sub = Pending(who) ? "Request sent" : Stranger(who) ? "" : "is your friend";
                    Pill("block", "Block", () => Sure("Block " + who + "?", () => { _host.Do(new FriendsCommand { Op = "block", Name = who, Code = p.Code }); Back(); }));
                    break;
                }

                case "steam":
                    Switch("steamfind", "Add by Itself", "Steam friends who have Friends too, once a friend of both of you is online", v.SteamFind, "");
                    foreach (var f in v.Steam) Add("s" + f.SteamId, f.Name, Pending(f.Name) ? "Request sent" : Stranger(f.Name) ? f.State.Length > 0 ? f.State : "Add" : "Friend ✓", f.Detail, "", f.State.Length > 0 || !Stranger(f.Name) ? null : () => _host.Do(new FriendsCommand { Op = "save", Name = f.Name, SteamId = f.SteamId }));
                    break;

                case "blocked":
                    foreach (var b in v.Blocked) Add(b.Name, b.Name, "", "", "Unblock", () => _host.Do(new FriendsCommand { Op = "unblock", Name = b.Name }));
                    if (v.Blocked.Count == 0) _sub = "Nobody is blocked";
                    break;

                case "settings":
                {
                    if (v.UpdateTo.Length > 0) Add("update", "Update", "to " + v.UpdateTo, "It installs by itself when the game is closed. Now: closes the game for a minute or two", "Now", () => Say("update"));
                    bool voice = v.GroupOn || v.AutoVoice;
                    var (shown, room) = (voice, v.VoiceRoom);
                    var talk = Add("voice", "Voice Chat", "", "Starts by itself in arenas with friends", voice ? "On" : "Off", () =>
                    {
                        var now = _host.View;
                        if ((now.GroupOn || now.AutoVoice, now.VoiceRoom) != (shown, room)) { _said = "Voice chat changed. Check it again."; return; }
                        string op = shown ? now.GroupOn ? "groupleave" : "voiceauto" : room.Length > 0 && now.Online && now.Call.Length == 0 ? "groupjoin" : "voiceauto";
                        _host.Do(new FriendsCommand { Op = op, Yes = op == "voiceauto" && !shown, Id = room, Note = FriendsView.HangoutState(now.AutoVoice, now.GroupMuteState) });
                    });
                    Bind(talk, ("voice", shown, room));
                    Device("mic", "Microphone", true);
                    Device("speakers", "Headset", false);
                    Add("near", "Hear Friends", "", "Near: quieter when their fighter is far away", Voice.Tuned.Near != 0 ? "Near" : "Always", () => Say("near"));
                    Switch("sound", "Sounds", "For messages and invites, never in a match", v.Sound, "");
                    Switch("online", "Show Me Online", "Off: nobody sees you, or can write to you", v.Online, "");
                    if (AtMenu)
                    {
                        var report = Add("bug", "Report a Bug", "", "Write what went wrong. It goes to the maker of Friends with the logs of the last game", "Write");
                        report.Types = "What went wrong?";
                        report.Text = text =>
                        {
                            text = text.Trim();
                            if (text.Length is 0 or > 170) { _said = "Use 1 to 170 characters."; return; }
                            Sure("Send this with the logs of your last game to the maker of Friends? No names, addresses or messages are in the logs.", () => Say("bug", text));
                        };
                    }
                    Switch("logs", "Session Logs", "A short log of each game goes to the maker of Friends. No messages, voice, names or addresses", v.Logs, "");
                    if (v.Blocked.Count > 0) Add("blocked", "Blocked", v.Blocked.Count.ToString(), "", ">", () => Go("blocked"));
                    break;
                }
            }
            return tiles;

            void Nothing(string name, string line) { var t = Add("nothing", name, line); t.Look = TileLook.Said; }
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
                if (canAdd) { var t = Person("", r, r.Detail, "", "Add", QuickAdd); t.Dot = -1; Bind(t, ("recent", name, code, steam)); }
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
                Add(key, name, shown, shown, "Change", () =>
                {
                    int next = (at + 1) % (all.Count + 1);
                    string id = next == 0 ? "" : all[next - 1].Id;
                    if (mic) _host.Choose(id, s); else _host.Choose(m, id);
                });
            }
        }

        public void Dispose() { Answer(false); _poll.Dispose(); _link.Dispose(); }
    }
}
