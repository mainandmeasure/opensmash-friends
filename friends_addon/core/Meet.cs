// SPDX-License-Identifier: GPL-3.0-or-later
// Friends' addresses without typing them, all from PC to PC:
//   add   "my name is ...": goes to a friend who does not answer yet, because this PC is not in their list. It puts them there by itself,
//         and they are told, with REMOVE. Only somebody who claims to be another friend, or one too many in a day, is asked about.
//   in    a guest tells the host of a private lobby who joined, with that lobby's secret as the proof of having been invited.
//   plays the same two tell each other their names in the game, by which its log knows them.
//   move  "I have a new address": proven with a key that the two PCs gave each other (key) while they knew each other's address.
// A name proves nothing: an address that is known changes by move only. Who comes with a friend's name from an address this PC does not have for
// them is asked about, once.
// The first key a friend's PC gives is kept; another one after it is taken only when the player says so.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public sealed partial class Engine
    {
        const int AskersMax = 5, NameMax = 32, CameMax = 10;
        readonly List<DateTime> _came = new();   // who was put on the list by their own word lately
        const string KeyMark = " key";
        readonly Dictionary<string, DateTime> _met = new();      // by friend's code: when they were last told something
        readonly HashSet<string> _keyed = new();                 // name|code|my address: told in this session
        /// <summary>a question that is open. It is for this friend's entry as it was then, this address, this key and this account: a yes to it is for nothing else.
        /// Kind: new, address, key (their PC gives another key than before), steam (is that account theirs?), them (something came from an address that only another friend's PC gave)</summary>
        sealed record Asker(string Id, string Kind, string Name, string Code, Friend? Friend, string Before, string Key, ulong Steam, DateTime At);
        readonly Dictionary<string, Asker> _askers = new();   // by code; " steam" behind it: about the account
        static readonly string[] Questions = { "wants to be your friend", "has a new address?", "set up anew?", "their Steam account?", "is it really them?" };
        static int QuestionOf(string kind) => Array.IndexOf(new[] { "new", "address", "key", "steam", "them" }, kind);
        const string Requests = "Approve if they sent you this message";
        const string Changed0 = "That changed just now, so nothing was done. Look again, then press it.";

        static string ShortName(string name) { name = Talk.Clean(name ?? "").Trim(); return name.Length > NameMax ? "" : name; }

        /// <summary>this PC's room code: from the router when it told its address, else as the game wrote it when it last hosted</summary>
        string MyCode() => Presence.Here is { } here ? Friends.RoomCode(here, PrivatePlay.Port) : PrivatePlay.Reachable(_ports.Address) ? Friends.RoomCode(IPAddress.Parse(_ports.Address), PrivatePlay.Port)
            : _seen.Length > 0 ? Friends.RoomCode(IPAddress.Parse(_seen), PrivatePlay.Port) : Friends.MyCode(_root);

        string _seen = "";      // this PC's address as the internet sees it (Seen.cs), when the router does not tell it
        DateTime _seenAt;
        /// <summary>every half hour, and when it is needed now: so that nobody has to host a lobby first to be given to a friend</summary>
        async Task SeeSelf(bool now = false)
        {
            if (_disposed || Presence.Here != null || PrivatePlay.Reachable(_ports.Address) || DateTime.UtcNow - _seenAt < (now ? TimeSpan.FromSeconds(5) : TimeSpan.FromMinutes(30))) return;
            _seenAt = DateTime.UtcNow;
            if (await Seen.Ask() is { Length: > 0 } seen && !_disposed && seen != _seen) { _seen = seen; Changed(); }
        }

        static string Proof(string key, string number, string code) =>
            Convert.ToHexString(HMACSHA256.HashData(Encoding.ASCII.GetBytes(key), Encoding.ASCII.GetBytes("OpenSmash move|" + number + "|" + code)));

        /// <summary>once a minute for each friend: what they need to know of this PC</summary>
        void Greet(Friend f, IPEndPoint to)
        {
            if (_presence is not { } line || _met.TryGetValue(line.Online(to.Address) ? f.Code + KeyMark : f.Code, out var last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(1)) return;
            string my = MyCode(), code = f.Code;
            if (line.Online(to.Address))
            {
                string once = f.Name + "|" + code + "|" + my;
                if (_keyed.Contains(once) && f.KnownAs == my) return;
                _met[code + KeyMark] = DateTime.UtcNow;   // (a minute of its own: who comes online right after an "add" is given the key at once)
                if (f.Mine.Length == 0) { f.Mine = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)); Save(); }
                Tell(line, f, code, to, "key", f.Mine, 3, _ => { _keyed.Add(once); f.KnownAs = my; Save(); });
            }
            else if (f.KnownAs.Length > 0 && my.Length > 0 && my != f.KnownAs)
            {
                _met[code] = DateTime.UtcNow;
                string number = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
                Tell(line, f, code, to, "move", number + "." + my + "." + Proof(f.Mine, number, my), 2, _ => { f.KnownAs = my; Save(); });
            }
            else if (f.Mine.Length == 0 && MyName() is { Length: > 0 } name)
            {
                _met[code] = DateTime.UtcNow;
                Tell(line, f, code, to, "add", f.Answer.Length > 0 ? name + "\n" + _self.Id + "\n" + f.Answer : _self.Id != 0 ? name + "\n" + _self.Id : name, 1, _ => { });
            }
        }

        async void Tell(Presence line, Friend f, string code, IPEndPoint to, string kind, string text, int tries, Action<string> told, Func<bool>? also = null)
        {
            string got = await line.TellAsync(to, kind, text, () => MayTell(line, f, code) && also?.Invoke() != false, tries);
            if (got.Length > 0 && !_disposed && Data.List.Contains(f) && f.Code == code) told(got);
        }

        /// <summary>the private lobby that a game was sent to: that game, until the invite's end, and for that friend only</summary>
        sealed record Entering(string Code, string Room, GameId Game, DateTime Until, Friend? Friend);
        Entering? _entering;
        bool Inside(Entering e) => !_disposed && _ours == e.Game && e.Until > DateTime.UtcNow && !Data.BlockedAddress(e.Code) && (e.Friend is not { } f || Data.List.Contains(f) && f.Code == e.Code && !Data.IsBlocked(f.Name));

        /// <summary>while that game runs: once its log names the other player it is in the room, and the host is told</summary>
        void LookIn()
        {
            if (_entering is not { } e || _starting) return;
            if (!Inside(e)) { _entering = null; return; }
            try
            {
                using var log = new FileStream(Path.Combine(_root, "build", "play.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                log.Seek(Math.Max(0, log.Length - 65536), SeekOrigin.Begin);
                if (!new StreamReader(log).ReadToEnd().Contains("[rb] handshake: ")) return;
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return; }
            _entering = null;
            TellHost(e);
        }

        /// <summary>after joining a private lobby: its host learns who came, and this PC the host's name</summary>
        async void TellHost(Entering e)
        {
            string code = e.Code, room = e.Room;
            if (_presence is not { } line || !Friends.IsSecret(room) || AddressOf(code, _port) is not { } to) return;
            string got = await line.TellAsync(to, "in", room + "|" + MyName(), () => _presence == line && Inside(e));
            if (_disposed || got.Length == 0 || Data.BlockedAddress(code)) return;
            Beside(code);
            string plays = await line.TellAsync(to, "plays", room + "|" + Plays(), () => _presence == line && Inside(e) , 3);
            if (_disposed || Data.BlockedAddress(code)) return;
            string name, called = "";
            try { called = ShortName(new UTF8Encoding(false, true).GetString(Convert.FromBase64String(plays))); } catch (Exception x) when (x is FormatException or ArgumentException) { }
            try { name = ShortName(new UTF8Encoding(false, true).GetString(Convert.FromBase64String(got))); } catch (Exception x) when (x is FormatException or ArgumentException) { return; }
            if (Data.List.Where(f => f.Code == code).ToList() is { Count: > 0 } mine)
            {
                Data.History.RemoveAll(h => h.Name == "Lobby " + code);
                if (mine.Count == 1) { mine[0].Came = false; if (called.Length > 0) mine[0].Plays = called; }
                Save();
                return;
            }
            if (name.Length == 0 || Data.IsBlocked(name)) return;
            Data.History.RemoveAll(h => h.Name == "Lobby " + code);
            Together(name, code, "you joined their lobby", called);
        }

        // Someone this PC played with in a private lobby: one press away from being a friend, or from having their address filled in.
        void Together(string name, string code, string how, string plays = "")
        {
            var friend = Data.Find(name) ?? (plays.Length > 0 ? Data.Who(plays, "") : null);
            if (friend == null)
            {
                Data.Seen(name, code, how, DateTime.UtcNow);
                if (plays.Length > 0 && Data.History.FirstOrDefault(h => h.Name == name) is { } row) row.Plays = plays;
            }
            else { Ask(friend.Name, code); return; }   // (the lobby's secret says that they were invited, not who they are)
            Save();
            Changed();
        }

        void Met(Presence.Word w)
        {
            string code = Friends.RoomCode(w.From.Address, PrivatePlay.Port);
            if (_presence == null || Data.BlockedAddress(code)) return;
            var at = Data.List.Where(f => AddressOf(f.Code, _port)?.Address.Equals(w.From.Address) == true).ToList();
            if (at.Count > 0 && w.Kind is "key" or "who" or "know" or "meet")
            {   // (an address that this player has not confirmed gives no key, no name and no introduction. Not answered: it is told again after the yes)
                at.RemoveAll(f => f.By.Length > 0);
                if (at.Count == 0) return;
            }
            switch (w.Kind)
            {
                case "add":
                    var said = w.Text.Split('\n');
                    if (said.Length == 3 && Answered(said[2], code) || at.Count > 0) break;   // (first the number: another friend can live behind the same address)
                    Claim(said[0], code, said.Length > 1 && ulong.TryParse(said[1], NumberStyles.None, null, out ulong steam) ? steam : 0);
                    break;

                case "key":
                    if (at.Count == 0 || !Regex.IsMatch(w.Text, "^[0-9A-F]{32}\\z")) break;
                    if (at.Count == 1 && at[0].Theirs.Length > 0 && at[0].Theirs != w.Text) { Ask(at[0].Name, at[0].Code, w.Text); break; }   // (not answered: it is told again after a yes)
                    if (at.Count == 1 && at[0].Theirs.Length == 0) { at[0].Theirs = w.Text; Save(); }   // (two friends in one home: neither can be told apart, so neither moves by itself)
                    _presence.Answer(w, "ok");
                    break;

                case "who": case "know": case "meet": SteamWord(w, at); break;

                case "in":
                    int bar = w.Text.IndexOf('|');
                    if (bar < 0 || !Data.KeyUsed || Data.Key.Length == 0 || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(w.Text[..bar]), Encoding.UTF8.GetBytes(Data.Key))) break;
                    _presence.Answer(w, Convert.ToBase64String(Encoding.UTF8.GetBytes(MyName() is { Length: > 0 } mine ? mine : " ")));
                    Beside(code);
                    string guest = ShortName(w.Text[(bar + 1)..]);
                    if (at.Count == 1) at[0].Came = false;
                    if (at.Count == 0 && guest.Length > 0 && !Data.IsBlocked(guest)) Together(guest, code, "joined your lobby");
                    break;

                case "plays":
                    int cut = w.Text.IndexOf('|');
                    if (cut < 0 || !Data.KeyUsed || Data.Key.Length == 0 || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(w.Text[..cut]), Encoding.UTF8.GetBytes(Data.Key))) break;
                    _presence.Answer(w, Convert.ToBase64String(Encoding.UTF8.GetBytes(Plays() is { Length: > 0 } own ? own : " ")));
                    string plays = ShortName(w.Text[(cut + 1)..]);
                    if (plays.Length == 0) break;
                    if (at.Count == 1) at[0].Plays = plays;
                    else if (at.Count == 0 && Data.History.Where(h => h.Code == code).Take(2).ToList() is { Count: 1 } row) row[0].Plays = plays;   // (their name in this game's log: the same row)
                    Save();
                    Changed();
                    break;

                case "move":
                    var m = Regex.Match(w.Text, "^([0-9]{1,12})\\.([0-9A-Z]{5}-[0-9A-Z]{5})\\.([0-9A-F]{64})\\z");
                    // (the address in the proof is the one it came from: a copy sent from elsewhere is worth nothing)
                    if (!m.Success || AddressOf(m.Groups[2].Value, _port)?.Address.Equals(w.From.Address) != true) break;
                    string number = m.Groups[1].Value, code2 = m.Groups[2].Value;
                    var friend = Data.List.FirstOrDefault(f => f.Theirs.Length == 32 && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Proof(f.Theirs, number, code2)), Encoding.ASCII.GetBytes(m.Groups[3].Value)));
                    if (friend == null || Data.IsBlocked(friend.Name)) break;
                    long when = long.Parse(number, CultureInfo.InvariantCulture);
                    if (friend.Code != code2)
                    {
                        if (when <= friend.Moved) break;
                        string before = friend.Code;
                        friend.Code = code2; friend.Moved = when;
                        Release(before);
                        Message = friend.Name + " has a new address: updated by itself.";
                        Note("a friend moved");
                        Save();
                        Tick();
                    }
                    _presence?.Answer(w, "ok");
                    break;
            }
        }

        readonly Dictionary<string, string> _numbers = new();   // by code: the number of a request that is asked about

        /// <summary>a friend request that this player copied from a chat: asked about, never taken by itself</summary>
        void Requested(string name, string code, ulong steam, string number)
        {
            if (code == MyCode() || steam != 0 && steam == _self.Id || Data.BlockedAddress(code) || Data.List.FirstOrDefault(f => f.Code == code) is { By: "" }) return;
            Data.Refused.Remove(code);   // (they copied it themselves: a no of before does not count)
            if (_numbers.Count > 50) _numbers.Clear();
            if (number.Length > 0) _numbers[code] = number; else _numbers.Remove(code);
            Claim(name, code, steam, true);
        }

        /// <summary>the number that went to one friend's chat came back: they approved, and that is their address</summary>
        bool Answered(string number, string code)
        {
            if (number.Length != 16) return false;
            var f = Data.List.FirstOrDefault(x => x.Sent.Length == 16 && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(x.Sent), Encoding.UTF8.GetBytes(number)));
            if (f == null || Data.IsBlocked(f.Name)) return false;
            Settle(f, code);
            f.Sent = ""; f.Came = false;
            Data.Refused.Remove(code);
            Asked(code, "", false);
            _askers.Remove(code);
            _shell.EndAsk(code);
            Message = f.Name + " approved: you are friends now.";
            Note("a friend request was approved");
            Save();
            _shell.Added(f.Name, code);
            Tick();
            return true;
        }

        /// <summary>someone says who they are, and perhaps which Steam account is theirs</summary>
        void Claim(string name, string code, ulong steam, bool ask = false)
        {
            name = ShortName(name);
            if (Account(steam) && steam != _self.Id)
            {
                _claims[code] = steam;
                if (Data.List.FirstOrDefault(f => f.SteamId == steam) is { } mine) name = mine.Name;
                else if (SteamName(steam) is { Length: > 0 } known) name = known;
            }
            else _claims.Remove(code);
            if (_claims.Count > 50) _claims.Clear();
            if (ask || !Welcome(name, code)) Ask(name, code);
        }

        /// <summary>who added this player is on this list too, by itself. False: that is asked first, or not done at all</summary>
        bool Welcome(string name, string code)
        {
            if (name.Length == 0 || code.Length == 0 || Data.IsBlocked(name) || Data.BlockedAddress(code) || Data.Refused.Contains(code) || Data.List.Any(x => x.Code == code)) return false;
            if (Data.Find(name) != null) return false;   // (a friend's name does not say that it is them: that is one question)
            _came.RemoveAll(t => DateTime.UtcNow - t > TimeSpan.FromHours(12));
            if (_came.Count >= CameMax || Data.List.Count >= 500) return false;
            _came.Add(DateTime.UtcNow);
            var f = new Friend { Name = name, Came = true };
            Data.List.Add(f);
            Settle(f, code);
            if (_claims.TryGetValue(code, out ulong steam) && !Data.NoAuto.Contains(steam)) Link(f, steam, false);
            Data.History.RemoveAll(h => h.Code == code && Questions.Contains(h.How));
            _askers.Remove(code);
            _shell.EndAsk(code);
            Message = f.Name + " added you: you are on each other's friends list now.";
            Note("added by a friend's word");
            Save();
            _shell.Added(f.Name, code);
            Tick();
            return true;
        }

        /// <summary>that is their address from now on. What was agreed with the PC before does not count for this one</summary>
        void Settle(Friend f, string code)
        {
            string before = f.Code;
            f.Code = code; f.By = ""; f.Theirs = ""; f.KnownAs = ""; f.Moved = 0;
            _keyed.RemoveWhere(k => k.StartsWith(f.Name + "|"));
            if (before == code) return;
            ResetTennis(f, before);
            if (f.Claimed) { f.SteamId = 0; f.Claimed = false; }
            Release(before);
            if (before.Length > 0) NoReports(f);
        }

        // Someone who has this PC's address wants to be in the list, or a friend seems to have another address, key or Steam account.
        // Asked once; when it is another thing by now, the question before counts no more.
        void Ask(string name, string code, string key = "", ulong account = 0)
        {
            if (name.Length == 0 || Data.IsBlocked(name) || account == 0 && Data.Refused.Contains(code)) return;
            foreach (var old in _askers.Where(a => DateTime.UtcNow - a.Value.At > TimeSpan.FromHours(12)).Select(a => a.Key).ToList()) _askers.Remove(old);
            var mine = Data.Find(name);
            string slot = account != 0 ? code + " steam" : code, kind = account != 0 ? "steam" : mine == null ? "new" : mine.Code != code ? "address" : mine.By.Length > 0 ? "them" : "key";
            ulong says = account != 0 ? account : kind == "them" ? 0 : _claims.GetValueOrDefault(code);
            bool quiet = false;
            if (_askers.TryGetValue(slot, out var last))
            {
                if (last.Friend == mine && last.Before == (mine?.Code ?? "") && last.Key == key && last.Kind == kind && last.Steam == says && (kind != "new" || last.Name == name)) return;
                if (kind == "new" && last.Name != name) Data.History.RemoveAll(h => h.Code == code && h.Name == last.Name && h.How == Questions[0]);   // (it is somebody else by their word now)
                quiet = DateTime.UtcNow - last.At < TimeSpan.FromMinutes(10);   // (no notification each time)
                _shell.EndAsk(slot);
            }
            else if (account == 0 && _askers.Keys.Count(k => !k.EndsWith(" steam")) >= AskersMax) return;
            var ask = _askers[slot] = new Asker(Guid.NewGuid().ToString("N"), kind, name, code, mine, mine?.Code ?? "", key, says, DateTime.UtcNow);
            string steam = kind != "steam" && OnSteam(ask.Steam) ? " They say they are " + SteamName(ask.Steam) + " from your Steam friends." : "";
            var known = Data.History.FirstOrDefault(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase));
            if (known == null || known.Code.Length == 0 || known.Code == code)   // (a name alone does not replace an address that is known)
            {
                if (known == null) Data.History.Insert(0, known = new RecentPlayer { Name = name, Seen = DateTime.UtcNow });
                known.Code = code;
                known.How = Questions[QuestionOf(kind)];
                Save();
            }
            var (title, text, yes, said) = kind switch
            {
                "key" => (name + " set up Friends anew?", "Their PC gives another key than before. YES only if you know that they installed it again, or have another PC.", "YES", name + "'s PC was set up anew? See RECENT PLAYERS."),
                "address" when mine!.Code.Length == 0 && _numbers.ContainsKey(code) => (name + " wants to be your friend", Requests, "ACCEPT", name + " wants to be your friend: press APPROVE."),
                "address" when mine!.Code.Length == 0 => ("Is it really " + name + "?", name + " added you, and is on your list without an address. YES if it is them: then you can join, message and call each other." + steam, "YES", name + " added you. Is it them? See RECENT PLAYERS."),
                "address" => (name + " has a new address?", "Someone with that name writes from another address than you have. UPDATE only if you know it is them." + steam, "UPDATE", name + " writes from an address you do not have: see RECENT PLAYERS."),
                "steam" => ("Is " + name + " " + SteamName(account) + " on Steam?", "Their PC says so. YES only if you know it: then friends of both of you can be added by themselves.", "YES", name + "'s PC says they are " + SteamName(account) + " on Steam: see RECENT PLAYERS."),
                "them" => ("Is it really " + name + "?", $"Something came for you from the address that {mine!.By}'s PC gave for {name}. YES only if you know that it is them: then their messages, calls and invites arrive.", "YES", "Is it really " + name + " who writes to you? See RECENT PLAYERS."),
                "new" when _numbers.ContainsKey(code) => (name + " wants to be your friend", Requests, "ACCEPT", name + " wants to be your friend: press APPROVE."),
                _ => (name + " wants to be your friend", "ACCEPT puts you on each other's friends list." + steam, "ACCEPT", name + " wants to be your friend: press APPROVE."),
            };
            Message = said;
            if (!quiet && kind != "steam") _shell.Asks(slot, ask.Id, name, code, title, text, yes);
            Changed();
        }

        /// <summary>a message, a call or an invite from an address that this player has not confirmed: it is not shown and not
        /// answered. Whether it is them is asked, once. False: a confirmed friend is there too, or nobody</summary>
        bool Unconfirmed(IPAddress from)
        {
            var at = Data.List.Where(f => AddressOf(f.Code, _port)?.Address.Equals(from) == true && !Data.IsBlocked(f.Name) && !Data.BlockedAddress(f.Code)).ToList();
            if (at.Count == 0 || at.Any(f => f.By.Length == 0)) return false;
            Ask(at[0].Name, at[0].Code);
            return true;
        }

        /// <summary>the question of that number, when everything in it is still as it was asked</summary>
        Asker? Open(string id, string code) => _askers.Values.FirstOrDefault(a => a.Id == id) is { } q && q.Code == code
            && (q.Friend == null ? Data.Find(q.Name) == null : Data.List.Contains(q.Friend) && q.Friend.Code == q.Before && (q.Kind != "steam" || q.Friend.SteamId == q.Steam)) ? q : null;

        void Close(Asker q)
        {
            string slot = q.Kind == "steam" ? q.Code + " steam" : q.Code;
            if (_askers.TryGetValue(slot, out var now) && now == q) _askers[slot] = q with { Id = "" };   // (answered: kept, so that the same is not asked again)
            _shell.EndAsk(slot);
        }

        void Asked(string code, string how, bool account)
        {
            foreach (var h in Data.History.Where(h => h.Code == code && ((h.How == Questions[3]) == account && Questions.Contains(h.How))).ToList())
                if (how.Length > 0) h.How = how; else Data.History.Remove(h);
        }

        /// <summary>yes to such a question, or ADD on a recent player: the address goes to the friend of that name, or a new friend</summary>
        void Befriend(string name, string code, string id)
        {
            name = ShortName(name); code = Friends.CodeOf(code);
            if (name.Length == 0 || code.Length == 0) return;
            if (Data.IsBlocked(name) || Data.BlockedAddress(code)) { Message = name + " is blocked: press UNBLOCK on the BLOCKED tab first."; return; }
            var q = id.Length > 0 ? Open(id, code) : null;
            if (id.Length > 0 && q == null) { Message = Changed0; return; }
            var f = q != null ? q.Friend : Data.Find(name);
            if (q == null && f != null && !Data.History.Any(h => h.Code == code && string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase) && !Questions.Contains(h.How)))
            {   // (a question of an earlier run: what it was about is not known any more)
                Message = f.Name + "'s PC asks again by itself: wait a moment, then press it.";
                return;
            }
            if (q?.Kind == "steam")
            {
                if (!Link(f!, q.Steam, true)) { Message = Changed0; return; }
                Data.NoAuto.Remove(q.Steam);
                Asked(code, "friend", true);
                Close(q);
                Message = f!.Name + " is " + SteamName(q.Steam) + " on Steam.";
                Rename(f, SteamName(q.Steam));
                Save();
                Tick();
                return;
            }
            if (f == null) Data.List.Add(f = new Friend { Name = name });
            string before = f.Code;
            if (before != code || q?.Kind == "key") ResetTennis(f, before);
            if (before != code && f.Claimed) { f.SteamId = 0; f.Claimed = false; }
            f.Came = false;
            bool request = _numbers.Remove(code, out var number);
            f.Answer = number ?? "";
            f.Code = code; f.By = ""; f.Theirs = q?.Key ?? ""; f.KnownAs = ""; f.Moved = 0;   // (what was agreed with the PC before does not count for this one)
            _keyed.RemoveWhere(k => k.StartsWith(f.Name + "|"));
            if (q is { Steam: not 0 } && Link(f, q.Steam, request && OnSteam(q.Steam))) Data.NoAuto.Remove(q.Steam);   // (a request: this player copied it from that friend's chat and says that it is them)
            if (before != code) { Release(before); NoReports(f); }
            Asked(code, "added", false);
            Data.Refused.Remove(code);
            if (q != null) Close(q); else _shell.EndAsk(code);
            Message = f.Name + " is in your friends now, with their address.";
            Save();
            Tick();
            _ = AskHosting();
        }

        void Refuse(string code, string id)
        {
            if (code.Length == 0) return;
            var q = id.Length > 0 ? _askers.Values.FirstOrDefault(a => a.Id == id && a.Code == code) : null;   // (a no counts also when the entry changed meanwhile)
            if (id.Length > 0 && q == null) { Message = Changed0; return; }
            if (q?.Kind == "steam")
            {   // (they stay a friend: only the account is not theirs)
                if (q.Friend is { Claimed: true } f && f.SteamId == q.Steam) { f.SteamId = 0; f.Claimed = false; f.NotTheirs.Remove(q.Steam); f.NotTheirs.Add(q.Steam); if (f.NotTheirs.Count > 50) f.NotTheirs.RemoveAt(0); }
                Asked(code, "", true);
                Close(q);
                Save();
                return;
            }
            NotFrom(code);
            Asked(code, "", false);
            if (q != null) Close(q); else _shell.EndAsk(code);
            Save();
        }

        void NotFrom(string code) { if (code.Length > 0 && !Data.Refused.Contains(code)) Data.Refused.Add(code); }
    }
}
