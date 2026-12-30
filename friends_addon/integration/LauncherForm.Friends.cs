// SPDX-License-Identifier: GPL-3.0-or-later
// The FRIENDS tab inside the official launcher: shows ui\FriendsPage with the launcher's own Theme and buttons. Everything
// it does is the companion's work, asked for over a pipe. patcher\ adds the few calls to these methods.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    static class FriendsBoot
    {
        // (no edit of the launcher's start: the first idle moment with its window open starts the tab)
        [ModuleInitializer]
        internal static void Wait()
        {
            void Idle(object? s, EventArgs e)
            {
                var form = Application.OpenForms.OfType<LauncherForm>().FirstOrDefault();
                if (form == null || !form.IsHandleCreated) return;
                Application.Idle -= Idle;
                form.FriendsSnap();
                form.FriendsStart();
            }
            Application.Idle += Idle;
        }

        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int how);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
        /// <summary>the launcher is open already: its window comes to the front (patcher\, 12.)</summary>
        internal static void ShowOther()
        {
            string? launched = Environment.ProcessPath;
            if (launched == null) return;
            foreach (var p in Process.GetProcessesByName("OpenSmash"))
                using (p)
                    try
                    {
                        if (p.Id == Environment.ProcessId || p.MainWindowHandle == IntPtr.Zero ||
                            !string.Equals(p.MainModule?.FileName, launched, StringComparison.OrdinalIgnoreCase)) continue;
                        if (IsIconic(p.MainWindowHandle)) ShowWindow(p.MainWindowHandle, 9);
                        SetForegroundWindow(p.MainWindowHandle);
                        return;
                    }
                    catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }

    public partial class LauncherForm : IFriendsHost
    {
        FriendsPage? _friendsPage;
        FriendsClient? _friendsLink;
        System.Windows.Forms.Timer? _friendsTimer;
        int _friendsStarted, _friendsShow, _friendsShowTab, _friendsPublic;
        bool _friendsBusy;

        float IFriendsHost.S => _s;
        float IFriendsHost.Alpha => _alpha;
        string IFriendsHost.Hover => _hover;
        float IFriendsHost.GutterPx => Gutter;
        float IFriendsHost.HeaderPx => 0;   // (the home draws the whole window)
        string IFriendsHost.Root => _repo;
        bool IFriendsHost.FromPad =>
#if FRIENDS_HAS__padPressing
            _padPressing;
#else
            false;
#endif
        static readonly (string Id, string Name, string Why)[] FriendsPages =
        {
            ("play", "Play Smash", "Vanilla, modded and offline"), ("competitive", "Ranked", "Your rank and your matches"), ("mods", "Mods", "Fighters, stages and music"),
            ("settings", "Smash Settings", "Graphics, HDR, controllers, folders"), ("news", "News", "What is new in OpenSmash"),
        };
        IReadOnlyList<(string Id, string Name, string Why)> IFriendsHost.Pages => FriendsPages;
        void IFriendsHost.OpenPage(string id) { if (FriendsPages.Any(p => p.Id == id)) ActivateNavHit("nav:" + id); }
        void IFriendsHost.PlaySmash()
        {
            if (FriendsGameRuns()) return;
#if FRIENDS_HAS_StartPlay
            if (!FriendsBusyNow()) StartPlay();   // (what it says while it starts: Waits)
#else
            ActivateNavHit("nav:play");
#endif
        }
#if FRIENDS_HAS_AccountMode && FRIENDS_HAS_AccountSignIn && FRIENDS_HAS__account && FRIENDS_HAS__accountBusy && FRIENDS_HAS__accountError && FRIENDS_HAS__accountCancel
        // OpenSmash's own sign-in, in the player's browser: its site has the password, nothing of it comes by here. The launcher keeps
        // the session itself. Whoever signed in once gets in without the server too: a session that is only not read yet, or a server
        // that does not answer, asks for nothing. (A session of another PC, in a copied folder, is none: known when it was tried.)
        bool _friendsWaited;
        (bool Wanted, bool Waits, string Trouble) IFriendsHost.Account
        {
            get
            {
                bool gone = AccountMode && _account!.SignedIn != true && (!File.Exists(Path.Combine(_repo, "config", "session.dat"))
                    || Environment.TickCount64 - _friendsSince > 20000 && _account.Me == null && !_accountError.StartsWith("Offline"));
                if (!gone && _friendsWaited) { _friendsWaited = false; BeginInvoke(new Action(() => { if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal; Activate(); })); }
                return (gone, _accountBusy, _accountError);
            }
        }
        readonly long _friendsSince = Environment.TickCount64;
        async void FriendsSignIn()
        {
            if (_accountBusy) { _accountCancel?.Cancel(); for (int i = 0; i < 40 && _accountBusy; i++) await System.Threading.Tasks.Task.Delay(50); }   // (the page was closed: a new one)
            if (IsDisposed || _accountBusy) return;
            _friendsWaited = true;
            AccountSignIn();
        }
        void IFriendsHost.SignIn() => FriendsSignIn();
#if FRIENDS_HAS_AccountSignOut
        string IFriendsHost.SignedInAs => AccountMode && _account!.SignedIn ? _account.Me.Username : "";
        void IFriendsHost.SignOut() { if (!_accountBusy) AccountSignOut(); }
#endif
#endif
        // OpenSmash's start screen, and what it says while the game starts, in this page's look: the player sees one launcher
        (string Title, string Text, float Done, bool Ask)? IFriendsHost.Waits
        {
            get
            {
#if FRIENDS_HAS__boot && FRIENDS_HAS__bootTitle && FRIENDS_HAS__bootText && FRIENDS_HAS__bootNote && FRIENDS_HAS__loadLabel && FRIENDS_HAS__loadProgress
                if (_boot != null) return (_bootTitle, (_boot == "work" && _loadLabel is { Length: > 0 } now ? now : _bootText) + "\n" + _bootNote, _boot == "done" ? 1 : _loadProgress, _boot == "failed");
#endif
#if FRIENDS_HAS__startingPlay && FRIENDS_HAS__gameProcess && FRIENDS_HAS__loadLabel && FRIENDS_HAS__loadProgress && FRIENDS_HAS__loadOn
                if (_startingPlay && !FriendsGameUp()) return ("Starting Smash", _loadOn && _loadLabel is { Length: > 0 } says ? says : "Your game opens in a moment.", _loadOn ? _loadProgress : -1, false);
#endif
                return null;
            }
        }
        // (the launcher's own clock paints all of its window: this page has a better one, and is only looked after now and then)
        long _friendsPaintAt;
        bool FriendsPaints() { if (Environment.TickCount64 - _friendsPaintAt < 500) return false; _friendsPaintAt = Environment.TickCount64; return true; }
#if FRIENDS_FREE_OnLoad
        // (before the first picture: the page is the first thing that is seen, also on a PC that is busy)
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            FriendsSnap();
            Room.Take(this);
            FriendsStart();
        }
#endif
        bool IFriendsHost.CanGoBack => true;
        Form IFriendsHost.Window => this;
        float IFriendsHost.Hov(string id, bool on) => Hov(id, on);
        float IFriendsHost.Press(string id) => Press(id);
        void IFriendsHost.AddHit(string id, float x, float y, float w, float h) => AddHit(id, x, y, w, h);
        Font IFriendsHost.FD(float px) => FD(px);
        Font IFriendsHost.FB(float px, bool bold) => FB(px, bold);
        Font IFriendsHost.FM(float px, bool bold) => FM(px, bold);
        Color IFriendsHost.A(Color c) => A(c);
        void IFriendsHost.Redraw() => Invalidate();
        void IFriendsHost.Back() => WindowState = FormWindowState.Minimized;

        bool FriendsBusyNow()
        {
            bool busy = Busy;
#if FRIENDS_HAS_YuzuGameRunning
            busy |= YuzuGameRunning();
#endif
#if FRIENDS_HAS_ArenaGameRunningNow
            busy |= ArenaGameRunningNow();
#endif
            return busy;
        }

        FriendsCommand FriendsHello() => new()
        {
            Op = "hello", Yes = _friendsBusy, Root = _repo,
#if FRIENDS_HAS_StartPlayCore && FRIENDS_HAS__privatePlay && FRIENDS_HAS__launchMode && FRIENDS_HAS__startingPlay && FRIENDS_HAS__gameProcess
            Silence = true, Id = "public",   // (this launcher can start the public lobby itself, and says which game that is)
#endif
        };

        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int process);

        Snapping? _friendsSnap;
        /// <summary>Windows may snap the launcher to a side or a corner; the page follows its size (patcher\, 9.)</summary>
        internal void FriendsSnap() => _friendsSnap ??= Snapping.For(this, new Size((int)(480 * Theme.MonitorScale(Screen.PrimaryScreen!)), (int)(270 * Theme.MonitorScale(Screen.PrimaryScreen!))));

        /// <summary>friends.ps1 says which version of OpenSmash may go in (OSF_UPDATE_OK; "": none for now). Not started by it: OpenSmash decides itself</summary>
        bool FriendsMayUpdate()
        {
            if (Environment.GetEnvironmentVariable("OSF_KEEP") != "1" || Environment.GetEnvironmentVariable("OSF_UPDATE_OK") is { Length: > 0 }) return true;
            const string why = "This version is being checked with Friends first. It goes in by itself after that.";
#if FRIENDS_HAS__updateMessage
            _updateMessage = why;
#endif
#if FRIENDS_HAS__lastUpdateWhy
            _lastUpdateWhy = why;
#endif
            Invalidate();
            return false;
        }

        internal void FriendsStart()
        {
            if (_friendsLink != null) return;
            _friendsBusy = FriendsBusyNow();
            FriendsNear();
            _friendsLink = new FriendsClient(FriendsHello, () => { if (!IsDisposed && IsHandleCreated) try { BeginInvoke(new Action(FriendsChanged)); } catch (InvalidOperationException) { } });
            _friendsLink.Missing = FriendsWake;
            _friendsPage = new FriendsPage(this, _friendsLink) { Press = ActivateFriendsHit };
            MouseUp += (s, e) => { if (e.Button == MouseButtons.Right && _view == "friends") _friendsPage.Menu(_hover, PointToScreen(e.Location)); };
            _friendsTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _friendsTimer.Tick += (s, e) =>
            {
                bool busy = FriendsBusyNow();
                if (_friendsWay != 0 && Environment.TickCount64 - _friendsWay > 5000 && (!busy || FriendsGameUp())) FriendsArenaWay(false);   // (only that one game walks)
                FriendsToArena();
                FriendsPlayNow();
                if (busy != _friendsBusy) { _friendsBusy = busy; _friendsLink.Send(new FriendsCommand { Op = "busy", Yes = busy }); }
            };
            _friendsTimer.Start();
            GoView("friends");   // (the home is what the launcher opens with)
            FormClosed += (s, e) => { _friendsTimer.Dispose(); _friendsLink.Dispose(); };
        }

        // Where Friends is: friends.ps1 said it; a launcher that something else opened (pinned to the taskbar) finds it beside itself
        static (string App, string Root, string Addon) FriendsAt()
        {
            string Said(string what) => Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_" + what) ?? "";
            if (Said("APP").Length > 0) return (Said("APP"), Said("ROOT"), Said("ADDON"));
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
            foreach (string addon in new[] { Path.Combine(root, "friends_addon"), Path.GetFullPath(Path.Combine(root, "..", "..", "friends_addon")) })
                if (File.Exists(Path.Combine(addon, "app", "OpenSmash.Friends.exe"))) return (Path.Combine(addon, "app", "OpenSmash.Friends.exe"), root, addon);
            return ("", "", "");
        }

        // the companion was closed: the tab needs it, so it is started again
        static void FriendsWake()
        {
            var (app, root, addon) = FriendsAt();
            if (!File.Exists(app)) return;
            var psi = new ProcessStartInfo(app) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(app)! };
            psi.Environment.Remove("SSBU_MODS"); psi.Environment.Remove("OSF_ROUTE");   // (this launcher's own: FriendsNear)
            foreach (var a in new[] { "--root", root, "--addon", addon }) psi.ArgumentList.Add(a);
            try { Process.Start(psi)?.Dispose(); } catch (System.ComponentModel.Win32Exception) { }
        }

        // PLAY's games tell Friends where the fighters are and which arena it is, as its own lobbies' games do (route\route.c, near):
        // voice chat fades and fools with that. Nothing is pressed or changed in them. Not beside native mods of the player's own.
        static void FriendsNear()
        {
            string app = FriendsAt().App, route = app.Length == 0 ? "" : Path.Combine(Path.GetDirectoryName(app)!, "route");
            if (Environment.GetEnvironmentVariable("OSF_ROUTE") is { Length: > 0 }) return;
            if (!GameStart.Walks(route)) return;
            Environment.SetEnvironmentVariable("SSBU_MODS", route);
            Environment.SetEnvironmentVariable("OSF_ROUTE", "near");
        }

        /// <summary>a game of this folder runs already: it comes to the front</summary>
        bool FriendsGameRuns()
        {
            bool runs = false;
            foreach (var p in GameId.Running())
                using (p)
                {
                    if (GameId.Of(p) is not { } id || !id.In(_repo)) continue;
                    runs = true;
                    foreach (var w in GameId.Windows(p.Id)) { FriendsToFront(w); break; }
                }
            if (runs) FriendsSayRuns();
            return runs;
        }
        [DllImport("user32.dll", EntryPoint = "SetForegroundWindow")] static extern bool FriendsToFront(IntPtr window);
        void FriendsSayRuns() { if (_friendsLink != null) _friendsLink.Send(new FriendsCommand { Op = "alreadyruns" }); }

        void FriendsChanged()
        {
            if (_friendsLink == null || _friendsPage == null || !_friendsLink.Connected)
            {
                _friendsPage?.Changed(_view == "friends");
                if (_view == "friends") Invalidate();
                return;
            }
            var v = _friendsLink.View;
            if (v.ShowFriends > _friendsShowTab) { GoView("friends"); FriendsFront(); }
            else if (v.Show > _friendsShow) FriendsFront();
            _friendsShow = v.Show;
            _friendsShowTab = v.ShowFriends;
            if (_friendsStarted != 0 && v.Started + 1 > _friendsStarted) WindowState = FormWindowState.Minimized;   // (a game starts)
            _friendsStarted = v.Started + 1;
            if (v.PublicStart > _friendsPublic) { _friendsPublic = v.PublicStart; _ = FriendsPublicLobby(v.PublicStart); }
            else _friendsPublic = v.PublicStart;
            if (v.ArenaStart > _friendsArena) { _friendsArena = v.ArenaStart; _friendsGo = (v.ArenaHost ? "host" : "join", Environment.TickCount64 + 240000); FriendsToArena(); }
            else _friendsArena = v.ArenaStart;
            _friendsPage.Changed(_view == "friends");
        }

        // A friend's Battle Arena: the game started as PLAY does, on the player's own server region. route\ goes past the title screen
        // and through the menus to Friends' Arenas (route\menu.lua, osf.walk).
        int _friendsArena;
        long _friendsWay;
        (string Way, long Until) _friendsGo = ("", 0);   // asked for: a launcher that is still busy does it when it is free
        void FriendsToArena()
        {
            if (_friendsGo.Way.Length == 0) return;
            if (FriendsGameRuns() || Environment.TickCount64 > _friendsGo.Until) { _friendsGo = ("", 0); return; }
            if (FriendsBusyNow()) return;
            FriendsArenaWay(true, _friendsGo.Way);
            _friendsGo = ("", 0);
            ((IFriendsHost)this).PlaySmash();
        }
        // opened by the icon that starts the game at once (friends.ps1 -Play): Play is pressed when the launcher is ready for it
        long _friendsPlay = Environment.GetEnvironmentVariable("OSF_PLAY") == "1" ? Environment.TickCount64 + 600000 : 0;
        void FriendsPlayNow()
        {
            if (_friendsPlay == 0) return;
            Environment.SetEnvironmentVariable("OSF_PLAY", null);
            var me = (IFriendsHost)this;
            if (Environment.TickCount64 > _friendsPlay || FriendsGameUp()) { _friendsPlay = 0; return; }
            if (me.Waits != null || me.Account.Wanted || FriendsBusyNow()) return;
            _friendsPlay = 0;
            me.PlaySmash();
        }
        void FriendsArenaWay(bool on, string way = "join")
        {
            _friendsWay = on ? Environment.TickCount64 : 0;
            Environment.SetEnvironmentVariable("OSF_TITLE", on ? "1" : null);
            Environment.SetEnvironmentVariable("OSF_ARENA_MENU", on ? way : null);
        }
        bool FriendsGameUp()
        {
#if FRIENDS_HAS__gameProcess
            try { return _gameProcess is { HasExited: false }; } catch (InvalidOperationException) { }
#endif
            return false;
        }

        void FriendsFront()
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Show();
            Activate();
        }

        // Public: the game started once on the official online lobby (the Play page's flow), where its room is listed.
        // Friends is told the process of that very game, or that none was started: what it did not hear of is not its lobby.
        async Task FriendsPublicLobby(int request)
        {
#if FRIENDS_HAS_StartPlayCore && FRIENDS_HAS__privatePlay && FRIENDS_HAS__launchMode && FRIENDS_HAS__startingPlay && FRIENDS_HAS__gameProcess
            string mode = _launchMode;
            _privatePlay = new Dictionary<string, string> { ["SSBU_NET_RELAY"] = "auto", ["SSBU_NET_ROOM"] = "smash" };
            _launchMode = "vanilla";
            _startingPlay = true;
            Invalidate();
            var before = _gameProcess;
            void Tell(int game) => _friendsLink?.Send(new FriendsCommand { Op = "public", Id = request.ToString(), Note = game.ToString() });
            int Fresh()
            {
                try { return _gameProcess is { HasExited: false } game && !ReferenceEquals(game, before) ? game.Id : 0; }
                catch (InvalidOperationException) { return 0; }
            }
            try
            {
                var start = StartPlayCore();   // (it goes on until that game has ended)
                int game = 0;
                while (!start.IsCompleted && (game = Fresh()) == 0) await Task.WhenAny(start, Task.Delay(200));
                Tell(game);
                await start;
            }
            finally
            {
                _launchMode = mode;
                _privatePlay = null;
                _startingPlay = false;
                Invalidate();
            }
#else
            await Task.CompletedTask;
#endif
        }

        // ---- called from the launcher's own methods (patcher\)

        void FriendsEnter() => _friendsPage?.Enter();
        void PaintFriends(Graphics g, int W, int H) => _friendsPage?.Paint(g, W, H);
        void FriendsKey(KeyEventArgs e) => _friendsPage?.Key(e);
        void FriendsWheel(int delta) => _friendsPage?.Wheel(delta);

        bool ActivateFriendsHit(string id)
        {
            if (id == "nav:friends") { GoView("friends"); return true; }
            if (!id.StartsWith("fr:")) return false;
            AllowSetForegroundWindow(-1);   // (the companion opens the game or a chat for this click)
            return _friendsPage?.Click(id) == true;
        }
    }
}
