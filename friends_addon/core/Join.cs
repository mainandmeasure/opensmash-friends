// SPDX-License-Identifier: GPL-3.0-or-later
// JOIN LOBBY without an invite. A private lobby's room has a name that nobody can guess, so its host is asked for it, from PC to PC:
//   knock   "may I come in?"; answered with the lobby (in.<room>.<end>), asked (its player is told), public, or none (no lobby there)
// Who was added by this player, or has played with them, is let in by itself (LET FRIENDS IN off: nobody is). Who only added this
// player is announced and needs an INVITE.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public sealed partial class Engine
    {
        static readonly TimeSpan KnockLife = TimeSpan.FromMinutes(5);
        readonly Dictionary<string, DateTime> _knocked = new();   // by code: when this player was last told that they want in

        void Knocked(Presence.Word w)
        {
            if (_presence is not { } line) return;
            var at = Data.List.Where(f => AddressOf(f.Code, _port)?.Address.Equals(w.From.Address) == true && f.By.Length == 0 && !Data.IsBlocked(f.Name) && !Data.BlockedAddress(f.Code)).ToList();
            if (at.Count == 0) { Unconfirmed(w.From.Address); return; }
            if (_running == "public") { line.Answer(w, "public"); return; }
            if (_running != "private" || _starting || !Playing() || !Hosts(out _)) { line.Answer(w, "none"); return; }
            string who = string.Join(" or ", at.Select(f => f.Name));
            bool open = Data.OpenLobby && at.Any(f => !f.Came);
            line.Answer(w, open ? "in." + Data.Key + "." + new DateTimeOffset(DateTime.UtcNow + KnockLife, TimeSpan.Zero).ToUnixTimeSeconds() : "asked");
            if (_knocked.TryGetValue(at[0].Code, out var told) && DateTime.UtcNow - told < TimeSpan.FromSeconds(20)) return;   // (the same press, repeated)
            _knocked[at[0].Code] = DateTime.UtcNow;
            Note(open ? "a friend came in without an invite" : "a friend asked to come in");
            Message = open ? who + " is joining your lobby." : who + " would like to join your lobby: INVITE lets them in.";
            _shell.Told(who, open ? "is joining your lobby" : "wants to join: INVITE lets them in");
            Changed();
        }

        // A friend's Battle Arena in the game's own Online menu: the game itself leads there
        string ArenaWay(string name, string code) => !Playing() ? name + " is in a Battle Arena: press PLAY, then Online > Smash > Battle Arenas > Join Arena > Friends' Arenas."
            : _lobby.Length > 0 && !ArenaListed(code) ? name + " is in a Battle Arena on another server region: choose the same one in Settings > Online."
            : name + " is in a Battle Arena: in the game, Online > Smash > Battle Arenas > Join Arena > Friends' Arenas.";

        string _toArena = "";   // the friend whose arena the game that starts now goes to
        DateTime _toArenaAt;
        /// <summary>once the game says which lobby server it is on: another one than the friend's never lists their arena, so the player is told</summary>
        void LookToArena()
        {
            if (_toArena.Length == 0) return;
            if (DateTime.UtcNow - _toArenaAt > TimeSpan.FromMinutes(5) || ArenaListed(_toArena) || !InArena(_toArena)) { _toArena = ""; return; }
            if (_lobby.Length == 0 || Data.List.FirstOrDefault(f => f.Code == _toArena) is not { } friend) return;
            _toArena = "";
            Message = ArenaWay(friend.Name, friend.Code);
            _shell.Told(friend.Name, "is on another server region: Settings > Online");
            Changed();
        }

        /// <summary>JOIN LOBBY on a friend's row</summary>
        async Task JoinFriend(Friend friend, IFriendsFront front, bool watch, bool arena)
        {
            if (friend.Code.Length == 0) { Message = friend.Name + "'s address is not known yet. It fills in by itself when they add you, or join your lobby."; return; }
            bool CanJoin(string room)
            {
                if (!(watch || arena) || Friends.Arena(room)) return true;
                Message = "Spectating needs a Battle Arena. Ask the host to open one.";
                return false;
            }
            string code = friend.Code;
            bool Still() => Data.List.Contains(friend) && friend.Code == code && (!arena || StateOf(code).StartsWith("HOST", StringComparison.Ordinal));
            // Only the newest invitation can be current. Ask the host again if it was for Classic.
            var invite = _invites.LastOrDefault(i => i.Code == code && i.Expires > DateTime.UtcNow);
            if (!arena && invite != null && (!watch || Friends.Arena(invite.Room))) { await Join(invite, front); return; }
            if (_presence is { } line && AddressOf(code, _port) is { } to && (line.Online(to.Address) || friend.Seen != null))
            {
                Message = "Asking " + friend.Name + "'s PC...";
                Changed();
                string said = await line.TellAsync(to, "knock", "1", () => _presence == line && Still() && !Data.BlockedAddress(code), 4);
                if (_disposed) return;
                if (!Still()) { Message = Changed0; Changed(); return; }
                var m = Regex.Match(said, @"^in\.([^.]+)\.([0-9]{1,11})\z");
                if (m.Success && Friends.IsSecret(m.Groups[1].Value))
                {
                    if (!CanJoin(m.Groups[1].Value)) return;
                    var until = DateTimeOffset.FromUnixTimeSeconds(long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)).UtcDateTime;
                    var most = DateTime.UtcNow + KnockLife;   // (two PCs' clocks: their answer came this moment)
                    if (until < most) until = most;
                    if (Friends.TooLate(until)) until = most;
                    friend.Came = false;
                    Note("joining by asking");
                    string room = m.Groups[1].Value;
                    async Task<bool> Confirm()
                    {
                        bool Current() => _presence == line && Still() && !Data.BlockedAddress(code);
                        string reply = await line.TellAsync(to, "knock", "1", Current, 4);
                        return Current() && Regex.IsMatch(reply, @"^in\." + Regex.Escape(room) + @"\.[0-9]{1,11}\z");
                    }
                    await StartRoom(false, code, friend.Name, room, front, until, Still, Instead("Close your game and join " + friend.Name + "'s lobby?"), confirm: arena ? Confirm : null);
                    return;
                }
                if (said == "none" && !Playing() && !_starting && _updating != "installing" && InArena(code) && front.StartArena())
                {
                    _toArena = code; _toArenaAt = DateTime.UtcNow;
                    Message = "Joining " + friend.Name + "'s arena: the game goes there by itself.";
                    Changed();
                    return;
                }
                if (said.Length > 0)
                {
                    Message = said switch
                    {
                        "asked" => friend.Name + " was told that you want to join: their INVITE lets you in.",
                        "public" => friend.Name + "'s lobby is public: PLAY, then Local Wireless > Rooms List.",
                        _ when InArena(code) => ArenaWay(friend.Name, code),
                        _ => friend.Name + " has no private lobby open. INVITE opens one for both of you.",
                    };
                    Changed();
                    return;
                }
                if (friend.Room.Length == 0)
                {
                    bool back = !Data.LastHost && Data.LastCode == code && Friends.IsSecret(Data.LastRoom) && !Data.LastEnded;
                    if (!back)
                    {   // (going there without the room's name ends in an empty room of another name)
                        Message = line.Online(to.Address) ? friend.Name + "'s Friends is an older version that cannot be asked: ask them to press INVITE." : friend.Name + "'s PC does not answer. They may be offline.";
                        Changed();
                        return;
                    }
                }
            }
            if (watch || arena) { Message = "No active Battle Arena was confirmed. Ask for an arena invite."; return; }
            if (!Data.LastHost && Data.LastCode == code && Friends.IsSecret(Data.LastRoom) && !Data.LastEnded) await StartRoom(false, code, friend.Name, Data.LastRoom, front, Data.LastUntil, Still, Instead("Close your game and go back to " + friend.Name + "'s lobby?"));   // (back into the lobby left before)
            else await StartRoom(false, code, friend.Name, RoomFor(friend), front, null, Still, Instead("Close your game and join " + friend.Name + "?"));   // (someone without this add-on: the .bat files' room)
        }

        /// <summary>the game that runs now, when it is this OpenSmash's: a lobby can take its place, once its player says so. Null: none runs, or not ours to close</summary>
        Replaced? Instead(string question)
        {
            if (!Playing()) return null;
            WatchGame();
            return _game is { } game && GameId.Of(game) is { } id && id.In(_root) ? new Replaced(id, question) { Whoever = true } : null;
        }
    }
}
