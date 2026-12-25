// SPDX-License-Identifier: GPL-3.0-or-later
// A way out of the arena and back into it: to Training while one waits, or to a side match in a second arena.
// It only looks (which screen, a match or not, which arena) and says what is to be done next, each thing once.
#nullable enable
using System;

namespace OpenSmash.FriendsCore
{
    public enum TripKind { Training, SideHost, SideGuest }
    public enum TripStep { Leaving, Going, There, Called, Returning, Over }

    public sealed class ArenaTrip
    {
        public const string Main = "MainMenuScene", Door = "OnlineMeleeRoomTopScene", Arena = "OnlineMeleeRoomScene";
        public const int CallMs = 5000;
        const int Leave = 60000, Go = 300000, Back = 600000, Calm = 1500, After = 6000, Stale = 20000;
        readonly Action<string> _act;
        readonly Func<long> _clock;
        readonly uint _home;
        string _scene = "";
        long _sceneAt, _stepAt, _doneAt;
        bool _asked, _fought;
        uint _there;

        public TripKind Kind { get; }
        public TripStep Step { get; private set; }
        /// <summary>it ended in the arena it began in</summary>
        public bool Home { get; private set; }

        /// <param name="act">press:out (leave this arena), walk:training, host (open an arena), join (the other one's), home, done (the side match is over)</param>
        public ArenaTrip(TripKind kind, uint home, Action<string> act, Func<long>? clock = null)
        {
            (Kind, _home, _act, _clock) = (kind, home, act, clock ?? (() => Environment.TickCount64));
            _sceneAt = _stepAt = _clock();
        }

        void To(TripStep step) { (Step, _stepAt, _asked, _doneAt) = (step, _clock(), false, 0); }
        void Do(string what) { if (_asked) return; _asked = true; _act(what); }

        /// <summary>the next match is this player's</summary>
        public void Call() { if (Kind == TripKind.Training && Step is TripStep.Leaving or TripStep.Going or TripStep.There) To(TripStep.Called); }
        /// <summary>back now: the player wants it, or the side match is over</summary>
        public void Return()
        {
            if (Step is TripStep.Returning or TripStep.Over) return;
            if (Kind == TripKind.SideHost) _act("done");
            To(TripStep.Returning);
        }

        /// <param name="room">the arena this game is in, 0: none</param>
        /// <param name="other">the arena the partner is in, 0: none or not known</param>
        public void Look(string scene, int phase, uint room, uint other = 0)
        {
            long now = _clock();
            if (scene.Length == 0) return;   // (between two screens)
            if (scene != _scene) (_scene, _sceneAt) = (scene, now);
            bool calm = now - _sceneAt >= Calm, menu = calm && scene is Main or Door, arena = calm && scene == Arena && phase == 0;
            long here = now - _stepAt;
            switch (Step)
            {
                case TripStep.Leaving:
                    if (menu) To(TripStep.Going);
                    else if (phase != 0 || here > Leave) End(true);   // (the player said No, or is needed in the ring)
                    else if (arena) Do("press:out");
                    break;
                case TripStep.Going:
                    if (arena && room == _home) End(true);   // (went back by themselves)
                    else if (here > Go) Return();
                    else if (menu) { if (Kind == TripKind.Training) Do("walk:training"); else if (Kind == TripKind.SideHost) Do("host"); else if (other != 0 && other != _home) Do("join"); }
                    else if (Kind == TripKind.Training ? calm && _asked && scene != Arena : arena && room != 0) { _there = room; To(TripStep.There); }
                    break;
                case TripStep.There:
                    if (menu) Return();   // (left it by themselves: that is the way home too)
                    else if (Kind == TripKind.Training) { }
                    else if (phase == 2) (_fought, _doneAt) = (true, 0);
                    else if (_fought && arena)
                    {
                        if (_doneAt == 0) _doneAt = now;
                        else if (now - _doneAt >= After) Return();
                    }
                    break;
                case TripStep.Called:
                    if (here >= CallMs) To(TripStep.Returning);
                    break;
                case TripStep.Returning:
                    if (menu) _since = 0;
                    else if (arena && _since == 0) _since = now;
                    if (arena && room == _home) End(true);
                    else if (arena && _walked && room == _there && now - _since < Stale) { }   // (just in: the number can still be the side arena's)
                    else if (here > Back || arena && room != 0 && room != _there || arena && _out && now - _outAt > Leave) End(false);   // (somewhere else, or they said No: they chose it)
                    else if (arena && !_out && room != 0) { (_out, _outAt, _asked) = (true, now, false); _act("press:out"); }   // (never with an arena whose number is not known: it can be the old one again)
                    else if (menu) { _out = false; _walked = true; Do("home"); }
                    break;
            }
        }
        bool _walked;   // (it was in the menus on its way back: out of the side arena)
        long _since;
        bool _out;   // (B was pressed in the side match's arena)
        long _outAt;
        void End(bool home) { Home = home; To(TripStep.Over); }

        /// <summary>what the player reads over the game: a few words, "" for nothing</summary>
        public string Card => Step switch
        {
            TripStep.Leaving when _asked => Kind == TripKind.Training ? "Off to Training" : "Off to your match",
            TripStep.Called => "Your turn!",
            TripStep.Returning when _scene != Arena && _scene != Main && _scene != Door => "Your turn! Leave Training",
            TripStep.Returning when _scene == Arena && _out => "Back to your arena",
            _ => ""
        };
        /// <summary>what is left of the count-down, 1 to 0; -1: none runs</summary>
        public float Left => Step == TripStep.Called ? Math.Clamp(1 - (_clock() - _stepAt) / (float)CallMs, 0, 1) : -1;
    }
}
