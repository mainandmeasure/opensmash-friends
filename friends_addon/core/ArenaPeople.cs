// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System.Linq;

namespace OpenSmash.FriendsCore
{
    public sealed partial class LobbyVoice
    {
        internal System.Collections.Generic.Dictionary<string,int> Seats()
        {
            lock (_gate) return _peers.Values.Where(p => Active(p) && p.LastSlot >= 0)
                .GroupBy(p => p.Name).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First().LastSlot);
        }

        // A peer vanishes with its connection. No name or balance is saved on disk.
        public int LevelFor(string name, int? percent = null)
        {
            lock (_gate)
            {
                var peer = _peers.Values.FirstOrDefault(p => p.Name == name);
                if (peer == null) return 100;
                if (percent is 25 or 50 or 75 or 100) peer.Percent = percent.Value;
                return peer.Percent;
            }
        }
    }
}
