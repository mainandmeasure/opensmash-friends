// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
namespace OpenSmash.Launcher;

sealed partial class NativeMenu
{
    // The route can see Create Arena, but cannot read its fields. Keep the player
    // in charge there instead of submitting a guessed set of rules.
    Tile SetupRow() => new()
    {
        Key = "setup", Name = "My Setup", Line = "Choose arena rules", Button = ">",
        Do = () => Go("setup")
    };

    Tile SetupPage() => new()
    {
        Key = "rules", Name = "Create Arena", Line = "Pick Friends and your rules",
        Help = "Press + when you're ready", Button = "Go",
        Do = () => ManualHost("setup", "Opening Create Arena")
    };

    Tile ReplaysRow() => new()
    {
        Key = "replays", Name = "Replays", Line = "Watch past matches", Button = "Open",
        Do = () => { _link.Ask("replays"); Leave?.Invoke(); }
    };
}
