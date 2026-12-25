// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Generic;
using System.Diagnostics;

namespace OpenSmash.FriendsCore
{
    /// <summary>The games Friends knows, looked at or not: while one runs, Steam is not restarted and no window of ours comes up over it.</summary>
    public static class OurGames
    {
        static readonly string[] Races = { "mkw", "mtf-recomp" };
        public static bool Runs(IEnumerable<string> names)
        {
            foreach (string name in names) { var p = Process.GetProcessesByName(name); foreach (var x in p) x.Dispose(); if (p.Length > 0) return true; }
            return false;
        }
        /// <summary>Mario Kart or Tennis</summary>
        public static bool Others() => Runs(Races);
        public static bool Any() => GameStart.Running() || Others();
    }
}
