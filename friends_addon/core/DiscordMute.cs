// SPDX-License-Identifier: GPL-3.0-or-later
// Discord's microphone around a match: it is asked for before GO (or goes by itself), and comes back when the match is over.
// It is Windows' own switch for what Discord records (companion\DiscordMic.cs): no login, no key of Discord's, and the friends'
// voice chat is not touched. What the player muted stays muted: only what this file wrote down is ever opened again.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenSmash.FriendsCore
{
    /// <summary>Id: this one recording of Discord's. Lasting: Discord on that microphone, the same after its restart (Windows keeps
    /// the mute by it). Using: it records now.</summary>
    public sealed record DiscordSession(string Id, string Lasting, bool Using, bool Muted);

    public interface IDiscordMic
    {
        IReadOnlyList<DiscordSession> Sessions();
        bool Mute(string id, bool on);
    }

    public enum MutePanel { None, Ask, Muted, Always, Back, Failed }

    public sealed class DiscordMute
    {
        public const string Ask = "ask", Auto = "auto", Off = "off";
        /// <summary>as the game's log and buttons say it: route\hud.c</summary>
        public const int Coming = 1, On = 2, Over = 3;
        const int HoldMs = 550, PatienceMs = 6000, SaidMs = 1700, AgainMs = 9000, FileDays = 60;

        readonly IDiscordMic _mic;
        readonly string _file;
        readonly List<(string Id, string Lasting)> _ours = new();   // muted by us, not yet opened again. Lasting "": only this very one
        bool _in, _yes, _asked;
        int _presses, _ignored, _game;
        long _until, _look, _holdFrom, _ended = -AgainMs - 1;
        bool _firstLook = true, _unkept;
        string _mode = "";

        public DiscordMute(IDiscordMic mic, string file)
        {
            _mic = mic; _file = file;
            try { if (File.Exists(file) && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < TimeSpan.FromDays(FileDays)) _ours.AddRange(File.ReadAllLines(file).Select(l => l.Split('\t')).Where(l => l.Length == 2 && l[0].Length > 0).Select(l => (l[0], l[1])).Distinct()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        public MutePanel Panel { get; private set; }
        public bool Holds => _ours.Count > 0;

        /// <summary>every 50 to 100 ms. game 0: none runs. The answer: the setting, which "Always" changes.</summary>
        public string Step(int game, int phase, int presses, bool held, string mode, long now)
        {
            if (game != _game)
            {
                // (another game, or none: nothing of the one before counts)
                (_game, _ignored, _presses, _holdFrom, _in, _yes, _asked, _look, _ended) = (game, 0, presses, 0, false, false, false, 0, -AgainMs - 1);
                Panel = MutePanel.None; _firstLook = true;
            }
            if (mode != _mode) { (_mode, _ignored, _asked, _look) = (mode, 0, false, 0); if (Panel == MutePanel.Ask) Panel = MutePanel.None; }
            if (_unkept && now >= _look) Keep();   // (the list could not be written: what is not ours any more must not be on it)
            // muted by a run that ended without a goodbye: open again first, whatever is going on
            if (_firstLook && Holds) Restore();
            _firstLook = false;
            bool match = game != 0 && phase is Coming or On && game != 0;
            if (match && !_in)
            {
                // (sudden death, or a match that starts anew at once: the answer still counts)
                if (now - _ended > AgainMs) (_yes, _asked) = (false, false);
                (_presses, _look) = (presses, 0);
            }
            if (!match && _in)
            {
                if (Panel != MutePanel.None) Panel = MutePanel.None;
                if (Holds) { Restore(); if (!Holds && game != 0 && mode == Ask) Say(MutePanel.Back, now); }
                (_look, _ended) = (now + 5000, now);
            }
            _in = match;
            if (Panel is not (MutePanel.None or MutePanel.Ask) && now >= _until) Panel = MutePanel.None;

            if (!match)
            {
                // (muted by a run that ended without a goodbye, or Discord was closed meanwhile: as soon as it is there again)
                if (Holds && now >= _look) { _look = now + 5000; Restore(); }
                return mode;
            }

            if (mode == Off) { Panel = MutePanel.None; if (Holds) Restore(); return mode; }
            if (mode == Ask && !_yes && !_asked && phase == Coming && _ignored < 3 && now >= _look)
            {
                _look = now + 500;   // (Discord may only just begin to record)
                if (_mic.Sessions().Any(s => s.Using && !s.Muted)) { _asked = true; Panel = MutePanel.Ask; _until = now + PatienceMs; _presses = presses; _holdFrom = 0; }
            }
            if (Panel == MutePanel.Ask && phase != Coming)
            {
                // GO: a button that went down before it was a yes, but no "always"; what comes now is the game's
                if (_holdFrom != 0) Yes(now, MutePanel.Muted); else { Panel = MutePanel.None; _ignored++; }
                _presses = presses;
            }
            else if (Panel == MutePanel.Ask)
            {
                if (_holdFrom == 0 && presses != _presses) { _holdFrom = now; if (!held) Yes(now, MutePanel.Muted); }
                else if (_holdFrom != 0 && !held) Yes(now, MutePanel.Muted);
                else if (_holdFrom != 0 && now - _holdFrom >= HoldMs) { mode = _mode = Auto; Yes(now, MutePanel.Always); }
                else if (_holdFrom == 0 && now >= _until) { Panel = MutePanel.None; _ignored++; }
                _presses = presses;
            }
            if ((mode == Auto || _yes) && now >= _look) { _look = now + 1000; if (!MuteAll() && Panel is MutePanel.Muted or MutePanel.Always) Say(MutePanel.Failed, now); }
            return mode;
        }

        void Yes(long now, MutePanel said) { _yes = true; _ignored = 0; _holdFrom = 0; _look = now + 1000; Say(MuteAll() ? said : MutePanel.Failed, now); }
        void Say(MutePanel p, long now) { Panel = p; _until = now + SaidMs; }

        /// <summary>false: Discord still hears</summary>
        bool MuteAll()
        {
            var all = _mic.Sessions();
            bool changed = false;
            foreach (var s in all.Where(s => s.Using && !s.Muted))
            {
                // (one of the same name that the player muted: then the name alone never opens anything)
                var one = (s.Id, all.Any(o => o.Lasting == s.Lasting && o.Muted && !_ours.Any(u => u.Id == o.Id)) ? "" : s.Lasting);
                bool had = _ours.Any(o => o.Id == s.Id);
                // written down first: a crash between the two opens one that was open, and never leaves one shut
                if (!had) _ours.Add(one);
                if (!Keep() || !_mic.Mute(s.Id, true)) { if (!had) { _ours.Remove(one); Keep(); } }
                changed = true;
            }
            return !changed || !_mic.Sessions().Any(s => s.Using && !s.Muted);
        }

        /// <summary>all that we muted is open again; what is not there now stays written down</summary>
        public void Restore()
        {
            if (!Holds) return;
            var there = _mic.Sessions();
            int gone = _ours.RemoveAll(o =>
            {
                // (Discord was started anew meanwhile: Windows gave the new one the mute of the old)
                var same = there.Where(s => s.Id == o.Id).ToList();
                if (same.Count == 0 && o.Lasting.Length > 0) same = there.Where(s => s.Lasting == o.Lasting).ToList();
                return same.Count > 0 && same.All(s => !s.Muted || _mic.Mute(s.Id, false));
            });
            if (gone > 0) Keep();
        }

        bool Keep()
        {
            try
            {
                if (_ours.Count == 0) File.Delete(_file);
                else { File.WriteAllLines(_file + ".new", _ours.Select(o => o.Id + "\t" + o.Lasting)); File.Move(_file + ".new", _file, true); }
                _unkept = false;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _unkept = true; return false; }
        }
    }
}
