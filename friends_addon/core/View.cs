// SPDX-License-Identifier: GPL-3.0-or-later
// What the companion shows a FRIENDS page (the launcher's tab or its own window), and what the page asks of it.
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public sealed class FriendRow
    {
        public string Name { get; set; } = "";
        public string Detail { get; set; } = "";
        public string Code { get; set; } = "";
        public string Note { get; set; } = "";
        public string Room { get; set; } = "";
        public string State { get; set; } = "";
        public bool Pending { get; set; }
        public bool Up { get; set; }   // online or hosting: the green dot
        public bool Away { get; set; }   // online, but nobody is at the PC: Zzz
        public int Place { get; set; } = 3;   // 0 in a game, 1 online, 2 away, 3 offline: the list's parts
        public string Game { get; set; } = "";      // what they play
        public string Doing { get; set; } = "";     // "Hosting a lobby", "Online on Steam"
        public string Art { get; set; } = "";       // that game's picture on this PC
        public string LastOnline { get; set; } = "";
        public DateTime Since { get; set; }         // when that game began; empty: before this PC looked
        public bool Favorite { get; set; }
        public ulong SteamId { get; set; }
        public string SteamAsk { get; set; } = "";   // the open question whether an account is theirs, and what Steam calls it
        public string SteamName { get; set; } = "";
        public bool AddSteam { get; set; }   // their account is known, and not on this player's Steam list
        public int Unread { get; set; }
        public string Ask { get; set; } = "";       // the question about them that is open: a yes or no names it
        public string Report { get; set; } = "";    // how it goes on their PC, in a word or two
        public bool ReportOpens { get; set; }       // ... and there is one to read
        public bool ReportBad { get; set; }
        public string Sends { get; set; } = "";     // reports of this PC go to them: "" (never asked for), asked, yes, no
        public bool Open { get; set; }              // there is something of theirs to join: a lobby, an arena or an invite
        public string Picture { get; set; } = "";   // a fighter, "#..." a picture of their own, or ""
    }

    /// <summary>a yes / no question of the companion's, asked in the window the player is using</summary>
    public sealed class FriendsAsk
    {
        public int Id { get; set; }
        public string Text { get; set; } = "";
        public string Yes { get; set; } = "Yes";
        public string No { get; set; } = "No";
        public bool CanSilence { get; set; }
        public string Silence { get; set; } = "Don't warn me again";   // the words beside that switch
    }

    /// <summary>one of the game's own settings on the BEST SETUP tab. Next: what a press sets, "" when it is set elsewhere;
    /// Fine: another value than the best is the player's own choice, not a mistake</summary>
    public sealed class TuneRow
    {
        public string Key { get; set; } = "";
        public string Label { get; set; } = "";
        public string Now { get; set; } = "";
        public string Shown { get; set; } = "";
        public string Next { get; set; } = "";
        public string Best { get; set; } = "";
        public string BestShown { get; set; } = "";
        public string Why { get; set; } = "";
        public bool Graphics { get; set; }
        public bool Fine { get; set; }
    }

    public sealed class FriendsView
    {
        public List<FriendRow> Friends { get; set; } = new();
        public string MyGame { get; set; } = "";
        public string TennisExe { get; set; } = "";
        public string KartExe { get; set; } = "";   // Mario Kart's program, once it ran with the friends mod
        public int MyPlace { get; set; } = 1;
        public List<FriendRow> Recent { get; set; } = new();
        public List<FriendRow> Blocked { get; set; } = new();
        public List<FriendRow> Steam { get; set; } = new();
        public List<TuneRow> Tune { get; set; } = new();
        public string Pc { get; set; } = "";      // the graphics card and screen, when they were looked at
        public bool Public { get; set; }
        public bool Online { get; set; }
        public bool Tray { get; set; }
        public bool Ports { get; set; }
        public bool Sound { get; set; }
        public bool KartNotes { get; set; }
        public bool OnlineNotes { get; set; }
        public bool TellGame { get; set; }
        public bool GameChat { get; set; }
        public bool Collect { get; set; }     // reports of friends' PCs
        public string ReportAsk { get; set; } = "";   // the friend who asked for reports and has no answer yet
        public string ReportCode { get; set; } = "";  // the address that this is about: goes back with the answer
        public string Router { get; set; } = "";      // one of PortState
        public bool SteamFind { get; set; }
        public bool SteamAsked { get; set; }
        public string KeepWhy { get; set; } = "";    // how OpenSmash's next version stands (Keep.cs): under its name, at the end of the line, and where GO BACK leads
        public string KeepSays { get; set; } = "";
        public string KeepBack { get; set; } = "";
        public string SteamApp { get; set; } = "";   // Smash's entry in the Steam library: "", busy, ready, restart, or trouble and why
        public string SteamHow { get; set; } = "";   // how adding by itself stands, and what it still needs
        public ulong SteamMe { get; set; }   // the account that this is about: goes back with the answer
        public string Version { get; set; } = "";      // of this add-on
        public string Update { get; set; } = "";       // "checking", "loading" or "installing"
        public string UpdateTo { get; set; } = "";     // a newer version that is there
        public string UpdateNotes { get; set; } = "";
        public int UpdatePercent { get; set; }
        public bool AutoUpdate { get; set; }
        public bool AutoCovers { get; set; } = true;
        public bool Mods { get; set; }
        public string CallId { get; set; } = "";
        public long GameRevision { get; set; }
        public string VoiceRoom { get; set; } = "";
        public bool GroupOn { get; set; }
        public bool GroupMuted { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public bool? GroupMuteState => GroupOn ? GroupMuted : null;
        public static string HangoutState(bool automatic, bool? muted) =>
            "hangout/" + (automatic ? "on/" : "off/") +
            (muted is true ? "muted" : muted is false ? "live" : "idle");
        public string GroupNames { get; set; } = "";
        public bool AutoVoice { get; set; }
        public bool OpenLobby { get; set; }
        public bool Discord { get; set; }
        public string DiscordMic { get; set; } = DiscordMute.Ask;
        public string DiscordAsk { get; set; } = "";       // who asks on Discord to come in, and their number there
        public string DiscordAskName { get; set; } = "";
        public bool Logs { get; set; }
        public bool GuideSeen { get; set; }
        public int Funny { get; set; }
        public string CallWith { get; set; } = "";
        public string Call { get; set; } = "";        // one of CallState, "" when there is none
        public bool Clip { get; set; }
        public bool ClipAsked { get; set; }
        public bool Playing { get; set; }
        public string Running { get; set; } = "";   // "private" or "public": the lobby started from here
        public bool CanAgain { get; set; }
        public bool LastHost { get; set; }
        public bool LastClassic { get; set; }
        public long LastRevision { get; set; }
        public string InviteId { get; set; } = "";
        public bool ArenaHost { get; set; }   // that game opens an own arena (somebody was invited)
        public string InviteFrom { get; set; } = "";
        public string LastMatch { get; set; } = "";
        public string MyCode { get; set; } = "";
        public string MyName { get; set; } = "";
        public string MyPicture { get; set; } = "";
        public bool RollbackOff { get; set; }
        public string Message { get; set; } = "";
        public string State { get; set; } = "";       // one of FriendsState
        public string StateWhy { get; set; } = "";
        public string NetState { get; set; } = "";    // the netplay, judged apart from the tab
        public string NetWhy { get; set; } = "";
        public string Root { get; set; } = "";        // the OpenSmash folder this companion works for
        public bool Free { get; set; }                // nothing runs or starts there
        public bool Starting { get; set; }   // a game is being started there
        public int Started { get; set; }      // goes up with each game started: the launcher gets out of the way
        public int Show { get; set; }         // goes up when the launcher's window is wanted
        public int ShowFriends { get; set; }  // ... at its FRIENDS tab
        public int ArenaStart { get; set; }   // goes up when this launcher is to start the game as PLAY does, for a friend's Battle Arena
        public int PublicStart { get; set; }  // goes up when this launcher is to start its public lobby
        public FriendsAsk? Ask { get; set; }
    }

    public static class FriendsState
    {
        public const string Integrated = "Integrated - Compatible";
        public const string Tab = "Integrated";   // (the tab is there; the netplay is not proven, or not yet looked at)
        public const string Standalone = "Standalone - Launcher integration unavailable";
        public const string NetOk = "Networking compatible";
        public const string Checking = "Checking networking compatibility";
        public const string Unverified = "Networking compatibility unverified";
        public const string Incompatible = "Incompatible - Hosting and joining unavailable";
    }

    public sealed class FriendsCommand
    {
        public const string NoCode = "-";   // (in Code, with join and invite: the page showed no address)
        public string Op { get; set; } = "";
        public string Name { get; set; } = "";
        public string Old { get; set; } = "";
        public string Code { get; set; } = "";
        public string Note { get; set; } = "";
        public string Room { get; set; } = "";
        public string Id { get; set; } = "";
        public string Root { get; set; } = "";   // hello: the sender's OpenSmash folder
        public ulong SteamId { get; set; }
        public bool Claim { get; set; }   // save: the account is only what a friend code says
        public bool Yes { get; set; }
        public bool Silence { get; set; }
        public string Pixels { get; set; } = "";   // picture: Pictures.cs
        public bool Whole() => Op is { Length: > 0 and <= 20 } && Name is { Length: <= 200 } && Old is { Length: <= 200 } && Code is { Length: <= 2000 } && Note is { Length: <= 1000 }
            && Room is { Length: <= 200 } && Id is { Length: <= 100 } && Pixels is { Length: <= 11000 } && Root is { Length: <= 1000 };
    }

    /// <summary>a page's line to the companion</summary>
    public interface IFriendsLink
    {
        FriendsView View { get; }
        bool Connected { get; }
        void Send(FriendsCommand command);
    }

    /// <summary>where a command came from: its questions go back there</summary>
    public interface IFriendsFront
    {
        Task<(bool Yes, bool Silence)> Ask(FriendsAsk ask);
        /// <summary>false: this window cannot start the launcher's public lobby</summary>
        bool CanPublic { get; }
        /// <summary>the process id of the game the launcher started for it, once it runs; 0: none came of it</summary>
        Task<int> StartPublic();
        /// <summary>the launcher starts the game as its PLAY does, and it goes to the friend's Battle Arena, or opens an own one (host), by itself; false: this window cannot</summary>
        bool StartArena(bool host) => false;
    }
}
