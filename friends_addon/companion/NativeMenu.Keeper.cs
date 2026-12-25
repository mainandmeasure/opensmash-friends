// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher;

sealed partial class NativeMenu
{
    public Engine? ArenaEngine { get; init; }
    public Func<bool>? CanWalk { get; set; }
    bool SafeWalk => ArenaEngine == null || CanWalk?.Invoke() == true && !Typing && _ask == null;
    string JoinLabel(FriendRow f) => ArenaEngine?.ArenaFull(f.Code) == true ? "Wait for a place" : "Join";

    string InviteLabel(string name) => ArenaEngine?.Data.Find(name) is { } f && ArenaEngine.ArenaFull(f.Code) ? "Wait for a place" : "Join";

    // The round button is only wide enough for a short word.
    static Tile PlaceLabel(Tile tile)
    {
        if (tile.Button == "Wait for a place") (tile.Line, tile.Button) = (tile.Button, "Wait");
        return tile;
    }

    bool WaitHere(string name)
    {
        if (ArenaEngine is not { } engine || engine.Data.Find(name) is not { } f || !engine.ArenaFull(f.Code)) return false;
        _said = engine.WaitForPlace(f.Code) ? "Waiting for a place" : "Check the arena again";
        return true;
    }

    bool CancelPlace()
    {
        if (_ask != null || ArenaEngine?.Keeper.Pending != true) return false;
        ArenaEngine.LeavePlace();
        _said = "Cancelled";
        Show();
        return true;
    }

    void PlaceTile(List<Tile> tiles)
    {
        if (ArenaEngine is not { } engine) return;
        if (engine.Keeper.Pending)
            tiles.Add(new Tile { Key = "cancelplace", Name = engine.Keeper.Waiting ? "Waiting for a place" : "Going back to the arena",
                Button = "Cancel", Help = "B to cancel", Do = () => CancelPlace() });
    }

    void LeaveTile(List<Tile> tiles)
    {
        if (ArenaEngine is { } engine && engine.Keeper.Guest)
            tiles.Add(new Tile { Key = "leaveplace", Name = "Leave", Line = "Don't bring me back", Button = "Leave",
                Do = () => { engine.LeavePlace(); _said = "You can leave the arena now"; } });
    }

    void MessageTile(List<Tile> tiles, string who)
    {
        if (ArenaEngine is not { } engine) return;
        var messages = engine.Talk.Messages;
        tiles.Add(new Tile { Key = "quiet", Name = messages.Muted(who) ? "Unmute messages" : "Mute messages",
            Do = () => messages.Toggle(who), Look = TileLook.Pill });
    }

    void ManualHost(string way, string says)
    {
        ArenaEngine?.Keeper.Expect(true, "", Environment.TickCount64);
        Walk(way, says);
    }
}
