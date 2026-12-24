// SPDX-License-Identifier: GPL-3.0-or-later
// Discord's microphone around a match, with a stand-in for Windows' list of who records.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenSmash.FriendsCore;

public static class DiscordMuteTests
{
    sealed class Mic : IDiscordMic
    {
        public Dictionary<string, (bool Using, bool Muted)> All = new();
        public bool Deaf, Half, Unsure; public Action Before;
        public IReadOnlyList<DiscordSession> Sessions(out bool whole) { whole = !Half; return All.Select(a => new DiscordSession(a.Key, a.Key.Split('#')[0], a.Value.Using, a.Value.Muted)).ToList(); }
        public bool? Mute(string id, bool on) { Before?.Invoke(); if (Deaf || !All.TryGetValue(id, out var s)) return false; All[id] = (s.Using, on); return Unsure ? null : true; }
        public bool Muted(string id = "d") => All[id].Muted;
    }

    public static void Run(Action<bool, string> check)
    {
        string dir = Directory.CreateTempSubdirectory("osf_mute").FullName, file = Path.Combine(dir, "m.txt");
        try
        {
            long now = 1000;
            (Mic, DiscordMute) New(bool uses = true, bool muted = false) { if (File.Exists(file)) File.Delete(file); var m = new Mic(); m.All["d"] = (uses, muted); return (m, new DiscordMute(m, file)); }
            string Go(DiscordMute d, int phase, string mode, int ms = 60, int presses = 0, bool held = false, int game = 7) { string r = mode; for (int t = 0; t < ms; t += 60) { now += 60; r = d.Step(game, phase, presses, held, r, now); } return r; }

            var (mic, mute) = New();
            Go(mute, 0, "ask"); Go(mute, 1, "ask", 300);
            check(mute.Panel == MutePanel.Ask && !mic.Muted(), "before GO it is asked, and nothing is muted yet");
            Go(mute, 1, "ask", 120, 1); 
            check(mute.Panel == MutePanel.Muted && mic.Muted() && File.ReadAllText(file).Trim() == "d\td", "one press: muted, and written down");
            Go(mute, 2, "ask", 3000, 1);
            check(mute.Panel == MutePanel.None && mic.Muted(), "in the fight nothing is shown, and it stays muted");
            Go(mute, 3, "ask", 60, 1);
            check(!mic.Muted() && !File.Exists(file) && mute.Panel == MutePanel.Back, "at the results it is on again, and that is said");
            Go(mute, 3, "ask", 3000, 1); Go(mute, 0, "ask", 600, 1); Go(mute, 1, "ask", 300, 1);
            check(mute.Panel != MutePanel.Ask && mic.Muted(), "sudden death: muted again without a question");
            Go(mute, 2, "ask", 3000, 1); Go(mute, 3, "ask", 10000, 1); Go(mute, 0, "ask", 600, 1); Go(mute, 1, "ask", 300, 1);
            check(mute.Panel == MutePanel.Ask && !mic.Muted(), "the next match asks again");

            (mic, mute) = New();
            Go(mute, 1, "ask", 300); string mode = Go(mute, 1, "ask", 300, 1, true);
            check(mode == "ask" && mute.Panel == MutePanel.Ask, "a button that is held is not a press yet");
            mode = Go(mute, 1, "ask", 480, 1, true);
            check(mode == "auto" && mute.Panel == MutePanel.Always && mic.Muted(), "held: always");
            Go(mute, 3, "auto"); Go(mute, 0, "auto"); Go(mute, 1, "auto", 120);
            check(mic.Muted() && mute.Panel == MutePanel.None, "automatic: muted without a question");
            mic.All["d2"] = (true, false); Go(mute, 2, "auto", 1200);
            check(mic.Muted("d2"), "a microphone that Discord takes during the match is muted too");
            Go(mute, 0, "auto", 60, 0, false, 0);
            check(!mic.Muted() && !mic.Muted("d2") && mute.Panel == MutePanel.None, "the game was closed or crashed: all on again");

            (mic, mute) = New(muted: true);
            Go(mute, 1, "auto", 2000); Go(mute, 2, "auto", 2000); Go(mute, 3, "auto");
            check(mic.Muted() && !File.Exists(file), "what the player muted stays muted");
            (mic, mute) = New(muted: true); Go(mute, 1, "ask", 2000);
            check(mute.Panel == MutePanel.None, "and is not asked about");
            (mic, mute) = New(uses: false); Go(mute, 1, "ask", 2000);
            check(mute.Panel == MutePanel.None, "Discord does not record: no question");
            mic.All["d"] = (true, false); Go(mute, 1, "ask", 600);
            check(mute.Panel == MutePanel.Ask, "it begins to before GO: the question");
            Go(mute, 2, "ask");
            check(mute.Panel == MutePanel.None && !mic.Muted(), "GO: the question is gone");
            Go(mute, 2, "ask", 600, 5);
            check(!mic.Muted() && mute.Panel == MutePanel.None, "a press in the fight does nothing");
            for (int i = 0; i < 2; i++) { Go(mute, 0, "ask", 12000, 5); Go(mute, 1, "ask", 600, 5); Go(mute, 2, "ask", 60, 5); }
            Go(mute, 0, "ask", 12000, 5); Go(mute, 1, "ask", 600, 5);
            check(mute.Panel == MutePanel.None, "not answered three times: not asked again");
            Go(mute, 0, "ask", 60, 0, false, 8); Go(mute, 1, "ask", 600, 0, false, 8);
            check(mute.Panel == MutePanel.Ask, "until the game starts anew");
            (mic, mute) = New(); Go(mute, 1, "off", 3000); Go(mute, 2, "off", 3000);
            check(mute.Panel == MutePanel.None && !mic.Muted(), "off: nothing at all");
            (mic, mute) = New(); Go(mute, 1, "auto", 600); Go(mute, 2, "off", 60);
            check(!mic.Muted(), "turned off in a match: on again at once");

            (mic, mute) = New(); Go(mute, 1, "auto", 600);
            var next = new DiscordMute(mic, file);
            check(next.Holds && mic.Muted(), "the companion ended in a match");
            Go(next, 0, "auto", 60, 0, false, 0);
            check(!mic.Muted() && !next.Holds && !File.Exists(file), "its next start opens what was muted");
            (mic, mute) = New(); Go(mute, 1, "auto", 600); var gone = mic.All["d"]; mic.All.Clear();
            Go(mute, 0, "auto", 6000, 0, false, 0);
            check(mute.Holds && File.Exists(file), "Discord was closed meanwhile: not forgotten");
            mic.All["d"] = gone; Go(mute, 0, "auto", 6000, 0, false, 0);
            check(!mic.Muted() && !mute.Holds, "and it is on again when Discord is there again");
            (mic, mute) = New(); bool written = false; mic.Before = () => written |= File.Exists(file); Go(mute, 1, "auto", 120);
            check(written && mic.Muted(), "it is written down before it is muted");
            (mic, mute) = New(); mic.All["d#2"] = (true, true); Go(mute, 1, "auto", 600);
            bool one = mic.Muted() && mic.Muted("d#2"); Go(mute, 3, "auto");
            check(one && !mic.Muted() && mic.Muted("d#2") && !mute.Holds, "two of the same name, one muted by the player: only ours is opened");
            (mic, mute) = New(); mic.All["d#2"] = (true, true); Go(mute, 1, "auto", 600); mic.All.Remove("d"); mic.All["d#3"] = (true, true); Go(mute, 3, "auto");
            check(mic.Muted("d#2") && mic.Muted("d#3"), "and a later one of that name is left as it is");
            (mic, mute) = New(); Go(mute, 1, "auto", 600); mic.All.Clear(); mic.All["d#2"] = (true, true); Go(mute, 3, "auto");
            check(!mic.Muted("d#2") && !mute.Holds, "Discord was started anew in the match and got our mute from Windows: open again");

            (mic, mute) = New(); Go(mute, 1, "ask", 300); Go(mute, 2, "ask", 60, 1);
            check(mic.Muted() && mute.Panel == MutePanel.Muted, "a press just before GO, heard of just after it: a yes");
            (mic, mute) = New(); Go(mute, 1, "ask", 1200, -1);
            check(mute.Panel == MutePanel.None, "no button can be read in the game: nothing is asked");
            Go(mute, 1, "auto", 120, -1); check(mic.Muted(), "the automatic needs none");
            Go(mute, 1, "ask", 60, -1); check(!mic.Muted() && !mute.Holds, "automatic changed to asking in a match: open again");
            (mic, mute) = New(); mic.Deaf = true; Go(mute, 2, "auto", 3000);
            check(!mic.Muted(), "(refused)"); (mic, mute) = New(); mic.Deaf = true; Go(mute, 2, "auto", 1200);
            check(mute.Panel == MutePanel.Failed, "automatic, and Windows refuses: that is said"); Go(mute, 2, "auto", 3000);
            check(mute.Panel == MutePanel.None, "once in a match");
            (mic, mute) = New(); Go(mute, 1, "ask", 300); mic.Half = true; Go(mute, 1, "ask", 60, 1);
            check(mute.Panel == MutePanel.Failed && mic.Muted(), "Windows did not say all: not called muted");
            (mic, mute) = New(); mic.Unsure = true; Go(mute, 1, "auto", 120);
            check(mic.Muted() && mute.Holds && File.Exists(file), "muted, but not confirmed: it stays on the list"); mic.Unsure = false; Go(mute, 3, "auto");
            check(!mic.Muted() && !mute.Holds, "and is opened after the match");
            (mic, mute) = New(); mic.All["d#2"] = (false, false); Go(mute, 1, "auto", 600); mic.All.Remove("d"); mic.All["d#2"] = (true, true); Go(mute, 3, "auto", 60);
            check(mic.Muted("d#2"), "one that was open in the match and that the player muted is left as it is");
            (mic, mute) = New(); Go(mute, 1, "ask", 300); Go(mute, 1, "ask", 120, 1, true); mode = Go(mute, 2, "ask", 1200, 1, true);
            check(mode == "ask" && mic.Muted(), "held over GO: yes for this match, not always");
            (mic, mute) = New(); mic.Deaf = true; Go(mute, 1, "ask", 300); Go(mute, 1, "ask", 60, 1);
            check(mute.Panel == MutePanel.Failed && !mic.Muted(), "it could not be muted: that is said");
            (mic, mute) = New(); Go(mute, 1, "ask", 300); Go(mute, 1, "auto", 60);
            check(mute.Panel == MutePanel.None && mic.Muted(), "set to automatic while it asks: the question goes");
            (mic, mute) = New(); Go(mute, 1, "ask", 300); Go(mute, 1, "ask", 60, 1); Go(mute, 1, "ask", 60, 0, false, 8);
            bool open = !mic.Muted(); Go(mute, 1, "ask", 300, 0, false, 8);
            check(open && !mic.Muted() && mute.Panel == MutePanel.Ask, "another game: its yes does not count for this one");
            (mic, mute) = New(); Go(mute, 1, "auto", 600); next = new DiscordMute(mic, file); Go(next, 2, "ask");
            check(!mic.Muted() && !next.Holds, "started anew in the middle of a match: open at once");
            (mic, mute) = New(); Go(mute, 1, "auto", 600);
            using (var busy = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) Go(mute, 3, "auto");
            one = File.Exists(file) && !new DiscordMute(mic, file + "x").Holds && File.Exists(file + ".done"); Go(mute, 0, "auto", 6000);
            check(one && !File.Exists(file) && !File.Exists(file + ".done") && !mic.Muted(), "the list could not be cleared: it is tried again");
            (mic, mute) = New(); mic.Deaf = true; Go(mute, 1, "auto", 600);
            check(!mute.Holds && !File.Exists(file), "Windows refused: nothing is claimed");
        }
        finally { Directory.Delete(dir, true); }
    }
}
