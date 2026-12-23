// SPDX-License-Identifier: GPL-3.0-or-later
// Friends and Steam. Everything known of Steam is read from the files its client keeps on this PC: no sign in, no Steam
// service, and Steam does not say who has this add-on.
//   names  this player is called what Steam calls them, and so is every friend whose Steam account is known (who)
//   who    a friend is told this player's Steam account and name, once
//   know   a friend who is on this player's Steam list too is told whose accounts are on it: the account numbers themselves.
//          Only after this player said yes to that, and only a friend whose account this player confirmed
//   meet   two friends of one friend who are on each other's Steam lists are told each other's address: they are added by themselves
// An account that a friend's PC names is its word, not a proof (Friend.Claimed): it gives a name and a button, and a question
// when it is on this player's Steam list. know, meet and that list's name for them wait for the yes. Only accounts on this PC's own
// Steam list are ever introduced, and somebody who was removed or blocked does not come back by itself.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public sealed partial class Engine
    {
        const ulong SteamBase = 76561197960265728UL;
        const int KnowPart = 80, KnowParts = 10, AutoMax = 50;
        static readonly TimeSpan KnowAgain = TimeSpan.FromMinutes(30), KnowFor = TimeSpan.FromHours(2);
        List<(string Name, ulong Id)>? _steam;
        (ulong Id, string Name) _self;
        DateTime _steamAt;
        string _steamFile = "";                                            // where the list was read, and as of when
        DateTime _steamStamp;
        readonly Dictionary<string, ulong> _says = new();                  // by address: the account that the PC there names since it is online
        int _auto;
        readonly HashSet<string> _revealed = new();                        // address|what was said
        readonly Dictionary<string, DateTime> _revealing = new();          // by address
        readonly Dictionary<string, DateTime> _knowTold = new();           // by address: when it was last told this player's Steam list
        readonly Dictionary<ulong, (string Set, SortedDictionary<int, string> Parts, int Of, HashSet<uint> All, DateTime At)> _knows = new();
        readonly HashSet<string> _introduced = new();
        readonly Dictionary<string, ulong> _claims = new();                // by code: the account of someone who asks to be added

        static bool Account(ulong id) => id > SteamBase && id <= SteamBase + uint.MaxValue;
        string SteamName(ulong id) => id != 0 && _steam?.FirstOrDefault(s => s.Id == id) is { Id: not 0 } s ? ShortName(s.Name) : "";
        bool OnSteam(ulong id) => id != 0 && _steam?.Any(s => s.Id == id) == true;

        /// <summary>the name Steam shows, else the game's</summary>
        string MyName() => ShortName(_self.Name) is { Length: > 0 } steam ? steam : Plays();
        string Plays() => ShortName(GameStart.Setting(_root, "online_name.txt"));

        void ReadSteam()
        {
            _steamAt = DateTime.UtcNow;
            if (!OperatingSystem.IsWindows()) { _steam ??= new(); return; }
            try
            {
                string steam = SteamPlace.Folder(out uint self);
                if (steam.Length == 0) { _steam = new(); _self = default; return; }
                if (self != 0 && _self.Id != 0 && _self.Id != SteamBase + self) Forget();   // (somebody else signed in: the list before was not theirs)
                string users = Path.Combine(steam, "userdata");
                string? file = self != 0 ? Path.Combine(users, self.ToString(), "config", "localconfig.vdf")
                    : Directory.EnumerateDirectories(users).Select(d => Path.Combine(d, "config", "localconfig.vdf"))
                        .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                if (file == null || !File.Exists(file)) { _steam ??= new(); return; }
                if (self == 0) uint.TryParse(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(file))), out self);   // (Steam is closed: who used it last)
                _steamFile = file; _steamStamp = default;   // (stands only once it was read whole)
                var stamp = File.GetLastWriteTimeUtc(file);
                using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                string text = reader.ReadToEnd();
                if (_self.Id != 0 && _self.Id != SteamBase + self) Forget();
                var list = Friends.SteamFriends(text, self);
                if (Friends.SteamWhole(text)) { _steam = list; _steamStamp = stamp; } else _steam ??= new();   // (read while Steam was writing it: the list from before stays. A whole file without friends: there are none)
                string name = Friends.SteamSelf(text);
                if (self != 0 && (name.Length > 0 || _self.Id != SteamBase + self)) _self = (SteamBase + self, name);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { _steam ??= new(); }
        }

        void Forget()
        {
            _steam = null; _self = default; _steamFile = "";
            _knows.Clear(); _knowTold.Clear(); _revealed.Clear(); _revealing.Clear(); _introduced.Clear();
        }

        /// <summary>this player said yes to it, or no, with the Steam account that is signed in now</summary>
        bool FindsAsked => Data.SteamFindAsked && Data.SteamFindFor == _self.Id;
        bool Finds => Data.SteamFind && FindsAsked;
        void FindSteam(bool yes) { Data.SteamFind = yes; Data.SteamFindAsked = true; Data.SteamFindFor = _self.Id; Save(); }

        /// <summary>the account that this was meant for is still the one that is signed in to Steam</summary>
        bool StillMe(ulong me)
        {
            if (_self.Id != me) return false;
            if (!OperatingSystem.IsWindows()) return true;
            SteamPlace.Folder(out uint now);
            return now == 0 || SteamBase + now == me;   // (0: Steam is closed)
        }

        /// <summary>Steam has not written its list again since it was read: somebody who was removed there is told nothing more</summary>
        bool ListStands() => _steamFile.Length == 0 || File.GetLastWriteTimeUtc(_steamFile) == _steamStamp;

        /// <summary>a friend whose account this player confirmed, who is on the Steam list, and whose PC names that account now too (another person can sit there)</summary>
        bool Known(Friend f) => !f.Claimed && OnSteam(f.SteamId) && _says.GetValueOrDefault(f.Code) == f.SteamId;

        /// <summary>the open question whether the account that a friend's PC names is theirs</summary>
        Asker? SteamAsked(Friend f) => _askers.Values.FirstOrDefault(a => a.Kind == "steam" && a.Friend == f && a.Id.Length > 0 && a.Steam == f.SteamId && f.Claimed);

        /// <summary>adding by itself, in a sentence: there is no server that knows who has this add-on, so somebody has to be the first</summary>
        string SteamHow()
        {
            if (_steam is not { Count: > 0 }) return "";
            if (!Finds) return "AUTO-ADD is off: press it to have friends of your friends added by themselves.";
            if (Data.List.FirstOrDefault(f => SteamAsked(f) != null) is { } open) return "AUTO-ADD waits for you: on the FRIENDS tab, confirm which Steam account is " + open.Name + "'s.";
            var sure = Data.List.Where(f => !f.Claimed && f.Code.Length > 0 && OnSteam(f.SteamId)).Select(f => f.Name).ToList();
            return sure.Count == 0 ? "AUTO-ADD needs a first friend: pick somebody, press ADD FRIEND. From then on their friends and yours find each other."
                : "AUTO-ADD is on: a Steam friend of yours who is also a friend of " + (sure.Count == 1 ? sure[0] : "one of your " + sure.Count + " friends here") + " is added by itself. Everybody else: ADD FRIEND.";
        }

        /// <summary>whether something personal may go to a friend: asked before each packet, also of a repetition</summary>
        bool MayTell(Presence line, Friend f, string code) => !_disposed && _presence == line && Data.List.Contains(f) && f.Code == code && f.By.Length == 0 && !Data.IsBlocked(f.Name) && !Data.BlockedAddress(code);

        /// <summary>every ten minutes, never during a game: Steam's names</summary>
        void Mirror()
        {
            if (_steam != null && DateTime.UtcNow - _steamAt < TimeSpan.FromMinutes(10)) return;
            ReadSteam();
            foreach (var f in Data.List.Where(f => !f.Claimed).ToList()) if (SteamName(f.SteamId) is { Length: > 0 } name) Rename(f, name);
        }

        /// <summary>a friend is called what Steam calls them, unless this player chose another name or somebody else has it</summary>
        void Rename(Friend f, string name)
        {
            name = ShortName(name);
            if (name.Length == 0 || f.Named || f.Name == name || Data.IsBlocked(name) || Data.Find(name) is { } other && other != f || Talk.Busy(f.Name)) return;
            if (f.Plays.Length == 0) f.Plays = f.Name;   // (the game's reports go on naming them so)
            string before = f.Name;
            f.Name = name;
            Renamed(before, name);
            Save();
            Changed();
        }

        void Renamed(string before, string name)
        {
            Talk.Rename(before, name);
            for (int i = 0; i < _invites.Count; i++) if (_invites[i].Name == before) _invites[i] = _invites[i] with { Name = name };
            _shell.Renamed(before, name);
        }

        /// <summary>an account goes to one friend only</summary>
        bool Link(Friend f, ulong id, bool sure)
        {
            if (f.SteamId != id)
            {
                if (f.SteamId != 0 && !(sure && f.Claimed) || !Account(id) || id == _self.Id || !sure && f.NotTheirs.Contains(id) || Data.List.Any(x => x.SteamId == id)) return false;
                f.SteamId = id;
                f.Claimed = true;
            }
            if (sure) { f.Claimed = false; f.NotTheirs.Remove(id); }
            return true;
        }

        /// <summary>every tick for a friend who is online, never during a game: what they may know of this player's Steam</summary>
        void Reveal(Friend f, IPEndPoint to)
        {
            if (_presence is not { } line) return;
            string code = f.Code;
            if (!line.Online(to.Address)) { _knowTold.Remove(code); _says.Remove(code); _revealed.RemoveWhere(r => r.StartsWith(code + "|")); if (f.SteamId != 0) _knows.Remove(f.SteamId); return; }
            // (who is signed in to Steam now, not when the list was read: a friend's PC goes by what is said here)
            if (_self.Id != 0 && !StillMe(_self.Id)) ReadSteam();
            ulong mine = _self.Id;
            bool Me() => _self.Id == mine && (mine == 0 || StillMe(mine));
            if (!Me()) return;
            string me = mine + "\n" + MyName() + "\n" + Plays(), once = code + "|" + me;
            if (!_revealed.Contains(once))
            {
                if (_revealing.TryGetValue(code, out var last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(1)) return;
                _revealing[code] = DateTime.UtcNow;
                Tell(line, f, code, to, "who", me, 3, _ => _revealed.Add(once), Me);
                return;
            }
            if (!Finds || !Known(f) || _knowTold.TryGetValue(code, out var told) && DateTime.UtcNow - told < KnowAgain) return;
            if (!StillMe(mine)) return;
            if (!ListStands()) { if (DateTime.UtcNow - _steamAt > TimeSpan.FromSeconds(3)) ReadSteam(); return; }   // (Steam wrote it since, or it could not be read whole)
            _knowTold[code] = DateTime.UtcNow;
            TellList(line, f, code, to);
        }

        /// <summary>somebody whose address another friend's PC gave: it is told who this is. When both say the account that the other one knows, no question is needed (Vouched)</summary>
        void Vouch(Friend f, IPEndPoint to)
        {
            if (_presence is not { } line || _self.Id == 0 || !Finds || f.SteamId == 0 || f.Claimed || !StillMe(_self.Id)) return;
            string code = f.Code;
            if (_met.TryGetValue(code + VouchMark, out var last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(1)) return;
            _met[code + VouchMark] = DateTime.UtcNow;
            ulong mine = _self.Id;
            _ = line.TellAsync(to, "who", mine + "\n" + MyName() + "\n" + Plays(), () => !_disposed && _presence == line && Finds && StillMe(mine) && Data.List.Contains(f) && f.Code == code && f.By.Length > 0 && !Data.BlockedAddress(code), 1);
        }
        const string VouchMark = " vouch";

        async void TellList(Presence line, Friend f, string code, IPEndPoint to)
        {
            var ids = _steam!.Select(s => ((uint)(s.Id - SteamBase)).ToString("X8")).Take(KnowPart * KnowParts).ToList();
            string set = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(2));
            int of = (ids.Count + KnowPart - 1) / KnowPart;
            ulong mine = _self.Id, theirs = f.SteamId;   // (looked at again before each packet: whose list it is, and that they are on it)
            for (int i = 0; i < of; i++)
                if ((await line.TellAsync(to, "know", $"{set}.{i}.{of}." + string.Concat(ids.Skip(i * KnowPart).Take(KnowPart)), () => Finds && f.SteamId == theirs && Known(f) && StillMe(mine) && ListStands() && MayTell(line, f, code))).Length == 0)
                {
                    if (!ListStands()) _knowTold.Remove(code);   // (begun anew with the list as it is now)
                    return;
                }
        }

        /// <summary>who, know, meet: from a friend's address (Presence lets nobody else's through)</summary>
        void SteamWord(Presence.Word w, List<Friend> at)
        {
            if (at.Count == 0) return;
            switch (w.Kind)
            {
                case "who":
                    var said = w.Text.Split('\n');
                    if (said.Length != 3 || !ulong.TryParse(said[0], System.Globalization.NumberStyles.None, null, out ulong id)) break;
                    _presence!.Answer(w, "ok");
                    var f = at.Count == 1 ? at[0] : at.FirstOrDefault(x => x.SteamId == id && id != 0);   // (two friends in one home: only who is known)
                    if (f == null) break;
                    _says[f.Code] = id;
                    if (DateTime.UtcNow - _revealing.GetValueOrDefault(f.Code) > TimeSpan.FromMinutes(2)) _revealed.RemoveWhere(r => r.StartsWith(f.Code + "|"));   // (their PC begins anew: it is told again as well)
                    if (ShortName(said[2]) is { Length: > 0 } plays && f.Plays != plays) { f.Plays = plays; Save(); }
                    if (id == 0 || !Link(f, id, false)) break;
                    Save();
                    if (f.Claimed && OnSteam(id)) Ask(f.Name, f.Code, account: id);   // (called what this player's Steam list says only after the yes)
                    else Rename(f, SteamName(id) is { Length: > 0 } known ? known : said[1]);
                    Changed();
                    break;

                case "know":
                    var m = Regex.Match(w.Text, "^([0-9A-F]{4})\\.([0-9])\\.([0-9]{1,2})\\.((?:[0-9A-F]{8}){1,80})\\z");
                    if (!m.Success) break;
                    _presence!.Answer(w, "ok");
                    int of = int.Parse(m.Groups[3].Value), part = int.Parse(m.Groups[2].Value);
                    if (!Finds || at.Count != 1 || !Known(at[0]) || of is 0 or > KnowParts || part >= of) break;
                    ulong whose = at[0].SteamId;
                    if (!_knows.TryGetValue(whose, out var k) || k.Set != m.Groups[1].Value || k.Of != of) k = (m.Groups[1].Value, new(), of, k.All ?? new(), k.At);
                    k.Parts[part] = m.Groups[4].Value;
                    if (k.Parts.Count == of)
                    {
                        k.All = string.Concat(k.Parts.Values).Chunk(8).Select(c => Convert.ToUInt32(new string(c), 16)).ToHashSet();
                        k.At = DateTime.UtcNow;
                    }
                    _knows[whose] = k;
                    Introduce();
                    break;

                case "meet":
                    var to = w.Text.Split('\n');
                    if (to.Length != 2 || !ulong.TryParse(to[0], System.Globalization.NumberStyles.None, null, out ulong who) || Friends.CodeOf(to[1]) != to[1] || to[1].Length == 0) break;
                    _presence!.Answer(w, "ok");
                    if (Finds && at.FirstOrDefault(Known) is { } by) MeetSteam(who, to[1], by.Name);
                    break;
            }
        }

        /// <summary>friends of this player who are on each other's Steam lists, and may not have each other here yet</summary>
        void Introduce()
        {
            if (!Finds || _presence is not { } line) return;
            if (!ListStands()) ReadSteam();
            var here = Data.List.Where(f => Known(f) && MayTell(line, f, f.Code) && _knows.TryGetValue(f.SteamId, out var k) && DateTime.UtcNow - k.At < KnowFor
                && AddressOf(f.Code, _port) is { } at && line.Online(at.Address)).ToList();
            bool Has(Friend a, Friend b) => _knows[a.SteamId].All.Contains((uint)(b.SteamId - SteamBase));
            void Send(Friend a, Friend b)
            {
                string once = a.Code + "|" + b.SteamId + "|" + b.Code;
                if (!_introduced.Add(once)) return;
                string code = a.Code, bCode = b.Code;
                ulong mine = _self.Id, aId = a.SteamId, bId = b.SteamId;
                async void Go(IPEndPoint to)
                {
                    string got = await line.TellAsync(to, "meet", bId + "\n" + bCode, () => Finds && a.SteamId == aId && b.SteamId == bId && Known(a) && Known(b) && StillMe(mine) && ListStands() && MayTell(line, a, code) && MayTell(line, b, bCode));
                    if (got.Length == 0) _introduced.Remove(once);
                }
                Go(AddressOf(code, _port)!);
            }
            for (int i = 0; i < here.Count; i++)
                for (int j = i + 1; j < here.Count; j++)
                    if (Has(here[i], here[j]) && Has(here[j], here[i]) && !AddressOf(here[i].Code, _port)!.Address.Equals(AddressOf(here[j].Code, _port)!.Address))
                    { Send(here[i], here[j]); Send(here[j], here[i]); }
        }

        void MeetSteam(ulong id, string code, string by)
        {
            string name = SteamName(id);
            if (name.Length == 0 || id == _self.Id || code == MyCode() || Data.NoAuto.Contains(id) || Data.Refused.Contains(code) || Data.BlockedAddress(code) || Data.IsBlocked(name)) return;
            var f = Data.List.FirstOrDefault(x => x.SteamId == id);
            if (f != null)
            {   // (an address that is known changes only with its owner's own proof: Meet.cs)
                if (f.Code.Length > 0) return;
                f.Code = code; f.By = by;
                Message = "Filled in " + f.Name + "'s address: " + by + " is a friend of both of you.";
            }
            else
            {
                if (Data.List.Any(x => x.Code == code) || Data.List.Count >= 500 || _auto >= AutoMax) return;
                if (Data.Find(name) != null) { _claims[code] = id; Ask(name, code); return; }   // (a name that this player typed: is it them?)
                _auto++;
                Data.List.Add(new Friend { Name = name, SteamId = id, Code = code, By = by });
                Message = name + " was added by itself: on your Steam list, and a friend of " + by + ".";
            }
            Note("a Steam friend was introduced");
            Save();
            Tick();
        }

        /// <summary>an address that only another friend's PC gave: before anything personal goes there, this player says that it is them</summary>
        async Task<bool> IsThem(Friend? f, bool overGame, IFriendsFront front)
        {
            if (f == null || f.By.Length == 0) return true;
            string code = f.Code, by = f.By; ulong account = f.SteamId;
            if (overGame) { Message = "Is it really " + f.Name + "? Say so on the FRIENDS page after the game: the address came from " + by + "'s PC."; return false; }
            var said = await front.Ask(new FriendsAsk { Text = $"Is this really {f.Name}?\n\nTheir address ({code}) came from {by}'s PC, not from {f.Name}. If you are not sure, ask {f.Name} on Steam first.", Yes = "It is them", No = "Not now" });
            if (!said.Yes) return false;
            if (!Data.List.Contains(f) || f.Code != code || f.By != by || f.SteamId != account || Data.IsBlocked(f.Name) || Data.BlockedAddress(code)) { Message = "That changed just now, so nothing was done. Look again, then press it."; return false; }
            f.By = "";
            Data.Refused.Remove(code);
            if (_askers.TryGetValue(code, out var open) && open.Kind == "them") { Asked(code, "added", false); Close(open); }
            Save();
            Tick();
            return true;
        }

        void SteamPage(string url, string done)
        {
            try { _shell.Open(url); Message = done; }
            catch (System.ComponentModel.Win32Exception e) { Message = "Steam did not open: " + e.Message; }
        }
    }
}
