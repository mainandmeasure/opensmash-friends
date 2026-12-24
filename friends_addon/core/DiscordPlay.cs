// SPDX-License-Identifier: GPL-3.0-or-later
// Discord and private lobbies. The host's card has Ask to Join: this player says yes or no in the game, and only then does Discord
// hand the way in (this PC's room code and the lobby's secret) to the one who asked. A guest's card has two download buttons
// instead (Discord takes either a way in or buttons). Public play keeps the game's own card.
// A Join for the official lobby, pressed while no game runs, is left for the game's next start, as the game itself does.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenSmash.FriendsCore
{
    public static class DiscordWords
    {
        const string Start = "osf1|";
        public const string GameUrl = "https://github.com/OpenSmash-Ultimate/OpenSmash-Ultimate/releases";

        /// <summary>the way in, as it goes through Discord to whom the host said yes ("" when there is none)</summary>
        public static string Secret(string code, string room) => Friends.IsSecret(room) && PrivatePlay.ReadRoomCode(code, out _, out _) ? Start + code + "|" + room : "";

        /// <summary>written by another PC: taken only when both parts are whole</summary>
        public static bool Read(string? secret, out string code, out string room)
        {
            code = room = "";
            var m = Regex.Match(secret ?? "", @"^osf1\|([0-9A-Z]{5}-[0-9A-Z]{5})\|([^|\s]{1,40})\z");
            if (!m.Success || !Friends.IsSecret(m.Groups[2].Value) || !PrivatePlay.ReadRoomCode(m.Groups[1].Value, out _, out _)) return false;
            (code, room) = (m.Groups[1].Value, m.Groups[2].Value);
            return true;
        }

        /// <summary>a Join of the game itself (runtime/net_discord_core.c, "os2"), as its next start reads it; "": not one</summary>
        public static string Official(string? secret, DateTime now)
        {
            var m = Regex.Match(secret ?? "", @"^os2\|([ar])\|([0-9A-Za-z.:-]{1,79})\|([0-9A-Za-z._-]{0,32})\|([0-9A-Za-z.]{1,47})\z");
            return !m.Success ? "" : string.Join(" ", m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Length > 0 ? m.Groups[3].Value : "-", m.Groups[4].Value, new DateTimeOffset(now).ToUnixTimeSeconds()) + "\n";
        }

        public static DiscordCard Card(bool host, bool arena, int players, string code, string room, string friendsUrl, DateTime since)
        {
            string secret = host && PrivatePlay.ReadRoomCode(code, out var ip, out _) && ip != null && PrivatePlay.Reachable(ip.ToString()) ? Secret(code, room) : "";
            int most = arena ? 8 : 4;
            return new DiscordCard
            {
                Details = "Private lobby with friends", State = arena ? "Battle Arenas" : "Local Wireless",
                LargeImage = "opensmash", LargeText = "OpenSmash", StartUnixSeconds = new DateTimeOffset(since).ToUnixTimeSeconds(),
                // (the party's name comes from the room's 100 random bits: nobody gets back from it to the room)
                PartyId = secret.Length > 0 ? "osf-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("party " + room)).AsSpan(0, 12)) : null,
                PartySize = secret.Length > 0 ? Math.Clamp(players, 1, most) : 0, PartyMax = secret.Length > 0 ? most : 0,
                JoinSecret = secret.Length > 0 ? secret : null,
                Buttons = secret.Length > 0 ? null : new[] { ("Download OpenSmash", GameUrl), ("Get OpenSmash Friends", friendsUrl) }.Where(b => b.Item2.Length > 0).ToArray(),
            };
        }
    }

    public sealed partial class Engine
    {
        const int DiscordAsksMax = 5;
        static readonly TimeSpan DiscordAskLife = TimeSpan.FromMinutes(5);
        DiscordLink? _discord;
        volatile int _discordGame;
        readonly List<(string Key, string Id, string Name, DateTime At, string Room, int Connection)> _discordAsks = new();   // (Key: this one request, not only who it is from)
        int _discordAskCount;
        readonly Dictionary<string, DateTime> _discordNo = new();   // who was told no, and when: not heard again for two minutes

        /// <summary>tests: "off", or the name of a stand-in's pipes. Nothing of a test reaches the real Discord.</summary>
        static string DiscordPipe()
        {
            string set = Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_DISCORD") ?? "";
            return set.Length > 0 ? set : Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_QUIET") == "1" ? "off" : "discord-ipc-";
        }

        string DiscordApp()
        {
            try { return Regex.Match(File.ReadAllText(Path.Combine(_root, "build", "discord.txt")), @"^ApplicationId=(\d{15,22})\s*$", RegexOptions.Multiline).Groups[1].Value; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
        }

        string? _friendsUrl;
        string FriendsUrl() => _friendsUrl ??= ReadFriendsUrl();
        string ReadFriendsUrl()
        {
            try
            {
                using var j = JsonDocument.Parse(File.ReadAllText(Path.Combine(Addon, "update_source.json")));
                string repo = j.RootElement.GetProperty("repo").GetString() ?? "";
                return Regex.IsMatch(repo, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$") ? "https://github.com/" + repo + "/releases/latest" : "";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { return ""; }
        }

        /// <summary>the card as it should be now. Cheap: called with every look, and Discord hears only of a change</summary>
        void TendDiscord()
        {
            if (_disposed) return;
            _discordAsks.RemoveAll(a => DateTime.UtcNow - a.At > DiscordAskLife);
            string pipe = DiscordPipe();
            if (!Data.Discord || pipe == "off") { _discord?.Dispose(); _discord = null; _discordAsks.Clear(); return; }
            if (_discord == null)
            {
                string app = DiscordApp();
                if (app.Length == 0) return;
                var link = _discord = new DiscordLink(app, () => _discordGame, _ => { }, pipe);
                link.Join += s => _home.Post(_ => { if (_discord == link) FromDiscord(s); }, null);
                link.JoinRequest += (id, name, on, shown) => _home.Post(_ => { if (_discord == link) DiscordAsks(id, name, on, shown); }, null);
                link.AnswerFailed += id => _home.Post(_ => { if (_discord != link) return; Message = "Discord did not pass the yes on: they can press Ask to Join again."; Changed(); }, null);
            }
            if (!_private || _ours is not { } game || _game is not { } g || Ended(g)) { _discordAsks.Clear(); _discordNo.Clear(); _discord.Show(null); return; }
            _discordGame = game.Pid;
            bool host = Hosts(out string code);
            _discordAsks.RemoveAll(a => !host || a.Room != Data.Key || a.Connection != _discord.Connection);   // (asked for another lobby, or before Discord was started anew)
            string room = host ? Data.Key : Data.LastRoom;
            int here = 1 + (Group != null && _voiceNames.Length > 0 ? _voiceNames.Split(',').Length : 0);
            _discord.Show(DiscordWords.Card(host, Friends.Arena(room), here, code, room, FriendsUrl(), game.Started));
        }

        void DiscordAsks(string id, string name, int on, string shown)
        {
            if (_disposed || _discord == null || !Hosts(out _)) return;
            if (on != _discord.Connection || !DiscordWords.Read(shown, out _, out string room) || room != Data.Key) return;   // (it was for another lobby, or before Discord was started anew)
            name = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (name.Length > 32) name = name[..32];
            if (name.Length == 0) name = "Someone";
            if (_discordNo.TryGetValue(id + "|" + room, out var no) && DateTime.UtcNow - no < TimeSpan.FromMinutes(2)) { _discord.Answer(id, false); return; }
            if (_discordAsks.Any(a => a.Id == id)) return;
            if (_discordAsks.Count >= DiscordAsksMax) { _discord.Answer(id, false); return; }
            _discordAsks.Add((id + "." + ++_discordAskCount, id, name, DateTime.UtcNow, room, on));
            Note("somebody on Discord asked to come in");
            Message = name + " asks on Discord to join your lobby.";
            _shell.Told(name, "asks on Discord to join: Online, Friends answers");
            Changed();
        }

        void AnswerDiscord(string key, bool yes)
        {
            int at = _discordAsks.FindIndex(a => a.Key == key);
            if (at < 0 || _discord == null || !Hosts(out _) || _discordAsks[at].Room != Data.Key || _discordAsks[at].Connection != _discord.Connection || DateTime.UtcNow - _discordAsks[at].At > DiscordAskLife) { Message = "That request is over."; return; }
            string name = _discordAsks[at].Name, id = _discordAsks[at].Id;
            _discordAsks.RemoveAt(at);
            if (!yes) _discordNo[id + "|" + Data.Key] = DateTime.UtcNow;
            bool heard = _discord.Answer(id, yes);
            Message = !heard ? "Discord is not connected: they can ask again." : yes ? "Discord is asked to let " + name + " in." : name + " was told no.";
        }

        /// <summary>this player pressed Join on Discord, or was let in there</summary>
        void FromDiscord(string secret)
        {
            if (_disposed) return;
            if (DiscordWords.Read(secret, out string code, out string room))
            {
                if (room == Data.Key || Data.BlockedAddress(code)) return;
                Note("joining from Discord");
                Offer(NameOf(code), code, room, DateTime.UtcNow + KnockLife);   // (as every invite: its player presses JOIN, and is asked about an address that is not a friend's)
                return;
            }
            // (a game that runs has its own link to Discord and takes it, but not in a private lobby: ours has the card then)
            string line = DiscordWords.Official(secret, DateTime.UtcNow);
            bool ours = _private && Playing();
            if (line.Length == 0 || Playing() && !ours || _starting) return;
            try { File.WriteAllText(Path.Combine(_root, "config", "discord_join.txt"), line); Message = (ours ? "Close your private lobby, then press PLAY" : "Press PLAY") + ": the game goes to your friend from Discord."; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Message = "The Join from Discord could not be kept: " + e.Message; }
            _shell.JoinWaits();
            Changed();
        }
    }
}
