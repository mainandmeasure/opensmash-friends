// SPDX-License-Identifier: GPL-3.0-or-later
// The Arena Menu's page for the big screen (Tv.cs): the TV Remote.
#nullable enable
namespace OpenSmash.Launcher
{
    sealed partial class NativeMenu
    {
        /// <summary>null: there is no TV in this one</summary>
        public Tv? Tv { get; set; }
        /// <summary>the matches, screens and replays that friends share</summary>
        public ArenaShare? Share { get; set; }

        delegate Tile AddCard(string key, string name, string line = "", string help = "", string button = "", Action? go = null);
        delegate Tile AddPill(string key, string name, Action? go = null, int row = -1);

        void Remote(AddCard card, AddPill pill)
        {
            if (Tv is not { } tv) return;
            if (tv.Place == TvPlace.Off) { card("tvon", "TV", "", "The big screen over the ring", "Off", () => tv.Move(TvPlace.Wall)); return; }
            var now = tv.Show.Now;
            card("tvchannel", "Channel", tv.Channel.Name, "", "Next", tv.Next);
            card("tvpaste", "YouTube Link", "Copy one, then press this", "Everybody here sees it on their TV", "Paste", () => _said = tv.Paste());
            if (tv.Tube && now.Id.Length > 0)
            {
                if (tv.Title.Length > 0) card("tvtitle", tv.Title).Look = TileLook.Said;
                pill("tvplay", now.Playing ? "Pause" : "Play", tv.PlayPause, 1);
                pill("tvnext", now.Next.Count == 0 ? "Stop" : "Next (" + now.Next.Count + ")", tv.Skip, 1);
            }
            if (Share is { } share) foreach (var r in share.Rows()) card(r.Key, r.Name, r.Line, r.Help, r.Button, r.Go);
            pill("tvless", "Quieter", () => tv.Louder(-10), 2);
            pill("tvmore", "Louder", () => tv.Louder(10), 2);
            card("tvmatch", "In a Match", tv.Matches ? "TV" : "Game Music", "What plays on the TV goes on in the match, instead of its music", "Change", () => tv.InMatches(!tv.Matches));
            GameLoud(pill);
            string Mark(TvPlace p, string name) => tv.Place == p ? name + " \u2713" : name;
            pill("tvwall", Mark(TvPlace.Wall, "Wall"), () => tv.Move(TvPlace.Wall), 3);
            pill("tvfull", Mark(TvPlace.Full, "Full"), tv.Watch, 3);
            pill("tvcorner", Mark(TvPlace.Corner, "Corner"), () => tv.Move(TvPlace.Corner), 3);
            pill("tvoff", "Off", () => tv.Move(TvPlace.Off), 3);
            if (tv.Place == TvPlace.Full)
            {
                string BothMark(TvBoth b, string name) => tv.Both == b ? name + " \u2713" : name;
                pill("tvone", BothMark(TvBoth.One, "One"), () => tv.Arranged(TvBoth.One), 5);
                pill("tvbeside", BothMark(TvBoth.Beside, "Beside"), () => tv.Arranged(TvBoth.Beside), 5);
                pill("tvstack", BothMark(TvBoth.Stacked, "Stacked"), () => tv.Arranged(TvBoth.Stacked), 5);
                pill("tvpop", BothMark(TvBoth.PopOut, "Pop-out"), () => tv.Arranged(TvBoth.PopOut), 5);
                if (tv.Second is { } second)
                {
                    card("tvsecond", "Second", second.Name, "Seen without sound; D-pad Up swaps", "Next", tv.NextSecond);
                    pill("tvswap", "Swap Sound", tv.Swap, 6);
                }
            }
            _sub = "TV " + tv.Volume + ", game " + tv.Game;
        }
        void GameLoud(AddPill pill)
        {
            pill("gameless", "Game Quieter", () => Tv!.GameLouder(-10), 4);
            pill("gamemore", "Game Louder", () => Tv!.GameLouder(10), 4);
        }
    }
}
