// SPDX-License-Identifier: GPL-3.0-or-later
// While you wait: Training, a side match, the tournament. (The words and rules: core\ArenaPlan.cs; the ways: core\ArenaTrip.cs)
#nullable enable
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    sealed partial class NativeMenu
    {
        ArenaPlan? Plan => _host.ArenaEngine?.Plan;
        /// <summary>the game's own name of its screen</summary>
        public string Scene { get; set; } = "";
        /// <summary>the trip out of the arena and back, for its card over the game</summary>
        public ArenaTrip? Trip => _host.ArenaEngine?.Trip;

        // true: somebody asks for a side match, and the menu is to open for it
        bool PlanTick(int game, int phase, bool back)
        {
            if (_host.ArenaEngine is not { } engine) return false;
            engine.PlanFrame(game, phase, Scene);
            if (!Typing && engine.TakeWish() is { Length: > 0 } wish) { _link.Ask(wish); if (Open) Leave?.Invoke(); }
            bool ask = back && Plan is { SideFrom.Length: > 0 } && Room is not { Asking: true };
            if (Open && InArena && !Typing && _ask == null)
            {
                if (ask && Page is not ("side" or "vote")) { Go("side"); Show(); }
                else if (Page == "side" && !ask) { Back(); Show(); Leave?.Invoke(); }
                else if (Page is "under" or "cup" && Environment.TickCount64 >= _refresh) { _refresh = Environment.TickCount64 + 250; Show(); }
            }
            return ask && !Open;
        }

        void PlanTiles(List<Tile> tiles)
        {
            var plan = Plan;
            Tile Add(string key, string name, string line, string button, Action action)
            {
                var t = new Tile { Key = key, Name = name, Line = line, Button = button, Do = () => { if (Plan == plan) action(); } };
                tiles.Add(t);
                return t;
            }
            void Off() { if (Trip != null) Leave?.Invoke(); }
            switch (Page)
            {
                case "arena":
                    if (Trip is { } trip) { Add("home", "Back to the Arena", "Your place is kept", "Go", () => { trip.Return(); Off(); }); return; }
                    if (plan == null) return;
                    _sub = plan.Said.Length > 0 && plan.Busy ? plan.Said : string.Join("   ", plan.Board);
                    if (plan.Free)
                    {
                        Add("train", "Training While You Wait", "Your place is kept", "Go", plan.Train);
                        if (plan.People.Any(n => n != plan.Leader)) Add("under", "Undercard", "A side match while you wait", ">", () => Go("under"));
                    }
                    Add("cup", "Tournament", plan.CupBoard == null ? "" : "It is on", ">", () => Go("cup"));
                    return;

                case "under":
                    if (plan == null) { _sub = "Left the arena"; return; }
                    _sub = plan.Said.Length > 0 ? plan.Said : "Who do you want to play?";
                    if (plan.Free)
                        foreach (string name in plan.People.Where(n => n != plan.Leader))
                            Bind(Add("", name, "", "Ask", () => plan.AskSide(name)), ("under", plan, name));
                    return;

                case "side":
                    if (plan is not { SideFrom.Length: > 0 }) return;
                    _sub = plan.SideFrom + " wants a side match";
                    Add("no", "No", "", "", () => plan.AnswerSide(false)).Look = TileLook.Pill;
                    Add("yes", "Yes", "", "", () => plan.AnswerSide(true)).Look = TileLook.Pill;
                    return;

                case "cup":
                    if (plan?.CupBoard is not { } cup)
                    {
                        if (plan == null) _sub = "With friends: open it in an arena";
                        else if (plan.Host) { _sub = plan.People.Count + 1 + " players"; if (plan.People.Count > 0) Add("start", "Start Tournament", "Everybody in the arena", "Start", () => { if (!plan.StartCup()) _said = "2 to 8 players"; }); else _sub = "Nobody is here yet"; }
                        else _sub = "The arena's host starts it";
                        if (Scene == ArenaTrip.Main) Add("pc", "On This PC", "The game's own bracket", "Go", () => Walk("bracket", "Opening the tournament"));
                        return;
                    }
                    var now = cup.Matches.FirstOrDefault(m => m.State == 1);
                    _sub = cup.Winner.Length > 0 ? cup.Winner + " wins the tournament!" : now.A is { Length: > 0 } ? "Now: " + now.A + " vs " + now.B : "";
                    if (plan.Host && plan.Now is { } m)
                    {   // (only needed when the game did not say it: two readings that agree count by themselves)
                        int id = m.Id;
                        foreach (bool a in new[] { true, false })
                        {
                            var t = Add(a ? "wona" : "wonb", (a ? m.PlayerA : m.PlayerB) + " won", "", "", () => plan.Won(id, a));
                            (t.Look, t.Row) = (TileLook.Pill, 1);
                            Bind(t, ("won", plan, id, a));
                        }
                    }
                    string round = "";
                    int nr = 0;
                    foreach (var x in cup.Matches)
                    {
                        if (x.Round != round) { round = x.Round; var head = new Tile { Key = "round" + nr, Name = round, Look = TileLook.Said }; tiles.Add(head); }
                        string Side(string who, int side) => who.Length == 0 ? "?" : who;
                        var t = new Tile { Key = "match" + nr++, Name = Side(x.A, 1) + " vs " + Side(x.B, 2), Line = x.State == 2 ? (x.Winner == 1 ? x.A : x.B) + " won" : x.State == 1 ? "Now" : "" };
                        t.Dot = x.State switch { 1 => 0, 2 => 2, _ => -1 };
                        tiles.Add(t);
                    }
                    if (plan.Host)
                    {
                        foreach (var (key, name, act) in new (string, string, Action)[] { ("undo", "Undo", plan.UndoCup), ("end", "End", plan.EndCup) })
                        { var t = Add(key, name, "", "", key == "end" ? () => Sure("End the tournament?", act) : act); (t.Look, t.Row) = (TileLook.Pill, 2); }
                    }
                    return;
            }
        }
    }
}
