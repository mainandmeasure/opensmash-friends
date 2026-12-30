// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System.Threading;

namespace OpenSmash.FriendsCore;

// No session URL or browser credentials cross the WebView boundary.
public sealed class RevealSession
{
    int ended;
    public void OnTunnelTransition() => Interlocked.Exchange(ref ended, 1);
    public bool IsExpired => Volatile.Read(ref ended) != 0;
    public string Finish(string observation) =>
        Interlocked.Exchange(ref ended, 1) == 0 ? observation : "Expired";
}
