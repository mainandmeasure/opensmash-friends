// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    sealed partial class NativeMenu
    {
        ArenaRoom? Room => _host.ArenaEngine?.ArenaState;
        bool IsHere(string name) => Room?.People.Contains(name) == true;
        int _seconds;
        long _refresh;
        internal bool ArenaTick(int game, int phase, bool back)
        {
            bool side = PlanTick(game, phase, back);
            _host.ArenaEngine?.ArenaFrame(game, phase, back);
            bool ask = back && Room is { Asking: true };
            if (Open && InArena && !Typing && _ask == null)
            {
                if ((Page == "people" || Page.StartsWith("ear:") || Page == "arena") && Environment.TickCount64 >= _refresh)
                {
                    _refresh = Environment.TickCount64 + 250;
                    Show();
                }
                if (ask && Page != "vote") { Go("vote"); Show(); }
                if (Page == "vote")
                {
                    if (!ask) { Back(); Show(); Leave?.Invoke(); }
                    else if (_seconds != Room!.Seconds) Show();
                }
            }
            return ask && !Open || side;
        }

        bool _copying;
        async void CopyCode(ArenaRoom room)
        {
            if (_copying || _host.ArenaEngine is not { } engine) return;
            _copying = true;
            try
            {
                _said = "Looking for Room ID";
                string code = await engine.RoomCode(room);
                if (!Open || Page != "arena" || Room != room) return;
                _said = code == "" ? "Room ID unavailable" : engine.CopyCode(room, code) ? "Copied" : "Clipboard busy";
                Show();
            }
            finally { _copying = false; }
        }

        void ArenaTiles(List<Tile> tiles)
        {
            var room = Room;
            Tile Add(string key, string name, string button, Action action)
            {
                var t = new Tile { Key = key, Name = name, Button = button, Do = () => { if (Room == room) action(); } };
                tiles.Add(t);
                return t;
            }
            if (Page == "arena")
            {
                Add("people", "Player List", ">", () => Go("people"));
                Add("sounds", "Soundboard", ">", () => Go("sounds"));
            }
            if (room == null) { if (Page != "arena") _sub = "Waiting for the arena"; return; }
            string on = room.Enabled ? "On" : "Off";
            if (Page == "arena")
            {
                if (room.Host)
                {
                    Add("rules", "Rematch", on, () => room.Configure(!room.Enabled, room.Limit));
                    if (room.Enabled) Add("limit", "Rematches in a row", room.Limit == 0 ? "No limit" : room.Limit.ToString(),
                        () => room.Configure(true, room.Limit switch { 1 => 3, 3 => 5, 5 => 0, _ => 1 }));
                    bool modsOn = _host.View.Mods;
                    Add("mods", "Mods", modsOn ? "On" : "Off", () => Sure(
                        modsOn ? "Turn Mods off and restart the arena?" : "Turn Mods on (HewDraw Remix) and restart the arena?",
                        () => { Leave?.Invoke(); _host.Do(new FriendsCommand { Op = "arenamods" }); }));
                }
                Add("copyroom", "Copy Room ID", "Copy", () => CopyCode(room));
            }
            else if (Page is "sounds" or "song") SoundTiles(tiles, _host.ArenaEngine!);
            else if (Page == "people" || Page.StartsWith("ear:"))
            {
                var engine = _host.ArenaEngine!;
                var group = engine.Group;
                var speakers = new List<(string Name, int Level, int Slot)>();
                group?.Speakers(speakers);
                var v = _host.View;
                if (Page == "people")
                {
                    tiles.Add(new Tile { Key = "me", Name = v.MyName.Length == 0 ? "You" : v.MyName, Face = v.MyPicture,
                        Line = _host.ArenaSpeaking ? "You   Talking" : "You", Dot = _host.ArenaSpeaking ? 0 : -1,
                        Button = "Invite", Do = () => Go("invite") });
                    foreach (var f in v.Friends.Where(f => !f.Pending && room.People.Contains(f.Name)))
                    {
                        string name = f.Name;
                        var t = Add("", name, ">", () => Go("ear:" + name));
                        Bind(t, ("ear", room, name, f.Code));
                        t.Face = f.Picture;
                        bool muted = engine.Silent.Contains(name), talking = speakers.Any(s => s.Name == name);
                        t.Line = muted ? "Muted" : talking ? "Talking" : "In the arena";
                        t.Dot = muted ? 3 : talking ? 0 : -1;
                    }
                    Add("add", "Add Friend", ">", () => Go("add"));
                }
                else
                {
                    string name = Page[4..];
                    var f = v.Friends.FirstOrDefault(f => !f.Pending && f.Name == name && room.People.Contains(name));
                    if (f == null) { _sub = "Left the arena"; return; }
                    bool Here() => room.People.Contains(name) && _host.View.Friends.Any(x => x.Name == name && !x.Pending && x.Code == f.Code);
                    bool muted = engine.Silent.Contains(name);
                    Add("mute", "Mute for me", muted ? "On" : "Off", () => { if (Here()) engine.Silence(name, !muted); }).Face = f.Picture;
                    if (group != null)
                    {
                        int volume = group.LevelFor(name);
                        Add("volume", "Volume for me", volume + "%", () => { if (Here()) group.LevelFor(name, volume == 100 ? 25 : volume + 25); });
                    }
                    Add("invite", "Invite", "", () => { if (Here()) Invite(name); });
                }
            }
            else if (Page == "vote" && room.Asking)
            {
                _seconds = room.Seconds;
                _sub = _seconds + " s";
                Add("no", "No", "", () => room.Vote(false)).Look = TileLook.Pill;
                Add("yes", "Yes", "", () => room.Vote(true)).Look = TileLook.Pill;
            }
        }
    }
}
