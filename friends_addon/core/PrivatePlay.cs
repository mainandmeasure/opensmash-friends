// The launchers' Host / Join button: what a one-launch private game needs outside the game itself.
// The game makes and reads room codes (runtime/room_code.h, runtime/net_relay.c); here the code is only read to ask
// the host whether it answers, and the router is asked whether it opens ports (UPnP) before hosting.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore
{
    public static class PrivatePlay
    {
        /// <summary>runtime/net.h's NET_DEFAULT_PORT: the port a hosted room listens on</summary>
        public const int Port = 39420;

        const string Digits = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

        /// <summary>the environment of one game start: this start only, the saved settings stay as they are</summary>
        public static Dictionary<string, string> Environment(bool host, string code) => new()
        {
            [Variable] = host ? "host" : (code ?? "").Replace(" ", ""),
        };

        public const string Variable = "SSBU_PRIVATE_PLAY";

        /// <summary>a typed or pasted code without the spaces, line breaks and invisible characters a chat can add</summary>
        public static string CleanCode(string text) => string.Concat((text ?? "")
            .Where(c => !char.IsWhiteSpace(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format)).ToUpperInvariant();

        /// <summary>runtime/room_code.h's room_code_read</summary>
        public static bool ReadRoomCode(string text, out IPAddress address, out int port)
        {
            address = null;
            port = 0;
            ulong v = 0;
            int n = 0;
            foreach (char raw in text ?? "")
            {
                if (raw == '-' || raw == ' ') continue;
                char c = char.ToUpperInvariant(raw);
                if (c == 'O') c = '0';
                if (c == 'I' || c == 'L') c = '1';
                int d = Digits.IndexOf(c);
                if (d < 0 || ++n > 10) return false;
                v = v << 5 | (uint)d;
            }
            if (n != 10 || v >> 48 != 0 || (v & 0xFFFF) == 0) return false;
            uint ip = (uint)(v >> 16);
            address = new IPAddress(new[] { (byte)(ip >> 24), (byte)(ip >> 16), (byte)(ip >> 8), (byte)ip });
            port = (int)(v & 0xFFFF);
            return true;
        }

        /// <summary>whether the host's game answers at the code's address. A JOIN of netplay version 0 is asked: the
        /// host's relay (net_relay.c) says "another version" and changes nothing.</summary>
        public static async Task<bool> HostAnswersAsync(string code, int tries = 3, int waitMs = 1000)
        {
            if (!ReadRoomCode(code, out var address, out int port)) return false;
            var join = new byte[4 + 8 + 32 + 32 + 40];
            join[0] = (byte)'S';
            join[1] = (byte)'N';
            join[3] = 1;   // (T_JOIN; byte 2, the version, stays 0)
            RandomNumberGenerator.Fill(join.AsSpan(4, 8));
            try
            {
                using var udp = new UdpClient(AddressFamily.InterNetwork);
                var to = new IPEndPoint(address, port);
                Task<UdpReceiveResult> receive = null;   // (one outstanding across the tries: a late answer is not lost)
                for (int i = 0; i < tries; i++)
                {
                    await udp.SendAsync(join, join.Length, to);
                    var wait = Task.Delay(waitMs);
                    while (true)
                    {
                        receive ??= udp.ReceiveAsync();
                        if (await Task.WhenAny(receive, wait) != receive) break;
                        var done = receive;
                        receive = null;
                        try
                        {
                            var got = await done;
                            if (got.Buffer.Length >= 4 && got.Buffer[0] == 'S' && got.Buffer[1] == 'N' && got.RemoteEndPoint.Equals(to)) return true;
                        }
                        catch (SocketException) { await wait; break; }   // (Windows: "port unreachable" comes back so)
                    }
                }
                // (closing the socket ends the receive still waiting: its error is taken)
                _ = receive?.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            }
            catch (SocketException) { }
            return false;
        }

        /// <summary>None: no router that opens ports by itself answers. Ready: one does; the game asks it for the port when
        /// it hosts. Open: the port is open to this PC now, on an address the internet reaches.</summary>
        public enum Router { None, Ready, Open }

        /// <summary>what the router says of the hosting port. Only looks: no port is opened, changed or closed (the official
        /// launcher's own check adds one and takes it away). Slow (seconds): off the window's thread.</summary>
        public static Router LookAtRouter()
        {
            if (!OperatingSystem.IsWindows()) return Router.Ready;
            try
            {
                var type = Type.GetTypeFromProgID("HNetCfg.NATUPnP");
                return type == null ? Router.None : LookAt(Get(Activator.CreateInstance(type), "StaticPortMappingCollection"), LocalAddress());
            }
            catch { return Router.None; }
        }

        public static Router LookAt(object maps, string local)
        {
            if (maps == null) return Router.None;
            try
            {
                object map = Get(maps, "Item", Port, "UDP");   // (throws when there is none)
                return map != null && Get(map, "InternalClient") as string == local && Reachable(Get(map, "ExternalIPAddress") as string) ? Router.Open : Router.Ready;
            }
            catch { return Router.Ready; }
        }

        static object Get(object target, string name, params object[] args) =>
            target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, args);

        // The address this PC goes out on (no packet is sent).
        static string LocalAddress()
        {
            try
            {
                using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                s.Connect("8.8.8.8", 53);
                return ((IPEndPoint)s.LocalEndPoint).Address.ToString();
            }
            catch { return null; }
        }

        /// <summary>not private and not carrier-grade NAT (net_relay.c's unreachable_address)</summary>
        public static bool Reachable(string address)
        {
            if (!IPAddress.TryParse(address ?? "", out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) return false;
            var b = ip.GetAddressBytes();
            return !(b[0] == 0 || b[0] == 10 || (b[0] == 172 && (b[1] & 0xF0) == 16) || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && (b[1] & 0xC0) == 64));
        }
    }
}
