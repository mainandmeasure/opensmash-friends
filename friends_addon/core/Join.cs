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
            if (DateTime.UtcNow - _toArenaAt > TimeSpan.FromMinutes(5) || ArenaListed(_toArena)) { _toArena = ""; return; }
            if (_lobby.Length == 0 || !InArena(_toArena) || Data.List.FirstOrDefault(f => f.Code == _toArena) is not { } friend) return;
            _toArena = "";
            Message = ArenaWay(friend.Name, friend.Code);
            _shell.Told(friend.Name, "is on another server region: Settings > Online");
            Changed();
        }

        /// <summary>into the friend's Battle Arena: the game that runs walks there from its menu, else it is started and goes there. It waits
        /// for an arena that is only being opened (route\menu.lua). False: Message says what is in the way</summary>
        bool GoToArena(Friend friend, IFriendsFront front, Invite? invite = null)
        {
            if (ArenaFull(friend.Code)) return WaitForPlace(friend.Code);
            if (!Playing())
            {
                if (_starting || _updating == "installing") { Message = "One moment, then press Join again."; return false; }
                if (!front.StartArena(false)) { Message = ArenaWay(friend.Name, friend.Code); return false; }
            }
            Keeper.Expect(false, friend.Code, Environment.TickCount64);
            _way = new Way(false, friend.Code, friend.Name, !Playing(), DateTime.UtcNow + (Playing() ? Friends.InviteLife : StartFor), invite);
            Only(friend.Code);
            Message = Playing() ? "You go to " + friend.Name + "'s arena as soon as you are back at the main menu." : "Joining " + friend.Name + "'s arena: the game goes there by itself.";
            if (Playing()) WalkOn();
            return true;
        }

        /// <summary>somebody was invited: an own arena opens, now or at the main menu. False: this window cannot start the game</summary>
        bool OpenArena(IFriendsFront front)
        {
            if (!Playing() && (_starting || _updating == "installing" || !front.StartArena(true))) return false;
            Keeper.Expect(true, "", Environment.TickCount64);
            _way = new Way(true, "", "", !Playing(), DateTime.UtcNow + (Playing() ? Friends.InviteLife : StartFor), null);
            Only("");
            return true;
        }

        // Where the game goes by itself: once it runs (Starts: the launcher was asked for it), or once its player is back at its main
        // menu. The newest press counts; a friend who was removed or blocked meanwhile is not gone to.
        sealed record Way(bool Host, string Code, string Name, bool Starts, DateTime Until, Invite? From);
        static readonly TimeSpan StartFor = TimeSpan.FromMinutes(5);
        Way? _way;
        bool Mine(string code) => Data.List.Any(f => f.Code == code && f.By.Length == 0 && !Data.IsBlocked(f.Name) && !Data.BlockedAddress(code));

        void WalkOn()
        {
            if (_way is not { } way) return;
            if (!way.Host && !Mine(way.Code)) { _way = null; Only(""); return; }
            if (way.Starts ? Playing() : Playing() && _shell.Walk(way.Host, way.Host ? "Your arena opens by itself" : "Joining " + way.Name))
            {
                _way = null;
                Only(way.Code);
                if (!way.Starts) { Message = way.Host ? "Your arena opens by itself." : "Joining " + way.Name + "'s arena: the game goes there by itself."; Changed(); }
                return;
            }
            if (DateTime.UtcNow < way.Until) return;
            _way = null;
            Only("");
            Message = (way.Starts ? "The game did not start. " : "That took too long. ") + (way.Host ? "Press Invite again." : "Press Join again.");
            if (way.From is { } from && from.Expires > DateTime.UtcNow && !_invites.Any(i => i.Code == from.Code)) { _invites.Add(from); ShowInvites(); }   // (the invite is there again)
            Changed();
        }

        // While the game goes to one friend's arena, its list has only that one: it never walks into another friend's
        string _only = "";
        DateTime _onlyAt;
        void Only(string code) { (_only, _onlyAt) = (code, DateTime.UtcNow); (_toArena, _toArenaAt) = (code, DateTime.UtcNow); }
        bool Shows(string code)
        {
            if (_only.Length > 0 && _way == null && (DateTime.UtcNow - _onlyAt > TimeSpan.FromMinutes(5) || Here is { Arena: not 0 } here && here == There(_only))) _only = "";
            return _only.Length == 0 || _only == code;
        }

        // Who was invited is told which arena it is, also with LET FRIENDS IN off
        readonly Dictionary<string, DateTime> _welcome = new();
        bool Welcome(string code) => _welcome.TryGetValue(code, out var until) && DateTime.UtcNow < until;

        // ---- "come and play": a friend's message that is shown as an invite, with Join and Decline. An Invite without a room.
        static readonly TimeSpan ArenaInvite = TimeSpan.FromMinutes(10);
        readonly Dictionary<string, DateTime> _calls = new();   // by code: when they last invited

        bool Invited(string name)
        {
            if (Data.List.FirstOrDefault(f => f.Name == name) is not { Code.Length: > 0 } friend) return false;
            var now = DateTime.UtcNow;
            if (_calls.TryGetValue(friend.Code, out var last) && now - last < TimeSpan.FromSeconds(15) && _invites.Any(i => i.Code == friend.Code && i.Room.Length == 0)) return true;   // (pressed again: it is there already)
            _calls[friend.Code] = now;
            foreach (var before in _invites.Where(i => i.Code == friend.Code && i.Room.Length == 0).ToList()) Drop(before);   // (a private lobby's stays)
            while (_invites.Count >= InvitesMax) Drop(_invites[0]);
            _invites.Add(new Invite(Guid.NewGuid().ToString("N"), friend.Name, friend.Code, "", now + ArenaInvite));
            Message = friend.Name + " invites you to play.";
            Note("invited to an arena");
            ShowInvites();
            if (Playing()) _shell.Told(friend.Name, "invites you to their lobby");
            Changed();
            return true;
        }

        void JoinInvited(Invite invite, IFriendsFront front)
        {
            if (Data.List.FirstOrDefault(f => f.Code == invite.Code) is not { } friend) { Drop(invite); Message = Changed0; Changed(); return; }
            if (GoToArena(friend, front, invite))
            {
                Note("joining from an arena invite");
                Drop(invite);
                _ = Talk.Say(friend.Name, "On my way!");
            }
            Changed();
        }

        /// <summary>the invite was declined. Who waits in an arena for this player hears it</summary>
        void Decline(Invite invite)
        {
            Drop(invite);
            Message = "Declined.";
            if (invite.Room.Length == 0) _ = Talk.Say(invite.Name, "Can't play right now");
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
            if (invite is { Room.Length: 0 } && !watch) { JoinInvited(invite, front); return; }
            if (!arena && invite is { Room.Length: > 0 } && (!watch || Friends.Arena(invite.Room))) { await Join(invite, front); return; }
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
                if (said == "none" && InArena(code) && !watch) { GoToArena(friend, front); Changed(); return; }
                if (said == "none" && !InArena(code) && !watch && !arena)
                {   // nothing to join there: one more press, and both meet in an own arena
                    Message = friend.Name + " has no arena open. Press Invite: yours opens, and they get a Join button.";
                    Changed();
                    if ((await front.Ask(new FriendsAsk { Text = friend.Name + " has no arena open right now. Invite them to yours?", Yes = "Invite", No = "Not Now" })).Yes && Still()) await InviteFriend(friend.Name, front);
                    return;
                }
                if (said.Length > 0)
                {
                    Message = said switch
                    {
                        "asked" => friend.Name + " was told that you want to join: their INVITE lets you in.",
                        "public" => friend.Name + "'s lobby is public: PLAY, then Local Wireless > Rooms List.",
                        _ when InArena(code) => ArenaWay(friend.Name, code),
                        _ => friend.Name + " has no arena open. Press Invite: yours opens, and they get a Join button.",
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
