// SPDX-License-Identifier: GPL-3.0-or-later
// The friends list (%LOCALAPPDATA%\OpenSmashFriends\friends.json: friends, recent players, blocked names) and what it reads
// from a room code, an address and the game's play.log.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OpenSmash.FriendsCore
{
    public sealed class Friend
    {
        public string Name { get; set; } = "";
        public string TennisId { get; set; } = "";
        public string TennisTag { get; set; } = "";
        public string KartId { get; set; } = "";
        /// <summary>who they are in Mario Kart, as their own PC told it: server|gamertag</summary>
        public string KartTag { get; set; } = "";
        public string Code { get; set; } = "";   // room code of their address, "" when not known
        public ulong SteamId { get; set; }
        public string Note { get; set; } = "";
        public string Room { get; set; } = "";   // their lobby's room name, "" = mine
        public bool Favorite { get; set; }
        public DateTime? LastPlayed { get; set; }
        public int Days { get; set; }   // days played together
        public DateTime? Seen { get; set; }   // last time their PC was online
        // so that an address that changes is found again by itself (Meet.cs). Never in a copied list
        public string Mine { get; set; } = "";      // the key this PC gave them
        public string Theirs { get; set; } = "";    // the key they gave this PC
        public string KnownAs { get; set; } = "";   // this PC's code when they were told the key
        public long Moved { get; set; }             // the number of their last move
        public string Picture { get; set; } = "";   // what their PC says it is (Pictures.cs)
        public string Plays { get; set; } = "";     // their name in the game, by which its reports know them
        public bool Came { get; set; }              // they added this player, who has done nothing with them yet: they are asked in, not let in (Join.cs)
        public string Sent { get; set; } = "";      // the number in the friend request that went to them: whoever answers with it had that message
        public string Answer { get; set; } = "";    // the number of their request, which this player approved: told to their PC with "add"
        public string By { get; set; } = "";        // whose PC gave the address, until this player said that it is them (Steam.cs)
        public bool Claimed { get; set; }           // the Steam account is their PC's word only: this player has not said that it is theirs
        public List<ulong> NotTheirs { get; set; } = new();   // ... or has said that these are not
        public string Sends { get; set; } = "";     // whether this PC's reports go to them (Reports.cs): "", asked, yes, no
        public string ReportSays { get; set; } = "";   // ... and theirs here: "", wait, yes, no
        public string Report { get; set; } = "";    // the file of the last one
        public int ReportBad { get; set; }          // how many problems are in it
        public DateTime? ReportAt { get; set; }
        public bool Named { get; set; }             // this player chose the name: it does not follow Steam's
        [JsonExtensionData] public Dictionary<string, JsonElement>? More { get; set; }   // (a newer version's fields are kept)
    }

    public sealed class RecentPlayer
    {
        public string Name { get; set; } = "";
        public string Code { get; set; } = "";   // known only for a room this PC joined
        public string How { get; set; } = "";
        public DateTime Seen { get; set; }
        public string Plays { get; set; } = "";   // their name in the game, when their PC said it
    }

    public sealed partial class Friends
    {
        public const int HistoryMax = 100, Format = 2;   // (1: config\friends.json, before the companion)
        public int Version { get; set; } = 1;
        [JsonExtensionData] public Dictionary<string, JsonElement>? More { get; set; }
        public List<Friend> List { get; set; } = new();
        public List<RecentPlayer> History { get; set; } = new();
        public List<string> Blocked { get; set; } = new();
        public string Room { get; set; } = "smash";   // Host SSBU Netplay.bat's default
        public List<string> BlockedCodes { get; set; } = new();   // addresses of blocked people
        public Dictionary<string, string> BlockedBy { get; set; } = new();   // whose address each is: names, a line each (one home, two players)
        public List<string> Refused { get; set; } = new();   // addresses that asked to be added, and were told no
        public string Picture { get; set; } = "";   // one's own; "" = the fighter played most
        public Dictionary<string, int> Fighters { get; set; } = new();   // matches with each, by the game's logs
        public string LastFighter { get; set; } = "";
        public List<long> Counted { get; set; } = new();   // the logs already counted, by their time
        public bool Mods { get; set; }   // the private lobbies hosted here are played with HewDraw Remix
        public bool SteamFind { get; set; } = true;   // friends of friends who are on Steam's list are added by themselves
        public bool SteamFindAsked { get; set; }   // it tells friends whose accounts are on this player's Steam list: not before a yes
        public ulong SteamFindFor { get; set; }    // the Steam account that was signed in then: another one's list is asked about anew
        public List<ulong> NoAuto { get; set; } = new();   // Steam accounts that were removed or blocked: not added by themselves again
        public bool RouterWarnOff { get; set; }
        public bool SmartInvites { get; set; } = true;   // watch the clipboard for invites: once the guide has told of it
        public bool SmartInvitesAsked { get; set; }
        public bool Ports { get; set; } = true;   // open the two ports in the router
        public bool Sound { get; set; } = true;   // for notifications
        public string TennisExe { get; set; } = "";
        public string TennisMe { get; set; } = "";
        public string KartExe { get; set; } = "";
        public string KartMe { get; set; } = "";   // this player in Mario Kart: server|gamertag
        public bool KartNotes { get; set; } = true;
        public bool OnlineNotes { get; set; } = true;   // a notification when a friend comes online
        public bool TellGame { get; set; } = true;      // friends see the name of the game that Steam runs here
        public bool AutoCovers { get; set; } = true;    // missing game covers are looked up online, by title only
        public bool Discord { get; set; } = true;       // the card on Discord for private lobbies, with Ask to Join
        public string DiscordMic { get; set; } = DiscordMute.Ask;   // Discord's microphone around a match: ask, auto, off
        public bool GameChat { get; set; } = true;   // messages show over a running Smash
        public string ChatLook { get; set; } = "";   // where, how big, how see-through: companion\ChatLook.cs
        public bool OpenLobby { get; set; } = true;  // JOIN LOBBY on a friend's PC gets into this player's private lobby without an invite
        public bool AutoVoice { get; set; } = true;   // voice chat starts by itself in every lobby and arena with friends
        public int TvLoud { get; set; } = 40;      // the Arena TV, 0 to 100
        public int GameLoud { get; set; } = 100;   // Smash itself, under its own options
        public bool TvMatch { get; set; } = true;  // what plays on the TV goes on in a match, instead of its music
        public bool ShareMatch { get; set; } = true;   // friends in the same arena can watch this player's matches on the Arena TV
        public bool LobbyMuted { get; set; }   // only an explicit unmute restores the lobby microphone
        public bool VoiceSet { get; set; }   // the player used that switch. (before 3.4 it was off until somebody turned it on: those who never did have it on now)
        public string Microphone { get; set; } = "";   // for calls; "": Windows' default
        public string Speakers { get; set; } = "";
        public string VoiceTune { get; set; } = "";   // core\VoiceTune.cs
        public bool Logs { get; set; } = true;   // a log of each game goes to the maker of this add-on (Sessions.cs)...
        public bool LogsTold { get; set; }   // ... not before the player was told
        public bool GuideSeen { get; set; }
        public bool Collect { get; set; }   // friends are asked for reports (Reports.cs)
        public bool Online { get; set; } = true;   // green dots and invites
        public bool Tray { get; set; } = true;   // the X button leaves the launcher in the notification area
        public Dictionary<string, int> TunedIn { get; set; } = new();   // by OpenSmash folder: its settings were put right once: 1 online, 2 the graphics too (Tune.cs)
        public bool Public { get; set; }   // next lobby's visibility; private unless chosen
        public string Key { get; set; } = "";   // the private lobby's room name: the host's game admits only who names it
        public bool KeyUsed { get; set; }
        public GameId? KeyGame { get; set; }   // the very process that hosts it: a companion started anew knows it again by this only
        public DateTime? KeyUntil { get; set; }   // when its invites end: set by the first one, the same for every later one
        public bool LastHost { get; set; }
        public bool LastClassic { get; set; }
        public string LastCode { get; set; } = "";
        public string LastRoom { get; set; } = "";   // "" = no lobby yet
        public DateTime? LastUntil { get; set; }   // when the invite to it ends: it is not joined again after that
        public DateTime LastAt { get; set; }

        static readonly StringComparison Same = StringComparison.OrdinalIgnoreCase;

        /// <summary>the list at path; a damaged file is kept aside and the save before it is used</summary>
        public static Friends Load(string path)
        {
            foreach (var file in new[] { path, path + ".bak" })
            {
                if (!File.Exists(file)) continue;
                try { return Read(File.ReadAllText(file)); }
                catch (JsonException) { if (file == path) File.Copy(path, path + ".damaged", true); }
            }
            return new Friends();
        }

        static Friends Read(string json)
        {
            var f = JsonSerializer.Deserialize<Friends>(json) ?? throw new JsonException("empty");
            f.List ??= new(); f.History ??= new(); f.Blocked ??= new(); f.BlockedCodes ??= new(); f.BlockedBy ??= new(); f.Refused ??= new(); f.NoAuto ??= new(); f.TunedIn ??= new(); f.Fighters ??= new(); f.Counted ??= new(); f.LastFighter ??= ""; if (f.Picture is null || !Pictures.IsOwn(f.Picture)) f.Picture = "";
            if (!f.VoiceSet) f.AutoVoice = true;
            if (!f.SmartInvitesAsked) f.SmartInvites = true;
            f.List.RemoveAll(x => x == null || string.IsNullOrWhiteSpace(x.Name));
            f.RepairTennisIds();
            foreach (var x in f.List) if (x.More != null && x.More.Remove("NotSteam", out var no) && no.ValueKind == JsonValueKind.Number && no.TryGetUInt64(out ulong not) && not != 0) (x.NotTheirs ??= new()).Add(not);   // (one number, in a version before)
            foreach (var x in f.List) { x.Code ??= ""; x.Note ??= ""; x.Room ??= ""; x.Mine ??= ""; x.Theirs ??= ""; x.KnownAs ??= ""; x.Plays ??= ""; x.By ??= ""; x.Sends ??= ""; x.ReportSays ??= ""; x.Report ??= ""; x.NotTheirs ??= new(); if (x.Picture is null || !Pictures.Valid(x.Picture)) x.Picture = ""; if (IsSecret(x.Room)) x.Room = ""; }   // (versions before 2.1 kept invites' rooms here)
            f.History.RemoveAll(x => x == null || string.IsNullOrWhiteSpace(x.Name));
            foreach (var x in f.History) { x.Code ??= ""; x.How ??= ""; x.Plays ??= ""; }
            f.Blocked.RemoveAll(string.IsNullOrWhiteSpace);
            f.BlockedCodes.RemoveAll(string.IsNullOrWhiteSpace);
            f.Microphone ??= ""; f.Speakers ??= ""; f.VoiceTune ??= ""; f.Key ??= ""; f.Room ??= "smash"; f.LastCode ??= ""; f.LastRoom ??= "";
            return f;
        }

        /// <summary>the list from dir, taken over once from the first of the older places that has one. The older file stays
        /// as it is, and a copy goes to dir\backups.</summary>
        public static Friends Open(string dir, params string[] older)
        {
            string path = Path.Combine(dir, "friends.json");
            Directory.CreateDirectory(dir);
            if (!File.Exists(path) && !File.Exists(path + ".bak") && older.FirstOrDefault(File.Exists) is { } from)
            {
                Backup(from, dir, "before-move");
                var moved = Load(from);
                moved.Version = Format;
                moved.Save(path);
                return moved;
            }
            var f = Load(path);
            if (f.Version != Format && File.Exists(path)) Backup(path, dir, "format-" + f.Version);
            if (f.Version < Format) f.Version = Format;   // (a newer format keeps its number and its unknown fields)
            return f;
        }

        static void Backup(string file, string dir, string why)
        {
            string folder = Path.Combine(dir, "backups"), to = Path.Combine(folder, "friends." + why + ".json");
            Directory.CreateDirectory(folder);
            if (!File.Exists(to)) File.WriteAllText(to, Blank(File.ReadAllText(file)));   // (no lobby's secret stays in it)
        }

        /// <summary>written whole beside the list and flushed, then swapped in; the list before it stays as .bak</summary>
        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var file = new FileStream(path + ".new", FileMode.Create, FileAccess.Write))
            {
                JsonSerializer.Serialize(file, this, new JsonSerializerOptions { WriteIndented = true });
                file.Flush(true);
            }
            Patiently(() =>
            {
                if (File.Exists(path)) File.Replace(path + ".new", path, path + ".bak");
                else File.Move(path + ".new", path);
            });
        }

        /// <summary>again for up to a fifth of a second while another program (a backup, a virus scanner) has the file open</summary>
        public static void Patiently(Action write)
        {
            for (int i = 0; ; i++)
                try { write(); return; }
                catch (IOException) when (i < 5) { System.Threading.Thread.Sleep(40); }
        }

        public IEnumerable<Friend> Sorted() => List.OrderByDescending(f => f.Favorite).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase);

        public Friend? Find(string name) => List.FirstOrDefault(f => string.Equals(f.Name, name, Same));

        public bool IsBlocked(string name) => Blocked.Any(b => string.Equals(b, name, Same));

        /// <summary>the address is a blocked person's, whatever port it names</summary>
        public bool BlockedAddress(string code) => PrivatePlay.ReadRoomCode(code, out var ip, out _) && ip != null
            && BlockedCodes.Any(b => PrivatePlay.ReadRoomCode(b, out var other, out _) && ip.Equals(other));

        /// <summary>they leave the lists, and what was kept to join their lobby goes too</summary>
        public void Block(string name, string code)
        {
            if (Find(name) is { Code.Length: > 0 } friend && friend.Code != code) Block(name, friend.Code);   // (every address known for the name)
            if (!IsBlocked(name)) Blocked.Add(name);
            if (code.Length > 0)
            {
                if (!BlockedCodes.Contains(code)) BlockedCodes.Add(code);
                BlockedBy[code] = string.Join('\n', Owners(code).Where(n => !string.Equals(n, name, Same)).Append(name));
            }
            History.RemoveAll(h => string.Equals(h.Name, name, Same));
            List.RemoveAll(f => string.Equals(f.Name, name, Same));
            if (!LastHost && BlockedAddress(LastCode)) ForgetLast();
        }

        IEnumerable<string> Owners(string code) => BlockedBy.TryGetValue(code, out var names) ? names.Split('\n') : Array.Empty<string>();

        /// <summary>the lobby kept for REJOIN goes, with what was needed to join it</summary>
        public void ForgetLast() { LastCode = LastRoom = ""; LastUntil = null; }

        /// <summary>the lobby kept for REJOIN is a private one whose invite has ended (or had no end: versions before 2.3)</summary>
        public bool LastEnded => IsSecret(LastRoom) && !(LastUntil > DateTime.UtcNow);

        public void Unblock(string name)
        {
            Blocked.RemoveAll(b => string.Equals(b, name, Same));
            foreach (var code in BlockedBy.Keys.Where(c => Owners(c).Any(n => string.Equals(n, name, Same))).ToList())
            {   // (an address stays blocked for as long as someone else who is blocked has it)
                var others = Owners(code).Where(n => !string.Equals(n, name, Same)).ToList();
                if (others.Count > 0) BlockedBy[code] = string.Join('\n', others);
                else { BlockedBy.Remove(code); BlockedCodes.Remove(code); }
            }
            if (Blocked.Count == 0) BlockedCodes.Clear();   // (addresses blocked before their names were noted)
        }

        public void Seen(string name, string code, string how, DateTime when)
        {
            if (name.Length == 0 || IsBlocked(name)) return;
            var friend = Who(name, code);
            if (friend != null) name = friend.Name;   // (one person, one row: the game knows them by another name than Steam does)
            else if (History.FirstOrDefault(h => h.Plays.Length > 0 && string.Equals(h.Plays, name, Same)) is { } same) name = same.Name;
            var r = History.FirstOrDefault(h => string.Equals(h.Name, name, Same));
            if (r == null) History.Add(r = new RecentPlayer { Name = name });
            if (code.Length > 0) r.Code = code;
            if (when >= r.Seen) { r.Seen = when; r.How = how; }
            if (friend != null && (friend.LastPlayed == null || friend.LastPlayed < when))
            {
                if (friend.LastPlayed == null || friend.LastPlayed.Value.ToLocalTime().Date < when.ToLocalTime().Date) friend.Days++;
                friend.LastPlayed = when;
            }
            History = History.OrderByDescending(h => h.Seen).Take(HistoryMax).ToList();
        }

        /// <summary>the friend with that name here or in the game, or the only one at that address</summary>
        public Friend? Who(string name, string code) => Find(name) ?? List.FirstOrDefault(f => f.Plays.Length > 0 && string.Equals(f.Plays, name, Same))
            ?? (code.Length > 0 && List.Where(f => f.Code == code).Take(2).ToList() is { Count: 1 } one ? one[0] : null);

        /// <summary>the same person twice in RECENT PLAYERS, once by their name in the game and once by the one here, becomes one row.
        /// keep: rows that are an open question stay as they are</summary>
        public void Tidy(Func<RecentPlayer, bool> keep)
        {
            foreach (var h in History.ToList())
            {
                if (keep(h)) continue;
                string name = Who(h.Name, h.Code)?.Name ?? History.FirstOrDefault(o => o != h && o.Plays.Length > 0 && string.Equals(o.Plays, h.Name, Same))?.Name ?? h.Name;
                var other = History.FirstOrDefault(o => o != h && !keep(o) && string.Equals(o.Name, name, Same));
                if (other == null) { h.Name = name; continue; }
                if (h.Seen > other.Seen) (other.Seen, other.How) = (h.Seen, h.How);
                if (other.Code.Length == 0) other.Code = h.Code;
                if (other.Plays.Length == 0) other.Plays = h.Plays;
                other.Name = name;
                History.Remove(h);
            }
        }

        /// <summary>adds another list's friends; names already here stay as they are. How many were added.</summary>
        public int Import(string json)
        {
            if ((json ?? "").Length > 200000) return -1;
            List<Friend>? others;
            try { others = JsonSerializer.Deserialize<List<Friend>>(json ?? ""); }
            catch (JsonException) { return -1; }
            if (others == null) return -1;
            int added = 0;
            foreach (var o in others)
            {
                if (o == null) continue;
                if (List.Count >= 500) break;
                string name = new string((o.Name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
                if (BlockedAddress(CodeOf(o.Code ?? ""))) continue;
                if (name.Length == 0 || name.Length > 32 || Find(name) != null || IsBlocked(name)) continue;
                string note = o.Note ?? "";
                List.Add(new Friend { Name = name, Code = CodeOf(o.Code ?? ""), Note = note.Length > 80 ? note[..80] : note, Room = IsSecret(o.Room ?? "") ? "" : CleanRoom(o.Room ?? ""), Favorite = o.Favorite });
                added++;
            }
            return added;
        }

        /// <summary>the list as text; addresses and notes only when asked for, private room names and addresses that this player has not confirmed never</summary>
        public string Export(bool withPrivate) => JsonSerializer.Serialize(List.Select(f => new Friend { Name = f.Name, Code = withPrivate && f.By.Length == 0 ? f.Code : "",
            Note = withPrivate ? f.Note : "", Room = IsSecret(f.Room) || f.Room.StartsWith("p-") || f.Room.StartsWith("h-") ? "" : f.Room, Favorite = f.Favorite }));

        /// <summary>what a game's log says about its last match's netcode, "" when it played none</summary>
        public static string MatchSummary(IEnumerable<string> log)
        {
            string delay = "", ping = "";
            bool waiting = false;
            foreach (var line in log)
            {
                var m = Regex.Match(line, @"^\[rb\] online: agreed after [\d.]+ s \(input delay (\d+)\)");
                if (m.Success) { delay = m.Groups[1].Value; waiting = false; continue; }
                if (line.StartsWith("[rb] online: a Local Wireless room's match") && line.Contains("waiting for the other game's rollback")) { waiting = true; delay = ""; ping = ""; continue; }
                m = Regex.Match(line, @"^\[net\] ping overlay: .*pings P\d (\d+)");
                if (m.Success) ping = m.Groups[1].Value;
            }
            if (delay.Length > 0) return "Last match: rollback active  ·  input delay " + delay + (ping.Length > 0 ? "  ·  ping " + ping + " ms" : "");
            return waiting ? "Last match: rollback was NOT agreed with the other game." : "";
        }

        /// <summary>the players a game's log names (a private room this PC hosted, or a match found by the lobby)</summary>
        public void ReadLog(string path, string myName)
        {
            if (!File.Exists(path)) return;
            var when = File.GetLastWriteTimeUtc(path);
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (!line.StartsWith("[net] ", StringComparison.Ordinal)) continue;
                    var (name, how) = PlayerIn(line);
                    if (name.Length > 0 && !string.Equals(name, myName, Same)) Seen(name, "", how, when);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public static (string Name, string How) PlayerIn(string line)
        {
            var m = Regex.Match(line, @"^\[net\] relay: (.+?) joined room .+ as 10\.13\.\d+\.\d+$");
            if (m.Success) return (m.Groups[1].Value, "joined your lobby");
            m = Regex.Match(line, @"^\[net\] match: matched with (.+?): ");
            if (m.Success) return (m.Groups[1].Value, "matchmaking");
            return ("", "");
        }

        /// <summary>a typed address (IPv4, IPv4:port), room code or pasted invite as a room code, "" when none</summary>
        public static string CodeOf(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return "";
            var ip = Regex.Match(text, @"(?<![\d.])(\d{1,3}(?:\.\d{1,3}){3})(?::(\d{1,5}))?(?![\d.])");
            if (ip.Success)
            {
                if (!IPAddress.TryParse(ip.Groups[1].Value, out var address) || address.AddressFamily != AddressFamily.InterNetwork) return "";
                int port = PrivatePlay.Port;
                if (ip.Groups[2].Success && (!int.TryParse(ip.Groups[2].Value, out port) || port < 1 || port > 65535)) return "";
                return RoomCode(address, port);
            }
            var code = Regex.Match(text.ToUpperInvariant(), @"(?<![0-9A-Z])[0-9A-Z]{5}-[0-9A-Z]{5}(?![0-9A-Z])");
            string c = code.Success ? code.Value : PrivatePlay.CleanCode(text);
            return PrivatePlay.ReadRoomCode(c, out var a, out int p) ? RoomCode(a, p) : "";
        }

        /// <summary>what COPY MY CODE copies: a name and an address in one line</summary>
        public static string Card(string name, string code, ulong steam = 0) => "OpenSmash friend: " + (name.Length > 0 ? name + " " : "") + code + (steam != 0 ? " Steam " + steam : "");

        /// <summary>a friend request for a chat: words for the reader, and what Friends reads in brackets</summary>
        public static string Request(string name, string code, ulong steam, string number, string url) =>
            "Let's play Smash together! Copy this whole message, then press Approve." + (url.Length > 0 ? " No Friends yet? Get it first: " + url : "")
            + " [OSF " + code + " " + steam + " " + number + " " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(name)) + "]";

        /// <summary>such a request anywhere in a copied text; Code is "" when there is none, or more than one</summary>
        public static (string Name, string Code, ulong Steam, string Number) ReadRequest(string text)
        {
            if (text is not { Length: > 0 and <= 4000 }) return ("", "", 0, "");
            var all = Regex.Matches(text, @"\[OSF ([0-9A-Z]{5}-[0-9A-Z]{5}) (0|7656119[0-9]{10}) ([0-9A-F]{16}) ([A-Za-z0-9+/=]{4,180})\]");
            if (all.Count != 1 || CodeOf(all[0].Groups[1].Value) is not { Length: > 0 } code) return ("", "", 0, "");
            try
            {
                string name = Talk.Clean(new System.Text.UTF8Encoding(false, true).GetString(Convert.FromBase64String(all[0].Groups[4].Value))).Trim();
                return name.Length is 0 or > 32 ? ("", "", 0, "") : (name, code, ulong.Parse(all[0].Groups[2].Value), all[0].Groups[3].Value);
            }
            catch (Exception e) when (e is FormatException or ArgumentException) { return ("", "", 0, ""); }
        }

        /// <summary>such a line, or a room code or address alone, from the clipboard; ("", "", 0) when it is something else</summary>
        public static (string Name, string Code, ulong Steam) ReadCard(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length > 130) return ("", "", 0);
            var card = Regex.Match(text, @"^OpenSmash friend: (?:(.{1,32}) )?([0-9A-Z]{5}-[0-9A-Z]{5})(?: Steam (7656119[0-9]{10}))?\z");
            if (card.Success) return CodeOf(card.Groups[2].Value) is { Length: > 0 } c ? (Talk.Clean(card.Groups[1].Value).Trim(), c, ulong.TryParse(card.Groups[3].Value, out ulong id) ? id : 0) : ("", "", 0);
            return ("", Regex.IsMatch(text, @"^(?:[0-9A-Za-z]{5}-[0-9A-Za-z]{5}|\d{1,3}(?:\.\d{1,3}){3}(?::\d{1,5})?)\z") ? CodeOf(text) : "", 0);
        }

        /// <summary>runtime/room_code.h's room_code_of</summary>
        public static string RoomCode(IPAddress address, int port)
        {
            const string digits = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
            var b = address.GetAddressBytes();
            ulong v = (ulong)b[0] << 40 | (ulong)b[1] << 32 | (ulong)b[2] << 24 | (ulong)b[3] << 16 | (uint)port;
            var c = new char[10];
            for (int i = 9; i >= 0; i--, v >>= 5) c[i] = digits[(int)(v & 31)];
            return new string(c, 0, 5) + "-" + new string(c, 5, 5);
        }

        const string Secret = "[pham]-[0-9A-HJKMNP-TV-Z]{20}";
        /// <summary>a private lobby's room name, as LobbyKey makes them</summary>
        public static bool IsSecret(string room) => Regex.IsMatch(room, "^" + Secret + "\\z");
        public static string Blank(string text) => Regex.Replace(text, Secret, "p-(private)");

        /// <summary>the room code and room of netplay_address.txt, which the game writes when it hosts</summary>
        public static (string Code, string Room, DateTime Written) Address(string root)
        {
            try
            {
                string path = Path.Combine(root, "netplay_address.txt"), text = File.ReadAllText(path);
                var code = Regex.Match(text, @"room code[^:]*:?\s+([0-9A-Z]{5}-[0-9A-Z]{5})");
                var room = Regex.Match(text, @"^Room: (\S+)\s*$", RegexOptions.Multiline);
                return (code.Success ? code.Groups[1].Value : "", room.Success ? room.Groups[1].Value : "", File.GetLastWriteTimeUtc(path));
            }
            catch (IOException) { return ("", "", default); }
            catch (UnauthorizedAccessException) { return ("", "", default); }
        }

        /// <summary>this PC's room code when it last hosted</summary>
        public static string MyCode(string root) => Address(root).Code;

        const string InviteStart = "Play Smash with me on OpenSmash! (private lobby)";

        /// <summary>how long a lobby's invites are taken by the add-on (the game itself knows no end)</summary>
        public static readonly TimeSpan InviteLife = TimeSpan.FromMinutes(30);
        static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);

        /// <summary>the end of a new lobby's invites, in whole seconds: every way an invite goes out can carry it as it is</summary>
        public static DateTime NewEnd() { var t = DateTime.UtcNow + InviteLife; return new DateTime(t.Ticks - t.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc); }

        /// <summary>an end no lobby of now can have (two PCs' clocks may differ a little)</summary>
        public static bool TooLate(DateTime expires) => expires > DateTime.UtcNow + InviteLife + ClockSkew;

        public enum InviteKind { None, Damaged, Expired, Good }

        /// <summary>any text with a part of an invite in it is one: whole and in time, or refused</summary>
        public static (InviteKind Kind, string Code, string Room, DateTime Expires) ReadInvite(string? text)
        {
            text ??= "";
            bool looks = text.Contains(InviteStart) || Regex.IsMatch(text, Secret + "|Room name:|Valid until:|SSBU_NET_", RegexOptions.IgnoreCase);
            if (!looks) return (InviteKind.None, "", "", default);
            var bad = (InviteKind.Damaged, "", "", default(DateTime));
            if (text.Length > 2000) return bad;
            var starts = Regex.Matches(text, Regex.Escape(InviteStart) + @" Room code: ([0-9A-Z]{5}-[0-9A-Z]{5})\s+Room name: (" + Secret + @")(?![0-9A-Za-z])");
            var until = Regex.Matches(text, @"Valid until: (\d{4}-\d\d-\d\d \d\d:\d\d(?::\d\d)?) UTC");   // (before 2.3: without the seconds)
            if (starts.Count != 1 || until.Count != 1 || Regex.Matches(text, "Valid until", RegexOptions.IgnoreCase).Count != 1
                || !PrivatePlay.ReadRoomCode(starts[0].Groups[1].Value, out _, out _)
                || Regex.Matches(text, Secret).Any(m => m.Value != starts[0].Groups[2].Value)
                || !DateTime.TryParseExact(until[0].Groups[1].Value, new[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm" }, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var expires)
                || TooLate(expires)) return bad;
            return (expires < DateTime.UtcNow ? InviteKind.Expired : InviteKind.Good, starts[0].Groups[1].Value, starts[0].Groups[2].Value, expires);
        }

        /// <summary>a text that is nothing but an address or a room code, as a room code; else ""</summary>
        public static string OnlyCode(string? text)
        {
            text = (text ?? "").Trim();
            return Regex.IsMatch(text, @"^(\d{1,3}(\.\d{1,3}){3}(:\d{1,5})?|[0-9A-Za-z]{5}-?[0-9A-Za-z]{5})$") ? CodeOf(text) : "";
        }

        /// <summary>the message a friend gets when their PC could not be told directly</summary>
        public static string Invite(string code, string room, DateTime expires) =>
            InviteStart + " Room code: " + code + "  Room name: " + room +
            "\nValid until: " + expires.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + " UTC" +
            (Arena(room) ? "\nOpenSmash Friends 3.4 required. Copy this invite and choose My Lobby > Copied Invite. In Battle Arenas, choose Join Arena > Public Arenas inside this private lobby."
                         : "\nTo join: copy this message, then press JOIN in the notification. (No friends add-on? Run launchers\\Join SSBU Netplay.bat with this code and name.)");

        /// <summary>the next private lobby's key (100 random bits): kept while its lobby runs, replaced after</summary>
        public string LobbyKey(bool gameRunning, bool mods = false, bool arena = false)
        {
            if (Key.Length == 0 || (KeyUsed ? !gameRunning : Modded(Key) != mods || Arena(Key) != arena))
            {
                const string digits = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
                Key = (arena ? mods ? "m-" : "a-" : mods ? "h-" : "p-") + new string(Enumerable.Range(0, 20).Select(_ => digits[System.Security.Cryptography.RandomNumberGenerator.GetInt32(32)]).ToArray());
                KeyUsed = false;
                KeyGame = null;
                KeyUntil = null;
            }
            return Key;
        }

        /// <summary>the friends Steam keeps on this PC (userdata\&lt;account&gt;\config\localconfig.vdf), by name</summary>
        public static List<(string Name, ulong Id)> SteamFriends(string vdf, uint self)
        {
            var found = new List<(string Name, ulong Id)>();
            var block = Regex.Match(vdf ?? "", @"^\t""friends""\r?\n\t\{(.*?)^\t\}", RegexOptions.Multiline | RegexOptions.Singleline);
            foreach (Match e in Regex.Matches(block.Groups[1].Value, @"^\t\t""(\d{1,10})""\r?\n\t\t\{(.*?)^\t\t\}", RegexOptions.Multiline | RegexOptions.Singleline))
            {
                var name = Regex.Match(e.Groups[2].Value, @"^\t{3}""name""\t+""((?:\\.|[^""\\])*)""", RegexOptions.Multiline);
                if (name.Success && uint.TryParse(e.Groups[1].Value, out var id) && id != 0 && id != self)
                    found.Add((Regex.Replace(name.Groups[1].Value, @"\\(.)", "$1"), 76561197960265728UL + id));
            }
            return found.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>the file was read to its end: Steam was not just writing it</summary>
        public static bool SteamWhole(string vdf) => Regex.IsMatch(vdf ?? "", @"^\s*""[^""]+""\r?\n\{.*\n\}\s*\z", RegexOptions.Singleline);

        /// <summary>the signed-in player's own name, from the same file</summary>
        public static string SteamSelf(string vdf)
        {
            var block = Regex.Match(vdf ?? "", @"^\t""friends""\r?\n\t\{(.*?)^\t\}", RegexOptions.Multiline | RegexOptions.Singleline);
            var name = Regex.Match(block.Groups[1].Value, @"^\t\t""PersonaName""\t+""((?:\\.|[^""\\])*)""", RegexOptions.Multiline);
            return name.Success ? Regex.Replace(name.Groups[1].Value, @"\\(.)", "$1") : "";
        }

        /// <summary>a room name as the game takes it: 1-32 of anything but spaces and control characters</summary>
        public static string CleanRoom(string text)
        {
            var t = new string((text ?? "").Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c)).ToArray());
            return t.Length > 32 ? t[..32] : t;
        }
    }
}
