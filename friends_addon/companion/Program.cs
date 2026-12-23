// SPDX-License-Identifier: GPL-3.0-or-later
//   OpenSmash.Friends.exe --root <OpenSmash folder> --addon <friends_addon folder> [--no-tab <why>] [--show] [--quit]
// One for each Windows user. A second start hands its wish to the first and ends.
#nullable enable
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            string Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : ""; }
            if (args.Contains("--check")) return Check();   // (before the mutex: a running companion does not matter)
            if (!args.Contains("--quit") && SteamShow.StepOut(args)) return 0;
            using var one = new Mutex(false, "Local\\" + FriendsPlace.Name);
            bool first;
            try { first = one.WaitOne(0); } catch (AbandonedMutexException) { first = true; }
            if (!first)
            {
                bool quit = args.Contains("--quit");
                using var up = new FriendsClient(() => quit ? new FriendsCommand { Op = "tell", Silence = true, Root = Arg("--root") } : new FriendsCommand { Op = "who" }, () => { });
                for (int i = 0; i < 100 && !up.Connected && !quit; i++) Thread.Sleep(100);
                if (!quit)
                {
                    if (!up.Connected) return 1;
                    if (FriendsPlace.SameRoot(up.View.Root, Arg("--root")))
                        return up.SendAsync(new FriendsCommand { Op = "tell", Root = Arg("--root"), Yes = args.Contains("--show"), Note = Arg("--no-tab"), Name = "started" }).Result ? 0 : 1;
                    // another OpenSmash folder's: it makes room unless it is in use (one list, one writer)
                    if (!up.View.Free) return 3;
                    up.SendAsync(new FriendsCommand { Op = "tell", Silence = true, Root = Arg("--root") }).Wait();
                }
                try { first = one.WaitOne(20000); } catch (AbandonedMutexException) { first = true; }
                if (quit) return first ? 0 : 1;
                if (!first) return 3;
            }
            if (args.Contains("--quit")) return 0;
            string root = Arg("--root");
            if (!File.Exists(Path.Combine(root, "OpenSmash.exe"))) return 2;
            ApplicationConfiguration.Initialize();
            using var app = new Companion(root, Arg("--addon"), Arg("--no-tab"));
            if (args.Contains("--show")) app.ShowFriends();
            Application.Run(app);
            return 0;
        }

        // The setup's question before it puts a new build in place: do all its parts and the .NET it needs load here?
        static int Check()
        {
            using var s = typeof(Program).Assembly.GetManifestResourceStream("opensmash.ico");
            using var form = new Form();
            return s != null && form.Handle != IntPtr.Zero && Theme.WindowSize().Width > 0 && new Friends().LobbyKey(false).Length == 22 ? 0 : 4;
        }
    }

    sealed class Companion : ApplicationContext, IFriendsShell, IFriendsLink, IFriendsFront
    {
        readonly string _root, _addon;
        readonly Engine _engine;
        readonly FriendsServer _server;
        readonly NotifyIcon _tray;
        readonly Icon _icon;
        readonly System.Windows.Forms.Timer _timer = new() { Interval = 10000 };
        readonly Dictionary<string, NotifyIcon> _notices = new();
        readonly Dictionary<string, InviteCard> _cards = new();
        readonly Hooks _hooks;
        FriendsWindow? _window;
        readonly Dictionary<string, ChatWindow> _chats = new(StringComparer.OrdinalIgnoreCase);
        GameChat? _gameChat;
        Voice? _voice;
        readonly System.Windows.Forms.Timer _ring = new() { Interval = 1000 };   // (while there is a call)
        int _rings;
        bool _micTold;   // that this call's microphone stopped
        static readonly bool Quiet = Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_QUIET") == "1";   // (tests: nothing pops up, nothing sounds)
        bool _changed, _sawLauncher, _tidy, _checking;
        int _lonely;

        public FriendsView View { get; private set; } = new();
        public bool Connected => true;

        public Companion(string root, string addon, string noTab)
        {
            _root = root;
            _addon = addon;
            _hooks = new Hooks(() => _engine!.ClipboardChanged(), () => Run(_engine!.JoinCopied(this)), WriteMessage, AnswerOrMute);
            if (SynchronizationContext.Current is not WindowsFormsSynchronizationContext) SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            int port = int.TryParse(Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_PORT"), out int p) ? p : Presence.DefaultPort;
            _engine = new Engine(root, FriendsPlace.Folder, this, port) { NoTab = noTab, Addon = addon, Route = Path.Combine(AppContext.BaseDirectory, "route") };
            using (var s = typeof(Companion).Assembly.GetManifestResourceStream("opensmash.ico")!) _icon = new Icon(s);
            var menu = new ContextMenuStrip();
            menu.Items.Add("Open OpenSmash", null, (s, e) => OpenLauncher());
            menu.Items.Add("Friends", null, (s, e) => ShowFriends());
            menu.Items.Add("Quit Friends", null, (s, e) => ExitThread());
            _tray = new NotifyIcon { Icon = _icon, Text = "OpenSmash Friends", ContextMenuStrip = menu, Visible = true };
            _tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) { if (_engine.NoTab.Length > 0 && LauncherRuns()) ShowFriends(); else OpenLauncher(); } };
            _server = new FriendsServer(Got, c => { if (c.IsLauncher) { _lonely = 0; Tick(); } });
            _engine.LauncherBusy = () => _server.Clients.Any(c => c.IsLauncher && c.Busy);
            _engine.LauncherUnknown = () => !_server.Clients.Any(c => c.IsLauncher) && LauncherRuns();
            _engine.RollbackAgreed = () => { Compat.Prove(FriendsPlace.Folder, _engine.Net); Run(Check()); };
            if (!_hooks.HotkeyOk) _engine.Standing = "Ctrl+Alt+J is taken by another program: use JOIN COPIED INVITE.";
            View = _engine.View();
            if (int.TryParse(Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_TICK"), out int ms)) _timer.Interval = ms;   // (tests)
            _ring.Tick += (s, e) => { _engine.Talk.Tick(); if (_voice is { MicrophoneLost: true } v && !_micTold) { _micTold = true; _engine.Message = "The microphone stopped: you hear them, they do not hear you. Plug it in and call again."; if (GameChat.Smash() != 0) Over.Line("", "🎤 Your microphone stopped"); Changed(); } if (_engine.Talk.State == CallState.Ringing && ++_rings % 3 == 0) Sound(); };
            _timer.Tick += (s, e) => Tick();
            _timer.Start();
            _engine.Tick();
            Run(Check());
            // (for the setup of an update: this build runs, with its window thread, its pipe and the list)
            string built = Path.Combine(AppContext.BaseDirectory, "built.txt");
            SynchronizationContext.Current!.Post(_ => { try { File.WriteAllText(Path.Combine(FriendsPlace.Folder, "started.txt"), File.Exists(built) ? File.ReadLines(built).FirstOrDefault() ?? "" : "tests"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }, null);
        }

        async Task Check()
        {
            if (_checking || GameStart.Running()) return;   // (Tick asks again after the match: nothing runs beside one)
            _checking = true;
            try { _engine.Net = await Task.Run(() => Compat.Run(_root, FriendsPlace.Folder, _addon)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _engine.Net = new NetCheck { Result = "unverified", Why = e.Message }; }
            finally { _checking = false; }
            _tidy = true;
            Changed();
        }

        // an error in one command is said, and the companion goes on
        async void Run(Task work)
        {
            try { await work; }
            catch (Exception e) when (e is not OutOfMemoryException) { _engine.Message = "Something went wrong: " + e.Message; Changed(); }
        }

        void Tick()
        {
            _engine.Tick();
            if (_tidy && _window == null) { _tidy = false; GC.Collect(2, GCCollectionMode.Aggressive, true, true); }   // (Steam's and the game's files were read: their memory goes back)
            if (_engine.Net.Result == "checking" && !_checking) Run(Check());
            // TRAY off: Friends closes with the launcher
            if (_engine.Data.Tray || _window != null || !_sawLauncher || _server.Clients.Any(c => c.IsLauncher) || LauncherRuns()) { _lonely = 0; return; }
            if (++_lonely >= 2) ExitThread();
        }

        static bool LauncherRuns() { var p = Process.GetProcessesByName("OpenSmash"); foreach (var x in p) x.Dispose(); return p.Length > 0; }

        // ---- the launcher's tab

        void Got(FriendsServer.Client client, FriendsCommand c)
        {
            switch (c.Op)
            {
                case "who" when client.Role is ClientRole.New or ClientRole.Handoff: client.Role = ClientRole.Handoff; Status(client); break;
                case "hello" when client.Role == ClientRole.New:
                    if (!FriendsPlace.SameRoot(c.Root, _root))
                    {   // (its buttons would start this folder's game: it gets the reason and nothing else)
                        client.Role = ClientRole.Refused;
                        _server.Send(client, new FriendsView { ClipAsked = true, Message = "Friends is running for another OpenSmash folder: " + _root + ". Right-click its tray icon, Quit Friends, then open this launcher again." });
                        break;
                    }
                    client.Role = ClientRole.Launcher;
                    _sawLauncher = true;
                    client.Busy = c.Yes;
                    SteamShow.Begin(this, LauncherOpen);
                    client.CanPublic = c.Silence && c.Id == "public";   // (one that also says which game it started)
                    client.Push = () => Push(client);
                    _engine.NoTab = "";
                    Changed();
                    Push(client);
                    break;
                case "busy" when client.IsLauncher: client.Busy = c.Yes; break;
                case "public" when client.IsLauncher: client.PublicStarted(c.Id, int.TryParse(c.Note, out int game) ? game : 0); break;
                case "answer" when client.IsLauncher: client.Answer(c.Id, c.Yes, c.Silence); break;
                case "tell" when client.Role is ClientRole.New or ClientRole.Handoff:
                    client.Role = ClientRole.Handoff;
                    bool same = FriendsPlace.SameRoot(c.Root, _root);
                    if (c.Silence && (same || Free())) { ExitThread(); return; }   // (its own setup or removal; or another folder's Friends takes over one that is not in use)
                    if (c.Silence || !same) { _server.Close(client); break; }
                    if (c.Name.Length > 0) { _engine.NoTab = c.Note; _sawLauncher = false; Run(Check()); }
                    if (c.Yes) ShowFriends();
                    Status(client);
                    break;
                case not ("who" or "hello" or "busy" or "public" or "answer" or "tell") when client.IsLauncher: _tidy |= c.Op == "enter"; Run(_engine.Do(c, client)); break;
                default: _server.Close(client); break;   // (not this client's to ask)
            }
        }

        bool LauncherOpen() => _server.Clients.Any(c => c.IsLauncher);
        bool Free() => _engine.View().Free && !_server.Clients.Any(c => c.IsLauncher);

        // All that a second start or the setup needs: no friend, address, code or invite is in it.
        void Status(FriendsServer.Client client) => _server.Send(client, new FriendsView { Root = _root, Free = Free() });

        void Push(FriendsServer.Client client)
        {
            var view = _engine.View();
            view.Ask = client.Asking;
            view.Show = client.Show;
            view.ShowFriends = client.ShowFriends;
            view.PublicStart = client.PublicStart;
            view.Root = _root;
            view.Free = false;
            _server.Send(client, view);
        }

        /// <summary>many changes in a row are shown once</summary>
        public void Changed()
        {
            if (_changed) return;
            _changed = true;
            SynchronizationContext.Current!.Post(_ =>
            {
                _changed = false;
                View = _engine.View();
                foreach (var c in _server.Clients) if (c.IsLauncher) Push(c);
                if (_window is { IsDisposed: false }) _window.Page.Changed(true);
            }, null);
        }

        // ---- this window

        public void Send(FriendsCommand command) => Run(_engine.Do(command, this));
        public Task<(bool Yes, bool Silence)> Ask(FriendsAsk ask) => Task.FromResult(FriendsQuestion.Show(_window, ask));
        public bool CanPublic => false;
        public Task<int> StartPublic() => Task.FromResult(0);

        public void ShowFriends()
        {
            if (_server?.Clients.FirstOrDefault(c => c.IsLauncher) is { } launcher)
            {
                AllowSetForegroundWindow(-1);
                launcher.ShowFriends++;
                Push(launcher);
                return;
            }
            if (_window == null)
            {
                _window = new FriendsWindow(this, _root, _icon, OpenLauncher);
                _window.FormClosed += (s, e) => { _window.Dispose(); _window = null; GC.Collect(); };
                _window.Show();
            }
            if (_window.WindowState == FormWindowState.Minimized) _window.WindowState = FormWindowState.Normal;
            _window.Activate();
        }

        void OpenLauncher()
        {
            if (_server.Clients.FirstOrDefault(c => c.IsLauncher) is { } launcher)
            {
                AllowSetForegroundWindow(-1);
                launcher.Show++;
                Push(launcher);
                return;
            }
            _window?.Close();
            // (the shortcut's way: after an update the tab is put back first)
            string script = Path.Combine(_addon, "friends.ps1");
            var psi = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _root };
            if (File.Exists(script))
            {
                psi.FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
                foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", script }) psi.ArgumentList.Add(a);
            }
            else psi.FileName = Path.Combine(_root, "OpenSmash.exe");
            try { Process.Start(psi)?.Dispose(); }
            catch (System.ComponentModel.Win32Exception e) { _engine.Message = "OpenSmash did not open: " + e.Message; Changed(); }
        }

        // ---- Windows, for the engine

        // An invite on the clipboard, kept out of Windows' clipboard history and cloud sync.
        public void CopyPrivate(string text)
        {
            var data = new DataObject();
            data.SetText(text, TextDataFormat.UnicodeText);
            foreach (var mark in new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
                data.SetData(mark, false, new MemoryStream(new byte[4]));
            Clipboard.SetDataObject(data, true, 5, 60);
        }

        public string ReadClipboard()
        {
            try { return Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
            catch (ExternalException) { return ""; }
        }

        public void Open(string url) { if (!Quiet) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        public void Listen(bool clipboard) => _hooks.Listen(clipboard);

        // Each invite has an icon of its own in the notification area, so its notification (also a late click in the
        // notification center) can only join that invite.
        public void Notify(Invite invite)
        {
            var icon = new NotifyIcon { Icon = _icon, Text = Short(invite.Name + "'s OpenSmash invite: click to join"), Visible = true };
            _notices[invite.Id] = icon;
            void Join() { AllowSetForegroundWindow(-1); Run(_engine.Accept(invite.Id, this)); }
            icon.BalloonTipClicked += (s, e) => Join();
            icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) Join(); };
            if (Quiet) return;
            bool welcome = InviteCard.Welcome();
            if (welcome) Sound();
            if (Toasts.Show(_icon, invite.Id, invite.Name + " invites you to play Smash", Friends.Modded(invite.Room) ? "With HewDraw Remix's fighters: JOIN turns them on, opens the game and takes you into the lobby." : "JOIN opens the game and takes you into the lobby.", new[] { ("JOIN", "join"), ("NOT NOW", "no") }, "join", welcome, false,
                word => Home(() => { if (word != "no") Join(); }))) return;
            if (welcome && InviteCard.Fits())
            {
                var card = new InviteCard(invite.Name, _icon, Join);
                _cards[invite.Id] = card;
                card.FormClosed += (s, e) => { _cards.Remove(invite.Id); card.Dispose(); };
                card.Show();
            }
            else   // (a full-screen game or quiet time: Windows keeps it for later, and no window comes up; or no more cards fit on the screen)
                icon.ShowBalloonTip(10000, "OpenSmash invite", invite.Name + " invites you to play. Click to join.", ToolTipIcon.None);
        }

        public bool Away() => AtPc.Away();

        // ---- messages and calls

        readonly SynchronizationContext _home = SynchronizationContext.Current as WindowsFormsSynchronizationContext ?? new WindowsFormsSynchronizationContext();
        void Home(Action what) => _home.Post(_ => what(), null);
        void Sound() { if (_engine.Data.Sound && !Quiet && !View.Playing && GameChat.Smash() == 0 && InviteCard.Welcome()) Chime.Play(); }   // (never while Smash runs, in a window or not)
        void Say(string friend, string text) => Send(new FriendsCommand { Op = "say", Name = friend, Note = text });
        void Call(string friend, string what, string number) => Send(new FriendsCommand { Op = what, Name = friend, Id = number });
        List<string> Reachable() => _engine.View().Friends.Where(f => f.Up).Select(f => f.Name).ToList();
        GameChat Over => _gameChat ??= new GameChat(Reachable, Say);

        public void OpenChat(string friend)
        {
            if (Quiet) return;
            if (!_chats.TryGetValue(friend, out var w))
            {
                _chats[friend] = w = new ChatWindow(friend, _engine.Talk, _icon, f => _engine.View().Friends.FirstOrDefault(x => x.Name == f)?.State.ToLowerInvariant() ?? "", Say, Call, Mute, Cursor.Position);
                w.FormClosed += (s, e) => { _chats.Remove(w.Friend); w.Dispose(); };
                w.Show();
            }
            w.Activate();
            SetForegroundWindow(w.Handle);
            Toasts.Hide("chat " + friend);
        }

        // Ctrl+Alt+M: over the game without leaving it, else in a window
        void WriteMessage()
        {
            string to = _engine.Talk.LastFrom.Length > 0 ? _engine.Talk.LastFrom : _engine.Data.List.FirstOrDefault(f => f.Code.Length > 0 && f.Code == _engine.Data.LastCode)?.Name ?? "";
            if (GameChat.Smash() != 0) { Over.Write(to); return; }
            if (to.Length == 0) to = Reachable().FirstOrDefault() ?? "";
            if (to.Length > 0) OpenChat(to); else ShowFriends();
        }

        // Ctrl+Alt+V: takes a call; in one, the microphone off or on
        void AnswerOrMute()
        {
            if (_engine.Talk.State == CallState.Ringing) { Call(_engine.Talk.With, "answercall", _engine.Talk.Number); return; }
            if (Mute() is { } off && GameChat.Smash() != 0) Over.Line("", off ? "🔇 You are muted" : "🎤 They hear you");
        }

        bool? Mute()
        {
            if (_voice == null) return null;
            _voice.Muted = !_voice.Muted;
            foreach (var w in _chats.Values) w.Muted(_voice.Muted);
            return _voice.Muted;
        }

        public void Asks(string slot, string id, string name, string code, string title, string text, string yes)
        {
            if (Quiet || GameChat.Smash() != 0) return;   // (after the game: on RECENT PLAYERS)
            Sound();
            Toasts.Show(_icon, "ask " + slot, title, text, new[] { (yes, "yes"), ("NO", "no") }, "open", InviteCard.Welcome(), false,
                word => Home(() => { if (word == "open") ShowFriends(); else Send(new FriendsCommand { Op = word == "yes" ? "befriend" : "refuse", Name = name, Code = code, Id = id }); }));
        }
        public void EndAsk(string slot) => Toasts.Hide("ask " + slot);
        public void CloseChat(string friend) { Toasts.Hide("chat " + friend); if (_chats.TryGetValue(friend, out var w)) w.Close(); _gameChat?.Forget(friend); }

        public bool InUse() => _window != null || _chats.Count > 0 || _cards.Count > 0 || LauncherOpen();
        public void Offer(string version, string hash, string notes, bool auto)
        {
            if (Quiet || GameChat.Smash() != 0) return;   // (the page shows it too)
            string first = notes.Split('\n')[0]; if (first.Length > 120) first = first[..120] + "...";
            Toasts.Show(_icon, "update", "Friends " + version + " is there", (first.Length > 0 ? first + "\n" : "") + (auto ? "It goes in by itself when OpenSmash is closed." : "UPDATE NOW closes OpenSmash for a minute or two."),
                new[] { ("UPDATE NOW", "yes"), ("LATER", "no") }, "open", InviteCard.Welcome(), false, word => Home(() => { if (word == "open") ShowFriends(); else Send(new FriendsCommand { Op = word == "yes" ? "updatenow" : "updatelater", Id = hash }); }));
        }

        public void Renamed(string before, string name)
        {
            Toasts.Hide("chat " + before);
            if (_chats.Remove(before, out var w)) { w.Rename(name); _chats[name] = w; }
        }

        public void ChatChanged() { foreach (var w in _chats.Values.ToList()) w.News(); Changed(); }

        public void Said(string friend, ChatLine line)
        {
            ChatChanged();
            if (Quiet) return;
            if (_chats.TryGetValue(friend, out var w) && Form.ActiveForm == w) { Sound(); return; }
            if (GameChat.Smash() != 0) { if (_engine.Data.GameChat) Over.Line(friend, line.Text); return; }   // (no sound, no notification during a match)
            Sound();
            Toasts.Show(_icon, "chat " + friend, friend, line.Text, new[] { ("REPLY", "reply") }, "reply", InviteCard.Welcome(), false, _ => Home(() => OpenChat(friend)));
        }

        public void CallChanged(string friend, CallState state)
        {
            _ring.Enabled = state != CallState.None;
            string number = _engine.Talk.Number;
            _rings = 0;
            Toasts.Hide("call");
            if (!Quiet)
            {
                bool game = GameChat.Smash() != 0;
                if (state == CallState.Ringing)
                {
                    if (game) Over.Line("", "📞 " + friend + " is calling: Ctrl+Alt+V answers");
                    else
                    {
                        Sound();
                        if (!Toasts.Show(_icon, "call", friend + " is calling you", "Voice chat in OpenSmash. A headset is best.", new[] { ("ANSWER", "yes"), ("NO", "no") }, "open", InviteCard.Welcome(), true,
                            word => Home(() => { if (word is "yes" or "no") Call(friend, word == "yes" ? "answercall" : "hang", number); else OpenChat(friend); })))
                            _tray.ShowBalloonTip(10000, "OpenSmash", friend + " is calling you: Ctrl+Alt+V answers.", ToolTipIcon.None);   // (no window comes up by itself)
                    }
                }
                else if (game && state == CallState.On) Over.Line("", "📞 Voice chat with " + friend + ". Ctrl+Alt+V mutes you");
                else if (game && state == CallState.None) Over.Line("", _engine.Talk.Message.Length > 0 ? _engine.Talk.Message : "The call ended.");
            }
            if (state == CallState.None && _engine.Talk.Message.Length > 0) _engine.Message = _engine.Talk.Message;
            ChatChanged();
        }

        public Action<byte[]>? OpenSound(Action<byte[]> send)
        {
            CloseSound();
            _micTold = false;
            _voice = Voice.Open(send, Quiet);
            if (_voice is { } v) { foreach (var w in _chats.Values) w.Muted(false); if (!Quiet && !v.HasMicrophone) _engine.Message = "No microphone was found: you hear them, they do not hear you."; return v.Heard; }
            return null;
        }

        public void CloseSound() { _voice?.Dispose(); _voice = null; }

        static string Short(string text) => text.Length > 63 ? text[..63] : text;

        public void EndNotice(string id)
        {
            Toasts.Hide(id);
            if (_cards.TryGetValue(id, out var card)) card.Close();
            if (!_notices.Remove(id, out var icon)) return;
            icon.Visible = false;
            icon.Dispose();
        }

        // The game's window comes to the front once when it opens, as when the launcher starts it.
        public async void GameStarted(int process)
        {
            _window?.Close();
            SteamShow.Begin(this, LauncherOpen);
            for (int i = 0; i < 120; i++)
            {
                await Task.Delay(250);
                try { using var game = Process.GetProcessById(process); if (game.HasExited) return; }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return; }
                var windows = GameId.Windows(process);
                if (windows.Count == 0) continue;
                if (!windows.Contains(GetForegroundWindow())) SetForegroundWindow(windows[0]);
                return;
            }
        }

        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int process);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                _ring.Dispose();
                _server.Dispose();
                foreach (var id in _notices.Keys.ToList()) EndNotice(id);
                _tray.Visible = false;
                _tray.Dispose();
                _hooks.Dispose();
                _engine.Dispose();
                foreach (var w in _chats.Values.ToList()) w.Close();
                _gameChat?.Dispose();
                CloseSound();
                Toasts.End();
            }
            base.Dispose(disposing);
        }

        // Told by Windows when the clipboard changes (only while Smart Invites is on) and when Ctrl+Alt+J is pressed.
        sealed class Hooks : NativeWindow, IDisposable
        {
            [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr window);
            [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr window);
            [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
            [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr window, int id);
            readonly Action _copied, _hotkey, _message, _call;
            bool _listening;
            public bool HotkeyOk { get; }

            public Hooks(Action copied, Action hotkey, Action message, Action call)
            {
                _message = message;
                _call = call;
                _copied = copied;
                _hotkey = hotkey;
                CreateHandle(new CreateParams());
                HotkeyOk = RegisterHotKey(Handle, 1, 0x4000 | 0x2 | 0x1, 'J');   // (no repeat, Ctrl, Alt)
                RegisterHotKey(Handle, 2, 0x4000 | 0x2 | 0x1, 'M');
                RegisterHotKey(Handle, 3, 0x4000 | 0x2 | 0x1, 'V');
            }

            public void Listen(bool on)
            {
                if (on == _listening) return;
                _listening = on;
                if (on) AddClipboardFormatListener(Handle); else RemoveClipboardFormatListener(Handle);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x031D) _copied();        // WM_CLIPBOARDUPDATE
                else if (m.Msg == 0x0312) (m.WParam == 1 ? _hotkey : m.WParam == 2 ? _message : _call)();   // WM_HOTKEY
                base.WndProc(ref m);
            }

            public void Dispose() { Listen(false); for (int i = 1; i <= 3; i++) UnregisterHotKey(Handle, i); DestroyHandle(); }
        }
    }
}
