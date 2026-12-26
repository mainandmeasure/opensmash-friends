// SPDX-License-Identifier: GPL-3.0-or-later
// The companion's brain, and the only writer of the friends list: friends, presence, invites, private lobbies. Every method
// runs on one thread (the companion's); the windows only show its View and send it commands.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    /// <summary>one lobby offered to this player. A notification keeps its own, so a click never joins another.</summary>
    public sealed record Invite(string Id, string Name, string Code, string Room, DateTime Expires);

    /// <summary>what the engine needs from Windows</summary>
    public interface IFriendsShell : ITalkShell
    {
        void OpenChat(string friend);
        void OpenGroupChat() { }
        void Asks(string slot, string id, string name, string code, string title, string text, string yes);   // someone wants to be added, or a friend has another address
        void Added(string friend, string code) { }   // they added this player, and are on this list now
        bool Walk(bool host, string says) => false;   // the game that runs goes from its menu into a friend's arena, or opens an own one; false: it is not at its menu, and goes there when it is
        void Told(string who, string what) { }   // a line for whoever plays: who joins, who would like to
        void Renamed(string before, string name);
        void EndAsk(string slot);
        void AsksReport(string friend, string code);   // whether reports of this PC may go to them, at that address
        void EndReport(string friend);
        (string Microphone, bool Blocked, bool Notices) Health();   // Blocked: by Windows' privacy settings
        void OpenVoice();
        void FixSteam() { }
        string SteamApp => "";
        (string Why, string Says, string Back) Kept => ("", "", "");
        void KeepReopen(bool back) { }
        void SetLobbyMicrophoneMuted(bool muted) { }
        void VoiceOn(bool arena) { }   // voice chat came on by itself
        void BugCame(string from, string folder) { }   // on the maker's PC: a bug report is whole
        void Crashed(string what) { }   // the game ended by itself: a report can go to the maker
        void WriteBug(string crash) { }   // the window for a bug report
        void JoinWaits() { }   // a Join for the official lobby waits for the next PLAY
        void Retuned() { }   // how voices sound was changed
        void CloseChat(string friend);   // removed or blocked: nothing more is written to them from an open window
        void Changed();
        void CopyPrivate(string text);   // (throws ExternalException when the clipboard is busy)
        string ReadClipboard();
        void Open(string url);
        void Notify(Invite invite);
        Process? StartTennis(string exe) => null;
        bool TennisNotice(string friend, string id, int seconds, Action<bool> answer) => false;
        void StartKart(string exe) { }
        bool KartNotice(string friend, string id, int seconds, Action<bool> answer) => false;
        void CameOnline(string friend);   // after some minutes offline
        void EndNotice(string id);
        void Listen(bool clipboard);
        void GameStarted(int process);
        void Offer(string version, string hash, string notes, bool auto);   // a new version of Friends is there: this very package
        bool InUse();   // a window of Friends is open, or its launcher tab
        bool Spare() => false;   // it is open, but may close for an update now: it was opened a moment ago, or nobody is at the PC
        void Updating(string version) { }   // a new version goes in by itself now
        void Updated(string version) { }
        void TrySounds() { }
        bool ListSeen() => false;   // somebody looks at the list of friends
        Task<string?> SteamSays() => Task.FromResult<string?>(null);   // what Steam's friends window shows (companion\SteamNow.cs)
        bool Away();   // nobody at this PC (keyboard, mouse, controller) for a while, or it is locked
    }

    public sealed partial class Engine : IDisposable
    {
        const int Probes = 5, InvitesMax = 5;
        static readonly TimeSpan StartPatience = TimeSpan.FromSeconds(60);
        static readonly TimeSpan Resend = TimeSpan.FromSeconds(60), Flood = TimeSpan.FromSeconds(30);

        readonly string _root, _dir, _file;
        readonly IFriendsShell _shell;
        readonly int _port;
        readonly SynchronizationContext _home;
        Presence? _presence;
        public Talk Talk { get; }
        readonly Ports _ports;
        DateTime _portsAt;
        bool _portsBusy, _tidied, _portsHeld;   // _portsHeld: the router has them open, and that must not end during a game
        volatile string[] _ips = Array.Empty<string>(), _unsure = Array.Empty<string>();
        readonly Dictionary<string, bool?> _hosting = new();   // by room code: null asking
        readonly Dictionary<string, (int Ping, int Lost)> _links = new();
        readonly Dictionary<string, DateTime> _asked = new();
        readonly Dictionary<string, (DateTime At, DateTime Expires)> _offered = new();   // by code and room
        readonly List<Invite> _invites = new();
        readonly HashSet<string> _shown = new();
        readonly Dictionary<string, (DateTime At, string What)> _told = new();   // by sender and invite id: what a repeat is answered
        long _gameRevision;
        Process? _game;      // the game that runs, whoever started it
        Process? _log;       // the cmd.exe of the game started here: it holds that game's log open, and ends right after it
        GameId? _ours;       // the one started from here, or by its own settings menu after that
        DateTime _startedAt;
        bool _starting, _playing, _wasPlaying, _disposed, _private, _agreed;   // _private: this game was started here on a private lobby; _agreed: its own log names rollback
        int _ticks, _startCount, _unknown;
        DateTime? _goneAt;
        string _running = "", _lastMatch = "";

        /// <summary>the folder of the add-in that walks the game to the room; "": the player does</summary>
        public string Route { get; set; } = "";
        public Friends Data { get; }
        public string Message { get; set; } = "";
        public string Standing { get; set; } = "";   // shown while there is nothing newer to say
        public NetCheck Net { get; set; } = new() { Result = "checking" };
        /// <summary>why the launcher has no FRIENDS tab, "" when it has</summary>
        public string NoTab { get; set; } = "";
        /// <summary>the launcher updates, builds or starts something: no game start now</summary>
        public Func<bool> LauncherBusy = () => false;
        /// <summary>a launcher is open that has not said yet whether it is busy</summary>
        public Func<bool> LauncherUnknown = () => false;
        /// <summary>a private match started here ended, and its game had agreed on rollback with the other one</summary>
        public Action RollbackAgreed = () => { };
        public string Running => _running;
        public IReadOnlyList<Invite> Invites => _invites;

        public Engine(string root, string dir, IFriendsShell shell, int port = Presence.DefaultPort)
        {
            _root = root;
            _dir = dir;
            _tennis = new Tennis(Path.Combine(dir, "tennis"), () => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            _kart = new Kart(Path.Combine(dir, "kart"), () => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            _shell = shell;
            _port = port;
            _home = SynchronizationContext.Current ?? throw new InvalidOperationException("no home thread");
            _file = Path.Combine(dir, "friends.json");
            Data = Friends.Open(dir, Path.Combine(root, "config", "friends.json"), Path.Combine(root, "friends.json"));
            Talk = new Talk(shell, name => Data.Online && Data.Find(name) is { } f && f.Code.Length > 0 && !Data.IsBlocked(f.Name) && !Data.BlockedAddress(f.Code) ? AddressOf(f.Code, _port) : null,
                ip => Data.List.FirstOrDefault(f => AddressOf(f.Code, _port)?.Address.Equals(ip) == true && f.By.Length == 0 && !Data.IsBlocked(f.Name) && !Data.BlockedAddress(f.Code))?.Name ?? "");
            Talk.Invited = Invited;
            _ports = new Ports(PrivatePlay.Port, port) { Notes = Path.Combine(dir, "ports.txt") };
            ReadLogs();
        }

        // The router keeps an opened port for two hours, or less when it says so: asked again after half of that. A failed try: again after five minutes.
        async Task OpenPorts(bool now = false)
        {
            if (_portsBusy || _disposed) return;
            if (!Data.Ports) { _portsHeld = false; _portsBusy = true; try { if (_ports.State != PortState.Off) await Task.Run(_ports.Dispose); if (!_tidied) { _tidied = true; await Task.Run(_ports.Tidy); } } finally { _portsBusy = false; } return; }
            if (!now && DateTime.UtcNow - _portsAt < (_ports.State is PortState.Open or PortState.ByHand or PortState.Shared ? _ports.Renew : TimeSpan.FromMinutes(_portsHeld ? 1 : 5))) return;
            _portsBusy = true;
            _portsAt = DateTime.UtcNow;
            var before = _ports.State;
            try { await Task.Run(_ports.Open); }
            finally { _portsBusy = false; }
            _portsHeld = _ports.State is PortState.Open or PortState.ByHand or PortState.Shared || _portsHeld && _playing;
            if (_ports.State != before) { Note("router: " + _ports.State); Changed(); }
            _ = SeeSelf();
            if (_ports.State == PortState.Open && _ports.Renew < TimeSpan.FromSeconds(20))
            {   // (shorter than the timer's ten seconds allow for)
                await Task.Delay(_ports.Renew);
                if (!_disposed && Data.Ports && (!_playing || _portsHeld)) _ = OpenPorts();
            }
        }

        public void SetChatLook(string look) { Data.ChatLook = look; Save(); }
        public void SetLoud(int tv, int game, bool match) { (Data.TvLoud, Data.GameLoud, Data.TvMatch) = (tv, game, match); Save(); }
        bool Save()
        {
            Data.Tidy(h => Questions.Contains(h.How));
            try { Data.Save(_file); return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Message = "Not saved: " + e.Message; return false; }
        }

        void Changed() { if (!_disposed) _shell.Changed(); }

        void Note(string what)
        {
            try
            {
                string path = Path.Combine(_dir, "friends.log");
                if (File.Exists(path) && new FileInfo(path).Length > 100_000) File.Delete(path);
                File.AppendAllText(path, DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss") + " UTC  " + what + Environment.NewLine);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        // ---- what a page shows

        static IPEndPoint? AddressOf(string code, int port) => PrivatePlay.ReadRoomCode(code, out var ip, out _) && ip != null ? new IPEndPoint(ip, port) : null;
        /// <summary>the quick menu's invite: a line to that friend. Their game shows this player's arena under Friends' Arenas by itself</summary>
        public const string ComePlay = "Come play with me! Battle Arenas, Join Arena, Friends' Arenas";

        bool IsOnline(string code) => _presence != null && AddressOf(code, _port) is { } to && _presence.Online(to.Address);
        bool Stale(string code) => !_asked.TryGetValue(code, out var t) || DateTime.UtcNow - t > TimeSpan.FromMinutes(1);
        bool IsHosting(string code) => !Stale(code) && _hosting.TryGetValue(code, out var up) && up == true;

        /// <summary>their PC never answered: it does so only for those in its own list</summary>
        bool Waits(Friend f) => f.Code.Length > 0 && f.By.Length == 0 && f.Seen == null && f.Theirs.Length == 0 && !IsOnline(f.Code) && !IsHosting(f.Code);
        bool IsAway(string code) => _presence != null && AddressOf(code, _port) is { } to && _presence.AwayOf(to.Address) && _presence.StateOf(to.Address) == "idle";

        /// <summary>the game that a friend plays, not Smash</summary>
        string GameOf(string code) => _presence != null && AddressOf(code, _port) is { } to && _presence.StateOf(to.Address) == "idle" ? _presence.GameOf(to.Address) : "";

        string StateOf(string code)
        {
            if (code.Length == 0) return "";
            string says = _presence != null && AddressOf(code, _port) is { } to ? _presence.StateOf(to.Address) : "";
            if (IsHosting(code)) return "HOSTING" + (_links.TryGetValue(code, out var l) ? $"  ·  {l.Ping} MS" + (l.Lost > 0 ? $"  ·  {l.Lost}% LOST" : "") : "");
            return says == "hosting" ? "HOSTING" : says == "playing" ? InArena(code) ? "IN AN ARENA" : "IN A GAME" : says == "idle" ? IsAway(code) ? "AWAY  ·  Zzz" : GameOf(code) is { Length: > 0 } game ? "PLAYING " + game.ToUpperInvariant() : "ONLINE"
                : _hosting.TryGetValue(code, out var up) && up == null ? "CHECKING" : "OFFLINE";
        }

        // Only a handoff needs a live process check. The usual view's Playing flag is Smash-specific.
        public bool CanReplaceCompanion(bool sameRoot, bool launcherOpen) =>
            (sameRoot || !launcherOpen && View().Free) && !OurGames.Any();

        public FriendsView View()
        {
            static string When(DateTime t) => t.ToLocalTime().ToString("d MMM HH:mm");
            static string Ago(DateTime t)
            {
                var d = DateTime.UtcNow - t;
                return d.TotalMinutes < 2 ? "just now" : d.TotalHours < 1 ? (int)d.TotalMinutes + " min ago" : d.TotalHours < 24 ? (int)d.TotalHours + " h ago" : When(t);
            }
            bool playing = _playing;
            var invite = _invites.LastOrDefault();
            var asks = Data.List.FirstOrDefault(f => f.Sends == "asked" && f.By.Length == 0);   // (reports)
            var v = new FriendsView
            {
                Friends = Data.Sorted().Select(f => (f, now: Doing(f))).OrderBy(x => x.now.Place).Select(x => (x.f, x.now, since: Since(x.f.Name, x.now.Game))).Select(x => { var (f, now, since) = x; return new FriendRow
                {
                    Open = f.Code.Length > 0 && (IsHosting(f.Code) || InArena(f.Code) || StateOf(f.Code).StartsWith("HOSTING") || _invites.Any(i => i.Name == f.Name)),
                    Pending = Waits(f), Place = now.Place, Doing = now.Doing, Game = now.Game, Art = now.Art, Since = since,
                    LastOnline = now.Place < 3 ? "" : f.Seen is DateTime was ? "Last online " + Ago(was) : f.Code.Length > 0 && Waits(f) ? "Waits for their ACCEPT" : f.Code.Length == 0 ? "No address yet" : "",
                    Name = f.Name, Code = f.Code, Note = f.Note, Room = f.Room, Favorite = f.Favorite, SteamId = f.SteamId, AddSteam = f.SteamId != 0 && _steam != null && !OnSteam(f.SteamId), Unread = Talk.Unread(f.Name), Picture = f.Picture, SteamAsk = SteamAsked(f)?.Id ?? "", SteamName = SteamAsked(f) is { } sq ? SteamName(sq.Steam) : "", Report = ReportOf(f), ReportOpens = f.Report.Length > 0, ReportBad = f.ReportBad > 0, Sends = f.Sends,
                    State = StateOf(f.Code), Up = f.Code.Length > 0 && (IsHosting(f.Code) || IsOnline(f.Code)), Away = IsAway(f.Code),
                    Detail = string.Join("  ·  ", new[] { f.Code.Length > 0 ? f.Code : "no address yet", f.By.Length > 0 ? "address from " + f.By + "'s PC" : "", Waits(f) ? "waits for their ACCEPT" : "", f.Seen is DateTime seen && !IsOnline(f.Code) && !IsHosting(f.Code) ? "last online " + Ago(seen) : "", f.LastPlayed is DateTime t ? "played " + When(t) : "",
                        f.Days > 0 ? f.Days == 1 ? "1 day together" : f.Days + " days together" : "", f.Note }.Where(x => x.Length > 0)),
                }; }).ToList(),
                MyGame = playing ? "Super Smash Bros. Ultimate" : _presence?.Game ?? "", MyPlace = playing || _presence?.Game is { Length: > 0 } ? 0 : _presence?.Away == true ? 2 : _presence != null ? 1 : 3,
                Recent = Data.History.Where(h => !Data.IsBlocked(h.Name) && !Data.BlockedAddress(h.Code)).Select(h => new FriendRow { Name = h.Name, Code = h.Code, Detail = $"{h.How}  ·  {When(h.Seen)}" + (Data.Find(h.Name) != null ? "  ·  friend" : ""),
                    Ask = _askers.Values.FirstOrDefault(a => a.Code == h.Code && string.Equals(a.Name, h.Name, StringComparison.OrdinalIgnoreCase) && Array.IndexOf(Questions, h.How) == QuestionOf(a.Kind))?.Id ?? "" }).ToList(),
                Blocked = Data.Blocked.Select(b => new FriendRow { Name = b, Detail = "hidden from recent players" }).ToList(),
                Steam = (_steam ?? new()).Select(s => new FriendRow { Name = s.Name, SteamId = s.Id, Detail = Data.List.FirstOrDefault(x => x.SteamId == s.Id) is not { } mine ? "not added yet" : mine.Code.Length > 0 ? "in your friends" : "waits for their code: they paste yours, or send you theirs", State = Data.List.FirstOrDefault(x => x.SteamId == s.Id) is not { } its ? "" : its.Code.Length > 0 ? "FRIEND" : "WAITING", Up = Data.List.Any(x => x.SteamId == s.Id && x.Code.Length > 0) }).ToList(),
                SteamHow = SteamHow(), SteamApp = _shell.SteamApp, KeepWhy = _shell.Kept.Why, KeepSays = _shell.Kept.Says, KeepBack = _shell.Kept.Back,
                Collect = Data.Collect, ReportAsk = asks?.Name ?? "", ReportCode = asks?.Code ?? "",
                Tune = _tune, Pc = _pc?.ToString() ?? "",
                Public = Data.Public, Online = Data.Online, Tray = Data.Tray, Ports = Data.Ports, SteamFind = Finds, SteamAsked = FindsAsked, SteamMe = _self.Id, Mods = Data.Mods, Sound = Data.Sound, KartNotes = Data.KartNotes, OnlineNotes = Data.OnlineNotes, TellGame = Data.TellGame, AutoCovers = Data.AutoCovers, GameChat = Data.GameChat, Router = _ports.State.ToString(),
                VoiceRoom = Group != null || _private && _ours != null ? _voiceId : "", GroupOn = Group != null, GroupMuted = Group?.Muted == true, GroupNames = _voiceNames, AutoVoice = Data.AutoVoice, OpenLobby = Data.OpenLobby, Discord = Data.Discord, DiscordMic = Data.DiscordMic, DiscordAsk = _discordAsks.FirstOrDefault().Key ?? "", DiscordAskName = _discordAsks.FirstOrDefault().Name ?? "", Logs = Data.Logs, GuideSeen = Data.GuideSeen, Funny = VoiceTune.Read(Data.VoiceTune).Funny,
                CallWith = Talk.With, CallId = Talk.Number, Call = Talk.State == CallState.None ? "" : Talk.State.ToString(), Clip = Data.SmartInvites, ClipAsked = Data.SmartInvitesAsked,
                GameRevision = _gameRevision, Playing = playing, Running = playing || _starting ? _running : "", Starting = _starting, CanAgain = Data.LastRoom.Length > 0 && !Data.LastEnded, LastHost = Data.LastHost, LastClassic = Data.LastClassic, LastRevision = Data.LastAt.Ticks,
                InviteId = invite?.Id ?? "", InviteFrom = invite?.Name ?? "", LastMatch = _lastMatch, MyCode = MyCode(), MyName = MyName(), MyPicture = MyPicture(), KartExe = Data.KartExe, TennisExe = _selectedTennis ?? "",
                RollbackOff = RollbackOff(), Message = Message.Length > 0 ? Message : Standing, Started = _startCount,
                State = NoTab.Length > 0 ? FriendsState.Standalone : Net.Result == "ok" ? FriendsState.Integrated : FriendsState.Tab, StateWhy = NoTab,
                NetState = Net.Result == "ok" ? FriendsState.NetOk : Net.Result == "incompatible" ? FriendsState.Incompatible
                    : Net.Result == "unverified" ? FriendsState.Unverified : FriendsState.Checking, NetWhy = Net.Why, 
                Free = !playing && !_starting && Talk.State == CallState.None && !_modsBusy && _updating is ("" or "checking") && !LauncherBusy(),
            };
            ShowUpdate(v);
            return v;
        }

        bool RollbackOff() => Tune.Line(_root, Tune.Rollback).StartsWith("off", StringComparison.OrdinalIgnoreCase);

        // ---- the game and its logs

        void ReadLogs()
        {
            string mine = GameStart.Setting(_root, "online_name.txt");
            try
            {
                Data.ReadLog(Path.Combine(_root, "build", "play.prev.log"), mine);
                Data.ReadLog(Path.Combine(_root, "build", "play.log"), mine);
                string log = Path.Combine(_root, "build", "play.log");
                Data.CountFighters(Path.Combine(_root, "build", "play.prev.log"));
                if (!Playing()) Data.CountFighters(log);
                if (File.Exists(log) && !Playing()) { _lastMatch = Friends.MatchSummary(File.ReadLines(log)); }
                Redact();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            Save();
        }

        // The game prints the room name to its log: a private lobby's name is blanked there once the game is closed.
        void Redact()
        {
            if (Playing()) return;
            foreach (var name in new[] { "play.prev.log", "play.log" })
            {
                string path = Path.Combine(_root, "build", name);
                if (!File.Exists(path)) continue;
                string text = File.ReadAllText(path), clean = Friends.Blank(text);
                if (clean == text) continue;
                var written = File.GetLastWriteTimeUtc(path);
                File.WriteAllText(path, clean);
                File.SetLastWriteTimeUtc(path, written);   // (recent players read the time)
            }
        }

        // (a handle on the running game answers at once; without one the process list is read)
        bool Playing()
        {
            try { if (_game is { HasExited: false }) return true; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return GameStart.Running();
        }

        // Windows says when the game ends: nothing is asked again and again during a match.
        void WatchGame()
        {
            if (_game != null || _starting) return;   // (a start looks for its own game itself)
            var found = GameId.Running();
            var mine = _ours ?? (Data.KeyUsed ? Data.KeyGame : null);
            bool Next(Process p, GameId? id) => mine != null && id != null && id != mine && id.In(_root) && id.Started >= mine.Started && GameId.ParentOf(p) == mine.Pid;
            var one = found.FirstOrDefault(p => mine != null && GameId.Of(p) == mine) ?? found.FirstOrDefault(p => Next(p, GameId.Of(p))) ?? found.FirstOrDefault(p => GameId.Of(p)?.In(_root) == true) ?? found.FirstOrDefault();
            foreach (var other in found) if (other != one) other.Dispose();
            if (one == null) return;
            var id = GameId.Of(one);
            if (id == null && _unknown++ < 10)
            {   // (it began a moment ago: which one it is can be said in the next)
                one.Dispose();
                _home.Post(async _ => { await Task.Delay(300); if (!_disposed) WatchGame(); }, null);
                return;
            }
            _unknown = 0;
            if (id != null && id == mine) _ours = id;   // (also for a companion that was started during the lobby)
            else if (id != null && Next(one, id))
            {   // (its settings menu started it again: the same lobby)
                _ours = id;
                if (_entering is { } e) _entering = e with { Game = id };
                _log?.Dispose(); _log = null;
                if (Data.KeyUsed) { Data.KeyGame = id; Save(); }
            }
            else
            {   // (another game: a lobby of ours only once its own address file says so)
                _ours = null;
                _private = false;
                _running = "";
            }
            Watch(one);
        }

        void Watch(Process game)
        {
            _game?.Dispose();
            _game = game;
            ++_gameRevision;
            _agreed = false;
            _wasPlaying = _playing = true;
            Changed();   // (once: a match gets no more of these)
            try
            {
                game.Exited += (s, e) => _home.Post(async _ =>
                {
                    if (_game != game) return;
                    HowItEnded(game);
                    if (int.TryParse(Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_SLOW"), out int slow)) await Task.Delay(slow);   // (tests: Windows' word of the end comes late)
                    await LookAtProof(game);
                    if (_game != game) return;
                    _game.Dispose();
                    _game = null;
                    await Task.Delay(1500);   // (its settings menu can start it again; its log is closed)
                    if (!_disposed) Tick();
                }, null);
                _game.EnableRaisingEvents = true;
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { _game?.Dispose(); _game = null; }
        }

        // Whether the game that just ended had rollback, by its own log. Its cmd.exe has that file open for writing until the
        // game has ended, and ends then itself. A file last written after that end is another start's, however late this looks.
        // (A game that started itself again has no such cmd.exe any more, and proves nothing.)
        async Task LookAtProof(Process game)
        {
            _agreed = false;
            if (!_private || _ours is not { } ours || _log is not { } holder) return;
            try
            {
                using (var patience = new CancellationTokenSource(TimeSpan.FromSeconds(3))) await holder.WaitForExitAsync(patience.Token);
                if (_log != holder || !game.HasExited) return;
                using var file = new FileStream(Path.Combine(_root, "build", "play.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var text = new StreamReader(file);
                var lines = new List<string>();
                while (text.ReadLine() is { } line) lines.Add(line);
                var written = File.GetLastWriteTimeUtc(file.SafeFileHandle);   // (of the very file that was read)
                _agreed = written >= ours.Started && written <= holder.ExitTime.ToUniversalTime() && Friends.MatchSummary(lines).StartsWith("Last match: rollback active");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
        }

        void GameEnded()
        {
            _wasPlaying = _playing = false;
            _running = "";
            ForgetKey();
            ReadLogs();
            KeepSession(DateTime.UtcNow);
            if (_private && _ours != null && _agreed) RollbackAgreed();
            _agreed = false;
            LeaveVoice(); _voiceRoom = _voiceId = "";
            _arena = ""; _arenaTold.Clear(); _doorway.Dispose(); ArenaState = null;
            _private = false;
            _ours = null;
            _entering = null;
        }

        void ForgetKey()
        {
            if (Data.KeyUsed)
            {   // (a closed private lobby's secret is not used again, and leaves the game's address file)
                if (Friends.Address(_root).Room == Data.Key)
                    try { string file = Path.Combine(_root, "netplay_address.txt"); Friends.Patiently(() => File.WriteAllText(file, Friends.Blank(File.ReadAllText(file)))); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                Data.Key = ""; Data.KeyUsed = false; Data.KeyGame = null; Data.KeyUntil = null;
                Save(); Save();   // (twice: the save before is kept as .bak, which then has no secret either)
            }
        }

        /// <summary>the running game, when it is certain that it is the lobby started from here</summary>
        GameId? Own()
        {
            WatchGame();
            if (_game == null) return null;
            if (_ours == null && Hosts(out _)) _ours = GameId.Of(_game);   // (this companion was started during the lobby)
            return _ours != null && GameId.Of(_game) == _ours ? _ours : null;
        }

        /// <summary>the game running now hosts this lobby: it is the process that was started for it, and it wrote the lobby's
        /// room to its address file itself</summary>
        bool Hosts(out string code)
        {
            code = "";
            if (_game == null || Data.Key.Length == 0 || !Data.KeyUsed) return false;
            var a = Friends.Address(_root);
            if (a.Room != Data.Key || GameId.Of(_game) is not { } id || id != Data.KeyGame || a.Written < id.Started.AddSeconds(-2)) return false;
            code = a.Code;
            return true;
        }

        /// <summary>every 10 s: presence, and invites that waited for a game to end</summary>
        readonly Arrivals _arrivals = new();

        void BindPresence(Presence line)
        {
            _presence = line;
            _presence.Invited += r => _home.Post(_ => GotInvite(r), null);
            _presence.Heard += w => _home.Post(_ => { if (_disposed) return; if (w.Kind is "add" or "key" or "in" or "plays" or "move" or "who" or "know" or "meet") Met(w); else if (w.Kind is "pic" or "bit") Shown(w); else if (w.Kind is "ask" or "rep" or "own" or "ses" or "bug") Reported(w); else if (Tennis.Word(w.Kind)) HearTennis(w); else if (w.Kind is "kart" or "karthop" or "kartstate" or "kartcheck" or "karttag") HearKart(w); else if (w.Kind == "knock") Knocked(w); else if (w.Kind == "keep") HearKeeper(w); else if (w.Kind == "tv") { if (!Unconfirmed(w.From.Address)) HearTv(w); } else if (w.Kind == "arena") { if (!Unconfirmed(w.From.Address)) Arena(w); } else if (w.Kind == "vote1") HearVote(w); else if (w.Kind == "plan1") HearPlan(w); else if (w.Kind == "room") { if (!Unconfirmed(w.From.Address)) Room(w); } else if (!Unconfirmed(w.From.Address)) { Talk.Got(w); Changed(); } }, null);
            Talk.Line = _presence;
        }

        public void Tick()
        {
            if (_disposed) return;
            WatchGame();
            if (_game != null && Ended(_game)) return;   // (its own word of the end is on the way, and calls this again)
            bool playing = _playing = Playing();
            WalkOn();
            if (!playing && !_starting && DateTime.UtcNow - _startedAt > TimeSpan.FromSeconds(30) && (_wasPlaying || Data.KeyUsed)) GameEnded();
            else if (!playing && _wasPlaying && _game == null && !_starting) GameEnded();
            // (the lobby's game is gone, and only another one runs: the secret does not wait for that one's end. A restart from its
            // settings menu has a few seconds)
            if (!playing || _starting || _ours != null || !Data.KeyUsed) _goneAt = null;
            else if (DateTime.UtcNow - (_goneAt ??= DateTime.UtcNow) > TimeSpan.FromSeconds(5) && Gone(Data.KeyGame)) ForgetKey();
            if (playing && !_starting && _running.Length == 0 && Hosts(out _))
            {   // This companion was started during a verified host game. Offer voice again with a fresh opt-in.
                _running = "private";
                _private = true;
                SetVoiceRoom(Data.Key);
                Changed();
            }
            if (Data.LastEnded) { Data.ForgetLast(); Save(); Save(); }   // (twice: nor does .bak keep a lobby whose invite has ended)
            _shell.Listen(Data.SmartInvites && Data.SmartInvitesAsked);
            var friends = Data.List.Where(f => f.Code.Length > 0 && !Data.BlockedAddress(f.Code)).ToList();
            _unsure = friends.GroupBy(f => AddressOf(f.Code, _port)?.Address.ToString() ?? "").Where(g => g.All(f => f.By.Length > 0)).Select(g => g.Key).ToArray();
            _ips = friends.Select(f => AddressOf(f.Code, _port)?.Address.ToString() ?? "").ToArray();
            if (!playing || _portsHeld) _ = OpenPorts();   // (beside a game only the renewal: some routers grant a few minutes, and a session can outlast two hours)
            if (!playing) { Mirror(); _ = FirstTune(); }
            else { LookIn(); PauseUpdate(); }
            if (!Data.Online) { LeaveVoice(); _presence?.Dispose(); _presence = Talk.Line = null; _arrivals.Clear(); }
            else
            {
                if (_presence == null)
                    try
                    {
                        BindPresence(new Presence(_port, ip => _ips.Contains(ip.ToString())) { Unsure = ip => _unsure.Contains(ip.ToString()) });
                    }
                    catch (SocketException) { Message = "Online status is unavailable: UDP port " + _port + " is in use. Copied invites still work."; }
                if (_presence != null)
                {
                    _presence.State = !playing ? "idle" : _running.Length > 0 ? "hosting" : "playing";
                    _presence.Away = !playing && _shell.Away();
                    _presence.Game = playing || !Data.TellGame ? "" : SteamGame.Now();
                    _presence.Port = PortSays();
                    bool gone = false;
                    foreach (var f in friends)
                        if (AddressOf(f.Code, _port) is { } at && _presence.SeenAt(at.Address) is { } seen && (f.Seen is not { } was || seen - was > TimeSpan.FromMinutes(5) || !_presence.Online(at.Address) && seen > was)) { if (f.Seen == null && f.By.Length == 0 && !playing) Message = "You and " + f.Name + " are on each other's friends list now."; f.Seen = seen; gone = true; }
                    if (gone && !playing) Save();
                    foreach (var f in friends)   // (who comes during a match is seen on the page after it)
                        if (AddressOf(f.Code, _port) is { } at && _arrivals.Came(f.Code, _presence.Online(at.Address), DateTime.UtcNow) && Data.OnlineNotes && f.By.Length == 0 && !_kart.Running && !_tennis.Running && _kart.Notice("online " + f.Code)) _shell.CameOnline(f.Name);
                    if (!playing || _ticks % 3 == 0)   // (in a game: a third as often)
                        foreach (var f in friends)
                            if (AddressOf(f.Code, _port) is { } to)
                            {
                                _presence.Ping(to);
                                if (f.By.Length > 0) continue;   // (an address that this player has not confirmed is told nothing but that it is here)
                                Greet(f, to);   // (beside a game too: a few bytes a minute, until they have each other)
                                if (!playing) { Reveal(f, to); ShowPicture(f, to); AskReport(f, to); AskLogs(f, to); if (_presence is { } bugs) { bugs.TakesBugs = IsMaker; SendBugs(bugs, f); } }
                            }
                    if (!playing) Introduce();
                }
            }
            LookAtSteam();
            TendDiscord();
            VoicePulse(true);
            if (_kartCards.Count > 0) CloseKartCards();
            Talk.Tick();
            _ticks++;
            foreach (var old in _invites.Where(i => i.Expires < DateTime.UtcNow).ToList()) Drop(old);
            if (!playing) { ShowInvites(); if (!_starting) { if (_modsBack != null) _ = PutBackMods(); LookAfterUpdates(); } Changed(); }
        }

        // ---- invites

        // A friend was removed, or has another address now: nothing that waits goes to the old one any more.
        void Release(string code)
        {
            if (code.Length == 0 || Data.List.Any(f => f.Code == code)) return;
            _kart.Forget(code);
            ForgetTennis(code);
            Talk.Tick();
            foreach (var i in _invites.Where(i => i.Code == code).ToList()) Drop(i);
            foreach (var key in _offered.Keys.Where(k => k.StartsWith(code + "|")).ToList()) _offered.Remove(key);
            _claims.Remove(code); _knowTold.Remove(code); _askers.Remove(code + " steam"); _shell.EndAsk(code + " steam");
            _hosting.Remove(code); _links.Remove(code); _asked.Remove(code); _met.Remove(code); _met.Remove(code + KeyMark);
            if (!Data.LastHost && Data.LastCode == code) { Data.ForgetLast(); Save(); }
        }

        void Drop(Invite invite)
        {
            _invites.Remove(invite);
            _shown.Remove(invite.Id);
            _shell.EndNotice(invite.Id);
        }

        void GotInvite(Presence.Received r)
        {
            // (an address is all that is known of the sender. The one joined is the saved friend's, never one from the message)
            if (Unconfirmed(r.From.Address)) return;
            var friends = Data.List.Where(f => AddressOf(f.Code, _port)?.Address.Equals(r.From.Address) == true && f.By.Length == 0 && !Data.IsBlocked(f.Name) && !Data.BlockedAddress(f.Code)).ToList();
            if (friends.Count == 0) return;
            foreach (var old in _told.Where(x => DateTime.UtcNow - x.Value.At > TimeSpan.FromMinutes(5)).Select(x => x.Key).ToList()) _told.Remove(old);
            string key = r.From.Address + "|" + r.Id;
            if (!_told.TryGetValue(key, out var told))
            {
                if (_told.Count >= 200) return;
                string what = r.Expires < DateTime.UtcNow || Friends.TooLate(r.Expires) ? Presence.Expired
                    : Offer(string.Join(" or ", friends.Select(f => f.Name)), friends[0].Code, r.Room, r.Expires);
                _told[key] = told = (DateTime.UtcNow, what);
                Note("invite received directly: " + what);
            }
            _presence?.Answer(r, told.What);
        }

        // Shared by Smash and Kart. A retry cannot extend an offer or bypass the per-address limit.
        string CheckOffer(string code, string room, ref DateTime expires)
        {
            var now = DateTime.UtcNow;
            string key = code + "|" + room;
            foreach (var old in _offered.Where(x => now - x.Value.At > Friends.InviteLife).Select(x => x.Key).ToList()) _offered.Remove(old);
            if (_offered.TryGetValue(key, out var last))
            {
                if (last.Expires < expires) expires = last.Expires;   // (one end, however often it comes)
                if (expires >= now && now - last.At < Resend) return Presence.Again;   // (a later resend shows again)
            }
            if (expires < now) return Presence.Expired;
            if (_offered.Any(x => x.Key != key && x.Key.StartsWith(code + "|") && now - x.Value.At < Flood)) return Presence.Limited;
            _offered[key] = (now, expires);
            return "";
        }

        string Offer(string name, string code, string room, DateTime expires)
        {
            string held = CheckOffer(code, room, ref expires);
            if (held.Length > 0) return held;
            foreach (var before in _invites.Where(i => i.Code == code).ToList()) Drop(before);   // (a friend's newest lobby replaces their last)
            while (_invites.Count >= InvitesMax) Drop(_invites[0]);
            _invites.Add(new Invite(Guid.NewGuid().ToString("N"), name, code, room, expires));
            Message = name + " invited you to their lobby.";
            ShowInvites();
            if (Playing()) _shell.Told(name, "invites you to their lobby");
            Changed();
            return Playing() ? Presence.Waiting : Presence.Shown;
        }

        // never over a running game: they wait until it is closed
        void ShowInvites()
        {
            if (_invites.Count == 0 || Playing()) return;
            foreach (var i in _invites) if (_shown.Add(i.Id)) _shell.Notify(i);
        }

        /// <summary>the notification or the page's button, each with its own invite</summary>
        public async Task Accept(string id, IFriendsFront front)
        {
            var invite = _invites.FirstOrDefault(i => i.Id == id);
            if (invite == null || invite.Expires < DateTime.UtcNow)
            {
                if (invite != null) Drop(invite);
                Message = "That invite expired: ask for a new one.";
                Changed();
                return;
            }
            if (invite.Room.Length == 0) JoinInvited(invite, front); else await Join(invite, front);
        }

        async Task Join(Invite invite, IFriendsFront front)
        {
            if (Data.List.FirstOrDefault(f => f.Code == invite.Code) is { Came: true } by) { by.Came = false; Save(); }
            bool known = Data.List.Any(f => f.Code == invite.Code);
            if (!known && !(await front.Ask(new FriendsAsk { Text = "This invite is from an address that is not in your friends. Joining shows it your IP address. Join?" })).Yes) return;
            Note("joining from an invite");
            if (await StartRoom(false, invite.Code, known ? invite.Name : "", invite.Room, front, invite.Expires, () => !known || Data.List.Any(f => f.Code == invite.Code), Instead("Close your game and join " + (known ? invite.Name : "this") + (known ? "'s lobby?" : " lobby?")))) Drop(invite);
        }

        string NameOf(string code) => Data.List.FirstOrDefault(f => f.Code == code)?.Name ?? "Someone not in your friends";

        public void ClipboardChanged()
        {
            if (!Data.SmartInvites) return;
            string text = _shell.ReadClipboard();
            var (kind, code, room, expires) = Friends.ReadInvite(text);
            if (kind == Friends.InviteKind.None && Friends.ReadRequest(text) is { Code.Length: > 0 } request) { Requested(request.Name, request.Code, request.Steam, request.Number); return; }
            if (kind == Friends.InviteKind.None && text.TrimStart().StartsWith("OpenSmash friend:"))
            {   // (a friend's code, from a chat: one press adds them)
                var card = Friends.ReadCard(text);
                if (card.Name.Length > 0 && card.Code.Length > 0) Requested(card.Name, card.Code, card.Steam, "");
                return;
            }
            if (kind != Friends.InviteKind.Good || room == Data.Key || code == MyCode() || Data.BlockedAddress(code)) return;
            Note("invite read from the clipboard");
            Offer(NameOf(code), code, room, expires);
        }

        /// <summary>JOIN COPIED INVITE (also with clipboard watching off), which takes a bare address too</summary>
        public async Task JoinCopied(IFriendsFront front, bool address = false)
        {
            if (_starting) return;
            void Say(string why) { Message = why; Changed(); }
            string text = _shell.ReadClipboard();
            var (kind, code, room, expires) = Friends.ReadInvite(text);
            switch (kind)
            {
                case Friends.InviteKind.Damaged: Say("That invite is incomplete or was changed: ask for a new one."); return;
                case Friends.InviteKind.Expired: Say("That invite expired: ask for a new one."); return;
                case Friends.InviteKind.Good:
                    if (room == Data.Key) { Say("That is your own invite."); return; }
                    await Join(_invites.FirstOrDefault(i => i.Code == code && i.Room == room) ?? new Invite("", NameOf(code), code, room, expires), front);
                    return;
            }
            code = address ? Friends.OnlyCode(text) : "";
            if (code.Length == 0) { Say(address ? "Copy your friend's invite, IP address or room code first." : "There is no OpenSmash invite on the clipboard."); return; }
            var known = Data.List.FirstOrDefault(f => f.Code == code);
            await StartRoom(false, code, known?.Name ?? "", RoomFor(known), front, null, () => known == null || Data.List.Contains(known) && known.Code == code, Instead("Close your game and join that lobby?"));
        }

        // JOIN without an invite: the room typed for the friend, else the .bat files' own
        string RoomFor(Friend? friend) => friend?.Room.Length > 0 ? friend.Room : Data.Room;

        // ---- lobbies

        string? DiscordWaits() => GameStart.DiscordJoin(_root, DateTime.UtcNow) is { } left
            ? "A Join pressed in Discord still waits for the game: it would go to the public lobby, not to your friend. Start the game once from OpenSmash's PLAY page to use it up, or try again in " + Math.Max(1, (int)Math.Ceiling(left.TotalMinutes)) + " min."
            : null;

        /// <summary>true once the game runs. until: the invite's end, needed for a private lobby's secret. still: false when
        /// what was asked for no longer holds (a friend removed or changed). over: the lobby running now, which this one takes
        /// the place of. It is closed last, when nothing is left to ask and nothing is known to stand in the way.</summary>
        async Task<bool> StartRoom(bool host, string code, string name, string room, IFriendsFront front, DateTime? until = null, Func<bool>? still = null, Replaced? over = null, bool classic = false, Func<Task<bool>>? confirm = null)
        {
            if (_starting) return false;
            bool Say(string why) { Message = why; Changed(); return false; }
            bool secret = !host && Friends.IsSecret(room), official = host && Data.Public;
            bool arena = host ? !official && !classic && GameStart.SupportsArena(Route) : Friends.Arena(room);
            string? No() => over == null && Playing() ? "Close the game first." : host ? null : Data.BlockedAddress(code) ? "That address belongs to someone you blocked."
                : secret && !(until > DateTime.UtcNow) ? "That invite expired: ask for a new one."
                : still?.Invoke() == false ? "That friend was changed or removed meanwhile: nothing was started." : DiscordWaits();
            // (asked again right before the game starts: a question can stay open for minutes. The launcher is busy for as long
            // as a public lobby's game runs, so not with that one still to be closed)
            string? NotNow() => _updating == "installing" ? "Friends is being updated: try again in a minute." : _modsBusy ? Mods.Name + " is still being prepared: try again when it is done." : (LauncherBusy() && !(over != null && (over.Whoever || _running == "public"))) || File.Exists(Path.Combine(_root, "config", "update-game-build.pending")) ? "OpenSmash is busy or its update is not finished. Try again in a moment."
                : !File.Exists(Path.Combine(_root, "build", "ssbu.exe")) ? "The game isn't built here yet."
                : arena && !GameStart.SupportsArena(Route) ? "Battle Arenas need the Friends 3.4 add-in. Ask the host to open a Classic Lobby."
                : host && Data.Public != official ? "Private or public was changed meanwhile: nothing was started."
                : official ? front.CanPublic ? null : "Public lobbies start from the launcher: press OPEN LAUNCHER and host on its FRIENDS tab, or MAKE PRIVATE."
                : Net.Result == "checking" && Playing() ? "Friends was started during this game and checks the netplay when it has ended: close the game, then host again."
                : Net.Result == "checking" ? "This version's netplay is still being checked. Try again in a moment."
                : Net.Result == "incompatible" ? "This OpenSmash version changed its netplay (" + Net.Why + "). Use the official Host / Join files until the add-on is updated." : null;
            bool asked = false, delay = false;   // (asked whether delay netcode will do; it will)
            string? Stop() => No() ?? NotNow() ?? (asked && !delay && RollbackOff() ? "Rollback was turned off in Settings meanwhile: nothing was started." : null);
            if (No() is { } no) return Say(no);
            _starting = true;
            bool? fighters = null; bool begun = false;
            try
            {
                // (however the join was asked for: an address that only another friend's PC gave is asked about first)
                if (!host && Data.List.FirstOrDefault(f => f.Code == code && f.By.Length > 0) is { } unsure && !await IsThem(unsure, false, front)) { Changed(); return false; }
                for (int i = 0; i < 100 && !official && Net.Result == "checking" && !Playing(); i++)
                {
                    if (i == 0) { Message = "Checking this version's netplay..."; Changed(); }
                    await Task.Delay(100);
                }
                if (Stop() is { } first) return Say(first);
                if (over is { Question.Length: > 0 } && !(await front.Ask(new FriendsAsk { Text = over.Question })).Yes) return false;
                if (RollbackOff() && !(delay = (await front.Ask(new FriendsAsk { Text = "Rollback is OFF in Settings > Online, so this match would use delay netcode. Start anyway?" })).Yes)) return false;
                asked = true;
                if (Stop() is { } before) return Say(before);
                if (official)
                {
                    if (over != null) { if (await CloseFor(over) is { Length: > 0 } open) return Say(open); over = null; }
                    if (Stop() is { } late) return Say(late);
                    // (the launcher's own online start. It says which game that is; one it did not name is never taken for this lobby)
                    _running = ""; _private = false; _ours = null; _lastMatch = ""; _agreed = false;
                    _startedAt = DateTime.UtcNow;
                    Message = "The launcher starts the public lobby...";
                    Changed();
                    var named = OfPid(await front.StartPublic());
                    GameId? its = null;   // (in its first moments Windows does not say yet which file a process is)
                    for (int i = 0; named != null && i < 50 && (its = GameId.Of(named)) == null && !Ended(named); i++) await Task.Delay(100);
                    if (_disposed || named == null || its == null || !its.In(_root) || its.Started < _startedAt.AddSeconds(-2))
                    {
                        named?.Dispose();
                        return Say("The launcher started no public lobby.");
                    }
                    _ours = its;
                    _running = "public";
                    Watch(named);
                    Data.LastHost = true; Data.LastClassic = false; Data.LastCode = ""; Data.LastRoom = "public"; Data.LastAt = DateTime.UtcNow;
                    Save(); Save();   // (twice: nor does .bak keep the secret of the lobby before)
                    Message = "Public lobby starting. In the game: Local Wireless > Create a Room.";
                    Changed();
                    return true;
                }
                if (host)
                {
                    if (Data.Ports) await OpenPorts(_ports.State is PortState.Off or PortState.None);
                    if (_ports.State is PortState.Off or PortState.None && !Data.RouterWarnOff && !GameStart.Ini(_root, "upnp_warn").Equals("off", StringComparison.OrdinalIgnoreCase))
                    {
                        Message = "Checking the router...";
                        Changed();
                        if (await Task.Run(PrivatePlay.LookAtRouter) == PrivatePlay.Router.None)
                        {
                            var (go, never) = await front.Ask(new FriendsAsk
                            {
                                Text = "The port could not be opened by itself.\n\nDid you forward UDP 39420 (and 39421) to this PC in your router? Then all is well: tick the box and host. If not, turn on UPnP in the router, or friends outside your network may not be able to join.",
                                Yes = "Host anyway", No = "Back", CanSilence = true,
                            });
                            if (!go) return Say("");
                            if (never) Data.RouterWarnOff = true;
                        }
                    }
                }
                else
                {
                    Message = "Looking for the host...";
                    Changed();
                    bool answers = false;
                    try { answers = await Task.Run(() => PrivatePlay.HostAnswersAsync(code)); } catch (SocketException) { }
                    if (!answers && !(await front.Ask(new FriendsAsk { Text = "The host does not answer.\n\nCheck the room code, and that the host's game is running.", Yes = "Join anyway", No = "Back" })).Yes) return Say("");
                }
                // (a game started, an update, a block, a removed friend, a Join in Discord or the invite's end while a question was open)
                if (Stop() is { } late1) return Say(late1);
                // (the host's mods for everyone, or none. An ordinary room has none either, as with the launcher's own Join; its public start does the same itself)
                bool mods = host ? Data.Mods : Friends.Modded(room);
                bool? newer = null;
                if (!mods && await AskModsOff(host, front) is { Length: > 0 } kept) return Say(kept);
                if (!mods && Stop() is { } late5) return Say(late5);
                if (confirm != null && (!await confirm() || Stop() != null)) return Say("That arena changed or did not answer. Check it again.");
                if (over != null)
                {   // (first what can fail or be answered with no: that leaves the open lobby as it is)
                    (string not, newer) = await ReadyMods(mods, front);
                    if (not.Length > 0) return Say(not);
                    if (host && Data.Mods != mods) return Say("The mods were switched meanwhile: nothing was started.");
                    if (Stop() is { } late3) return Say(late3);
                    if (await CloseFor(over) is { Length: > 0 } open) return Say(open);
                    over = null;
                    if (Stop() is { } late2) return Say("The lobby was closed. " + late2);
                }
                {
                    if (Mods.On(_root) is { } were && were != mods) fighters = were;
                    if (await UseMods(mods, front, newer) is { Length: > 0 } without) return Say(without);
                    if (!mods && await OwnModsOff() is { Length: > 0 } still2) return Say(still2);   // (last: turning HDR off puts the player's own mods back)
                    if (host && Data.Mods != mods) return Say("The mods were switched meanwhile: nothing was started.");
                    if (Stop() is { } late4) return Say(late4);
                }
                if (host) room = Data.LobbyKey(false, Data.Mods, arena);
                bool walks = GameStart.Walks(Route);
                var psi = GameStart.Prepare(_root, host, code, room, Route, host ? GameStart.HostRoute : secret ? GameStart.JoinRoute : GameStart.MenusRoute, _ports.State is PortState.Open or PortState.ByHand ? _ports.Address : "");
                if (host) { Data.KeyUsed = true; Save(); }   // (whatever happens from here on, no later lobby has this secret)
                _running = ""; _private = false; _ours = null; _lastMatch = ""; _agreed = false;
                Message = "Starting the game...";
                Changed();
                var (game, why) = await Launch(psi, host);
                if (game == null || GameId.Of(game) is not { } id)
                {   // (nothing is noted as played, and the invite stays)
                    if (host) { Data.Key = ""; Data.KeyUsed = false; Data.KeyGame = null; Data.KeyUntil = null; Save(); Save(); }
                    return Say(why.Length > 0 ? why : "The game closed as soon as it started. What it said is in build\\play.log.");
                }
                _ours = id;
                LeaveVoice();
                SetVoiceRoom(room);
                _private = true;
                _running = host ? "private" : "";
                if (host) Data.KeyGame = id;
                Watch(game);
                // (while it started, the host can have been blocked, removed or changed: what that took away is not written back)
                bool wanted = host || !Data.BlockedAddress(code) && still?.Invoke() != false;
                if (!host && wanted) Data.Seen(name.Length > 0 ? name : "Lobby " + code, code, "you joined their lobby", DateTime.UtcNow);
                if (wanted && (!secret || until > DateTime.UtcNow))
                {
                    Data.LastHost = host; Data.LastClassic = host && !arena; Data.LastCode = host ? "" : code; Data.LastRoom = host ? "private" : room; Data.LastUntil = secret ? until : null; Data.LastAt = DateTime.UtcNow;
                }
                Save(); Save();   // (twice: nor does .bak keep the secret of the lobby before)
                _entering = secret && wanted ? new Entering(code, room, id, until!.Value, Data.List.FirstOrDefault(f => f.Code == code)) : null;
                begun = true;
                _modsBack = null;   // (what this lobby is played with counts now)
                _startCount++;
                _shell.GameStarted(id.Pid);
                Message = !wanted ? "That friend was blocked, removed or changed while the game started. It still goes to their lobby: close the game if you don't want that."
                    : arena ? host ? "Battle Arenas: choose Create Arena. Leave visibility on Public. Only this private lobby sees it." : "Battle Arenas: choose Join Arena, then Public Arenas. Only this private lobby is listed."
                    : walks ? (host ? "Private lobby starting: the game opens its room by itself." : secret ? "Joining: the game goes to their room by itself." : "Joining: the game opens Local Wireless by itself. Pick the room there.") + " Your B button stops that."
                    : host ? "Private lobby starting. In the game: Local Wireless > Create a Room. Then send an invite." : "Joining: Local Wireless > Rooms List. No room? Ask for a new invite.";
                Changed();
                return true;
            }
            finally
            {
                if (!begun && fighters is { } before) { _modsBack ??= before; _modsTried = default; await PutBackMods(); }
                _starting = false;
            }
        }

        // The game is started when its own process, the child of this start's cmd.exe, runs and still does a second later. A
        // start that is slow (a virus scanner reads the game first) is waited for; one that fails is said so.
        async Task<(Process? Game, string Why)> Launch(ProcessStartInfo psi, bool host)
        {
            _startedAt = DateTime.UtcNow;
            Process cmd;
            try { cmd = GameStart.Start(_root, psi, host); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return (null, "Could not start the game: " + e.Message); }
            _log?.Dispose();
            _log = cmd;
            {
                Process? game = null;
                int parent = cmd.Id;
                var since = Stopwatch.StartNew();
                var alive = new Stopwatch();
                while (!_disposed)
                {
                    if (game is { HasExited: true }) { parent = game.Id; game.Dispose(); game = null; alive.Reset(); }   // (it may have started itself again)
                    if (game == null)
                    {
                        foreach (var p in GameId.Running())
                            if (game == null && GameId.ParentOf(p) == parent && GameId.Of(p) is { } id && id.Started > _startedAt.AddSeconds(-2)) { game = p; alive.Restart(); }
                            else p.Dispose();
                    }
                    if (game != null && alive.Elapsed > TimeSpan.FromSeconds(1)) return (game, "");
                    if (game == null && cmd.HasExited) return (null, "The game did not start, or closed at once. What it said is in build\\play.log.");
                    if (game == null && since.Elapsed > StartPatience)
                    {   // (this start's own cmd.exe and what it started: no game comes up after this was said to have failed)
                        try { cmd.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
                        return (null, "The game did not start within a minute.");
                    }
                    await Task.Delay(100);
                }
                game?.Dispose();
                return (null, "");
            }
        }

        // INVITE on a friend's row: host a private lobby if no game runs, copy the invite, then tell their companion.
        readonly Dictionary<string, long> _invitePressed = new();

        async Task InviteFriend(string name, IFriendsFront front)
        {
            var friend = Data.Find(name);
            if (friend == null) return;
            if (_invitePressed.TryGetValue(friend.Name, out long pressed) && Environment.TickCount64 - pressed < 2000) return;   // (a button pressed again and again is one invite)
            _invitePressed[friend.Name] = Environment.TickCount64;
            string code = friend.Code;
            bool Still() => Data.List.Contains(friend) && friend.Code == code && !Data.IsBlocked(friend.Name) && !Data.BlockedAddress(code);
            const string Gone = "That friend was removed, blocked or has another address now: nothing was sent.";
            if (!await StartOver()) return;
            if (!Still()) { Message = Gone; Changed(); return; }
            if (_running != "private" || !Playing())
            {   // (friends meet in the game's own arenas: an invite says so, and no game starts anew for it)
                Message = "Inviting " + friend.Name + "...";
                Changed();
                Note("inviting to an arena");
                _welcome[code] = DateTime.UtcNow + Friends.InviteLife;
                bool there = await Talk.Say(friend.Name, ComePlay);
                if (_disposed) return;
                Message = !there ? friend.Name + " did not get the invite: their PC does not answer. Try again when they are online."
                    : friend.Name + " is invited. " + (Here.Arena != 0 ? "They come into your arena."
                    : OpenArena(front) ? !Playing() ? "The game starts, and your arena opens by itself." : _way != null ? "Your arena opens by itself when you are back at the main menu." : "Your arena opens by itself."
                    : "Press PLAY, then open an arena: Online > Smash > Battle Arenas.");
                Note(there ? "arena invite: arrived" : "arena invite: not confirmed");
                Changed();
                return;
            }
            if (await LobbyInvite(front) is not { } lobby) { Changed(); return; }
            if (!Still()) { Message = Gone; Changed(); return; }
            bool copied = Copy(Friends.Invite(lobby.Code, lobby.Room, lobby.Until));
            string paste = (copied ? "Invite copied: paste it to them (Ctrl+V)." : "The invite could not be copied: press DISCORD or STEAM.") + HomeOnly(lobby.Code);
            Tick();
            if (_presence != null && Still() && AddressOf(code, _port) is { } to)
            {
                Message = paste + " Notifying " + friend.Name + "...";
                Changed();
                // (each repetition too: only while that very lobby runs and its invites have not ended)
                var host = Own();
                bool Open() => _running == "private" && _ours == host && Data.KeyUsed && Data.Key == lobby.Room && lobby.Until > DateTime.UtcNow && _game is { } g && !Ended(g);
                string got = await _presence.InviteAsync(to, lobby.Room, lobby.Until, () => Still() && Open());
                if (!Still()) { Message = "That friend was removed, blocked or has another address now: no more is sent."; Changed(); return; }
                if (got.Length == 0 && !Open()) { Message = "The lobby was closed or its invites have ended: no more is sent."; Changed(); return; }
                Note("direct invite sent: " + (got.Length > 0 ? "answered" : "not confirmed"));
                Message = paste + " " + got switch
                {
                    Presence.Shown => friend.Name + "'s PC received it.",
                    Presence.Waiting => friend.Name + " is in a game, and was told there.",
                    Presence.Again => friend.Name + "'s PC has it already.",
                    Presence.Limited => friend.Name + "'s PC did not show it: another invite of yours came just before.",
                    Presence.Expired => friend.Name + "'s PC takes it as expired: check both PCs' clocks.",
                    _ => "Delivery to " + friend.Name + "'s PC is not confirmed.",
                };
            }
            else Message = paste;
            Changed();
        }

        static string HomeOnly(string code) => PrivatePlay.ReadRoomCode(code, out var ip, out _) && ip != null && !PrivatePlay.Reachable(ip.ToString())
            ? " Your router did not open the port, so it works on your home network only." : "";

        // The running private lobby's invite, from what its own game says. Null, with the reason in Message, when there is none.
        // An invite asked for while the lobby is still starting goes out when it runs.
        async Task<bool> StartOver()
        {
            for (int i = 0; i < 900 && _starting && !_disposed; i++) await Task.Delay(100);
            return !_starting && !_disposed;
        }

        async Task<(string Code, string Room, DateTime Until)?> LobbyInvite(IFriendsFront front)
        {
            if (!await StartOver()) return null;
            string code = "";
            for (int i = 0; ; i++)   // (the game writes it a few seconds after it starts)
            {
                if (_running != "private" || !Playing()) { Message = "No private lobby is running from here: host one first, then send the invite."; return null; }
                if (Hosts(out code) && code.Length > 0) break;
                if (i == 40) { Message = "The game gave no room code yet, so nothing was sent. Try again in a moment."; return null; }
                if (i == 0) { Message = "Getting your room code..."; Changed(); }
                await Task.Delay(500);
            }
            // (one end for every invite to this lobby, however it is sent; its host inviting again after that gives it a new one: nobody is thrown out)
            if (Data.KeyUntil is not { } until || until <= DateTime.UtcNow) { Data.KeyUntil = until = Friends.NewEnd(); Save(); }
            return (code, Data.Key, until);
        }

        bool Copy(string text)
        {
            try { _shell.CopyPrivate(text); return true; }
            catch (System.Runtime.InteropServices.ExternalException) { return false; }
        }

        async Task InviteBy(string url, string app, IFriendsFront front)
        {
            string text;
            if (Playing() && _running == "public") text = "I'm hosting a public room on OpenSmash: open PLAY, then Local Wireless > Rooms List.";
            else if (await LobbyInvite(front) is { } lobby) text = Friends.Invite(lobby.Code, lobby.Room, lobby.Until);
            else return;
            if (!Copy(text)) { Message = "The clipboard is busy: try again."; return; }
            try { if (url.Length > 0) _shell.Open(url); Message = $"Invite copied. Paste it to your friend in {app}."; }
            catch (System.ComponentModel.Win32Exception e) { Message = $"Invite copied, but {app} did not open: {e.Message}"; }
        }

        async Task<bool> Rehost(IFriendsFront front, string why)
        {
            bool Say(string what) { Message = what; Changed(); return false; }
            if (_starting) return false;
            var target = Own();
            if (target == null && Playing()) return Say(NotOurs);
            if (AnotherThan(target)) return Say(AnotherToo);
            if (target != null && Data.Public && _running == "public") return Say("The running lobby is public already.");
            return await StartRoom(true, "", "", "", front, over: new Replaced(target, why));
        }

        const string AnotherToo = "Another game is open as well, so the next lobby could not start. Nothing was closed: close that game first.";
        static bool AnotherThan(GameId? target)
        {
            bool other = false;
            foreach (var p in GameId.Running()) using (p) other |= !Ended(p) && GameId.Of(p) != target;
            return other;
        }

        /// <summary>Whoever: also a game that was not started from here (the launcher's PLAY)</summary>
        sealed record Replaced(GameId? Target, string Question) { public bool Whoever { get; init; } }
        const string NotOurs = "The running game is not the lobby started from here, so it is left alone. Close it yourself, then host again.";

        // The lobby that another one takes the place of: "" once it is closed, else why it is not.
        async Task<string> CloseFor(Replaced over)
        {
            bool open = _running == "public" || over.Whoever && LauncherBusy();
            if (over.Target?.Find() is { } game)
                using (game)
                {   // (looked up again: the same process, file and start as before the question)
                    if (over.Whoever ? GameId.Of(game) != over.Target : Own() != over.Target) return NotOurs;
                    if (AnotherThan(over.Target)) return AnotherToo;
                    Message = "Closing the lobby...";
                    Changed();
                    over.Target.AskToClose();
                    for (int i = 0; i < 100 && !game.HasExited; i++) await Task.Delay(100);
                    if (!game.HasExited) return "The game did not close. Close it, then host again.";
                    await LookAtProof(game);
                }
            if (GameStart.Running()) return NotOurs;
            if (_wasPlaying) GameEnded();
            for (int i = 0; open && i < 450 && LauncherBusy(); i++) await Task.Delay(100);   // (it sends off its report, then closes)
            return "";
        }

        static bool Ended(Process p)
        {
            try { return p.HasExited; }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return true; }
        }

        /// <summary>it is certain that this process is over: its number is nobody's, or another's by now</summary>
        static bool Gone(GameId? game)
        {
            using var p = OfPid(game?.Pid ?? 0);
            return p == null || Ended(p) || GameId.Of(p) is { } now && now != game;
        }

        static Process? OfPid(int pid)
        {
            try { return pid > 0 ? Process.GetProcessById(pid) : null; }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; }
        }

        // Which friends' lobbies answer now.
        async Task AskHosting()
        {
            if (Playing()) return;   // (no probes during a match)
            if (!Data.Online) { _hosting.Clear(); return; }   // (switched off: nobody is asked)
            bool Wanted(string c) => !_disposed && !_playing && Data.Online && Data.List.Any(f => f.Code == c && f.By.Length == 0) && !Data.BlockedAddress(c);
            var codes = Data.List.Select(f => f.Code).Where(c => c.Length > 0 && Wanted(c)).Distinct().ToList();
            foreach (var c in codes) _hosting[c] = null;
            Changed();
            await Task.WhenAll(codes.Select(async c =>
            {
                var times = new List<long>();
                try
                {
                    for (int i = 0; i < Probes && Wanted(c); i++)
                    {
                        var watch = Stopwatch.StartNew();
                        if (await Task.Run(() => PrivatePlay.HostAnswersAsync(c, 1, 800))) times.Add(watch.ElapsedMilliseconds);
                        else if (i == 1 && times.Count == 0) break;   // (nobody there)
                    }
                }
                catch (Exception e) when (e is SocketException or ArgumentException) { }
                if (!Wanted(c)) { _hosting.Remove(c); return; }
                if (times.Count > 0) _links[c] = ((int)times.OrderBy(t => t).ElementAt(times.Count / 2), (Probes - times.Count) * 100 / Probes);
                _hosting[c] = times.Count > 0;
                _asked[c] = DateTime.UtcNow;
                Changed();
            }));
        }

        // ---- what the pages ask

        public async Task Do(FriendsCommand c, IFriendsFront front)
        {
            Message = "";
            var friend = Data.Find(c.Name);
            // (what the page showed when it was pressed: the friend's address, or private / public)
            if (c.Op is "voiceauto" or "groupjoin" or "groupleave" or "groupmute" or "groupunmute" && VoiceChanged(c)
                || c.Op is "join" or "invite" or "say" && c.Code.Length > 0 && friend?.Code != (c.Code == FriendsCommand.NoCode ? "" : c.Code)
                || c.Op is "host" or "rehost" or "visibility" && c.Note.Length > 0 && c.Note != (Data.Public ? "public" : "private")
                || c.Op == "block" && c.Code.Length > 0 && Data.History.FirstOrDefault(h => h.Name == c.Name)?.Code != c.Code
                || c.Op == "again" && c.Id.Length > 0 && c.Id != Data.LastAt.Ticks.ToString()
                || c.Op == "again" && c.Note.Length > 0 && c.Note != (!Data.LastHost ? "rejoin" : Data.Public ? "public" : "private"))
            {
                Message = "That changed just now, so nothing was done. Look again, then press it.";
                Changed();
                return;
            }
            var whom = c.Op is "join" or "invite" or "say" or "call" or "answercall" ? friend
                : c.Op == "accept" && _invites.FirstOrDefault(i => i.Id == c.Id) is { } from ? Data.List.FirstOrDefault(f => f.Code == from.Code) : null;
            if (!await IsThem(whom, c.Op is "say" or "call" or "answercall" && Playing(), front)) { Changed(); return; }
            switch (c.Op)
            {
                case "groupjoin": case "groupleave": case "groupmute": case "groupunmute": VoiceCommand(c); break;
                case "voiceauto": SwitchVoice(c.Yes); break;
                case "funny": Data.VoiceTune = (VoiceTune.Read(Data.VoiceTune) is { } vt ? vt with { Funny = vt.Funny == VoiceFx.All ? VoiceFx.Off : vt.Funny + 1 } : new VoiceTune()).ToString(); Save(); _shell.Retuned(); break;
                case "guide": Data.GuideSeen = Data.LogsTold = Data.SmartInvitesAsked = true; if (!FindsAsked && _self.Id != 0) FindSteam(c.Yes); Save(); _shell.Listen(Data.SmartInvites); break;   // (its last page says what is on, with a switch for each)
                case "logs": SwitchLogs(); break;
                case "logstold": Data.LogsTold = true; Save(); break;
                case "alreadyruns": Message = "OpenSmash runs already: its window is in front."; break;
                case "openlobby": Data.OpenLobby = !Data.OpenLobby; Save(); Message = Data.OpenLobby ? "Friends can join your private lobby from their list, without an invite." : "Friends need an invite for your private lobby."; break;
                case "discordcard": Data.Discord = !Data.Discord; Save(); TendDiscord(); Message = Data.Discord ? "Discord shows your private lobbies. Whoever asks there to join waits for your yes." : "Discord shows nothing of your private lobbies."; break;
                case "discordmic": Data.DiscordMic = c.Note is DiscordMute.Ask or DiscordMute.Auto or DiscordMute.Off ? c.Note : Data.DiscordMic switch { DiscordMute.Ask => DiscordMute.Auto, DiscordMute.Auto => DiscordMute.Off, _ => DiscordMute.Ask }; Save(); break;
                case "discordyes": case "discordno": AnswerDiscord(c.Id, c.Op == "discordyes"); break;
                case "tune": case "tunebest": case "tunescan": await DoTune(c); break;
                case "enter": ReadTune(); if (_steam == null || c.Yes) ReadSteam(); if (!Playing()) ReadLogs(); _ = AskHosting(); break;
                case "save": SaveFriend(c); break;
                case "befriend": Befriend(c.Name, c.Code, c.Id); break;
                case "refuse": Refuse(c.Code, c.Id); break;
                case "mine":
                    if (MyCode().Length == 0) await SeeSelf(true);
                    string card = MyCode();
                    Message = card.Length == 0 ? "No internet right now. Check your connection, then try again." : Copy(Friends.Card(MyName(), card, _self.Id)) ? "Your friend code is copied. It holds your IP address: give it to friends only. Who adds you is asked about here." : "The clipboard is busy: try again.";
                    break;
                case "picture": ChoosePicture(c.Pixels); break;
                case "reports":
                    if (friend == null) break;
                    if (c.Yes && (friend.By.Length > 0 || c.Code != friend.Code)) Message = "The address of " + friend.Name + " changed just now: no reports go to them. REPORTS on their row turns it on.";   // (a yes is for the one who was asked about)
                    else Sends(friend, c.Yes);
                    break;
                case "report": if (friend != null) await ShowReport(friend, front); break;
                case "bugform": _shell.WriteBug(""); break;
                case "bug": { var (kept, why) = await KeepBugAsync(new BugDraft { Text = c.Note }); Message = kept ? BugGoes() : why; break; }
                case "reportcopy": await CopyReport(c.Note); break;
                case "voice": _shell.OpenVoice(); break;
                case "fixsteam": _shell.FixSteam(); break;
                case "keepnow": case "goback":
                    if (Playing() || _starting || LauncherBusy()) { Message = "Close the game first."; break; }
                    _shell.KeepReopen(c.Op == "goback"); break;
                case "near": { var tune = VoiceTune.Read(Data.VoiceTune); Data.VoiceTune = (tune with { Near = tune.Near == 0 ? 1 : 0 }).ToString(); Save(); _shell.Retuned(); break; }
                case "notnow": if (_invites.FirstOrDefault(i => i.Id == c.Id) is { } unwanted) Decline(unwanted); else Message = "That invite is over."; break;
                case "mic":   // (the quick menu's: also before anybody is there to hear it)
                    Data.LobbyMuted = !c.Yes;
                    if (c.Yes) Data.AutoVoice = Data.VoiceSet = true;
                    if (Group is { } room) room.Muted = !c.Yes;
                    _shell.SetLobbyMicrophoneMuted(!c.Yes);
                    Save();
                    break;
                case "voiceset": Data.Microphone = c.Name; Data.Speakers = c.Old; Data.VoiceTune = VoiceTune.Read(c.Note).ToString(); Save(); break;
                case "collect": SwitchCollect(); Tick(); break;
                case "favorite": if (friend != null) { friend.Favorite = !friend.Favorite; Save(); } break;
                case "remove": if (friend != null) { NotAgain(friend); Talk.Forget(friend.Name); _shell.CloseChat(friend.Name); _shell.EndReport(friend.Name); Data.List.Remove(friend); _coming.Remove(friend); TidyReports(); Release(friend.Code); TidyPictures(); Save(); Save(); Tick(); } break;
                case "block":
                    if (c.Name.Length == 0) break;
                    if (friend != null) { NotAgain(friend); _kart.Forget(friend.Code); ForgetTennis(friend.Code); }
                    Talk.Forget(friend?.Name ?? c.Name);
                    _shell.CloseChat(friend?.Name ?? c.Name);
                    Data.Block(c.Name, Data.History.FirstOrDefault(h => h.Name == c.Name)?.Code ?? "");   // (and the friend's address, when that is another)
                    foreach (var i in _invites.Where(i => i.Name == c.Name || Data.BlockedAddress(i.Code)).ToList()) Drop(i);
                    TidyReports();
                    Save(); Save();   // (twice: nor does .bak keep what the block took away)
                    Tick();
                    if (Playing() && _running == "private") Message = c.Name + " is blocked, but whoever has the running lobby's invite can still join it. Host a new one to keep them out.";
                    break;
                case "unblock": Data.Unblock(c.Name); Save(); break;
                case "forget": Data.History.RemoveAll(h => h.Name == c.Name); Save(); break;
                case "online": Data.Online = !Data.Online; Save(); Tick(); break;
                case "ports": Data.Ports = !Data.Ports; Save(); await OpenPorts(true); Message = Data.Ports ? PortsSay() : "The ports opened by Friends are closed again. Your router's own rules are untouched."; break;
                case "kartjoin": if (friend != null) HopKart(friend); break;
                case "kartnotes": Data.KartNotes = !Data.KartNotes; Save(); break;
                case "onlinenotes": Data.OnlineNotes = !Data.OnlineNotes; Save(); Message = Data.OnlineNotes ? "You are told when a friend comes online." : "You are not told when a friend comes online."; break;
                case "soundtest": _shell.TrySounds(); break;
                case "tellgame": Data.TellGame = !Data.TellGame; Save(); Tick(); Message = Data.TellGame ? "Friends see which game you play on Steam." : "Friends only see that you are online, not what you play."; break;
                case "sound": Data.Sound = !Data.Sound; Save(); Message = Data.Sound ? "Notifications play a sound (never during a match)." : "Notifications are silent."; break;
                case "gamechat": Data.GameChat = !Data.GameChat; Save(); Message = Data.GameChat ? "Messages show over the game." : "During a match messages wait until it is over."; break;
                case "chat": if (friend != null) _shell.OpenChat(friend.Name); break;
                case "groupchat": _shell.OpenGroupChat(); break;
                case "say": if (friend != null) await Talk.Say(friend.Name, c.Note); break;
                case "call":
                    if (friend == null) break;
                    if (Talk.State == CallState.Ringing && Talk.With == friend.Name) Talk.Accept();   // (they called at the same moment)
                    else { await Talk.Call(friend.Name); if (Talk.Message.Length > 0) Message = Talk.Message; }
                    break;
                // (both name the call they are for: by now it can be another one, with somebody else)
                case "answercall": if (Talk.State == CallState.Ringing && Talk.With == c.Name && Talk.Number == c.Id) Talk.Accept(); else Message = "That call is over."; break;
                case "hang": if (Talk.With == c.Name && Talk.Number == c.Id) Talk.Hang(); break;
                case "tray": Data.Tray = !Data.Tray; Save(); Message = Data.Tray ? "Closing OpenSmash keeps Friends in the notification area, so invites still arrive." : "Closing OpenSmash closes Friends too."; break;
                case "clip":
                    Data.SmartInvites = !Data.SmartInvites; Data.SmartInvitesAsked = true; Save(); _shell.Listen(Data.SmartInvites);
                    Message = Data.SmartInvites ? "Copying an OpenSmash invite offers to join it. Other text is not kept." : "Clipboard not watched.";
                    break;
                case "clipasked": Data.SmartInvites = c.Yes; Data.SmartInvitesAsked = true; Save(); _shell.Listen(c.Yes); break;
                case "visibility":
                    Data.Public = !Data.Public; Save();
                    if (Playing()) Message = "This applies to your next lobby. To change the running one, close the game and host again (players are disconnected).";
                    break;
                case "classic":
                    if (Data.Public) { Message = "Switch to private before opening a Classic Lobby."; break; }
                    await StartRoom(true, "", "", "", front, over: Instead("Close this game and open a Classic Lobby for 3.3? Everyone in this lobby will disconnect."), classic: true);
                    break;
                case "host": await StartRoom(true, "", "", "", front, over: _running == "private" ? null : Instead("Close this game and open a private lobby?")); break;
                case "join": if (friend != null) await JoinFriend(friend, front, c.Note is "watch" or "arenawatch", c.Note is "arena" or "arenawatch"); break;
                case "again":
                    if (Data.LastRoom.Length == 0) break;
                    if (Data.LastEnded) { Data.ForgetLast(); Save(); Save(); Message = "That lobby's invite expired: ask for a new one."; break; }
                    string last = Data.LastCode;
                    long revision = Data.LastAt.Ticks;
                    await StartRoom(Data.LastHost, last, Data.List.FirstOrDefault(f => f.Code == last)?.Name ?? "", Data.LastRoom, front, Data.LastUntil, () => Data.LastCode == last && Data.LastAt.Ticks == revision, Instead("Close this game and go to that lobby?"), classic: Data.LastHost && !Data.Public && Data.LastClassic);
                    break;
                case "rehost": await Rehost(front, "Close the running game and host a new " + (Data.Public ? "PUBLIC" : "PRIVATE") + " lobby? Everyone in the current one is disconnected."); break;
                case "invite": await InviteFriend(c.Name, front); break;
                case "accept": await Accept(c.Id, front); break;
                case "paste": await JoinCopied(front, true); break;
                case "test": await TestNetwork(); break;
                case "copyinvite": await InviteBy("", "a chat", front); break;
                case "discord": await InviteBy("discord://", "Discord", front); break;
                case "steam": if (c.SteamId != 0) await InviteBy("steam://friends/message/" + c.SteamId, "the Steam chat with " + c.Name + " (Ctrl+V, Enter)", front); break;
                case "steamcard":
                    if (c.SteamId == 0) break;
                    if (MyCode().Length == 0) await SeeSelf(true);
                    string own = MyCode();
                    if (own.Length == 0) { Message = "No internet right now. Check your connection, then press Add again."; break; }
                    if (Data.List.FirstOrDefault(f => f.SteamId == c.SteamId) is not { } asked || MyName() is not { Length: > 0 } called) break;
                    if (asked.Sent.Length == 0) { asked.Sent = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)); Save(); }   // (the same one until it is answered: an earlier message counts too)
                    if (!Copy(Friends.Request(called, own, _self.Id, asked.Sent, FriendsUrl()))) { Message = "The clipboard is busy: try again."; break; }
                    SteamPage("steam://friends/message/" + c.SteamId, "Now paste it in the chat with " + asked.Name + ": Ctrl+V, then Enter.");
                    break;
                case "steamadd": if (Account(c.SteamId)) SteamPage("steam://friends/add/" + c.SteamId, "Steam sends " + c.Name + " your friend request."); break;
                case "mods": await SwitchMods(front); break;
                case "arenamods": await HostArenaMods(front, c.Yes); break;
                case "update": await UpdateButton(front, c.Note == "now" && _release != null); break;   // (one press where it says what happens)
                case "updatenow": case "updatelater":   // (a notification is for one package: by now it can be another)
                    if (c.Id.Length > 0 && _release?.Sha256 != c.Id) { Message = "That version of Friends is not the newest any more: press UPDATE to look again."; break; }
                    if (c.Op == "updatenow") await UpdateButton(front, true); else if (_release is { } rl) Later(rl);
                    break;
                case "autoupdate":
                    Data.AutoUpdate = !Data.AutoUpdate; Save();
                    Message = Data.AutoUpdate ? "New versions of Friends are loaded and installed by themselves, when OpenSmash is closed." : "New versions are only shown: UPDATE installs one.";
                    break;
                case "autocovers":
                    Data.AutoCovers = !Data.AutoCovers; Save();
                    Message = Data.AutoCovers ? "Missing game covers are looked up online, by title only." : "Missing game covers are not looked up online.";
                    break;
                case "steamfind":
                    if (c.SteamId != 0 && c.SteamId != _self.Id) { Message = Changed0; break; }
                    FindSteam(!Finds);
                    if (!Finds) _knows.Clear(); else _knowTold.Clear();
                    Message = Finds ? "Steam friends who play with this add-on are added by themselves, once a friend of both of you is online. For that, friends who are on your Steam list are told whose accounts are on it." : "Nobody is added by themselves, and nobody is told who is on your Steam list.";
                    break;
                case "steamasked": if (c.SteamId == _self.Id) FindSteam(c.Yes); break;   // (a question from before another account signed in: asked anew)
                case "export": Message = !Copy(Data.Export(c.Yes)) ? "The clipboard is busy: try again." : c.Yes ? "List copied with addresses: keep it private." : "Names copied."; break;
                case "import":
                    int added = Data.Import(_shell.ReadClipboard());
                    if (added < 0) Message = "Copy a friends list first (COPY LIST on the other PC).";
                    else { Save(); Message = $"Added {added}."; Tick(); _ = AskHosting(); }
                    break;
            }
            Changed();
        }

        // (their account and their address: neither asks nor comes back by itself. ADD FRIEND by this player takes both back)
        void NotAgain(Friend f) { NotFrom(f.Code); if (f.SteamId != 0 && !Data.NoAuto.Contains(f.SteamId)) Data.NoAuto.Add(f.SteamId); }

        void SaveFriend(FriendsCommand c)
        {
            string name = new string(c.Name.Where(x => !char.IsControl(x)).ToArray()).Trim();
            if (name.Length is 0 or > 32) return;
            var editing = c.Old.Length > 0 ? Data.Find(c.Old) : null;
            if (c.Old.Length > 0 && editing == null) { Message = "That friend was removed or blocked meanwhile: nothing was saved."; return; }
            if (Data.IsBlocked(name)) { Message = name + " is blocked: press UNBLOCK on the BLOCKED tab first."; return; }
            if (Data.Find(name) is { } other && other != editing) { Message = "You already have a friend with that name."; return; }
            if (c.Id.Length > 0 && !_askers.Values.Any(a => a.Id == c.Id)) { Message = Changed0; return; }   // (it was about somebody who says something else by now)
            var f = editing;
            if (f == null) Data.List.Add(f = new Friend());
            string before = f.Code, called = f.Name;
            f.Name = name;
            if (c.SteamId != 0 && !c.Claim && c.SteamId != f.SteamId) { f.SteamId = c.SteamId; f.Claimed = false; Data.NoAuto.Remove(c.SteamId); }
            if (f.SteamId != 0 && !(f.Claimed && called == name)) f.Named = SteamName(f.SteamId) is { Length: > 0 } steam ? steam != name : f.Named || called.Length > 0 && called != name;   // (another name than Steam's stays)
            if (called.Length > 0 && called != name) { if (f.Plays.Length == 0) f.Plays = called; Renamed(called, name); }
            f.Code = Friends.CodeOf(c.Code);
            if (f.Code != before) { ResetTennis(f, before); f.By = ""; f.Theirs = ""; f.KnownAs = ""; if (f.Claimed) { f.SteamId = 0; f.Claimed = false; } Release(before); NoReports(f); }
            if (c.Claim && Link(f, c.SteamId, false)) f.Named = SteamName(f.SteamId) is { Length: > 0 } card && card != name;   // (a friend code's account: asked about when their PC says it too)
            if (c.Id.Length > 0 && _askers.Values.FirstOrDefault(a => a.Id == c.Id && a.Code == f.Code && a.Kind == "new") is { Steam: not 0 } q && Link(f, q.Steam, false)) Data.NoAuto.Remove(q.Steam);   // (ADD FRIEND on somebody who asked: with the account they name, which is asked about by itself when their PC says it too)
            if (f.Code.Length > 0) { Data.Refused.Remove(f.Code); _shell.EndAsk(f.Code); if (_numbers.Remove(f.Code, out var number)) f.Answer = number; }
            f.Note = c.Note.Length > 80 ? c.Note[..80] : c.Note;
            f.Room = Friends.CleanRoom(c.Room);
            Save();
            Tick();
            _ = AskHosting();
        }

        async Task TestNetwork()
        {
            Message = "Testing your router...";
            Changed();
            if (Data.Ports) { await OpenPorts(true); Message = PortsSay(); return; }
            Message = await Task.Run(PrivatePlay.LookAtRouter) switch
            {
                PrivatePlay.Router.Open => "UDP 39420 is open to this PC: friends should be able to join you.",
                PrivatePlay.Router.Ready => "Your router can open ports (UPnP): the game asks it for UDP 39420 when you host. Nothing was changed.",
                _ => "No router with UPnP answered. Friends may still get in; if not, turn on UPnP or forward UDP 39420 to this PC.",
            };
        }

        string PortsSay() => _ports.State switch
        {
            PortState.Open => "UDP 39420 and 39421 are open to this PC: friends can join, message and call you.",
            PortState.ByHand => "Your router already uses these ports by a rule of its own. If that rule is for this PC, all is well.",
            PortState.Taken => "Another device in your network has UDP 39420 or 39421 in the router: close it there, or friends may not reach you.",
            PortState.Shared => "The ports are open, but your internet provider shares your address with others: friends may not reach you. Let the friend host, or ask the provider for a public address.",
            _ => "No router answered that opens ports by itself. If you forwarded UDP 39420 and 39421 to this PC yourself, all is well; if not, turn on UPnP in the router.",
        };

        public void Dispose()
        {
            LeaveVoice();
            Talk.Hang();
            _disposed = true;
            _net?.Cancel();
            if (!Task.Run(_ports.Dispose).Wait(6000)) { }   // (what stays open ends by itself within two hours; one without an end is written down, and closed at the next start)
            _discord?.Dispose();
            _presence?.Dispose();
            _game?.Dispose();   // (the handles only: the game goes on)
            _startedTennis?.Dispose();
            _log?.Dispose();
        }
    }
}
