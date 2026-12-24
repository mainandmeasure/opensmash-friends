// SPDX-License-Identifier: GPL-3.0-or-later
// This PC's address as the internet sees it, for a router that does not tell it. Asked of the server that the game itself asks
// when it hosts (runtime/net_relay.c, SSBU_ONLINE_STUN), in the same way: a question of 20 bytes with nothing about the player in it.
#nullable enable
using System;
using System.Buffers.Binary;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public static class Seen
    {
        /// <summary>the address, "" when no server answered</summary>
        public static async Task<string> Ask(CancellationToken stop = default)
        {
            string server = Environment.GetEnvironmentVariable("SSBU_ONLINE_STUN") is { Length: > 0 } own ? own
                : Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_ROUTER") is { Length: > 0 } ? "off" : "stun.l.google.com:19302";   // (tests: nothing leaves this PC)
            if (server is "off" or "0") return "";
            int colon = server.LastIndexOf(':'), port = 3478;
            if (colon > 0 && int.TryParse(server.AsSpan(colon + 1), out int said) && said is > 0 and < 65536) { port = said; server = server[..colon]; }
            try
            {
                var to = (await Dns.GetHostAddressesAsync(server, AddressFamily.InterNetwork, stop)).FirstOrDefault();
                if (to == null) return "";
                using var u = new UdpClient(AddressFamily.InterNetwork);
                u.Connect(to, port);
                var ask = new byte[20];
                ask[1] = 1;
                BinaryPrimitives.WriteUInt32BigEndian(ask.AsSpan(4), Cookie);
                RandomNumberGenerator.Fill(ask.AsSpan(8));
                for (int i = 0; i < 3; i++)
                {
                    await u.SendAsync(ask, stop);
                    using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    wait.CancelAfter(1000);
                    try { while (true) if (Read((await u.ReceiveAsync(wait.Token)).Buffer, ask) is { Length: > 0 } seen) return seen; }
                    catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
                }
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException or ArgumentException) { }
            return "";
        }

        const uint Cookie = 0x2112A442;

        /// <summary>the answer to that question; "" for anything else</summary>
        public static string Read(byte[] p, byte[] ask)
        {
            if (p.Length < 20 || p[0] != 1 || p[1] != 1 || !p.AsSpan(4, 16).SequenceEqual(ask.AsSpan(4, 16))) return "";
            int end = Math.Min(p.Length, 20 + BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(2)));
            for (int at = 20; at + 4 <= end;)
            {
                int type = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(at)), length = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(at + 2));
                if (type is 0x20 or 1 && length >= 8 && at + 12 <= end && p[at + 5] == 1)
                {
                    uint ip = BinaryPrimitives.ReadUInt32BigEndian(p.AsSpan(at + 8)) ^ (type == 0x20 ? Cookie : 0);
                    string text = $"{ip >> 24}.{ip >> 16 & 255}.{ip >> 8 & 255}.{ip & 255}";
                    return PrivatePlay.Reachable(text) ? text : "";
                }
                at += 4 + (length + 3 & ~3);
            }
            return "";
        }
    }
}
