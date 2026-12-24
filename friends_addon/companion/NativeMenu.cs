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
        bool? Mute();
        /// <summary>null: no call and no voice chat</summary>
        bool? Muted { get; }
        (string Microphone, string Speakers) Devices { get; }
        void Choose(string microphone, string speakers);   // (and what Voice.Tuned says)
        void TestSound();
        string Root { get; }
        (string Name, string Code, ulong Steam) CopiedCard();
        /// <summary>the last messages with them, which are read by this</summary>
        List<(string From, string Text)> Lines(string friend);
        /// <summary>the game starts anew: a card says so until it is there again</summary>
        void Leaving(string what);
        /// <summary>the messages over the game stay on the screen, or fade after a few seconds</summary>
        bool ChatStays { get; set; }
        void ArrangeChat();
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
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("ssbu"))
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
            public Action? Do, More;            // A and Y
            public Action<string>? Text;
            internal object? Binding;        // what was typed
        }

        static readonly string[] Quick = { "GG!", "One more?", "Get rekt!", "Too easy", "Invite me", "Lag?", "Back in 2 minutes", "Last one" };
        static readonly (string Name, string Text, string Icon)[] Cheers =
        {
            ("Wave", "\U0001F44B", "\uE8BD"),
            ("Applause", "\U0001F44F", "\uE8BD"),
            ("Thumbs Up", "\U0001F44D", "\uE8BD"),
            ("Great Play", "\u2B50 Great play!", "\uE735"),
            ("Great Teammate", "\U0001F3C6 Great teammate!", "\uE735"),
            ("Good Sport", "\U0001F3C6 Great sportsmanship!", "\uE735")
        };

        long _nextBinding;
        (string Name, string Code)? _cheerTo;

        readonly IGameMenuHost _host;
        readonly PageLink _link = new();
        /// <summary>the process of the game whose menus these are, 0: none</summary>
        public int Game => _link.Process;
        readonly TilePictures _pictures;
        readonly string _cupPath;
        Cup? _cup;
        readonly List<string> _seeds = new();
        CupKind _format;
        int _bestOf = 1;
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
            _cupPath = Path.Combine(data, "tourney.txt");
            try
            {
                _cupSaved = ReadCup();
                if (_cupSaved.Length != 0)
                {
                    _cup = Cup.Load(_cupSaved);
                    _cupUnreadable = _cup == null;
                }
            }
            catch (FileNotFoundException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _cupUnreadable = true; }
            _poll.Tick += (_, _) => Poll();
            _poll.Start();
        }

        /// <summary>a page of ours is on the game's screen</summary>
        public bool Open => _path.Count > 0 && _link.Open;
        public int Scene => _link.Scene;
        public int ListenSlot { get; private set; } = -1;
        /// <summary>the voice chat is over: the next one begins as everybody hears it</summary>
        public void ListenAnew() => ListenSlot = -1;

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

        bool _cupUnreadable;
        string? _cupSaved;
        string ReadCup()
        {
            using var file = File.OpenRead(_cupPath);
            if (file.Length > 32768) throw new IOException();
            using var reader = new StreamReader(file);
            return reader.ReadToEnd();
        }
        void KeepCup(Cup? next)
        {
            try
            {
                if (_cupUnreadable) { _said = "The saved bracket could not be read. It has been kept."; return; }
                string saved = next?.Save() ?? "";
                string tmp = _cupPath + ".new";
                using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    if (_cupSaved != null && ReadCup() != _cupSaved)
                    {
                        _said = "The bracket changed. Reopen Friends to load it.";
                        return;
                    }
                    stream.Write(Encoding.UTF8.GetBytes(saved));
                }
                File.Move(tmp, _cupPath, _cupSaved != null);
                _cupSaved = saved;
                _cup = next;
                _seeds.Clear();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _said = "Could not save the bracket. Your last score is unchanged."; }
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
                _cheerTo = null;
                _tiles.Clear();
                _path = new() { (a, "") };
                _opened = Environment.TickCount64;   // (the game says each frame that the page is there, but not yet)
                _online = _shown = _said = ""; _before = _host.View.Message; _want = "";
                _host.Do(new FriendsCommand { Op = "enter" });
            }
            else if (_path.Count == 0) return;
            else if (e[0] == "close")
            {
                _cheerTo = null;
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
                else if (e[0] == "key" && a == "Y") t.More?.Invoke();
            }
            Show();
        }

        string Page => _path[^1].Page;
        void Go(string page) { _path.Add((page, "")); _want = ""; }
        void Back()
        {
            if (_ask != null) { Answer(false); return; }
            if (Page == "cheer") _cheerTo = null;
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
                "listen" => "Listen Through", "cheers" => "Choose a Friend",
                "cheer" => "React or Award",
                "arenas" => "Friends' Arenas", "friends" => "Friends", "friend" or "quick" or "player" => Page[(Page.IndexOf(':') + 1)..], "lobby" => "Lobby", "voice" => "Voice Chat", "chat" => "Chat on Screen", "settings" => "Settings",
                "recent" => "Recent Players", "steam" => "Steam Friends", "blocked" => "Blocked", "setup" => "Best Setup", "help" => "How It Works", "hangout" => "Hang Out", "tourney" => "Tourney", "add" => "Add a Friend", _ => "Friends",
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

        static (string Room, bool On, bool? Muted, bool Auto, bool Online)
            VoiceState(FriendsView v) =>
            (v.VoiceRoom, v.GroupOn, v.GroupMuteState,
                v.AutoVoice, v.Online);

        static bool SafeFriendName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) ||
                name.Length > 24 ||
                name != name.Trim() ||
                name.Contains(':') ||
                name.Any(char.IsControl))
                return false;

            foreach (var rune in name.EnumerateRunes())
            {
                if (rune == Rune.ReplacementChar ||
                    Rune.GetUnicodeCategory(rune) ==
                        System.Globalization.UnicodeCategory.Format)
                    return false;
            }

            return FriendWords.Plain(name) == name;
        }

        static bool EligibleFriend(FriendsView v, string name, string code, bool watching)
        {
            if (!v.Online ||
                !SafeFriendName(name) ||
                string.IsNullOrWhiteSpace(v.MyName) ||
                string.IsNullOrWhiteSpace(code) ||
                string.Equals(name, v.MyName,
                    StringComparison.OrdinalIgnoreCase))
                return false;

            if (v.Blocked.Any(f =>
                string.Equals(f.Name, name,
                    StringComparison.OrdinalIgnoreCase) ||
                f.Code == code))
                return false;

            var matches = v.Friends.Where(f =>
                string.Equals(f.Name, name,
                    StringComparison.OrdinalIgnoreCase) ||
                f.Code == code).Take(2).ToArray();

            return matches.Length == 1 &&
                matches[0].Name == name &&
                matches[0].Code == code &&
                (watching ? !matches[0].Pending && matches[0].State.StartsWith("HOST", StringComparison.Ordinal)
                    : matches[0].Up && !matches[0].Away && matches[0].Place is 0 or 1);
        }

        static bool CheerRecipient(FriendsView v, string name, string code) =>
            EligibleFriend(v, name, code, watching: false);

        void SendCheer(string name, string code, string text)
        {
            if (_path.Count == 0 ||
                Page != "cheer" ||
                _ask != null ||
                _cheerTo is not { } selected ||
                selected.Name != name ||
                selected.Code != code ||
                !CheerRecipient(_host.View, name, code) ||
                !Cheers.Any(c => c.Text == text))
            {
                _cheerTo = null;
                _said = "That friend is no longer available.";
                return;
            }

            _cheerTo = null;

            _host.Do(new FriendsCommand
            {
                Op = "say",
                Name = name,
                Code = code,
                Note = text
            });

            Back();
            _said = "";   // do not cover an engine rejection with an optimistic status
        }

        void Say(string op, string note = "") => _host.Do(new FriendsCommand { Op = op, Note = note });

        void Friend(string op, string name, string note = "")
        {
            var v = _host.View;
            if (v.Friends.FirstOrDefault(f => f.Name == name) is not { } f) return;
            if (op == "invite" && v.Running != "private") _host.Leaving("Opening your lobby for " + name);   // (the game starts anew for it)
            _host.Do(new FriendsCommand { Op = op, Name = name, Note = note, Code = op is "join" or "invite" ? f.Code.Length > 0 ? f.Code : FriendsCommand.NoCode : f.Code, SteamId = op == "steamadd" ? f.SteamId : 0 });
        }

        async void LetIn(string name, string id) { var a = await Ask(new FriendsAsk { Text = "Let " + name + " from Discord into your lobby?", Yes = "Let In", No = "No" }); _host.Do(new FriendsCommand { Op = a.Yes ? "discordyes" : "discordno", Id = id }); Show(); }
        async void Sure(string text, Action yes) { if ((await Ask(new FriendsAsk { Text = text })).Yes) { yes(); Show(); } }

        static string Short(FriendRow f) => f.Pending ? "Request sent" : f.Unread > 0 ? f.Unread + (f.Unread == 1 ? " new message" : " new messages")
            : f.State.StartsWith("HOST") ? "In a lobby" : f.Game.Length > 0 ? f.Game : f.Place == 3 ? "Offline" : f.Place == 2 ? "Away" : "Online";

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
            void VoiceAction(
                string op, string name, string line,
                string help, string icon, string? confirmation = null)
            {
                var expected = VoiceState(v);
                var path = _path;

                bool Current()
                {
                    if (!ReferenceEquals(path, _path) ||
                        _path.Count == 0 ||
                        Page != page ||
                        _ask != null ||
                        VoiceState(_host.View) != expected)
                    {
                        _said = "Voice chat changed. Check it again.";
                        return false;
                    }

                    return true;
                }

                void Run()
                {
                    if (!Current()) return;

                    if (op == "voiceauto")
                    {
                        _host.Do(new FriendsCommand
                        {
                            Op = op,
                            Yes = !expected.Auto,
                            Id = expected.Room,
                            Note = FriendsView.HangoutState(expected.Auto, expected.Muted)
                        });
                        return;
                    }

                    if (string.IsNullOrWhiteSpace(expected.Room))
                        return;

                    _host.Do(new FriendsCommand
                    {
                        Op = op,
                        Id = expected.Room,
                        Note = FriendsView.HangoutState(
                            expected.Auto, expected.Muted)
                    });
                }

                var tile = Add(op, name, line, help, icon, () =>
                {
                    if (!Current()) return;

                    if (confirmation == null) Run();
                    else Sure(confirmation, Run);
                });

                Bind(tile, ("voice", page, op, expected));
            }

            void RoomControls()
            {
                if (string.IsNullOrWhiteSpace(v.VoiceRoom))
                    return;

                if (!v.GroupOn)
                {
                    if (!v.Online || v.Call.Length != 0) return;

                    VoiceAction(
                        "groupjoin", "Join Voice", "",
                        "Talk with friends in your lobby",
                        "\uE720",
                        v.AutoVoice
                            ? "Join this voice room?"
                            : "Join this room and turn on automatic voice chat for future lobbies?");

                    return;
                }

                bool muted = v.GroupMuteState == true;

                VoiceAction(
                    muted ? "groupunmute" : "groupmute",
                    muted ? "Unmute Mic" : "Mute Mic",
                    muted ? "Muted" : "On",
                    muted ? "Let friends hear you" : "Stop sending your voice",
                    muted ? "\uE720" : "\uE74F",
                    muted ? "Turn your microphone back on?" : null);

                VoiceAction(
                    "groupleave", "Leave Voice", "",
                    "Leave voice chat in this lobby",
                    "\uE778",
                    v.AutoVoice
                        ? "Leave and turn off automatic voice chat for future lobbies?"
                        : "Leave this voice room?");
            }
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
                    int there = v.Friends.Count(f => f.Place < 3);
                    _sub = v.Friends.Count == 0 ? "" : there + " of " + v.Friends.Count + " online";
                    if (v.InviteId.Length > 0) Add("invite", v.InviteFrom, "invites you: JOIN", "Your game changes over to their lobby", "\uE8FA", () => { _host.Leaving("Joining " + v.InviteFrom); _host.Do(new FriendsCommand { Op = "accept", Id = v.InviteId }); });
                    if (v.DiscordAsk.Length > 0)
                    {
                        string from = v.DiscordAsk, named = v.DiscordAskName;
                        Bind(Add("discordask", named, "on Discord: LET IN?", "Asks to join your lobby. They then see your IP address, as with every invite", "\uE8FA",
                            () => LetIn(named, from)), ("discordask", from));
                    }
                    if (v.Call == "Ringing") CallButton("answercall", v.CallWith, "is calling: ANSWER");
                    foreach (var r in v.Recent.Where(r => r.Ask.Length > 0)) Add("ask" + r.Name, r.Name, "wants to be friends", r.Detail, "\uE8FA", () => Go("player:" + r.Name));
                    int own = 0;
                    foreach (var f in v.Friends)
                    {
                        var t = Person("f" + f.Name, f, Short(f), Mood.Line(f) + (f.Place < 3 ? ".  X: message, Y: invite" : ""), () => Go("friend:" + f.Name));
                        t.Write = "Message to " + f.Name;
                        t.Text = text => Friend("say", f.Name, text);
                        t.More = () => Friend("invite", f.Name);
                        if (tiles.Count == 5 && own++ == 0) More();
                    }
                    if (own == 0) More();
                    if (v.Friends.Count > 0) break;
                    AddPages();
                    break;

                    void More() { if (v.Friends.Count > 0) Add("more", "More", "", "Add a friend, your lobby, voice chat and settings", "\uE712", () => Go("more")); }
                }
                case "more": AddPages(); break;

                case "friend":
                {
                    if (v.Friends.FirstOrDefault(f => f.Name == who) is not { } it) { _sub = "not in your friends any more"; break; }
                    _sub = Short(it);
                    var last = _host.Lines(who).LastOrDefault();
                    string said = last.Text is { Length: > 0 } ? (last.From.Length > 0 ? last.From : "You") + ": " + last.Text : "";
                    if (it.State.StartsWith("HOST")) Person("join", it, "Join their lobby", "Your game changes over to it", () => Friend("join", who)).Name = "Join";
                    var m = Add("message", "Message", "", said.Length > 0 ? said : "Write with the game's keyboard, or your own", "\uE8BD");
                    m.Types = "Message to " + who; m.Text = text => Friend("say", who, text);
                    Add("invite", "Invite", "to my lobby", v.Running == "private" ? "They are told at once" : "Opens a private lobby first: your game starts anew", "\uE8FA", () => Friend("invite", who));
                    if (v.CallWith != who || v.Call.Length == 0) Add("call", "Call", "", "Talk, wherever you both are in the game", "\uE717", () => Friend("call", who));
                    else if (v.Call == "Ringing") CallButton("answercall", "Answer", "their call");
                    else CallButton("hang", "Hang Up", v.Call);
                    Add("quick", "Quick Message", "", "Ready-made ones", "\uE945", () => Go("quick:" + who));
                    if (!it.State.StartsWith("HOST")) Add("join", "Join", "their lobby", "Asks them for the way in", "\uE8AF", () => Friend("join", who));
                    Add("fav", it.Favorite ? "Favorite" : "Not a Favorite", "", "Favorites are first on the list", it.Favorite ? "\uE735" : "\uE734", () => Friend("favorite", who));
                    if (it.AddSteam) Add("steamadd", "Add on Steam", "", "Steam asks you in a window of its own", "\uE8FA", () => Friend("steamadd", who));
                    Add("remove", "Remove", "", "You leave each other's list", "\uE74D", () => Sure("Remove " + who + " from your friends?", () => { Friend("remove", who); Back(); }));
                    Add("block", "Block", "", "They cannot write, call or invite you any more", "\uE8F8", () => Sure("Block " + who + "? They leave your friends, and cannot write, call or invite you.", () => { _host.Do(new FriendsCommand { Op = "block", Name = who }); Back(); }));
                    break;
                }

                case "quick":
                    foreach (string text in Quick) Add(text, text, "", "Sends it to " + who, "\uE8BD", () => { Friend("say", who, text); Back(); });
                    break;

                case "add":
                {
                    _sub = "both of you have each other then";
                    foreach (var r in v.Recent.Where(r => r.Code.Length > 0 && Stranger(r.Name)).Take(4)) Player(r);
                    var typed = Add("code", "Type a Code", "", "The code that your friend sees on this page", "\uE765");
                    typed.Types = "Your friend's code"; typed.Text = AddCode;
                    Add("copied", "Copied Code", "", "Takes the friend code that you copied", "\uE77F", () => { var (n, c, s) = _host.CopiedCard(); Take(n, c, s); });
                    Add("mine", "My Code", "copy it", "To send to a friend. It holds your IP address: to friends only", "\uE8C8", () => { Say("mine"); });
                    if (v.Steam.Count > 0) Add("steam", "Steam Friends", v.Steam.Count.ToString(), "Add them by their name", "\uE8FA", () => Go("steam"));
                    Add("recent", "Recent Players", v.Recent.Count.ToString(), "Who you played with lately", "\uE81C", () => Go("recent"));
                    break;
                }

                case "recent":
                    if (v.Recent.Count == 0) Add("empty", "Nobody yet", "Back", "Recent players appear here after you play.", "\uE72B", Back);
                    foreach (var r in v.Recent) Player(r);
                    break;

                case "player":
                {
                    if (v.Recent.FirstOrDefault(r => r.Name == who) is not { } p) { _sub = "not on this list any more"; break; }
                    if (p.Ask.Length > 0)
                    {
                        _sub = "wants to be your friend";
                        Add("yes", "Accept", "", "Only if you know that it is them", "\uE73E", () => { _host.Do(new FriendsCommand { Op = "befriend", Name = who, Code = p.Code, Id = p.Ask }); Back(); });
                        Add("no", "No", "", "", "\uE711", () => { _host.Do(new FriendsCommand { Op = "refuse", Name = who, Code = p.Code, Id = p.Ask }); Back(); });
                    }
                    else if (Stranger(who)) Add("add", "Add Friend", "", p.Code.Length > 0 ? "You are on their list too, by itself" : "It fills in when you play together again", "\uE8FA", () => { Take(who, p.Code, p.SteamId, true); Back(); });
                    else _sub = Pending(who) ? "Request sent" : "is your friend";
                    Add("forget", "Forget", "", "Off this list", "\uE74D", () => { _host.Do(new FriendsCommand { Op = "forget", Name = who }); Back(); });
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

                case "lobby":
                    _sub = v.Running switch { "private" => "your private lobby is open", "public" => "your public lobby is open", _ => "none is open" };
                    // Public hosting is launcher-only. The engine rejects restarting a running public lobby.
                    if (v.Public) Add("private", "Make Private", "", "Switch from the public server to your own lobby", "\uE7F6", () => Say("visibility", "public"));
                    else if (!v.Starting)
                    {
                        static (long, bool, string, bool, bool) Lobby(FriendsView x) =>
                            (x.GameRevision, x.Playing, x.Running, x.Public, x.Starting);
                        var shown = Lobby(v);
                        void Host(string op, string label, string line, string help)
                        {
                            var tile = Add("", label, line, help, "\uE7F6", () =>
                            {
                                if (Lobby(_host.View) != shown) { _said = "The lobby changed. Check it again."; return; }
                                Say(op, op == "classic" ? "" : "private");
                            });
                            Bind(tile, (op, shown));
                        }
                        if (v.Running.Length > 0)
                            Host("rehost", "New Lobby", "Battle Arenas", "Close this lobby and open a new one. Everyone disconnects.");
                        else
                            Host("host", "Open a Lobby", "Battle Arenas", "Choose Create Arena, then Public. Only this private lobby sees it.");
                        Host("classic", "Classic Lobby", "Local Wireless", "Play with friends on 3.3. No spectators. Replaces an open lobby.");
                    }
                    if (v.CanAgain && v.Running.Length == 0 && !v.Starting && !(v.LastHost && v.Public))
                    {
                        static (long, long, bool, bool, bool) Last(FriendsView x) =>
                            (x.LastRevision, x.GameRevision, x.LastHost, x.LastClassic, x.Public);
                        var shown = Last(v);
                        string mode = !v.LastHost ? "rejoin" : v.Public ? "public" : "private";
                        var again = Add("", v.LastHost ? "Host Again" : "Last Lobby",
                            v.LastHost && !v.Public && v.LastClassic ? "Classic Lobby" : "", "", "\uE81C", () =>
                            {
                                var current = _host.View;
                                if (!current.CanAgain || current.Starting || current.Running.Length > 0 || Last(current) != shown)
                                { _said = "The last lobby changed. Check it again."; return; }
                                _host.Do(new FriendsCommand { Op = "again", Note = mode, Id = shown.Item1.ToString() });
                            });
                        Bind(again, ("again", shown));
                    }
                    Switch("openlobby", "Open Door", "Friends come in without an invite", v.OpenLobby, "\uE785");
                    Add("copyinvite", "Copy an Invite", "", "Paste into a private chat with a friend you trust", "\uE8C8", () => Say("copyinvite"));
                    Add("paste", "Copied Invite", "join it", "", "\uE77F", () => { _host.Leaving("Joining the invite"); Say("paste"); });
                    Switch("mods", "Mod Fighters", "HewDraw Remix, in the next private lobby", v.Mods, "\uE943");
                    Add("test", "Test My Ports", "", "Whether friends can reach this PC", "\uE9D9", () => Say("test"));
                    break;

                case "voice":
                {
                    var tuned = Voice.Tuned;
                    _sub = v.GroupOn ? "with " + (v.GroupNames.Length > 0 ? v.GroupNames : "nobody yet") : "";
                    VoiceAction(
                        "voiceauto", "Voice Chat",
                        v.AutoVoice ? "On" : "Off",
                        "Starts by itself in lobbies and arenas with friends",
                        "\uE720",
                        v.AutoVoice
                            ? "Turn off automatic voice chat for future lobbies?"
                            : "Turn on automatic voice chat for future lobbies?");
                    if (v.VoiceRoom.Length != 0 && (v.GroupOn || v.Call.Length == 0))
                        RoomControls();
                    else if (!v.GroupOn && v.CallId.Length > 0 && _host.Muted is { } muted)
                    {
                        string call = v.CallId;
                        var mic = Add("", "My Microphone", muted ? "Muted" : "On", "Ctrl+Alt+V does the same",
                            muted ? "\uE74F" : "\uE720", () =>
                            {
                                var now = _host.View;
                                if (!now.GroupOn && now.CallId == call && _host.Muted == muted) _host.Mute();
                                else _said = "The call changed. Check it again.";
                            });
                        Bind(mic, ("call", call, muted));
                    }
                    Device("mic", "Microphone", true);
                    Device("speakers", "Headset", false);
                    Amount("out", "Friends' Volume", tuned.Speakers, 300, 25, "\uE767", (t, n) => t with { Speakers = n });
                    Amount("in", "Mic Volume", tuned.Microphone, 300, 25, "\uE720", (t, n) => t with { Microphone = n });
                    Add("sense", "Sends My Voice", tuned.Sense >= 100 ? "Always" : tuned.Sense > 65 ? "Quiet speech too" : tuned.Sense >= 35 ? "When I talk" : "When I talk loudly", "How loud you must be", "\uE9D9", () => { int s = Voice.Tuned.Sense; Voice.Tuned = Voice.Tuned with { Sense = s >= 100 ? 20 : s > 65 ? 100 : s >= 35 ? 80 : 50 }; Keep(); });
                    Add("near", "Proximity", tuned.Near != 0 ? "On" : "Off", "In a fight far away friends are quieter, and left or right of you", "\uE81D", () => { Voice.Tuned = Voice.Tuned with { Near = Voice.Tuned.Near == 0 ? 1 : 0 }; Keep(); });
                    Add("discordmic", "Discord Mic", v.DiscordMic switch { DiscordMute.Auto => "Off in matches", DiscordMute.Off => "Stays on", _ => "Asks" }, v.DiscordMic switch { DiscordMute.Auto => "Muted in every match by itself, on again after it. Discord's own button does not show it", DiscordMute.Off => "Friends does nothing with it", _ => "Before a match you can mute it with the - button. On again after it" }, "\uE720", () => Say("discordmic"));
                    Add("funny", "Funny Voices", v.Funny switch { 0 => "Off", 1 => "On", _ => "All of it" }, v.Funny switch { 0 => "", 1 => "High near the blast zones, and some surprises", _ => "Everything, also panic and walkie-talkie" }, "\uE76E", () => Say("funny"));
                    Add("test", "Test Sound", "", "Plays one on your headset", "\uE768", _host.TestSound);
                    break;
                }

                case "chat":
                    Switch("gamechat", "Messages in Game", "ENTER writes one, with emojis", v.GameChat, "\uE8BD");
                    if (!v.GameChat) break;
                    Add("stays", "Keep on Screen", _host.ChatStays ? "On" : "Off", "On: the chat stays. Off: a message fades after some seconds", "\uE718", () => _host.ChatStays = !_host.ChatStays);
                    Add("arrange", "Move and Resize", "", "With the mouse: drag it, pull its edges, wheel for see-through, ESC when done. Also Ctrl+Alt+C", "\uE7C2", _host.ArrangeChat);
                    break;

                case "settings":
                    if (v.UpdateTo.Length > 0) Add("update", "Update", "to " + v.UpdateTo, "It installs by itself when the game is closed. Now: closes the game for a minute or two", "\uE895", () => Say("update"));
                    Add("setup", "Best Setup", "", "Netcode and graphics of the game for this PC", "\uE945", () => { if (v.Pc.Length == 0) Say("tunescan"); Go("setup"); });
                    Switch("online", "Show Me Online", "Off: no green dots, messages or invites", v.Online, "\uE774");
                    Add("chat", "Chat on Screen", !v.GameChat ? "Off" : _host.ChatStays ? "Stays" : "Fades", "How messages show over the game", "\uE8BD", () => Go("chat"));
                    Switch("sound", "Sounds", "For messages, invites and calls", v.Sound, "\uE767");
                    Switch("onlinenotes", "Online Alerts", "A small note when a friend does", v.OnlineNotes, "\uEA8F");
                    Switch("tellgame", "Show My Game", "Friends see which other Steam game you play", v.TellGame, "\uE7FC");
                    Switch("discordcard", "Show on Discord", "Private lobbies, with Ask to Join. You say who comes in", v.Discord, "\uE774");
                    Switch("ports", "Open Ports", "UDP 39420 and 39421 in the router, by itself", v.Ports, "\uE968");
                    Switch("autoupdate", "Update by Itself", "Looks at the start and every hour, never while you play", v.AutoUpdate, "\uE895");
                    Switch("logs", "Session Logs", "A short log of each game goes to the maker of Friends. No messages, voice, names or addresses", v.Logs, "\uE9F9");
                    var report = Add("bug", "Report a Bug", "", "Write what went wrong. It goes to the maker of Friends with the logs of the last game", "\uEBE8");
                    report.Types = "What went wrong?";
                    report.Text = text =>
                    {
                        text = text.Trim();
                        if (text.Length is 0 or > 170) { _said = "Use 1 to 170 characters."; return; }
                        Sure("Send this with the logs of your last game to the maker of Friends? No names, addresses or messages are in the logs.", () => Say("bug", text));
                    };
                    Add("bugform", "Bug with Pictures", "On the PC", "Opens a window beside the game, for pictures, videos and longer words", "\uEB9F", () => Say("bugform"));
                    if (v.Blocked.Count > 0) Add("blocked", "Blocked", v.Blocked.Count.ToString(), "", "\uE8F8", () => Go("blocked"));
                    Add("help", "How It Works", "", "", "\uE897", () => Go("help"));
                    break;

                case "setup":
                    if (v.Tune.Count == 0) { _sub = "Looking at your settings..."; break; }
                    _sub = v.Pc;
                    foreach (bool graphics in new[] { false, true })
                        if (v.Tune.Any(t => t.Graphics == graphics && t.Now != t.Best && !t.Fine)) Add("best" + graphics, graphics ? "Best Graphics" : "Best Netcode", "use it", "What suits this PC", "\uE945", () => _host.Do(new FriendsCommand { Op = "tunebest", Name = graphics ? "graphics" : "net", Note = Tune.Plan(v.Tune, graphics) }));
                    foreach (var t in v.Tune) Add("t" + t.Key, t.Label, t.Shown, (t.BestShown.Length > 0 ? "Suggested: " + t.BestShown + ". " : "") + t.Why, t.Graphics ? "\uE7F4" : "\uE968", t.Next.Length > 0 ? () => _host.Do(new FriendsCommand { Op = "tune", Name = t.Key, Note = t.Now }) : null);
                    break;

                case "help":
                    foreach (var (name, help, icon) in new[] { ("Add", "One of you adds the other. Both are on each other's list then", "\uE8FA"), ("Play", "Invite opens a private lobby and tells them. Join gets you into theirs", "\uE7FC"),
                        ("Talk", "Voice chat starts by itself with friends in your lobby or arena", "\uE720"), ("Write", "ENTER in the game writes a message. On this list: X", "\uE8BD"), ("Mute", "Ctrl+Alt+V, or in Voice Chat", "\uE74F"), ("Watch", "Online, then Spectate: your friends' lobbies", "\uE7B3") }) Add(name, name, "", help, icon);
                    break;

                case "tourney":
                {
                    if (_cupUnreadable) { Add("saved", "Saved bracket", "Unreadable", "Your previous bracket is still on disk."); break; }
                    if (_cup is not { } cup)
                    {
                        _sub = "Local bracket · " + _seeds.Count + " of 16 players";
                        string[] formats = { "Single elimination", "Double elimination", "Round robin", "King of the Hill", "Crew battle" };
                        Add("format", "Format", formats[(int)_format], "Change how the winner is decided", "\uE7FC",
                            () => _format = (CupKind)(((int)_format + 1) % formats.Length));
                        if (_format != CupKind.Crew) Add("set", "Best of", _bestOf.ToString(), "Games per set", "\uE8EF",
                            () => _bestOf = _bestOf == 5 ? 1 : _bestOf + 2);
                        void Pick(string name, bool toggle = true)
                        {
                            name = name.Trim();
                            if (!Cup.ValidName(name)) { _said = "Choose a shorter player name."; return; }
                            if (toggle && _seeds.Remove(name)) return;
                            if (_seeds.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase))) { _said = "That player is already entered."; return; }
                            if (_seeds.Count == 16) { _said = "All 16 places are taken."; return; }
                            _seeds.Add(name);
                        }
                        Add("begin", "Start Tourney", "Local scores", "Enter results together on this PC. No invites or scores are sent.", "\uE768", () =>
                        {
                            if (_seeds.Count < 2) { _said = "Pick at least two players."; return; }
                            KeepCup(new Cup(_format, _seeds, _format == CupKind.Crew ? 1 : _bestOf));
                        });
                        var manual = Add("guest", "Add Player", "Type a name", "Enter a player who is not listed below.", "\uE8FA");
                        manual.Types = "Player name"; manual.Text = name => Pick(name, false);
                        int index = 0;
                        foreach (string name in _seeds.Concat(new[] { v.MyName }).Concat(v.Friends.Select(f => f.Name)).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct())
                        {
                            int seed = _seeds.IndexOf(name);
                            Add("seed" + index++, name, seed < 0 ? "Add" : _format == CupKind.Crew ? "Team " + (seed % 2 + 1) : "Seed " + (seed + 1),
                                seed < 0 ? "Add to the local bracket" : "Remove this player", "\uE77B", () => Pick(name));
                        }
                        break;
                    }
                    _sub = cup.Finished ? "Winner · " + cup.Winner : "Local bracket · pick the winner after each game";
                    if (cup.Now.FirstOrDefault() is { } next)
                    {
                        _sub = next.Round + " · " + next.WinsA + " – " + next.WinsB;
                        foreach (string winner in new[] { next.PlayerA, next.PlayerB })
                        {
                            int max = cup.Kind == CupKind.Crew ? (winner == next.PlayerA ? next.StocksA : next.StocksB) : 1;
                            for (int n = 1; n <= max; n++)
                            {
                                int stocks = n;
                                Add("win" + next.Id + (winner == next.PlayerA ? "a" : "b") + n, winner, cup.Kind == CupKind.Crew ? "Won · " + n + " left" : "Won this game",
                                    "Record the winner on this PC", "\uE735", () => Sure("Record a win for " + winner + "?", () =>
                                {
                                    var copy = Cup.Load(cup.Save());
                                    string error = next.State == CupMatchState.Ready ? copy.Start(next.Id) : "";
                                    if (error.Length == 0) error = copy.Report(winner, next.Id, winner, stocks);
                                    if (error.Length == 0) KeepCup(copy); else _said = error;
                                }));
                            }
                        }
                    }
                    if (!cup.Finished && cup.Kind == CupKind.KingOfTheHill && cup.Matches.Any(m => m.State == CupMatchState.Done))
                        Add("end", "Finish Tourney", "", "Rank by longest winning streak", "\uE735", () => Sure("Finish with the current standings?", () =>
                        {
                            var copy = Cup.Load(cup.Save());
                            if (copy.End()) KeepCup(copy);
                        }));
                    Add("undo", "Undo", "Last game", "Take back the last result", "\uE7A7", () =>
                    {
                        var copy = Cup.Load(cup.Save());
                        if (!copy.Undo()) { _said = "No result to undo."; return; }
                        KeepCup(copy);
                    });
                    Add("arenas", "Friends' Arenas", "", "Join a friend to play or watch", "\uE7B3", () => Go("arenas"));
                Add("lobby", "My Lobby", "", "Open or invite from your lobby", "\uE7F6", () => Go("lobby"));
                    Add("reset", "New Tourney", "", "Clear the local bracket", "\uE74D", () => Sure("Clear this bracket and all its scores?", () => KeepCup(null)));
                    foreach (var player in cup.Players) Add("place" + tiles.Count, player, cup.Places.TryGetValue(player, out int place) ? "#" + place : cup.Eliminated(player) ? "Out" : "In play", cup.Next(player));
                    break;
                }
                case "listen":
                    _sub = "While watching with proximity on";
                    Add("flat", "Normal Voice", ListenSlot < 0 ? "Selected" : "", "Hear everyone at normal volume", "\uE720",
                        () => { ListenSlot = -1; Back(); });
                    for (int i = 0; i < 8; ++i)
                    {
                        int slot = i;
                        Add("slot" + i, "Player " + (i + 1), ListenSlot == i ? "Selected" : "",
                            "Hear the match from this fighter. Normal voice when absent or KO'd.", "\uE81D",
                            () => { ListenSlot = slot; Back(); });
                    }
                    break;
                case "arenas":
                    Arenas(true);
                    if (tiles.Count == 0) Add("empty", "No open arenas", "Back", "Friends hosting a lobby appear here.", "\uE72B", Back);
                    break;
                case "hangout":
                {
                    _sub = "watch, talk and cheer";

                    RoomControls();

                    Add("listen", "Listen Through", ListenSlot < 0 ? "Normal" : "Player " + (ListenSlot + 1),
                        "Choose a fighter to listen through while watching. Only affects what you hear.", "\uE81D", () => Go("listen"));
                    Add("cheers", "React or Award", "",
                        "Choose an online friend and a message",
                        "\uE735", () => Go("cheers"));

                    Arenas(false);

                    Add("watch", "How to Watch", "Spectator Stands",
                        "Press A on your token. Move it to the green stands and press A again. Move back to the ring to play.",
                        "\uE7B3",
                        () => _said =
                            "Pick up your token with A, move it to the green stands and press A again.");

                    Add("arenas", "Friends' Arenas", "", "Join a friend to play or watch", "\uE7B3", () => Go("arenas"));
                Add("lobby", "My Lobby", "",
                        "Create a Battle Arena or invite friends",
                        "\uE7F6", () => Go("lobby"));

                    Add("tourney", "Tourney", "",
                        "Run a bracket and record results on this PC",
                        "\uE735", () => Go("tourney"));

                    Add("voice", "Voice Chat",
                        v.GroupOn ? "with " + v.GroupNames : "",
                        "Microphone and voice settings",
                        "\uE720", () => Go("voice"));

                    break;
                }
                case "cheers":
                {
                    _sub = "Online now";

                    foreach (var f in v.Friends)
                    {
                        string name = f.Name;
                        string code = f.Code;

                        if (!CheerRecipient(v, name, code)) continue;

                        var recipient = Add("", name, Short(f),
                            "Choose a reaction or a friendly award",
                            "\uE8BD", () =>
                            {
                                if (!CheerRecipient(_host.View, name, code))
                                {
                                    _said = "That friend is no longer available.";
                                    return;
                                }

                                _cheerTo = (name, code);
                                Go("cheer");
                            });

                        Bind(recipient, ("recipient", name, code));
                    }

                    if (tiles.Count == 0)
                        Add("empty", "Nobody online", "Back", "Go back and try later", "\uE72B", Back);

                    break;
                }

                case "cheer":
                {
                    if (_cheerTo is not { } selected ||
                        !CheerRecipient(v, selected.Name, selected.Code))
                    {
                        _cheerTo = null;
                        Add("gone", "Friend unavailable", "", "Choose another friend", "\uE72B", Back);
                        break;
                    }

                    string name = selected.Name;
                    string code = selected.Code;

                    _sub = "To " + name;

                    foreach (var choice in Cheers)
                    {
                        string payload = choice.Text;

                        var tile = Add("", choice.Name, "",
                            "Send to " + name, choice.Icon,
                            () => SendCheer(name, code, payload));

                        Bind(tile, ("cheer", name, code, payload));
                    }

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
                string line = ask.Length > 0 ? "Request" : known?.Pending == true ? "Request sent" :
                    known != null ? "Friend" : canAdd ? Page == "add" ? "Add" : "Y: Add" : "Not added";
                void QuickAdd()
                {
                    var now = _host.View;
                    if (!now.Recent.Any(f => f.Name == name && f.Code == code && f.SteamId == steam && f.Ask.Length == 0) ||
                        now.Friends.Concat(now.Blocked).Any(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || f.Code == code))
                    { _said = "That player changed. Check again."; return; }
                    Take(name, code, steam, true);
                }
                var row = Person("", r, line, canAdd && Page == "recent" ? "Y to add this player. A for details." : r.Detail,
                    () => { if (canAdd && Page == "add") QuickAdd(); else Go("player:" + name); });
                Bind(row, ("recent", Page, name, code, steam, ask, line));
                if (canAdd && Page == "recent") row.More = QuickAdd;
            }
            void Take(string name, string code, ulong steam, bool met = false)
            {
                if (code.Length == 0 && !met) { _said = "No friend code is copied. Your friend presses My Code and sends it to you."; return; }
                if (code.Length > 0 && v.Friends.Any(f => f.Code == code)) { _said = "They are in your friends already."; return; }
                if (!Stranger(name)) { _said = "You have a friend with that name already."; return; }
                _host.Do(new FriendsCommand { Op = "save", Name = name, Code = code, SteamId = steam, Claim = !met });
                _said = "";   // let the engine report rejection or success
            }
            void AddCode(string text)
            {
                var card = Friends.ReadCard(text);
                if (card.Code.Length == 0) _said = "That is no friend code. Your friend finds theirs on this page: My Code."; else Take(card.Name, card.Code, card.Steam);
            }
            void Arenas(bool play)
            {
                foreach (var f in v.Friends.Where(f =>
                    EligibleFriend(v, f.Name, f.Code, watching: true)))
                {
                    string name = f.Name;
                    string code = f.Code;
                    string state = f.State;

                    void Join(string mode)
                    {
                        var now = _host.View;

                        if (!EligibleFriend(now, name, code, watching: true) ||
                            !now.Friends.Any(x =>
                                x.Name == name &&
                                x.Code == code &&
                                x.State == state))
                        {
                            _said = "That lobby changed. Check it again.";
                            return;
                        }

                        Friend("join", name, mode);
                    }
                    var watch = Person("", f, play ? "A: Play   Y: Watch" : "Join to watch",
                        "To watch, move your token to the green Spectator Stands.",
                        () => Join(play ? "" : "watch"));
                    if (play) watch.More = () => Join("watch");

                    Bind(watch, ("watch", play, name, code, state));
                }
            }
            void AddPages()
            {
                Add("add", "Add a Friend", "", "From who you just played with, Steam, or by their code", "\uE8FA", () => Go("add"));
                Add("arenas", "Friends' Arenas", "", "Join a friend to play or watch", "\uE7B3", () => Go("arenas"));
                Add("lobby", "My Lobby", v.Running.Length > 0 ? "is open" : "", "A private one, with the good connection", "\uE7F6", () => Go("lobby"));
                Add("voice", "Voice Chat", _host.Muted is { } m ? m ? "Muted" : "On" : "", "Microphone, volume, proximity, funny voices", "\uE720", () => Go("voice"));
                Add("hangout", "Hang Out", "", "Watch your friends play, and talk", "\uE7B3", () => Go("hangout"));
                Add("settings", "Settings", v.UpdateTo.Length > 0 ? "an update is there" : "", "Sounds, messages, setup, updates, bug report", "\uE713", () => Go("settings"));
                Add("help", "How It Works", "", "", "\uE897", () => Go("help"));
            }
            void Device(string key, string name, bool mic)
            {
                var all = SoundDevice.All(mic);
                var (m, s) = _host.Devices;
                string now = mic ? m : s;
                int at = now.Length == 0 ? 0 : all.FindIndex(d => d.Id == now) + 1;
                string shown = all.Count == 0 ? "None was found" : at == 0 ? now.Length == 0 ? "Windows' default" : "Not plugged in" : all[at - 1].Name;
                Add(key, name, shown, shown + ". A: the next one", mic ? "\uE720" : "\uE7F6", () =>
                {
                    int next = (at + 1) % (all.Count + 1);
                    string id = next == 0 ? "" : all[next - 1].Id;
                    if (mic) _host.Choose(id, s); else _host.Choose(m, id);
                });
            }
            void Amount(string key, string name, int now, int most, int step, string icon, Func<VoiceTune, int, VoiceTune> set) =>
                Add(key, name, now + " %", "A: louder, and back to quiet after " + most + " %", icon, () => { Voice.Tuned = set(Voice.Tuned, now + step > most ? step : now + step); Keep(); });
            void Keep() { var (m, s) = _host.Devices; _host.Choose(m, s); }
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
