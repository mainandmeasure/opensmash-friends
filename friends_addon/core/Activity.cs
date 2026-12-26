// SPDX-License-Identifier: GPL-3.0-or-later
// What friends do now, for the list: Smash and the other game from their own Friends, else what Steam's friends window shows on
// this PC. And the name and picture of a game, from Steam's shop: only the game's number is asked for, once for each game.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public sealed partial class Engine
    {
        internal readonly record struct Live(int State, uint App, int Kind);
        Dictionary<ulong, Live>? _live;   // null: Steam does not run here, or was not asked yet
        DateTime _liveAt;
        bool _liveBusy;
        GameNames? _names;
        readonly Dictionary<string, (string What, DateTime Since)> _doing = new();   // by friend; Since is empty when it had begun before this was looked at
        static readonly TimeSpan LiveOld = TimeSpan.FromMinutes(3);

        internal static Dictionary<ulong, Live> ReadLive(string said)
        {
            var all = new Dictionary<ulong, Live>();
            foreach (var line in said.Split('\n').Skip(1))
                if (line.Trim().Split(' ') is [var id, var state, var app, var kind] && ulong.TryParse(id, out ulong who) && int.TryParse(state, out int how) && uint.TryParse(app, out uint which) && int.TryParse(kind, out int of)) all[who] = new(how, which, of);
            return all;
        }

        /// <summary>asks Steam, when somebody looks at the list; beside a game only when its menu of friends is open</summary>
        async void LookAtSteam()
        {
            if (_liveBusy || _disposed || DateTime.UtcNow - _liveAt < TimeSpan.FromSeconds(12) || !Data.List.Any(f => f.SteamId != 0) || !_shell.ListSeen()) return;
            _liveBusy = true;
            _liveAt = DateTime.UtcNow;
            try
            {
                string? said = await _shell.SteamSays();
                if (_disposed) return;
                _live = said == null ? null : ReadLive(said);
                _names ??= new GameNames(Path.Combine(_dir, "steam"));
                if (_live != null && !_playing)
                    foreach (uint app in Data.List.Select(f => LiveOf(f)).Where(l => l is { Kind: 0, App: not 0 }).Select(l => l.App).Distinct())
                        if (await _names.Fetch(app) && _disposed) return;
                Changed();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            finally { _liveBusy = false; }
        }

        Live LiveOf(Friend f) => _live != null && DateTime.UtcNow - _liveAt < LiveOld && !f.Claimed && f.SteamId != 0 && _live.TryGetValue(f.SteamId, out var l) ? l : default;

        /// <summary>where a friend stands in the list, and what is written under the name</summary>
        (int Place, string Doing, string Game, string Art) Doing(Friend f)
        {
            string says = f.Code.Length > 0 && _presence != null && AddressOf(f.Code, _port) is { } to ? _presence.StateOf(to.Address) : "";
            const string smash = "Super Smash Bros. Ultimate";
            if (says == "hosting" || f.Code.Length > 0 && IsHosting(f.Code)) return (0, "Hosting a lobby" + (_links.TryGetValue(f.Code, out var l) ? $"  ·  {l.Ping} ms" : ""), smash, "");
            if (says == "playing") return (0, InArena(f.Code) ? "In a Battle Arena" : "In a match", smash, "");
            if (Data.Online && f.By.Length == 0 && _kart.State(f.Code).Plays) return (0, "In Mario Kart", "", "");
            if (Data.Online && f.By.Length == 0 && _tennis.State(f.Code).Plays) return (0, "In Mario Tennis Fever", "Mario Tennis Fever", "");
            var live = LiveOf(f);
            string told = f.Code.Length > 0 ? GameOf(f.Code) : "", shop = live is { App: not 0, Kind: 0 } ? _names?.Name(live.App) ?? "" : "";
            string art = live is { App: not 0, Kind: 0 } && (told.Length == 0 || string.Equals(told, shop, StringComparison.OrdinalIgnoreCase)) ? _names?.Art(live.App) ?? "" : "";
            if (told.Length > 0 || live.App != 0) return (0, "", told.Length > 0 ? told : shop.Length > 0 ? shop : "Playing a game", art);
            if (says == "idle") return IsAway(f.Code) ? (2, "Away  ·  Zzz", "", "") : (1, "Online", "", "");
            return live.State switch { 1 or 5 or 6 => (1, "Online on Steam", "", ""), 2 => (1, "Busy on Steam", "", ""), 3 or 4 => (2, "Away on Steam  ·  Zzz", "", ""), _ => (3, "Offline", "", "") };
        }

        /// <summary>how long, as far as this PC has seen it begin</summary>
        DateTime Since(string friend, string what)
        {
            if (!_doing.TryGetValue(friend, out var was)) { _doing[friend] = (what, default); return default; }
            if (was.What != what) _doing[friend] = was = (what, what.Length > 0 ? DateTime.UtcNow : default);
            return was.Since;
        }
    }

    /// <summary>names and pictures of Steam's games, kept on this PC</summary>
    sealed class GameNames
    {
        readonly string _dir, _shop;
        readonly Dictionary<uint, (string Name, string Art)> _known = new();
        readonly Dictionary<uint, DateTime> _tried = new();
        static readonly string[] Pictures = { ".steamstatic.com", ".steampowered.com" };

        public GameNames(string dir)
        {
            _dir = dir;
            // (tests: a server of their own; one without it asks nobody)
            _shop = Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_SHOP") ?? (Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_STEAM") is { Length: > 0 } ? "" : "https://store.steampowered.com/");
        }

        public string Name(uint app) => Kept(app).Name;
        public string Art(uint app) => Kept(app).Art;

        (string Name, string Art) Kept(uint app)
        {
            if (_known.TryGetValue(app, out var k)) return k;
            string name = Path.Combine(_dir, app + ".txt"), art = Path.Combine(_dir, app + ".jpg");
            try { if (File.Exists(name) && new FileInfo(name).Length < 1000) k = (SteamGame.Tidy(File.ReadAllText(name)), File.Exists(art) ? art : ""); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return _known[app] = (k.Name ?? "", k.Art ?? "");
        }

        /// <summary>asks for a game that is not known here; false when nothing was to be done</summary>
        public async Task<bool> Fetch(uint app)
        {
            if (_shop.Length == 0 || Kept(app) is { Name.Length: > 0, Art.Length: > 0 } || _tried.TryGetValue(app, out var at) && DateTime.UtcNow - at < TimeSpan.FromHours(6)) return false;
            _tried[app] = DateTime.UtcNow;
            try
            {
                using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 2 << 20 };
                using var json = JsonDocument.Parse(await http.GetStringAsync(_shop + "api/appdetails?filters=basic&l=english&appids=" + app));
                if (!json.RootElement.TryGetProperty(app.ToString(), out var it) || !it.TryGetProperty("data", out var data) || !data.TryGetProperty("name", out var said)) return true;
                string name = SteamGame.Tidy(said.GetString() ?? "");
                if (name.Length == 0) return true;
                Directory.CreateDirectory(_dir);
                await File.WriteAllTextAsync(Path.Combine(_dir, app + ".txt"), name);
                if (data.TryGetProperty("header_image", out var where) && Uri.TryCreate(where.GetString(), UriKind.Absolute, out var url)
                    && (url.Scheme == "https" && Pictures.Any(p => url.Host.EndsWith(p, StringComparison.OrdinalIgnoreCase)) || _shop.StartsWith("http://127.0.0.1") && url.Host == "127.0.0.1"))
                {
                    var bytes = await http.GetByteArrayAsync(url);
                    if (bytes.Length > 1000 && bytes[0] == 0xFF && bytes[1] == 0xD8)
                    {
                        string art = Path.Combine(_dir, app + ".jpg");
                        await File.WriteAllBytesAsync(art + ".new", bytes);
                        File.Move(art + ".new", art, true);
                    }
                }
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or IOException or UnauthorizedAccessException or InvalidOperationException) { }
            _known.Remove(app);
            return true;
        }
    }
}
