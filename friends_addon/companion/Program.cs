// SPDX-License-Identifier: GPL-3.0-or-later
//   OpenSmash.Friends.exe --root <OpenSmash folder> --addon <friends_addon folder> [--no-tab <why>] [--show] [--quit]
// One for each Windows user. A second start hands its wish to the first and ends.
#nullable enable
using System.Diagnostics;
using System.Drawing;
using System.Text.RegularExpressions;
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
            if (args.Length == 1 && args[0] == SteamNow.Word) return SteamNow.Say();   // (a moment's errand of the one that runs)
            if (args.Contains("--keep")) return KeepNow.Errand(Arg("--root"), Arg("--addon"), Arg("--keep"), Arg("--why"));   // (friends.ps1, before the launcher opens)
            if (args.Contains("--check")) return Check();   // (before the mutex: a running companion does not matter)
            if (args.Length >= 3 && args[0] == "resolve" && args[1] == "--print")
            {
                ApplicationConfiguration.Initialize();
                return DownloadConfirmation.PrintGatewayListing(args[2], Arg("--fixture"));
            }
            if (args.Length > 0 && args[0] == "probe" && args.Contains("--manual"))
            {
                int Seconds(string flag, int fallback) => int.TryParse(Arg(flag), out int seconds)
                    ? Math.Clamp(seconds, 1, 600) : fallback;
                ApplicationConfiguration.Initialize();
                return DownloadConfirmation.RunManualProbe(Arg("--source"), Seconds("--timeout", 120), Seconds("--keep-open", 300));
            }
            if (args.Length == 1 && args[0] == "--network")
            {
                var folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
                var parent = Path.GetDirectoryName(folder)!;
                var game = File.Exists(Path.Combine(parent,"tools","install_opensmash.ps1")) ? parent : Path.Combine(parent,"downloads","OpenSmash");
                var network = new Ports(PrivatePlay.Port) { Notes = Path.Combine(FriendsPlace.Folder, "ports.txt") };
                network.Reconcile(game, folder, true);
                Console.WriteLine(network.Status.Length == 0 ? "Router unavailable" : network.Status);
                return 0;
            }
            if (!args.Contains("--quit") && SteamShow.StepOut(args)) return 0;
            string root = Arg("--root");
            string addon = Arg("--addon");
            bool directLaunch = args.Length == 0 || string.IsNullOrEmpty(root);
            if (string.IsNullOrEmpty(root))
            {
                // Allow direct double-click of OpenSmash.Friends.exe without crashing with exit code 2
                string baseDir = AppContext.BaseDirectory;
                string[] rootCandidates =
                {
                    Path.GetFullPath(Path.Combine(baseDir, "..", "..", "downloads", "OpenSmash")),
                    Path.GetFullPath(Path.Combine(baseDir, "..", "..")),
                };
                root = rootCandidates.FirstOrDefault(p => File.Exists(Path.Combine(p, "OpenSmash.exe"))) ?? "";
            }
            if (string.IsNullOrEmpty(addon))
            {
                string baseDir = AppContext.BaseDirectory;
                string[] addonCandidates =
                {
                    Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..")),
                    Path.GetFullPath(Path.Combine(baseDir, "..")),
                    baseDir,
                };
                addon = addonCandidates.FirstOrDefault(p => File.Exists(Path.Combine(p, "friends.ps1"))) ?? baseDir;
            }
            if (!args.Contains("--quit") && (root.Length == 0 || !File.Exists(Path.Combine(root, "OpenSmash.exe")))) return 2;
            using var one = new Mutex(false, "Local\\" + FriendsPlace.Name);
            bool first;
            try { first = one.WaitOne(0); } catch (AbandonedMutexException) { first = true; }
            if (!first)
            {
                bool quit = args.Contains("--quit");
                if (quit && OurGames.Any()) return 3;
                using var up = new FriendsClient(() => quit && !OurGames.Any() ? new FriendsCommand { Op = "tell", Silence = true, Root = root } : new FriendsCommand { Op = "who" }, () => { });
                for (int i = 0; i < 40 && !up.Connected && !quit; i++) Thread.Sleep(100);
                if (!quit)
                {
                    if (!up.Connected) return 1; // An unanswered pipe cannot establish ownership.
                    if (FriendsPlace.SameRoot(up.View.Root, root))
                        return up.SendAsync(new FriendsCommand { Op = "tell", Root = root, Yes = args.Contains("--show"), Note = Arg("--no-tab"), Name = args.Contains("--reopen") ? "reopen" : "started" }).Result ? 0 : 1;
                    // another OpenSmash folder's: hard-block instead of taking over the running instance
                    return 3;
                }
                try { first = one.WaitOne(20000); } catch (AbandonedMutexException) { first = true; }
                if (quit) return first ? 0 : 1;
                if (!first) return 3;
            }
            if (args.Contains("--quit")) return 0;
            ApplicationConfiguration.Initialize();
            Companion? up1 = null;
            AppDomain.CurrentDomain.UnhandledException += (s, e) => { if (e.ExceptionObject is Exception x) up1?.Broke(x, "Friends stopped"); };
            Application.ThreadException += (s, e) => up1?.Broke(e.Exception, "Friends");
            using var app = up1 = new Companion(root, addon, Arg("--no-tab"));
            if (args.Contains("--show") || directLaunch) app.ShowOnStart(args.Contains("--reopen"));
            Application.Run(app);
            return 0;
        }

        // The setup's question before it puts a new build in place: do all its parts and the .NET it needs load here?
        static int Check()
        {
            using var s = typeof(Program).Assembly.GetManifestResourceStream("LuminaPlay.ico");
            using var form = new Form();
            return s != null && form.Handle != IntPtr.Zero && Theme.WindowSize().Width > 0 && new Friends().LobbyKey(false).Length == 22 ? 0 : 4;
        }
    }

    sealed partial class Companion : ApplicationContext, IFriendsShell, IFriendsLink, IFriendsFront, IGameMenuHost, IQuickHost
    {
        readonly string _root, _addon;
        readonly Engine _engine;
        readonly FriendsServer _server;
        readonly NotifyIcon _tray;
        readonly Icon _icon;
        readonly System.Windows.Forms.Timer _kartTimer = new() { Interval = 2000 };
        readonly System.Windows.Forms.Timer _timer = new() { Interval = 10000 };
        readonly Dictionary<string, NotifyIcon> _notices = new();
        readonly Dictionary<string, InviteCard> _cards = new();
        readonly Hooks _hooks;
        FriendsWindow? _window;
        readonly Dictionary<string, ChatWindow> _chats = new(StringComparer.OrdinalIgnoreCase);
        GameChat? _gameChat;
        readonly HashSet<string> _writing = new();   // (who the messages over the game say is writing)
        Engine? IGameMenuHost.ArenaEngine => _engine;
        bool IGameMenuHost.ArenaSpeaking => _voice is { Speaking: true, Muted: false, MicrophoneLost: false };
        NativeMenu? _gameMenu;
        GameHud? _hud;
        MovingCard? _moving;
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
            _hooks = new Hooks(() => _engine!.ClipboardChanged(), () => { if (_engine!.Data.GameChat && _gameMenu is not { Open: true }) Over.Write(_engine.Talk.LastFrom.Length > 0 ? _engine.Talk.LastFrom : _engine.Data.List.FirstOrDefault(f => f.Code.Length > 0 && f.Code == _engine.Data.LastCode)?.Name ?? ""); });
            if (SynchronizationContext.Current is not WindowsFormsSynchronizationContext) SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            int port = int.TryParse(Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_PORT"), out int p) ? p : Presence.DefaultPort;
            _gameIcon = new GameIcon(addon);
            _steamFix = new SteamFix(addon, () => { if (_engine != null) Changed(); });
            _engine = new Engine(root, FriendsPlace.Folder, this, port) { NoTab = noTab, Addon = addon, Route = Path.Combine(AppContext.BaseDirectory, "route") };
            using (var s = typeof(Companion).Assembly.GetManifestResourceStream("LuminaPlay.ico")!) _icon = new Icon(s);
            var menu = new ContextMenuStrip();
            menu.Items.Add("Open OpenSmash", null, (s, e) => OpenLauncher());
            menu.Items.Add("Friends", null, (s, e) => ShowFriends());
            var game = new ToolStripMenuItem("Show friends the Steam game I play", null, (s, e) => Send(new FriendsCommand { Op = "tellgame" }));
            var told = new ToolStripMenuItem("Tell me when friends come online", null, (s, e) => Send(new FriendsCommand { Op = "onlinenotes" }));
            var kart = new ToolStripMenuItem("Mario Kart notices", null, (s, e) => Send(new FriendsCommand { Op = "kartnotes" }));
            menu.Items.Add(told);
            menu.Items.Add(kart);
            menu.Items.Add(game);
            menu.Opening += (s, e) => { told.Checked = View.OnlineNotes; kart.Checked = View.KartNotes; game.Checked = View.TellGame; };
            menu.Items.Add("Quit Lumina Play", null, (s, e) => ExitThread());
            MenuLook.Dress(menu, Theme.MonitorScale(Screen.PrimaryScreen!));
            _tray = new NotifyIcon { Icon = _icon, Text = LauncherBrand.Name, ContextMenuStrip = menu, Visible = true };
            _tray.MouseClick += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                if (_engine.NoTab.Length > 0 && (LauncherRuns() || !OldLauncher.Ours(_addon))) ShowFriends();
                else OpenLauncher();
            };
            _server = new FriendsServer(Got, c => { if (c.IsLauncher) { _lonely = 0; Tick(); } });
            _engine.LauncherBusy = () => _server.Clients.Any(c => c.IsLauncher && c.Busy);
            _engine.LauncherUnknown = () => !_server.Clients.Any(c => c.IsLauncher) && LauncherRuns();
            _engine.RollbackAgreed = () => { Compat.Prove(FriendsPlace.Folder, _engine.Net); Run(Check()); };
            View = _engine.View();
            if (int.TryParse(Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_TICK"), out int ms)) _timer.Interval = ms;   // (tests)
            _ring.Tick += (s, e) => { _engine.Talk.Tick(); if (_gameChat != null) foreach (var f in _engine.Data.List) if (_engine.Talk.Writes(f.Name) || _writing.Contains(f.Name)) { bool now = _engine.Talk.Writes(f.Name) && _engine.Data.GameChat; Over.Writes(f.Name, now); if (now) _writing.Add(f.Name); else _writing.Remove(f.Name); } if (_voice is { MicrophoneLost: true } v && !_micTold) { _micTold = true; _engine.Message = "The microphone stopped: you hear them, they do not hear you. Plug it in and call again."; if (GameChat.Smash() != 0) Over.Line("", "🎤 Your microphone stopped"); Changed(); } if (_engine.Talk.State == CallState.Ringing && ++_rings % 4 == 0) Sound(Sounds.Call); };
            Voice.Tuned = VoiceTune.Read(_engine.Data.VoiceTune);
            _nearby.Tick += (s, e) =>
            {
                _engine.VoicePulse();
                if (_voice is not { } v) return;
                _share?.Pulse(v.Scene = CurrentScene());
            };
            _timer.Tick += (s, e) => Tick();
            _timer.Start();
            string kartSounds = "";
            _kartTimer.Tick += (s, e) =>
            {
                _engine.PollKart();
                _engine.PollTennis();
                if (Quiet || _engine.Data.KartExe is not { Length: > 0 } exe || exe == kartSounds) return;
                kartSounds = exe;   // (once for each start and each copy of the game)
                _ = Task.Run(() => Sounds.MakeKart(_root, _addon, FriendsPlace.Folder, exe));
            };
            _kartTimer.Start();
            _gameMenu = new NativeMenu(this) { ArenaEngine = _engine };
            _engine.ArenaCard = text => _hud?.Notice(() => Banner.Picture("Friends", text, "B to cancel in Friends", "", "", _root), () => _engine.Keeper.Pending, () => { });
            _gameMenu.Tv = new Tv(Quiet, _engine.TellTv, ReadClipboard, () => (_engine.ArenaNow, _engine.Finale is { Present: not 0 } over ? over : _voice?.Scene ?? Near.Scene.None, TvSeats()), TvPage.Open) { Won = name => _engine.Group?.Winner(name), Changed = () => _gameMenu.News() };
            _engine.TvHeard = _gameMenu.Tv.Heard;
            _gameMenu.Tv.Begin(_engine.Data.TvLoud, _engine.Data.GameLoud, _engine.Data.TvMatch);
            _gameMenu.Tv.Chosen = () => { var tv = _gameMenu.Tv; _engine.SetLoud(tv.Volume, tv.Game, tv.Matches); };
            _share = new ArenaShare(() => _engine.Video, () => GameId.Windows(_gameMenu?.Game ?? 0).FirstOrDefault(), Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_DIR") is { Length: > 0 } test ? Path.Combine(test, "clips") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "OpenSmash Friends")) { ShareMatch = _engine.Data.ShareMatch, Voice = () => _engine.Group, Quiet = Quiet, Showing = () => _gameMenu.Tv.Showing };
            _share.Changed = () => _home.Post(_ => { _engine.SetShareMatch(_share.ShareMatch); Changed(); }, null);
            foreach (var c in _share.Channels) _gameMenu.Tv.Add(c);
            _gameMenu.Tv.Me = MyRow;
            _gameMenu.Tv.Fight = () => _share.Fight;
            _gameMenu.Share = _share;
            if (!Quiet) _discord = new DiscordSwitch(new DiscordButton(), Path.Combine(FriendsPlace.Folder, "discordbutton.txt"));
            _hud = new GameHud(FriendsPlace.Folder, Quiet, () => _gameMenu?.Game ?? 0, DiscordNow, m => Send(new FriendsCommand { Op = "discordmic", Note = m }), () => _voice is { Muted: false }, HudRows, () => _voice?.Scene.Present ?? 0, Pad) { Quick = Quiet ? null : this, Friends = _gameMenu, Tv = _gameMenu.Tv, Face = Face, NoGame = () => _discord?.End(), Learned = Path.Combine(FriendsPlace.Folder, "quickmenu.txt") };
            if (!Quiet) _hud.Badge = new MatchMic(this, () => _voice, () => _engine.SoundScene(_near, false), Again);
            _front.Tick += (s, e) => Front();
            if (!Quiet) { _front.Start(); _switched = (_, _, w, _, _, _, _) => { Front(); if (OldLauncher.Of(w, _root, _addon) is > 0 and int old) Run(Swap(old)); }; _switch = SetWinEventHook(3, 3, 0, _switched, 0, 0, 0); }   // (at once when another window comes to the front)
            _engine.Tick();
            Run(Check());
            Run(MakeSounds());
            // (for the setup of an update: this build runs, with its window thread, its pipe and the list)
            string built = Path.Combine(AppContext.BaseDirectory, "built.txt");
            SynchronizationContext.Current!.Post(_ => { try { File.WriteAllText(Path.Combine(FriendsPlace.Folder, "started.txt"), File.Exists(built) ? File.ReadLines(built).FirstOrDefault() ?? "" : "tests"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }, null);
        }

        // OpenSmash's own launcher came up: it goes, and ours opens
        bool _swaps;
        bool _openLater;   // the old launcher is closed, and ours waits until the game that began meanwhile is over
        async Task Swap(int old, bool atWork = false)
        {
            if (_swaps || GameChat.Smash() != 0 || OldLauncher.WaitForGame(old) || !OldLauncher.Ours(_addon) || !atWork && _engine.NoTab.Length > 0 && !OwnUpdate) return;   // (no launcher with Friends on this PC: this one is wanted)
            if (!OldLauncher.Finished(_root, _addon))
            {
                if (OurGames.Any()) return;
                if (_updates == default) _updates = DateTime.UtcNow;
                if (DateTime.UtcNow - _updates > Patience) return;
                _engine.NoTab = Unfinished;
                OldLauncher.Away(old, true);
                ShowFriends();
                Changed();
                return;
            }
            _swaps = true;
            try { if (await OldLauncher.Close(old, atWork)) { if (OwnUpdate) return; if (OurGames.Any()) _openLater = true; else OpenLauncher(automatic: true); } }   // (after an update TendUpdate opens ours; closing takes some seconds: a game may have begun meanwhile)
            finally { _swaps = false; }
        }

        // OpenSmash finishes an update of its own, which only its own launcher can (friends.ps1 opened it, minimized): our window says so,
        // and when it is done the new launcher with Friends is made and opens
        const string Unfinished = "the OpenSmash update is not finished";
        static readonly TimeSpan Patience = TimeSpan.FromMinutes(15);   // (it may be waiting for an answer: then it is shown after all)
        bool OwnUpdate => _engine.NoTab == Unfinished;
        DateTime _updates, _again, _shown;
        bool _showUpdateLater, _showOnExit;
        void TendUpdate()
        {
            if (_updates == default) _updates = DateTime.UtcNow;
            var old = OldLauncher.Running(_root, _addon);
            if (OldLauncher.Finished(_root, _addon)) { if (old.Count > 0) Run(Swap(old[0], true)); else if (!_swaps && !OurGames.Any()) { _updates = default; _engine.NoTab = ""; OpenLauncher(automatic: true); } }
            else if (old.Count == 0) { if (!_swaps && !OurGames.Any() && DateTime.UtcNow - _again > TimeSpan.FromMinutes(1)) { _again = DateTime.UtcNow; if (_updates < DateTime.UtcNow - TimeSpan.FromSeconds(20)) OpenLauncher(automatic: true); } }   // (it was closed half way: it goes on)
            else if (DateTime.UtcNow - _updates is var since && since > Patience && _shown != _updates && !OurGames.Any()) { _shown = _updates; OldLauncher.Away(old[0], false); }   // (once)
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
            catch (Exception e) when (e is not OutOfMemoryException) { Broke(e, "Friends"); }
        }

        /// <summary>said, and kept for the report: what went wrong and in which of its parts</summary>
        public void Broke(Exception e, string who)
        {
            _engine.Message = "Something went wrong: " + e.Message;
            var at = new StackTrace(e).GetFrames().Select(f => f.GetMethod()).FirstOrDefault(m => m?.DeclaringType?.Namespace?.StartsWith("OpenSmash") == true);
            _engine.Fault(who + ": " + e.GetType().Name + ": " + e.Message + (at != null ? " (" + at.DeclaringType!.Name + "." + at.Name + ")" : ""));
            if (who == "Friends") Changed();
        }

        // While Smash is what the player looks at: ENTER is taken, and writes a message.
        readonly System.Windows.Forms.Timer _front = new() { Interval = 500 };
        delegate void Switched(nint hook, uint what, nint window, int a, int b, uint thread, uint time);
        [DllImport("user32.dll")] static extern nint SetWinEventHook(uint first, uint last, nint module, Switched call, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(nint hook);
        Switched? _switched;
        nint _switch;
        DateTime _smashSince;
        void Front()
        {
            bool smash = GameChat.Smash() != 0;
            _hooks.Game(smash && _engine.Data.GameChat && _gameMenu is not { Open: true } && !KeyboardPlays());
            if (!smash) { _smashSince = default; return; }
            if (_smashSince == default) _smashSince = DateTime.UtcNow;
            if (_engine.Data.LogsTold || DateTime.UtcNow - _smashSince < TimeSpan.FromSeconds(25) || _near.Fights(GameKeys.Process(GameChat.Smash()))) return;
            Notice("Friends", "Play together in Battle Arenas", "Your friends find yours under Join Arena");
            Notice("Friends", "A short log goes to the maker of Friends", "Online, Friends, Settings turns it off");
            Send(new FriendsCommand { Op = "logstold" });
        }

        // (a player on the keyboard has ENTER as the + button)
        bool KeyboardPlays()
        {
            if (Environment.TickCount64 < _keyboardAt) return _keyboard;
            _keyboardAt = Environment.TickCount64 + 10000;
            try { _keyboard = File.ReadLines(Path.Combine(_root, "config", "controllers.ini")).Select(l => l.Split('=')).Any(p => p.Length == 2 && p[0].Trim() == "keyboard_player" && p[1].Trim() is not ("0" or "")); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _keyboard = false; }
            return _keyboard;
        }
        long _keyboardAt;
        bool _keyboard;

        // ---- the panel in the game

        public void Leaving(string what) { if (!Quiet && _gameMenu is not { Open: true }) (_moving ??= new MovingCard(() => (View.Starting, View.Message))).Begin(what); }
        public void Do(FriendsCommand c) => Send(c);

        // ---- the quick menu (Start held): what it shows and changes

        QuickState IQuickHost.Quick
        {
            get
            {
                var names = View.GroupOn ? View.GroupNames.Split(", ", StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();
                bool mic = _voice is { } v ? !v.Muted : !_engine.Data.LobbyMuted && _engine.Data.AutoVoice;
                var mics = Microphones();
                int chosen = _engine.Data.Microphone.Length == 0 ? -1 : mics.FindIndex(d => d.Id == _engine.Data.Microphone);
                return new QuickState(mic, Voice.Tuned.Speakers, Voice.Tuned.Funny != VoiceFx.Off,
                    View.Friends.Where(f => !f.Pending && (f.Up || names.Contains(f.Name))).Select(f => (f.Name, NativeMenu.Short(f), names.Contains(f.Name))).OrderByDescending(f => f.Item3).ToList())
                {
                    Mics = mics.Count == 0 ? Array.Empty<string>() : mics.Select(d => SoundDevice.Short(d.Name)).Prepend("Automatic: " + _autoMic).ToArray(),
                    MicAt = chosen + 1,
                    Discord = !_discord?.Muted,
                    Invite = View.InviteId, InviteFrom = View.InviteFrom,
                    MicWrong = _micBlocked ? "blocked in Windows' settings" : _voice is { MicrophoneLost: true } ? "it was unplugged" : "",
                    Level = _voice is { HasMicrophone: true } live ? Loud(live.Level) : -1,
                    Silent = _engine.Silent
                };
            }
        }
        // (asked again every two seconds: the menu shows them 40 times a second)
        List<SoundDevice> Microphones()
        {
            if (Environment.TickCount64 < _micsAt) return _mics;
            _micsAt = Environment.TickCount64 + 2000;
            _mics = SoundDevice.All(true);
            _autoMic = SoundDevice.Auto() is { } a ? SoundDevice.Short(a.Name) : "";
            _micBlocked = SoundDevice.Blocked();
            return _mics;
        }
        List<SoundDevice> _mics = new();
        string _autoMic = "";
        bool _micBlocked;
        long _micsAt;
        static int Loud(int level) => level < 150 ? 0 : level < 500 ? 1 : level < 1200 ? 2 : level < 2600 ? 3 : level < 6000 ? 4 : 5;
        void IQuickHost.QuickMicrophone(int which, string name)
        {
            _micsAt = 0;
            var mics = Microphones();
            if (which == 0) Choose("", _engine.Data.Speakers);
            else if (which <= mics.Count && SoundDevice.Short(mics[which - 1].Name) == name) Choose(mics[which - 1].Id, _engine.Data.Speakers);
        }
        void IQuickHost.QuickSilence(string friend, bool silent) => _engine.Silence(friend, silent);
        void IQuickHost.QuickMic(bool on)
        {
            Send(new FriendsCommand { Op = "mic", Yes = on });
            foreach (var w in _chats.Values) if (_voice is { } v) w.Muted(v.Muted);
        }
        void Tuned(VoiceTune to) { Voice.Tuned = to; Send(new FriendsCommand { Op = "voiceset", Name = _engine.Data.Microphone, Old = _engine.Data.Speakers, Note = to.ToString() }); }
        void IQuickHost.QuickVolume(int percent) => Tuned(Voice.Tuned with { Speakers = percent });
        // Discord's own Mute button: only Discord stops hearing this player
        DiscordSwitch? _discord;
        long _discordAt;
        void IQuickHost.QuickDiscord(bool hears) => _discord?.Set(!hears);
        void IQuickHost.QuickLook() { if (Environment.TickCount64 >= _discordAt) { _discordAt = Environment.TickCount64 + 3000; _discord?.Look(); } }
        void IQuickHost.QuickFunny(bool on) => Tuned(Voice.Tuned with { Funny = on ? VoiceFx.All : VoiceFx.Off });
        void IQuickHost.QuickAnswer(string invite, bool yes) => Send(new FriendsCommand { Op = yes ? "accept" : "notnow", Id = invite });
        Task<bool> IQuickHost.QuickInvite(string friend) => Invite(friend);
        public async Task<bool> Invite(string friend)
        {
            try { await _engine.Do(new FriendsCommand { Op = "invite", Name = friend }, this); }
            catch (Exception e) when (e is not OutOfMemoryException) { Broke(e, "Friends"); return false; }
            return !_engine.Message.Contains("did not get the invite") && !_engine.Message.Contains("nothing was sent");
        }
        string IQuickHost.QuickButton { get { if (Environment.TickCount64 >= _padAt) { _padAt = Environment.TickCount64 + 5000; _pad = Pad(); _padLabels = Regex.IsMatch(GameStart.Setting(_root, "controllers.ini"), @"^layout[ \t]*=[ \t]*labels", RegexOptions.Multiline | RegexOptions.IgnoreCase); } return GameHud.PlusOf(_pad); } }
        bool IQuickHost.QuickLabels => _padLabels;
        long _padAt;
        string _pad = "";
        bool _padLabels;

        // Discord is not muted through Windows any more (the quick menu presses its own button instead). Windows ties a program's own mute on a microphone to the whole microphone
        // (IAudioEndpointVolume: a shared-mode capture stream), so it silenced the player for everybody. What an earlier version
        // muted is still opened again: DiscordMute.Step does that when the setting is off.
        static string DiscordNow() => DiscordMute.Off;
        public bool? Muted => _voice?.Muted;
        public (string Microphone, string Speakers) Devices => (_engine.Data.Microphone, _engine.Data.Speakers);
        public string Root => _root;
        public (string Name, string Code, ulong Steam) CopiedCard() { var card = Friends.ReadCard(ReadClipboard()); return card.Code == View.MyCode ? ("", "", 0) : card; }
        public List<(string From, string Text)> Lines(string friend)
        {
            _engine.Talk.Read(friend);
            return _engine.Talk.Chat(friend).TakeLast(3).Select(l => (l.Mine ? "" : friend, l.Text)).ToList();
        }

        public (string From, string Text, DateTime At) Last(string friend) => _engine.Talk.Chat(friend).LastOrDefault() is { } l ? (l.Mine ? "" : friend, l.Text, l.At) : ("", "", default);
        void IGameMenuHost.Mic(bool on) => ((IQuickHost)this).QuickMic(on);
        // a friend's picture for the game's menu
        Bitmap? Face(string picture, bool dim, int side)
        {
            var b = new Bitmap(side, side, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(b);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var letter = Theme.Body(side / 2f, true);
            using (var back = new SolidBrush(Color.FromArgb(54, 60, 72))) g.FillRectangle(back, 0, 0, side, side);
            Avatar.Draw(g, picture, "", _root, 0, 0, side, true, Color.Transparent, letter, c => c);
            if (dim) { using var grey = new SolidBrush(Color.FromArgb(120, 200, 202, 208)); g.FillRectangle(grey, 0, 0, side, side); }
            return b;
        }

        /// <summary>other devices, or the same with what Voice.Tuned says now</summary>
        public void Choose(string mic, string speakers)
        {
            bool others = mic != _engine.Data.Microphone || speakers != _engine.Data.Speakers;
            Send(new FriendsCommand { Op = "voiceset", Name = mic, Old = speakers, Note = Voice.Tuned.ToString() });
            foreach (var w in _chats.Values) w.Invalidate();
            if (!others) return;
            if (_sendSound != null) Again(); else if (_voiceForm != null) Try();
        }

        void Tick()
        {
            _engine.Tick();
            TellPort();
            _gameIcon.Look();
            if (_showOnExit && !OurGames.Any()) ShowOnStart(true);
            if (_showUpdateLater && !OurGames.Any()) { _showUpdateLater = false; if (OwnUpdate && !OldLauncher.Finished(_root, _addon)) ShowFriends(); }
            if (OwnUpdate) { _openLater = false; TendUpdate(); }   // (it opens ours itself)
            else { if (_openLater && !_swaps && !OurGames.Any()) { _openLater = false; if (!LauncherRuns()) OpenLauncher(automatic: true); } _updates = default; if (OldLauncher.Running(_root, _addon) is { Count: > 0 } old) Run(Swap(old[0])); }   // (one that did not come to the front)
            if (_steamFix.State == "restart") Run(SteamAlone());
            Run(LookAtSteam(false));
            Run(LookAtGames());
            Run(TendKeep());
            if (!_engine.Data.Sound) Chime.Stop();
            if (_tidy && _window == null) { _tidy = false; GC.Collect(2, GCCollectionMode.Aggressive, true, true); }   // (Steam's and the game's files were read: their memory goes back)
            if (_engine.Net.Result == "checking" && !_checking) Run(Check());
            // TRAY off: Friends closes with the launcher
            if (_engine.Data.Tray || _showOnExit || _openLater || _swaps || _keepAgain || OwnUpdate || _steamFix.Busy || _window != null || !_sawLauncher || _server.Clients.Any(c => c.IsLauncher) || LauncherRuns()) { _lonely = 0; return; }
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
                        _server.Send(client, new FriendsView { ClipAsked = true, Message = "Lumina Play is running for another OpenSmash folder: " + _root + ". Right-click its tray icon, Quit Lumina Play, then open this launcher again." });
                        break;
                    }
                    client.Role = ClientRole.Launcher;
                    if (!_server.Clients.Any(x => x.IsLauncher && x != client)) { _launcherAt = Environment.TickCount64; _engine.LookNow(); }
                    _sawLauncher = true;
                    client.Busy = c.Yes;
                    SteamShow.Begin(this, LauncherOpen);
                    Run(LookAtSteam(true));   // (at every start of the launcher, and then once an hour)
                    client.CanPublic = c.Silence && c.Id == "public";   // (one that also says which game it started)
                    client.Push = () => Push(client);
                    _engine.NoTab = "";
                    Changed();
                    Push(client);
                    if (_arenaWaits is { } waits) { _arenaWaits = null; if (Environment.TickCount64 < waits.Until) client.StartArena(waits.Host); }
                    break;
                case "busy" when client.IsLauncher: client.Busy = c.Yes; break;
                case "public" when client.IsLauncher: client.PublicStarted(c.Id, int.TryParse(c.Note, out int game) ? game : 0); break;
                case "answer" when client.IsLauncher: client.Answer(c.Id, c.Yes, c.Silence); break;
                case "tell" when client.Role is ClientRole.New or ClientRole.Handoff:
                    client.Role = ClientRole.Handoff;
                    bool same = FriendsPlace.SameRoot(c.Root, _root);
                    if (c.Silence && _engine.CanReplaceCompanion(same, LauncherOpen())) { ExitThread(); return; }
                    if (c.Silence || !same) { _server.Close(client); break; }
                    if (c.Name.Length > 0) { _engine.NoTab = c.Note; _sawLauncher = false; Run(Check()); }
                    if (c.Yes) ShowOnStart(c.Name == "reopen");
                    Status(client);
                    break;
                case not ("who" or "hello" or "busy" or "public" or "answer" or "tell") when client.IsLauncher: _tidy |= c.Op == "enter"; Run(_engine.Do(c, client)); break;
                default: _server.Close(client); break;   // (not this client's to ask)
            }
        }

        bool LauncherOpen() => _server.Clients.Any(c => c.IsLauncher);

        // All that a second start or the setup needs: no friend, address, code or invite is in it.
        void Status(FriendsServer.Client client) => _server.Send(client, new FriendsView { Root = _root, Free = _engine.CanReplaceCompanion(false, LauncherOpen()) });

        void Push(FriendsServer.Client client)
        {
            var view = _engine.View();
            view.Ask = client.Asking;
            view.Show = client.Show;
            view.ShowFriends = client.ShowFriends;
            view.PublicStart = client.PublicStart; view.ArenaStart = client.ArenaStart; view.ArenaHost = client.ArenaHost;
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
                _gameMenu?.News();
            }, null);
        }

        // ---- this window

        public void Send(FriendsCommand command) => Run(_engine.Do(command, this));
        public Task<(bool Yes, bool Silence)> Ask(FriendsAsk ask)
        {
            if (_gameMenu is { Open: true } menu) return menu.Ask(ask);
            if (Quiet || GameChat.Smash() is not (not 0 and var game)) return Task.FromResult(FriendsQuestion.Show(_window, ask));
            if (_near.Fights(GameKeys.Process(game))) { Notice("Friends", "Not during a fight", "Do that again when it is over"); return Task.FromResult((false, false)); }
            var answer = new TaskCompletionSource<(bool, bool)>();   // (from a shortcut: a card at the side, which leaves the game its keys)
            Card("question", "Friends", ask.Text, "", ask.Yes.ToUpperInvariant(), ask.No.ToUpperInvariant(), Sounds.Request, 30, word => answer.TrySetResult((word == "yes", false)), open: false);
            Task.Delay(31000).ContinueWith(_ => answer.TrySetResult((false, false)));
            return answer.Task;
        }
        public bool CanPublic => false;
        public Task<int> StartPublic() => Task.FromResult(0);
        // Join on a card, with or without the launcher open: the launcher starts the game. One that is only opening is told when it is there
        (bool Host, long Until)? _arenaWaits;
        public bool StartArena(bool host)
        {
            if (_server.Clients.FirstOrDefault(c => c.IsLauncher) is { } launcher) return launcher.StartArena(host);
            if (Quiet && Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_OPENS") != "1" || _engine.NoTab.Length > 0) return false;   // (OPENS: a test that has a launcher of its own)
            _arenaWaits = (host, Environment.TickCount64 + 120000);
            OpenLauncher();
            return true;
        }
        public bool Walk(bool host, string says) => _gameMenu?.Lead(host, says) == true;

        // A second start can spend several seconds connecting to the running companion.
        public void ShowOnStart(bool automatic)
        {
            if (automatic && OurGames.Any()) { _showOnExit = true; return; }
            ShowFriends();
        }

        public void ShowFriends()
        {
            _showOnExit = false;
            if (OwnUpdate && OurGames.Any()) { _showUpdateLater = true; return; }
            _showUpdateLater = false;
            if (_server?.Clients.FirstOrDefault(c => c.IsLauncher) is { } launcher)
            {
                AllowSetForegroundWindow(-1);
                launcher.ShowFriends++;
                Push(launcher);
                return;
            }
            // The launcher may be visible before its pipe connects. Send this click through
            // the start script, which focuses that process, instead of opening a second home.
            if (!OwnUpdate && _engine.NoTab.Length == 0 && LauncherRuns()) { OpenLauncher(); return; }
            if (_window == null)
            {
                _window = new FriendsWindow(this, _root, _icon, OpenLauncher) { Plays = () => _engine.NoTab.Length > 0 && !OwnUpdate ? PlayAlone : null, Opens = OpenOld, Works = () => OwnUpdate };
                _window.FormClosed += (s, e) => { _window.Dispose(); _window = null; GC.Collect(); };
                _window.Show();
            }
            if (_window.WindowState == FormWindowState.Minimized) _window.WindowState = FormWindowState.Normal;
            _window.Activate();
        }

        // (its settings and mods are only in OpenSmash's own then: the player asked for them)
        void OpenOld() { try { Process.Start(new ProcessStartInfo(Path.Combine(_root, "OpenSmash.exe")) { UseShellExecute = false, WorkingDirectory = _root })?.Dispose(); } catch (System.ComponentModel.Win32Exception e) { _engine.Message = "OpenSmash did not open: " + e.Message; Changed(); } }

        // The launcher with Friends could not be made on this PC: Smash starts without a launcher, with everything of ours that is in the game
        void PlayAlone()
        {
            if (GameStart.Running()) return;
            var psi = new ProcessStartInfo(Path.Combine(_root, "OpenSmash.exe"), "--play") { UseShellExecute = false, WorkingDirectory = _root };
            if (GameStart.Walks(_engine.Route)) { psi.Environment["SSBU_MODS"] = _engine.Route; psi.Environment["OSF_ROUTE"] = "near"; }
            try { Process.Start(psi)?.Dispose(); _engine.Message = "Smash is starting"; }
            catch (System.ComponentModel.Win32Exception e) { _engine.Message = "Smash did not start: " + e.Message; }
            Changed();
        }

        void OpenLauncher() => OpenLauncher(automatic: false);
        void OpenLauncher(bool automatic)
        {
            if (automatic && OurGames.Any()) { _openLater = true; return; }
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
                if (automatic) psi.Environment["OSF_REOPEN"] = "1";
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
            Card(invite.Id, invite.Name, "Come play Smash!", Friends.Modded(invite.Room) ? "With HewDraw Remix. Join turns it on" : "", "JOIN", "DECLINE", Sounds.Invite, 30,
                word => { if (word == "yes") Join(); else if (word == "no") Send(new FriendsCommand { Op = "notnow", Id = invite.Id }); }, picture: Face(invite.Name));
        }

        string Face(string friend) => View.Friends.FirstOrDefault(f => f.Name == friend)?.Picture ?? "";

        /// <summary>Everything Friends tells beside the game: a card of ours. word: "yes", "no" or "open" (a press beside the buttons).
        /// Over another game or film on the whole screen, and in Windows' quiet time, no window comes up and Windows' own does not
        /// either: it waits in the notification center. Seconds: how long it stays, 0 until it is taken away.</summary>
        void Card(string id, string who, string says, string extra, string yes, string no, string sound, int seconds, Action<string> act, string picture = "", bool open = true, bool ownOnly = false)
        {
            Sound(sound);
            bool welcome = InviteCard.Welcome();
            if (_cards.Remove(id, out var before)) before.Leave();
            if (welcome && !InviteCard.Fits()) { _cards.FirstOrDefault(c => c.Value.Lives is > 0 and < 20000).Value?.Close(); }
            if (welcome && InviteCard.Fits())
            {
                var card = new InviteCard(who, _icon, () => act("yes"))
                {
                    Picture = picture, Root = View.Root, Says = says, Extra = extra, Yes = FriendsPage.Plainly(yes), No = FriendsPage.Plainly(no), Lives = seconds * 1000,
                    Pressed = ok => { string button = ok ? Sounds.Select : Sounds.Back; Sound(Sounds.IsKart(sound) ? Sounds.Kart(button) : button); }, Refused = () => act("no"), Opened = open ? () => act("open") : null,
                };
                _cards[id] = card;
                card.FormClosed += (s, e) => { if (_cards.TryGetValue(id, out var c) && c == card) _cards.Remove(id); card.Dispose(); };
                card.Show();
                return;
            }
            if (ownOnly) return;
            Toasts.Show(_icon, id, who + " " + says, extra, new[] { (yes, "yes"), (no, "no") }, "open", false, false, word => Home(() => act(word)));
        }
        void EndCard(string id) { Toasts.Hide(id); if (_cards.Remove(id, out var card)) card.Leave(); }

        public bool Away() => AtPc.Away();

        // ---- messages and calls

        readonly SynchronizationContext _home = SynchronizationContext.Current as WindowsFormsSynchronizationContext ?? new WindowsFormsSynchronizationContext();
        void Home(Action what) => _home.Post(_ => what(), null);
        /// <summary>also while Smash runs: what is for its player in this moment</summary>
        void SoundInGame(string what) { if (_engine.Data.Sound && !Quiet && what is not (Sounds.Online or Sounds.Info) && !_near.Fights(GameKeys.Process(GameChat.Smash()))) Chime.Play(what); }   // (none in a match, none for mere news)
        /// <summary>a notice that the game draws, at the top right. When its drawing cannot be reached: a line of the chat</summary>
        void Notice(string who, string says, string extra = "", string button = "", string sound = "", Func<bool>? still = null)
        {
            string picture = Face(who), root = View.Root;
            if (_hud?.Notice(() => Banner.Picture(who, says, extra, button, picture, root), still ?? (() => true), () => { if (sound.Length > 0) SoundInGame(sound); }) == true) return;
            if (sound.Length > 0) SoundInGame(sound);
            Over.Line(who == "Friends" ? "" : who, says + (extra.Length > 0 ? ". " + extra : ""));
        }
        // A notice in the game with its sound; false: the player is not in the game.
        bool Tell(string who, string text, string sound, string extra = "", string button = "", Func<bool>? still = null)
        {
            if (Quiet || GameChat.Smash() == 0) return false;
            if (!_engine.Data.GameChat) SoundInGame(sound); else Notice(who, text, extra, button, sound, still);
            return true;
        }
        // (an invite is shown also with the chat in the game off: it wants an answer)
        bool Ask(string who, string button, Func<bool> still)
        {
            if (Quiet || GameChat.Smash() == 0) return false;
            Notice(who, "Come play Smash!", "", button, Sounds.Invite, still);
            return true;
        }
        public void Told(string who, string what) => _ = what.StartsWith("invites you to their lobby") && _engine.Invites.LastOrDefault()?.Id is { } id
            ? Ask(who, "Hold " + GameHud.PlusOf(Pad()) + " to Answer", () => _engine.Invites.Any(i => i.Id == id))
            : Tell(who, what, what.StartsWith("invites") ? Sounds.Invite : Sounds.Request);
        public void Added(string friend, string code)
        {
            if (Quiet || Tell(friend, "added you", Sounds.Request, "You are on each other's friends list now")) return;
            Card("added " + friend, friend, "added you", "You are on each other's friends list now", "OK", "REMOVE", Sounds.Request, 12,
                word => { if (word == "open") ShowFriends(); else if (word == "no" && _engine.Data.Find(friend)?.Code == code) Send(new FriendsCommand { Op = "remove", Name = friend }); }, Face(friend));
        }
        public void VoiceOn(bool arena) { if (GameChat.Smash() != 0) Notice("Friends", "Voice chat is on", arena ? "With your friends in this arena" : "With your friends in this lobby", still: () => _engine.Group != null); }
        BugForm? _bugForm;
        public void WriteBug(string crash)
        {
            if (_bugForm == null)
            {
                var f = _bugForm = new BugForm(_engine, Theme.MonitorScale(Screen.FromPoint(Cursor.Position)), crash);
                f.FormClosed += (_, _) => { _bugForm = null; f.Dispose(); };
                f.Show();
            }
            _bugForm.Activate();
            SetForegroundWindow(_bugForm.Handle);
        }
        public void Crashed(string what) { if (!Quiet) Home(() => WriteBug(what)); }
        public void BugCame(string from, string folder)
        {
            if (!Quiet) Card("bug " + folder, from, "sent a bug report", "", "OPEN", "LATER", Sounds.Request, 0,
                word => { if (word is "yes" or "open") { Engine.ReadBug(folder); Open(folder); } }, Face(from));
        }
        public void JoinWaits() { if (!Quiet) OpenLauncher(); }
        public void Retuned() => Voice.Tuned = VoiceTune.Read(_engine.Data.VoiceTune);
        void Sound(string what) { if (_engine.Data.Sound && !Quiet && InviteCard.Hears()) Chime.Play(what); }
        /// <summary>TEST SOUNDS: each once, with its name</summary>
        public async void TrySounds()
        {
            if (Quiet || _trying) return;
            _trying = true;
            foreach (var (what, says) in new[] { (Sounds.Invite, "an invite"), (Sounds.Online, "a friend comes online"), (Sounds.Message, "a message"), (Sounds.Call, "a call"), (Sounds.Request, "a friend request"), (Sounds.Info, "news") })
            {
                bool game = Sounds.Find(FriendsPlace.Folder, what).Length > 0;
                _engine.Message = "You hear: " + says + (game ? "" : " (the sound that comes with Friends: Smash's own is not made yet)");
                Changed();
                Chime.Play(what);
                await Task.Delay(2300);
            }
            _engine.Message = _engine.Data.Sound ? "Heard nothing? Look at OpenSmash.Friends in Windows' volume mixer." : "SOUNDS is off: turn it on to hear these.";
            _trying = false;
            Changed();
        }
        bool _trying;
        void Say(string friend, string text)
        {
            if (GameChat.Smash() != 0 && _engine.Data.GameChat) Over.Line(friend, text, true);
            Send(new FriendsCommand { Op = "say", Name = friend, Note = text });
        }
        void Call(string friend, string what, string number) => Send(new FriendsCommand { Op = what, Name = friend, Id = number });
        List<string> Reachable() => _engine.View().Friends.Where(f => f.Up).Select(f => f.Name).ToList();
        GameChat Over => _gameChat ??= new GameChat(Reachable, Say, f => (Face(f), View.Root), _engine.Data.ChatLook, _engine.SetChatLook);

        public void OpenChat(string friend) => OpenChatWith(new[] { friend });

        public void OpenGroupChat()
        {
            if (Quiet) return;
            var picked = PickFriendsForChat(Array.Empty<string>(), "New group chat", "START GROUP CHAT");
            if (picked is { Count: > 0 }) OpenChatWith(picked);
        }

        List<string>? PickFriendsForChat(IReadOnlyList<string> exclude, string title = "Add people to chat", string action = "ADD TO CHAT")
        {
            var available = View.Friends.Where(f => !exclude.Contains(f.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            if (available.Count == 0) { Modern.Tell(null, "All of your friends are already in this chat."); return null; }
            float s = Theme.MonitorScale(Screen.FromPoint(Cursor.Position));
            using var sheet = new Sheet(title, 400, s);
            sheet.StartPosition = FormStartPosition.CenterScreen;
            sheet.Words("Choose one or more friends to include in this conversation.", 13, Modern.MutedInk);
            var picks = new List<(string Name, SwitchBox Box)>();
            foreach (var f in available)
            {
                var sw = sheet.Add(new SwitchBox((int)(400 * s), s) { Text = f.Name + (f.Place < 3 ? "  \u2022  Online" : "  \u2022  Offline") });
                picks.Add((f.Name, sw));
            }
            List<string>? chosen = null;
            sheet.Row((action, true, () =>
            {
                chosen = picks.Where(p => p.Box.Checked).Select(p => p.Name).ToList();
                if (chosen.Count == 0) { Modern.Tell(sheet, "Pick at least one friend."); return; }
                sheet.DialogResult = DialogResult.OK;
            }), ("CANCEL", false, () => sheet.DialogResult = DialogResult.Cancel));
            return sheet.ShowDialog() == DialogResult.OK ? chosen : null;
        }

        static string ChatKey(IReadOnlyList<string> members) =>
            members.Count == 1 ? members[0] : "group:" + string.Join('|', members.OrderBy(n => n, StringComparer.OrdinalIgnoreCase));

        void OpenChatWith(IReadOnlyList<string> members)
        {
            if (Quiet || members.Count == 0) return;
            string key = ChatKey(members);
            if (!_chats.TryGetValue(key, out var w))
            {
                _chats[key] = w = new ChatWindow(
                    members[0], _engine.Talk, _icon,
                    f => View.Friends.FirstOrDefault(x => x.Name == f) is { } row ? Mood.Line(row) : "",
                    Say, Call, Mute, Cursor.Position,
                    existing => PickFriendsForChat(existing),
                    members,
                    nextMembers => OpenChatWith(nextMembers))
                {
                    Face = f => View.Friends.FirstOrDefault(x => x.Name == f) is { } row ? (row.Picture, View.Root, row.Place) : ("", View.Root, 3)
                };
                w.FormClosed += (s, e) =>
                {
                    foreach (var kv in _chats.Where(kv => ReferenceEquals(kv.Value, w)).ToList()) _chats.Remove(kv.Key);
                    w.Dispose();
                };
                w.Show();
            }
            w.TakeKeys();
            foreach (var m in members) EndCard("chat " + m);
        }

        bool? Mute()
        {
            if (_voice == null) return null;
            if (_engine.Group is { } group)
                Send(new FriendsCommand { Op = group.Muted ? "groupunmute" : "groupmute", Id = View.VoiceRoom });
            else _voice.Muted = !_voice.Muted;
            if (_voice == null) return null;
            foreach (var w in _chats.Values) w.Muted(_voice.Muted);
            return _voice.Muted;
        }

        public void Asks(string slot, string id, string name, string code, string title, string text, string yes)
        {
            if (Quiet || Tell(name, yes == "ACCEPT" ? "wants to be your friend" : title, Sounds.Request, "Answer under Online, Friends")) return;
            // (a friend request is answered on the card; whether an address or an account is really theirs, where all of it is to be read)
            bool plain = yes == "ACCEPT";
            Card("ask " + slot, name, plain ? "wants to be your friend" : title, !plain ? "" : text.StartsWith("Approve if") ? text : "You are then on each other's friends list", plain ? "APPROVE" : "LOOK", plain ? "NO" : "LATER", Sounds.Request, 20,
                word => { if (word == "open" || !plain && word == "yes") ShowFriends(); else if (plain) Send(new FriendsCommand { Op = word == "yes" ? "befriend" : "refuse", Name = name, Code = code, Id = id }); }, Face(name));
        }
        public void AsksReport(string friend, string code)
        {
            if (Quiet || GameChat.Smash() != 0) return;   // (the page asks too)
            Card("report " + friend, friend, "wants your bug reports", "Short, only when something goes wrong. Nothing private", "SEND THEM", "NO", Sounds.Info, 20,
                word => { if (word == "open") ShowFriends(); else Send(new FriendsCommand { Op = "reports", Name = friend, Code = code, Yes = word == "yes" }); }, Face(friend));
        }
        public void EndReport(string friend) => EndCard("report " + friend);
        public (string, bool, bool) Health()
        {
            var all = SoundDevice.All(true);
            string chosen = _engine.Data.Microphone;
            return (all.Count == 0 ? "none" : all.Count + " found, " + (chosen.Length == 0 ? "Windows' default is used" : all.Any(d => d.Id == chosen) ? "one was chosen" : "the chosen one is not plugged in"), SoundDevice.Blocked(), Toasts.Works(_icon));
        }

        // ---- which microphone and which speakers

        VoiceForm? _voiceForm;
        readonly Near _near = new();   // proximity voice
        (int Game, int Mark) _portTold;
        /// <summary>what player 1 holds: "" when the game's log does not say, or when its buttons were changed by hand</summary>
        string Pad()
        {
            try
            {
                string own = GameStart.Setting(_root, "controllers.ini");
                var set = Regex.Matches(own, @"^MINUS[ \t]*=[ \t]*(\w+)", RegexOptions.Multiline);   // (the first is the keyboard's)
                if (set.Count > 1) return "";
                using var log = new StreamReader(new FileStream(Path.Combine(_root, "build", "play.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                string kind = GameHud.PadOf(log.ReadToEnd());
                return kind.Length == 0 && Regex.IsMatch(own, @"^keyboard_player[ \t]*=[ \t]*1", RegexOptions.Multiline) && set.Count == 1 && set[0].Groups[1].Value == "Backspace" ? "keyboard" : kind;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
        }

        List<(string Name, int Level, int Slot)> HudRows(int game, bool arena)
        {
            var rows = new List<(string, int, int)>();
            if (arena)
            {
                if (_gameMenu?.Open != true && _engine.ArenaVoice(game) && _engine.Group is { } room)
                {
                    if (room.Muted || _voice is { Muted: true }) rows.Add(("You", -1, -1));
                    else if (_voice is { Speaking: true, MicrophoneLost: false } mic) rows.Add(("You", Math.Max(1, mic.Level), -1));
                    room.Speakers(rows);
                }
                return rows;
            }
            var (ping, port, name) = _engine.MatchInfo(game);
            string link = GameHud.Connection(ping, port);
            if (link.Length > 0) rows.Add((link, 0, -1));
            if (_voice is { } voice)
            {
                if (voice.Scene.Local < 0 && voice.Speaking && !voice.Muted && !voice.MicrophoneLost) rows.Add(("You", Math.Max(1, voice.Level), -1));
                if (_engine.Group is { } group) group.Speakers(rows);
                else if (_engine.Talk.State == CallState.On && voice.OtherLevel is > 0 and var level)
                    rows.Add((_engine.Talk.With, level, voice.Scene is { Local: >= 0 } s && System.Numerics.BitOperations.PopCount((uint)s.Present) == 2 ? System.Numerics.BitOperations.TrailingZeroCount(s.Present & ~(1 << s.Local)) : -1));
            }
            if (name.Length > 0 && !rows.Any(r => r.Item1 == name)) rows.Add((name, 0, -1));
            return rows;
        }

        // (once per opponent and answer, as a message of the chat over the game; nothing new appears when a fight is on)
        void TellPort()
        {
            var now = _engine.OpenPort();
            if (now == _portTold || now.Game != 0 && (!_engine.Data.GameChat || GameChat.Smash() == 0 || _near.Fights(now.Game))) return;
            _portTold = now;
            if (now.Game != 0) Notice("Friends", now.Mark switch { 1 => "Open Port", 2 => "Port Closed", _ => "Port not known" }, "Your opponent's connection");
        }
        readonly System.Windows.Forms.Timer _nearby = new() { Interval = 50 };   // (only during a call)
        volatile bool _hearMe;
        volatile Voice? _trial;   // the microphone of that window, while there is no call

        // ---- the games' updates

        DateTime _gamesLooked = DateTime.UtcNow.AddHours(-6).AddMinutes(1);   // (a minute after the start, then every six hours)
        async Task LookAtGames()
        {
            if (Quiet || DateTime.UtcNow - _gamesLooked < TimeSpan.FromHours(6) || OurGames.Any() || SteamPlace.Running() != 0) return;
            _gamesLooked = DateTime.UtcNow;
            var view = _engine.View();
            string root = _root, kart = view.KartExe, tennis = view.TennisExe;
            var news = await Task.Run(async () =>
            {
                var library = new GameLibrary(FriendsPlace.Folder);
                var games = library.Look(root, kart, tennis).Where(g => g.Kind == "Recomp").ToList();
                await Updates.Look(games);
                return games.Where(g => g.Id != "smash" && library.FirstToldOf(g)).ToList();   // (Smash's own launcher tells and installs its updates)
            });
            if (news.Count == 0) return;
            Card("gamenews", news.Count == 1 ? news[0].Name : news.Count + " games", news.Count == 1 ? "has an update" : "have updates", news.Count == 1 ? "Version " + news[0].Newer.TrimStart('v') + " is out" : string.Join(", ", news.Select(g => g.Name)), "SHOW", "LATER", Sounds.Info, 12, word => { if (word is "open" or "yes") OpenLauncher(); });
        }

        // ---- OpenSmash's next version (KeepNow.cs)

        KeepNow? _keep;
        KeepNow Keep { get { if (_keep == null) { _keep = new KeepNow(_root, _addon); _keep.Read(); } return _keep; } }
        public (string Why, string Says, string Back) Kept => (Keep.Why, Keep.Says, Keep.Back);
        bool _keepAgain, _reopens;   // (the launcher has to open again; it is on the way)
        async Task TendKeep()
        {
            if (Quiet && Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_KEEP") != "1" || OurGames.Any()) return;
            string word = await Keep.Tend(_server.Clients.Any(c => c.IsLauncher && c.Busy) || _engine.View().Playing);
            if (word == "again") _keepAgain = true;
            if (_keepAgain)
            {   // (a game may have begun meanwhile: after it)
                if (OurGames.Any() || _reopens) return;
                _reopens = true;
                try { await Keep.Reopen(); } finally { _keepAgain = _reopens = false; }
                return;
            }
            if (word.Length == 0) return;
            Changed();
            string to = word.Split(' ')[1];
            if (word.StartsWith("ready ")) Card("keep", "OpenSmash " + to, "is ready", "It was checked with Friends. Your saves stay", "UPDATE", "LATER", Sounds.Info, 20, w => { if (w == "yes") KeepReopen(false); else if (w == "open") ShowFriends(); });
            else Card("keep", "OpenSmash " + to, "is out", "It goes in once it is checked with Friends. You can go on playing", "OK", "", Sounds.Info, 12, w => { if (w == "open") ShowFriends(); });
        }
        public void KeepReopen(bool back) => Run(KeepAgain(back));
        async Task KeepAgain(bool back)
        {
            if (back && !Keep.GoBack()) { _engine.Message = "There is no version to go back to."; Changed(); return; }
            if (!await Keep.Reopen()) { _engine.Message = "The launcher did not close. Close it and open it again."; Changed(); }
        }

        // ---- Smash in the Steam library

        readonly GameIcon _gameIcon;
        readonly SteamFix _steamFix;
        public string SteamApp => _steamFix.Busy ? "busy" : _steamFix.State == "trouble" ? "trouble " + _steamFix.Trouble : _steamFix.State;
        public void FixSteam() => Run(_steamFix.Fix());

        // The entry in Steam still opens the old launcher, and Steam reads its list only as it starts. So: at once when Steam is closed, and
        // else when the player is away for some minutes and nothing runs in it. Whoever does not want to wait presses the card.
        async Task SteamAlone()
        {
            if (Quiet || _steamFix.Busy || OurGames.Any() || SteamPlace.Running() != 0) return;
            var steam = Process.GetProcessesByName("steam");
            foreach (var p in steam) p.Dispose();
            if (steam.Length == 0) await _steamFix.Look(true);
            else if (Idle() > TimeSpan.FromMinutes(5)) await _steamFix.Fix();
        }
        static TimeSpan Idle() { var i = new LastInput { Size = 8 }; return GetLastInputInfo(ref i) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - i.At)) : default; }
        [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size, At; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput i);
        async Task LookAtSteam(bool now)
        {
            if (Quiet || OurGames.Any() || SteamPlace.Running() != 0 || !await _steamFix.Look(now)) return;
            Card("steam", "Steam", "still opens the old launcher", "Steam closes and opens again once", "FIX IT", "LATER", Sounds.Info, 20, word => { if (word == "open") ShowFriends(); else if (word == "yes") FixSteam(); });
        }

        public void OpenVoice()
        {
            if (Quiet) return;
            if (_voiceForm == null)
            {
                Try();
                var f = _voiceForm = new VoiceForm(_icon, _engine.Data.Microphone, _engine.Data.Speakers, Theme.MonitorScale(Screen.FromPoint(Cursor.Position)), () => _voice ?? _trial, Choose, on => _hearMe = on, TestSound, Open);
                f.FormClosed += (s, e) => { _voiceForm = null; _hearMe = false; EndTrial(); f.Dispose(); };
                f.Show();
            }
            _voiceForm.Activate();
            SetForegroundWindow(_voiceForm.Handle);
        }

        void Try() { EndTrial(); if (_sendSound == null) _trial = Voice.Open(p => { if (_hearMe) _trial?.Test(p); }, Quiet, _engine.Data.Microphone, _engine.Data.Speakers); }
        void EndTrial() { _trial?.Dispose(); _trial = null; }

        // The call goes on, on the devices that were chosen just now.
        void Again()
        {
            if ((_voice ?? _still) is not { } old || _sendSound is not { } send) return;
            bool muted = _voice?.Muted ?? _wasMuted;
            ushort next = (ushort)(old.Next + 5);
            old.Dispose();
            _still = null;
            _voice = Voice.Open(send, Quiet, _engine.Data.Microphone, _engine.Data.Speakers, next, muted, CurrentScene(), _engine.Group);
            _micTold = false;
            _wasMuted = muted;
            if (_voice == null)
            {   // (the call stays up without a sound, until devices that open are chosen)
                _still = Voice.Open(send, true, from: next, muted: true);
                _engine.Message = "These devices do not open: choose others."; Changed(); }
        }

        Voice? _still;   // in place of _voice while no device opens: it only says that this side is still there
        bool _wasMuted;

        void TestSound()
        {
            if ((_voice ?? _trial) is not { } v) return;
            int index = 0; double at = 0; var pcm = new short[VoiceCodec.Samples]; ushort n = (ushort)Random.Shared.Next(65536);
            var all = new List<byte[]>();
            for (int k = 0; k < 40; k++)
            {
                double hz = k < 20 ? 523 : 784;
                for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(5000 * Math.Min(1, Math.Min(k * pcm.Length + i, (40 - k) * pcm.Length - i) / 800.0) * Math.Sin(at += 2 * Math.PI * hz / VoiceCodec.Rate));
                all.Add(VoiceCodec.Pack(n++, pcm, ref index));
            }
            Play();
            async void Play() { foreach (var chunk in all.Chunk(5)) { foreach (var p in chunk) v.Test(p); await Task.Delay(95); } }
        }
        public void EndAsk(string slot) => EndCard("ask " + slot);
        public void CloseChat(string friend) { EndCard("chat " + friend); if (_chats.TryGetValue(friend, out var w)) w.Close(); _gameChat?.Forget(friend); }

        public bool ListSeen() => _gameMenu is { Open: true } || !View.Playing && (_window != null || LauncherOpen());
        public async Task<string?> SteamSays()
        {
            if (Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_STEAM") is { Length: > 0 })   // (tests: a file in place of the real Steam)
                return Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_STEAMLIVE") is { Length: > 0 } file && File.Exists(file) ? File.ReadAllText(file) : null;
            return await SteamNow.Ask();
        }
        public bool InUse() => _window != null || _chats.Count > 0 || _cards.Count > 0 || LauncherOpen();
        public void Offer(string version, string hash, string notes, bool auto)
        {
            if (Quiet || GameChat.Smash() != 0) return;   // (the page shows it too)
            string first = notes.Split('\n')[0]; if (first.Length > 90) first = first[..90] + "...";
            Card("update", "Friends " + version, "is there", first, "UPDATE NOW", "LATER", Sounds.Info, 20,
                word => { if (word == "open") ShowFriends(); else Send(new FriendsCommand { Op = word == "yes" ? "updatenow" : "updatelater", Id = hash }); });
        }
        long _launcherAt = long.MinValue / 2;
        static readonly long JustOpened = long.TryParse(Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_JUSTOPENED"), out long ms) ? ms : 90000;   // (tests: another time)
        public bool Spare()
        {
            if (LauncherRuns() && !LauncherOpen() || _voiceForm != null || Application.OpenForms.OfType<Sheet>().Any() || _chats.Values.Any(c => c.Writing) || GameChat.Smash() != 0) return false;
            return AtPc.Away() || LauncherOpen() && Environment.TickCount64 - _launcherAt < JustOpened && _chats.Count == 0;
        }
        public void Updating(string version)
        {
            if (Quiet) return;
            Card("update", "Updating Friends", "to version " + version + ", by itself", LauncherOpen() ? "OpenSmash opens again in a minute or two" : "It takes a minute or two", "OK", "HIDE", Sounds.Info, 20, _ => { });
        }
        public void Updated(string version)
        {
            if (Quiet || GameChat.Smash() != 0) return;
            Card("update", "Friends " + version, "is ready", "You have the latest version", "SEE IT", "CLOSE", Sounds.Info, 9, word => { if (word != "no") ShowFriends(); });
        }

        public void Renamed(string before, string name)
        {
            EndCard("chat " + before);
            foreach (var kv in _chats.ToList())
            {
                var w = kv.Value;
                if (!w.Members.Any(m => m.Equals(before, StringComparison.OrdinalIgnoreCase))) continue;
                _chats.Remove(kv.Key);
                w.Rename(before, name);
                _chats[ChatKey(w.Members)] = w;
            }
        }

        public void StartKart(string exe)
        {
            try
            {
                if (Kart.Executable(exe) && File.Exists(exe))
                {
                    using var game = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) });
                    return;
                }
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { }
            Card("kart none", "Mario Kart World", "is not known here yet", "Start it once with the friends mod, then press JOIN again", "OK", "CLOSE", "", 12, _ => { }, open: false, ownOnly: true);
        }

        public bool KartNotice(string friend, string id, int seconds, Action<bool>? answer)
        {
            if (Quiet) return false;
            bool invite = answer != null;
            Card(id, friend, invite ? "invites you to Mario Kart World" : "opened a room in Mario Kart", "",
                invite ? "JOIN" : "MESSAGE", invite ? "NOT NOW" : "CLOSE", Sounds.Kart(invite ? Sounds.Invite : Sounds.Opened),
                seconds, word => { if (answer != null) { if (word is "yes" or "no") answer(word == "yes"); } else if (word == "yes") OpenChat(friend); },
                Face(friend), open: false, ownOnly: true);
            return _cards.ContainsKey(id);
        }

        public void CameOnline(string friend)
        {
            if (Quiet) return;
            if (View.Playing || GameChat.Smash() != 0) return;   // (in the game the quick menu and the Friends page say who is there)
            Card("online " + friend, friend, "is online", View.Friends.FirstOrDefault(f => f.Name == friend)?.Game is { Length: > 0 } plays ? "Playing " + plays : "", "MESSAGE", "CLOSE", Sounds.Online, 7,
                word => { if (word == "yes") OpenChat(friend); else if (word == "open") ShowFriends(); }, Face(friend), ownOnly: true);
        }

        // The sounds from the player's own games: once, and not while Smash runs.
        async Task MakeSounds()
        {
            if (Quiet) return;
            await Task.Delay(TimeSpan.FromSeconds(20));
            for (bool stopped = true; stopped;)
            {
                while (GameChat.Smash() != 0 || View.Playing) await Task.Delay(TimeSpan.FromSeconds(30));
                stopped = false;
                await Task.Run(() => Sounds.Make(_root, _addon, FriendsPlace.Folder, Sounds.Zelda(), () => stopped = GameChat.Smash() != 0));   // (a game that starts meanwhile has the PC for itself)
            }
        }

        public void ChatChanged() { foreach (var w in _chats.Values.ToList()) w.News(); Changed(); }

        public void Said(string friend, ChatLine line)
        {
            ChatChanged();
            if (Quiet) return;
            if (_chats.TryGetValue(friend, out var w) && Form.ActiveForm == w) { Sound(Sounds.Message); return; }
            if (Tell(friend, line.Text, Sounds.Message)) return;
            Card("chat " + friend, friend, line.Text, "", "REPLY", "CLOSE", Sounds.Message, 9, word => { if (word != "no") OpenChat(friend); }, Face(friend));
        }

        public void CallChanged(string friend, CallState state)
        {
            _ring.Enabled = state != CallState.None;
            string number = _engine.Talk.Number;
            _rings = 0;
            EndCard("call");
            if (!Quiet)
            {
                bool game = GameChat.Smash() != 0;
                if (state == CallState.Ringing)
                {
                    if (game) { string call = _engine.Talk.Number; Notice(friend, "is calling you", "Answer under Online, Friends", "", Sounds.Call, () => _engine.Talk.State == CallState.Ringing && _engine.Talk.Number == call); }
                    else
                    {
                        Card("call", friend, "is calling you", "Voice chat. A headset is best", "ANSWER", "NO", Sounds.Call, 0,
                            word => { if (word is "yes" or "no") Call(friend, word == "yes" ? "answercall" : "hang", number); else OpenChat(friend); }, Face(friend));
                    }
                }
                else if (game && state == CallState.On) Notice(friend, "is on the line", "Voice chat is on", still: () => _engine.Talk.State == CallState.On);
                else if (game && state == CallState.None) Notice(friend.Length > 0 ? friend : "Friends", _engine.Talk.Message.Length > 0 ? _engine.Talk.Message : "The call ended");
            }
            if (state == CallState.None && _engine.Talk.Message.Length > 0) _engine.Message = _engine.Talk.Message;
            ChatChanged();
        }

        // who each fighter is, for the TV's scoreboard
        Dictionary<int, string> TvSeats() { var all = _engine.Group?.SlotNames() ?? new(); if (_voice?.Scene.Local is >= 0 and var me) all[me] = MyRow(); return all; }
        string MyRow() => View.MyName.Length > 0 ? View.MyName : "You";
        ArenaShare? _share;   // the arena TV's pictures from and to friends
        Near.Scene CurrentScene()
        {
            var scene = _engine.SoundScene(_near, Voice.Tuned.Near != 0);
            if (_engine.Group is { } group)
            {
                group.Scene = scene;
            }
            Voice.Distance = _engine.Group == null && scene.Local < 0 && Voice.Tuned.Near != 0
                ? (float)_near.Loudness(_engine.PlaysWith(_engine.Talk.With)) : 1;
            return scene;
        }

        Action<byte[]>? _sendSound;
        public Action<byte[]>? OpenSound(Action<byte[]> send)
        {
            CloseSound();
            EndTrial();
            var out_ = send;
            _sendSound = send = p => { if (_hearMe) _voice?.Test(p); out_(p); };   // ("hear myself" in a call too)
            _nearby.Start();
            _micTold = false;
            _voice = Voice.Open(send, Quiet, _engine.Data.Microphone, _engine.Data.Speakers, muted: _engine.Group?.Muted == true, scene: CurrentScene(), group: _engine.Group);
            if (_voice is { } v) { foreach (var w in _chats.Values) w.Muted(v.Muted); if (!Quiet && !v.HasMicrophone) _engine.Message = "No microphone was found: you hear them, they do not hear you. MICROPHONE + SPEAKERS chooses one."; return p => _voice?.Heard(p); }
            return null;
        }

        public void SetLobbyMicrophoneMuted(bool muted)
        {
            _wasMuted = muted;
            if (_voice is { } voice) voice.Muted = muted;
        }

        public void CloseSound() { _share?.Gone(); _voice?.Dispose(); _still?.Dispose(); _voice = _still = null; _sendSound = null; _nearby.Stop(); _near.Dispose(); Voice.Distance = 1; if (_voiceForm != null) _home.Post(_ => { if (_voiceForm != null && _voice == null && _trial == null) Try(); }, null); }

        static string Short(string text) => text.Length > 63 ? text[..63] : text;

        public void EndNotice(string id)
        {
            EndCard(id);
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
                _kartTimer.Dispose();
                _timer.Dispose();
                _ring.Dispose();
                _server.Dispose();
                foreach (var id in _notices.Keys.ToList()) EndNotice(id);
                _tray.Visible = false;
                _tray.Dispose();
                _hooks.Dispose();
                _engine.Dispose();
                foreach (var w in _chats.Values.ToList()) w.Close();
                if (_switch != 0) UnhookWinEvent(_switch);
                _front.Dispose();
                try { _discord?.End().Wait(2500); } catch (AggregateException) { } _share?.Dispose(); _hud?.Dispose(); _gameMenu?.Dispose(); _moving?.Dispose();
                _gameChat?.Dispose();
                _voiceForm?.Close();
                CloseSound();
                EndTrial();
                Toasts.End();
            }
            base.Dispose(disposing);
        }

        // Told by Windows when the clipboard changes (only while Smart Invites is on); ENTER writes to friends while Smash is in front.
        sealed class Hooks : NativeWindow, IDisposable
        {
            [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr window);
            [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr window);
            [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
            [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr window, int id);
            readonly Action _copied, _enter;
            bool _listening, _return;

            public Hooks(Action copied, Action enter)
            {
                _enter = enter;
                _copied = copied;
                CreateHandle(new CreateParams());
            }

            /// <summary>ENTER is this program's only while Smash is in front</summary>
            public void Game(bool enter)
            {
                if (enter != _return) { _return = enter; if (enter) RegisterHotKey(Handle, 5, 0x4000, 0x0D); else UnregisterHotKey(Handle, 5); }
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
                else if (m.Msg == 0x0312) _enter();   // WM_HOTKEY
                base.WndProc(ref m);
            }

            public void Dispose() { Listen(false); UnregisterHotKey(Handle, 5); DestroyHandle(); }
        }
    }
}
