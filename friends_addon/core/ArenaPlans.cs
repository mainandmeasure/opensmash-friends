// SPDX-License-Identifier: GPL-3.0-or-later
// ArenaPlan and ArenaTrip in the running companion: who may be heard, and how a wish gets into the game.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;

namespace OpenSmash.FriendsCore
{
    public sealed partial class Engine
    {
        public ArenaPlan? Plan { get; private set; }
        public ArenaTrip? Trip { get; private set; }
        ArenaRoom? _planRoom;
        string _homeName = "", _homeScope = "", _partner = "";   // (by this player's own names: whose arena the trip began in, and who comes along)
        readonly Dictionary<string, (long At, int N)> _planWords = new();
        readonly Queue<string> _planIds = new();
        (string What, long At) _wish;
        bool _myFight;
        long _fightAt;
        FightEnd _end;

        // One thing at a time that only the game can do (NativeMenu asks for it); after three seconds it is not wanted any more
        void Wish(string what) => _wish = (what, Environment.TickCount64);
        public string TakeWish()
        {
            var (what, at) = _wish;
            if (string.IsNullOrEmpty(what)) return "";
            _wish = ("", 0);
            return Environment.TickCount64 - at < 3000 ? what : "";
        }

        int _outOf;   // the game that is in no arena, whatever number it still shows
        void RefreshPlan(int game)
        {
            if (game == 0 || _presence == null || !Data.Online) { Plan = null; _planRoom = null; Trip = null; _myFight = false; return; }
            if (ArenaState is not { } room) { Plan = null; _planRoom = null; return; }
            if (Plan == null || _planRoom != room)
            {
                _planRoom = room;
                _myFight = false;
                _planWords.Clear();
                var plan = Plan = new ArenaPlan(room.Host, MyName(), SendPlan);
                plan.Off += (kind, partner) => { if (plan == Plan) SetOff(kind, partner); };
            }
            Plan.Members(room.People, room.Leader);
            Plan.Tick();
        }

        // ---- the words: only a friend at their own address, in this arena or away from it with their place kept

        IPEndPoint? PlanFriend(string name) => Data.Find(name) is { Code.Length: > 0 } f && f.By.Length == 0 && f.Seen != null && !Data.IsBlocked(f.Name) && !Data.BlockedAddress(f.Code) ? AddressOf(f.Code, _port) : null;
        bool MayPlan(string name, bool home) => home || _seats.ContainsKey(name) || Plan is { Host: true } p && p.IsAway(name);

        void SendPlan(string name, string word)
        {
            bool home = Trip != null && name == _homeName;
            string scope = home ? _homeScope : _scope;
            if (_presence is not { } line || !MayPlan(name, home) || PlanFriend(name) is not { } to) return;
            _ = line.TellAsync(to, "plan1", scope + word, () => !_disposed && line == _presence && to.Equals(PlanFriend(name)), 5, 500);
        }

        void HearPlan(Presence.Word w)
        {
            if (Unconfirmed(w.From.Address) || w.Text.Length is < 17 or > 800) return;
            string scope = w.Text[..16], word = w.Text[16..];
            bool away = Trip != null && scope == _homeScope;
            string? name = Data.List.Select(f => f.Name).FirstOrDefault(n => w.From.Equals(PlanFriend(n)) && (away && n == _homeName || Plan != null && scope == _scope && MayPlan(n, false)));
            if (name == null) return;
            long now = Environment.TickCount64;
            var (at, n) = _planWords.GetValueOrDefault(name);
            if (now - at >= 10000) (at, n) = (now, 0);
            if (n >= 40) return;
            _planWords[name] = (at, n + 1);
            _presence?.Answer(w, "ok");
            string id = name + w.Id;   // (said again because the answer was lost: it counts once)
            if (_planIds.Contains(id)) return;
            _planIds.Enqueue(id);
            if (_planIds.Count > 64) _planIds.Dequeue();
            if (away && name == _homeName && word == "N") { Trip?.Call(); return; }
            if (scope == _scope) Plan?.Hear(name, word);
        }

        // ---- out and back

        void SetOff(TripKind kind, string partner)
        {
            if (Trip != null || ArenaState is not { Host: false } room || room.Leader.Length == 0) return;
            (_homeName, _homeScope, _partner) = (room.Leader, _scope, partner);
            ArenaTrip? trip = null;
            trip = Trip = new ArenaTrip(kind, _room, what => { if (trip == Trip) TripDoes(what); });
        }

        void TripDoes(string what)
        {
            switch (what)
            {
                case "host":
                    if (Data.Find(_partner) is { } guest) _welcome[guest.Code] = DateTime.UtcNow + TimeSpan.FromMinutes(20);
                    _way = new Way(true, "", "", false, DateTime.UtcNow + Friends.InviteLife, null);
                    Only("");
                    WalkOn();
                    break;
                case "join": WayTo(_partner); break;
                case "home": WayTo(_homeName); break;
                case "done": SendPlan(_homeName, "D"); break;
                default: Wish(what); break;
            }
        }

        void WayTo(string name)
        {
            if (Data.Find(name) is not { } f || !Mine(f.Code)) { Message = name + " is not in your friends any more."; return; }
            _way = new Way(false, f.Code, f.Name, false, DateTime.UtcNow + Friends.InviteLife, null);
            Only(f.Code);
            WalkOn();
        }

        /// <summary>looked at with every picture of the game's: before ArenaFrame, which forgets the fight that ended</summary>
        public void PlanFrame(int game, int phase, string scene)
        {
            // An arena that broke down is never signed off by the game: whoever stands in the main menu or before the arenas is in none, until the next one opens.
            if (scene is ArenaTrip.Main or ArenaTrip.Door) (_outOf, _room) = (game, 0);
            else if (scene == ArenaTrip.Arena) _outOf = 0;
            if (Trip is { } trip && _lobbyGame == game)
            {
                trip.Look(scene, phase, _room, There(Data.Find(_partner)?.Code ?? "").Arena);
                if (trip.Step == TripStep.Over)
                {
                    if (trip.Home) SendPlan(_homeName, "B");
                    if (trip.Home && _way is { Host: false } way && way.Code == Data.Find(_homeName)?.Code) { _way = null; Only(""); }   // (there already)
                    Trip = null;
                }
            }
            if (Plan is not { } plan || _seat.Game != game) return;
            long now = Environment.TickCount64;
            // (the last stock is lost with the end of the fight, and seen a moment after it: until then nobody has won)
            if (phase == 3 && _myFight && _end.Result == '?' && _finish is { Winner: >= 0 } over) _end = _end.Won(over.Winner, Finale.StocksOf(over.Winner));
            if (phase == 2)
            {
                var (slot, players) = Fighters;
                if (_fightAt == 0) _fightAt = now;
                if (slot < 0 || slot >= players || players is < 2 or > 8 || now - _fightAt < 2000) return;   // (a watcher; or the log still says the last fight)
                if (!_myFight) { _myFight = true; plan.Fight(); }
                int won = _finish?.Winner ?? -1;
                _end = new FightEnd(slot, players, '?', 0);
                if (won >= 0) _end = _end.Won(won, Group?.Scene.StocksOf(won) ?? 0);
            }
            else if (phase == 0 && scene == ArenaTrip.Arena)
            {
                _fightAt = 0;
                if (_myFight) { _myFight = false; plan.Fight(_end); }
            }
        }
    }
}
