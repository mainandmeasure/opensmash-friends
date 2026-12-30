// SPDX-License-Identifier: GPL-3.0-or-later
// Opens the two ports in the player's own router: the game's (a lobby hosted here) and Friends' (status, invites, messages, voice).
// The router of the network this PC goes out on is asked directly, by UPnP and else by NAT-PMP: Windows' own UPnP help does not
// find it on a PC with VPN adapters. Another device's port is never taken over, and temporary companion leases are closed at the end.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;

namespace OpenSmash.FriendsCore
{
    /// <summary>Open: both reach this PC. ByHand: the router says that a rule of its own has the port (forwarded by hand).
    /// Taken: another device has it. Shared: open, but the router itself has no address the internet reaches.
    /// None: no router that opens ports answered. Off: not asked.</summary>
    public enum PortState { Off, None, Taken, Shared, ByHand, Open }

    public sealed partial class Ports : IDisposable
    {
        const string Mark = "OpenSmash Friends";
        /// <summary>the name of every entry made here: with a number of this PC, this player and their Friends folder, so that
        /// nobody else's entry of a like name is taken for this one's</summary>
        string Tag => _tag ??= Mark + " " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName + "|" + Environment.UserName + "|" + Notes.ToLowerInvariant())))[..8];
        string? _tag;
        const int Lease = 7200;
        // tests: "off", or a stand-in router's "ip:port" on this PC
        static readonly string Test = Environment.GetEnvironmentVariable("OPENSMASH_FRIENDS_ROUTER") ?? "";
        readonly int[] _ports;
        readonly Dictionary<(int Port, string Router), string> _mine = new();   // opened here by UPnP, and the name the router gives it: closed again at the end
        readonly object _one = new();
        /// <summary>a router as it describes itself. Id: its own number, by which it is known again ("" when it gives none)</summary>
        sealed record Gate(Uri Page, Uri Control, string Service, string Me, string Id);
        Gate? _upnp;
        /// <summary>ask again after this long: half of what the router granted</summary>
        public TimeSpan Renew { get; private set; } = TimeSpan.FromSeconds(Lease / 2);

        public PortState State { get; private set; } = PortState.Off;
        /// <summary>the address the internet sees, as the router told it last; "" when it did not</summary>
        public string Address { get; private set; } = "";

        /// <summary>where the ports are written down that the router opened without an end, until they are closed for sure; "" nowhere</summary>
        public string Notes { get; init; } = "";

        public Ports(params int[] ports) { _ports = ports; }

        /// <summary>one port left open without an end: in which router, for which address of this PC, and the name the entry has there</summary>
        /// <param name="Shown">the same as the router shows it, when it cuts names short</param>
        sealed record Left(int Port, string Router, string Me, string Text, string Shown = "") { public string Name => Shown.Length > 0 ? Shown : Text; }

        /// <summary>null: the notes are there and cannot be read whole. Then nothing is added to them, taken out or written over</summary>
        List<Left>? Forever()
        {
            try
            {
                if (!File.Exists(Notes)) return new();
                var all = new List<Left>();
                foreach (string line in File.ReadAllLines(Notes))
                {
                    var p = line.Split('|');
                    if (p.Length is not (4 or 5) || !int.TryParse(p[0], out int port) || port is < 1 or > 65535 || p[1].Length == 0 || !IPAddress.TryParse(p[2], out _) || !Regex.IsMatch(p[3], "^" + Mark + " [0-9A-F]{8}\\z") || p.Length == 5 && (p[4].Length == 0 || !p[3].StartsWith(p[4], StringComparison.Ordinal))) return null;
                    all.Add(new Left(port, p[1], p[2], p[3], p.Length == 5 ? p[4] : ""));
                }
                return all;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        /// <summary>false: it could not be written down, so nothing without an end is opened</summary>
        bool Remember(Left what, bool on)
        {
            if (Notes.Length == 0 || Forever() is not { } all) return false;
            try
            {
                all.RemoveAll(l => l.Port == what.Port && l.Router == what.Router);
                if (on) all.Add(what);
                if (all.Count == 0) { File.Delete(Notes); return true; }
                File.WriteAllLines(Notes + ".new", all.Select(l => l.Port + "|" + l.Router + "|" + l.Me + "|" + l.Text + (l.Shown.Length > 0 ? "|" + l.Shown : "")));
                File.Move(Notes + ".new", Notes, true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }

        /// <summary>closes what an earlier run had to leave open. Slow, as Open is</summary>
        public void Tidy()
        {
            lock (_one)
                try
                {
                    if (Test == "off" || Forever() is not { Count: > 0 } left) return;
                    var (router, search, me) = Way();
                    if (router != null && Find(router, search!, me) is { } u)
                        foreach (var l in left)
                            if (l.Router == u.Id && Close(u, l))
                            {
                                if (l.Port == PrivatePlay.Port && Notes == Path.Combine(FriendsPlace.Folder, "ports.txt")) SaveVerified("");
                                Remember(l, false);
                            }
                }
                catch (Exception e) when (Usual(e)) { }
        }

        // (only what is still the very entry made here; true: it is not there any more, or is another's by now)
        static bool Close(Gate u, Left was)
        {
            int port = was.Port;
            var (now, error) = Entry(u, port);
            if (error == Missing) return true;
            if (error != 0) return false;
            if (now.Client != was.Me || now.Port != port.ToString() || now.Text != was.Name) return true;
            return Call(u, "DeletePortMapping", ("NewRemoteHost", ""), ("NewExternalPort", port.ToString()), ("NewProtocol", "UDP")).Error is 0 or Missing;
        }
        const int Missing = 714;   // NoSuchEntryInArray: the only answer that means "free"
        // (by its number: this one's, the one written down, or as this router showed it when it was made)
        bool Ours(Gate u, (string Client, string Port, string Text, int Lease) e, int port) => e.Client == u.Me && e.Port == port.ToString()
            && (e.Text == Tag || _mine.TryGetValue((port, u.Id), out var made) && e.Text == made || Forever()?.Any(l => l.Port == port && l.Router == u.Id && l.Me == u.Me && l.Name == e.Text) == true);

        /// <summary>opens what is not open yet, or renews it. Slow (seconds): off the window's thread</summary>
        public PortState Open() => Reconcile("", "", false);

        public PortState Reconcile(string root, string addon, bool manual)
        {
            lock (_one)
            {
                try
                {
                    if (Test == "off") return State = PortState.Off;
                    using var gate = new Mutex(false, @"Local\LuminaPlayNetwork39420");
                    try { if (!gate.WaitOne(TimeSpan.FromSeconds(60))) return State = PortState.None; }
                    catch (AbandonedMutexException) { }
                    try { return State = Work(root, addon, manual); }
                    finally { gate.ReleaseMutex(); }
                }
                catch (Exception e) when (Usual(e)) { _upnp = null; return State = PortState.None; }
            }
        }

        public void Dispose()
        {
            lock (_one)
            {
                // (in the router that is asked now, and only what was opened in that one: another network's router can answer at the same address)
                try
                {
                    if (_mine.Count > 0 && _upnp is { } known && Describe(known.Page, known.Page.Host, known.Me) is { } u && u.Id == known.Id)
                    {
                        var left = Forever() ?? new();
                        foreach (var ((port, _), text) in _mine.Where(m => m.Key.Router == u.Id))
                        {
                            var l = left.FirstOrDefault(l => l.Port == port && l.Router == u.Id);
                            if (l == null) Close(u, new Left(port, u.Id, u.Me, text)); else if (Close(u, l)) Remember(l, false);
                        }
                    }
                }
                catch (Exception e) when (Usual(e)) { }
                _mine.Clear();
                State = PortState.Off;
            }
        }

        static bool Usual(Exception e) => e is SocketException or HttpRequestException or System.Xml.XmlException or OperationCanceledException or InvalidOperationException or UriFormatException or System.IO.IOException or FormatException or ArgumentException;

        PortState Work(string root, string addon, bool manual)
        {
            Status = "";
            var (router, search, me) = Way();
            var managed = root.Length > 0 && addon.Length > 0;
            string fingerprint = managed ? $"{me}|{router}|39420|{Path.GetFullPath(Path.Combine(root,"build","ssbu.exe"))}" : "";
            var cached = managed && !manual && Verified(fingerprint) &&
                File.Exists(Path.Combine(root,"build","ssbu.exe")) && File.Exists(Path.Combine(addon,"app","OpenSmash.Friends.exe"));
            if (cached && _ports.Length == 1) { Status = "Already configured"; return PortState.Open; }
            if (router == null) { if (managed) Firewall(addon, manual); return PortState.None; }
            Renew = TimeSpan.FromSeconds(Lease / 2);
            // (another network can have the same addresses: the router says each time which one it is)
            _upnp = (_upnp is { } known && known.Me == me && known.Page.Host == router.ToString() && Again(known) is { } same && same.Id == known.Id ? same : null) ?? Find(router, search!, me);
            var states = new List<PortState>();
            string outside = "";
            if (_upnp is { } u)
            {
                foreach (int port in _ports)
                {
                    if (port != PrivatePlay.Port) { states.Add(OpenUpnp(u, port, managed && (manual || !_mine.ContainsKey((port,u.Id))))); continue; }
                    if (cached) { states.Add(PortState.Open); continue; }
                    if (managed) SaveVerified("");
                    PortState state;
                    try { state = GameMapping(u, managed); }
                    catch (Exception e) when (Usual(e)) { state = PortState.None; }
                    states.Add(state);
                    if (managed && Firewall(addon, manual) && _permanent && state == PortState.Open)
                        SaveVerified(fingerprint);
                }
                outside = Call(u, "GetExternalIPAddress").Values.GetValueOrDefault("NewExternalIPAddress", "");
            }
            else if (Test.Length == 0)
            {
                if (managed && !cached) Firewall(addon, manual);
                foreach (int port in _ports)
                {
                    // NAT-PMP cannot inspect existing ownership. Never overwrite a hidden game forward.
                    if (port == PrivatePlay.Port) { states.Add(cached ? PortState.Open : PortState.None); continue; }
                    var (got, life) = Pmp(router, port, Lease);
                    if (got == 0) return PortState.None;
                    if (Half(life) < Renew) Renew = Half(life);   // (it may grant less than was asked for)
                    // (another number is of no use: the invite names this one. Nothing is taken back here: such a router does not say whose
                    // a port was before, so what was asked for just ends within two hours)
                    states.Add(got == port ? PortState.Open : PortState.Taken);
                }
                outside = Outside(router);
            }
            else return PortState.None;
            Address = outside;
            var worst = states.Min();
            return worst > PortState.Shared && outside.Length > 0 && !PrivatePlay.Reachable(outside) ? PortState.Shared : worst;
        }

        /// <summary>when to ask again for what was granted for so many seconds</summary>
        public static TimeSpan Half(int seconds) => TimeSpan.FromSeconds(Math.Max(5, seconds / 2));

        // The way out of this PC: the adapter with the address used for the internet, and its router.
        static (IPAddress? Router, IPEndPoint? Search, string Me) Way()
        {
            if (Test.Length > 0) { var at = IPEndPoint.Parse(Test); return (at.Address, at, "127.0.0.1"); }
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect("8.8.8.8", 53);   // (no packet is sent)
            var me = ((IPEndPoint)s.LocalEndPoint!).Address;
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                var p = n.GetIPProperties();
                if (!p.UnicastAddresses.Any(a => a.Address.Equals(me))) continue;
                var router = p.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
                return (router, router == null ? null : new IPEndPoint(router, 1900), me.ToString());
            }
            return (null, null, "");
        }

        // ---- UPnP

        static Gate? Find(IPAddress router, IPEndPoint search, string me)
        {
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Parse(me), 0));
            foreach (int kind in new[] { 1, 2 })
            {
                var ask = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: urn:schemas-upnp-org:device:InternetGatewayDevice:" + kind + "\r\n\r\n");
                udp.Send(ask, ask.Length, search);
                if (Test.Length == 0) udp.Send(ask, ask.Length, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));
            }
            var until = DateTime.UtcNow.AddSeconds(3);
            var looked = new HashSet<string>();
            while (DateTime.UtcNow < until)
            {
                udp.Client.ReceiveTimeout = Math.Max(1, (int)(until - DateTime.UtcNow).TotalMilliseconds);
                IPEndPoint? from = null;
                byte[] got;
                try { got = udp.Receive(ref from); } catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset) { continue; } catch (SocketException) { return null; }
                var at = Regex.Match(Encoding.ASCII.GetString(got), @"^LOCATION:\s*(\S+)", RegexOptions.IgnoreCase | RegexOptions.Multiline);
                // (only the router itself, and only an address on it, is asked anything)
                if (!from!.Address.Equals(router) || !at.Success || !looked.Add(at.Groups[1].Value) || !Uri.TryCreate(at.Groups[1].Value, UriKind.Absolute, out var page) || !On(page, router)) continue;
                try { if (Describe(page, router.ToString(), me) is { } gate) return gate; }
                catch (Exception e) when (Usual(e)) { }
            }
            return null;
        }

        static Gate? Again(Gate known) { try { return Describe(known.Page, known.Page.Host, known.Me); } catch (Exception e) when (Usual(e)) { return null; } }

        static Gate? Describe(Uri page, string router, string me)
        {
            using var http = Http();
            var xml = XDocument.Parse(http.GetStringAsync(page).GetAwaiter().GetResult());
            string id = xml.Descendants().FirstOrDefault(x => x.Name.LocalName == "UDN")?.Value.Trim() ?? "";
            if (!Regex.IsMatch(id, @"^[A-Za-z0-9:_.-]{8,100}\z")) id = "";
            foreach (var service in xml.Descendants().Where(x => x.Name.LocalName == "service"))
            {
                string Part(string name) => service.Elements().FirstOrDefault(x => x.Name.LocalName == name)?.Value.Trim() ?? "";
                string type = Part("serviceType");
                if (!Regex.IsMatch(type, @"^urn:schemas-upnp-org:service:WAN(IP|PPP)Connection:\d$")) continue;
                string root = xml.Descendants().FirstOrDefault(x => x.Name.LocalName == "URLBase")?.Value.Trim() ?? "";
                var control = new Uri(root.Length > 0 ? new Uri(root) : page, Part("controlURL"));
                if (On(control, IPAddress.Parse(router))) return new Gate(page, control, type, me, id);
            }
            return null;
        }

        static bool On(Uri page, IPAddress router) => page.Scheme == "http" && IPAddress.TryParse(page.Host, out var ip) && ip.Equals(router);
        static HttpClient Http() => new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(4), MaxResponseContentBufferSize = 300_000 };

        /// <summary>a router's answer: its values, or its error number (0: none)</summary>
        static (Dictionary<string, string> Values, int Error) Call(Gate u, string action, params (string Name, string Value)[] parts)
        {
            string body = "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:" + action + " xmlns:u=\"" + u.Service + "\">"
                + string.Concat(parts.Select(p => "<" + p.Name + ">" + SecurityElement.Escape(p.Value) + "</" + p.Name + ">")) + "</u:" + action + "></s:Body></s:Envelope>";
            using var http = Http();
            using var ask = new HttpRequestMessage(HttpMethod.Post, u.Control) { Content = new StringContent(body, Encoding.UTF8, "text/xml") };
            ask.Headers.TryAddWithoutValidation("SOAPAction", "\"" + u.Service + "#" + action + "\"");
            using var got = http.SendAsync(ask).GetAwaiter().GetResult();
            string text = got.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            var values = new Dictionary<string, string>();
            foreach (var x in XDocument.Parse(text).Descendants().Where(x => !x.HasElements)) values[x.Name.LocalName] = x.Value.Trim();
            return (values, got.IsSuccessStatusCode ? 0 : int.TryParse(values.GetValueOrDefault("errorCode"), out int n) ? n : -1);
        }

        static ((string Client, string Port, string Text, int Lease) Is, int Error) Entry(Gate u, int port)
        {
            var (v, error) = Call(u, "GetSpecificPortMappingEntry", ("NewRemoteHost", ""), ("NewExternalPort", port.ToString()), ("NewProtocol", "UDP"));
            return ((v.GetValueOrDefault("NewInternalClient", ""), v.GetValueOrDefault("NewInternalPort", ""), v.GetValueOrDefault("NewPortMappingDescription", ""), int.TryParse(v.GetValueOrDefault("NewLeaseDuration"), out int lease) ? lease : 0), error);
        }

        PortState OpenUpnp(Gate u, int port, bool reuse)
        {
            var (now, unknown) = Entry(u, port);
            if (unknown == 0 && now.Client != u.Me) return PortState.Taken;
            if (unknown == 0 && (reuse || !Ours(u, now, port)))
            {   // (the game's, the player's, or another installation's: it stays theirs. One with an end is looked at again right after that)
                if (now.Lease > 0 && now.Lease + 5 < Renew.TotalSeconds) Renew = TimeSpan.FromSeconds(now.Lease + 5);
                return now.Port == port.ToString() ? PortState.Open : PortState.Taken;
            }
            if (unknown != 0 && unknown != Missing) return PortState.None;   // (it does not say whether the port is free: left alone)
            int Add(int lease, string text) => Call(u, "AddPortMapping", ("NewRemoteHost", ""), ("NewExternalPort", port.ToString()), ("NewProtocol", "UDP"), ("NewInternalPort", port.ToString()),
                ("NewInternalClient", u.Me), ("NewEnabled", "1"), ("NewPortMappingDescription", text), ("NewLeaseDuration", lease.ToString())).Error;
            string text = Tag;
            Left? noted = null;
            int error = Add(Lease, text);
            if (error is 725 or 402)
            {   // (a router that knows no end: closed when Friends ends, or at its next start in this network. Only when it can be known again)
                var note = Forever()?.FirstOrDefault(l => l.Port == port && l.Router == u.Id && l.Me == u.Me) ?? new Left(port, u.Id, u.Me, Tag);
                if (u.Id.Length > 0 && Remember(note, true)) { error = Add(0, text = note.Text); noted = note; }
            }
            if (error == 718) return PortState.ByHand;   // (no entry that it shows, yet the port is in use: a rule made in the router itself)
            if (error != 0) return PortState.None;
            // (a router can cut the name short: then it is known by that; and it can grant less than was asked for)
            if (Entry(u, port) is (var made, 0) && made.Client == u.Me)
            {
                if (made.Text.Length > 0 && text.StartsWith(made.Text, StringComparison.Ordinal))
                {
                    if (noted != null) { string shown = made.Text == noted.Text ? "" : made.Text; if (noted.Shown != shown) Remember(noted with { Shown = shown }, true); }
                    text = made.Text;
                }
                if (made.Lease > 0 && Half(made.Lease) < Renew) Renew = Half(made.Lease);
            }
            _mine[(port, u.Id)] = text;
            return PortState.Open;
        }

        // ---- NAT-PMP

        static byte[]? AskPmp(IPAddress router, byte[] ask, int length)
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Connect(router, 5351);
            for (int wait = 250; wait <= 1000; wait *= 2)
            {
                udp.Send(ask, ask.Length);
                udp.Client.ReceiveTimeout = wait;
                IPEndPoint? from = null;
                try { var got = udp.Receive(ref from); if (got.Length >= length && got[0] == 0 && got[1] == 128 + ask[1] && got[2] == 0 && got[3] == 0) return got; }
                catch (SocketException) { }
            }
            return null;
        }

        /// <summary>what a router's answer to a request for this port grants: the outside port and for how many seconds; (0, 0): nothing of use</summary>
        public static (int Port, int Seconds) ReadPmp(byte[]? got, int port)
        {
            if (got is not { Length: >= 16 } || (got[8] << 8 | got[9]) != port) return (0, 0);
            uint life = (uint)(got[12] << 24 | got[13] << 16 | got[14] << 8 | got[15]);
            return life == 0 ? (0, 0) : (got[10] << 8 | got[11], (int)Math.Min(life, Lease));
        }

        static (int Port, int Seconds) Pmp(IPAddress router, int port, int lease)
        {
            byte hi = (byte)(port >> 8), lo = (byte)port;
            var got = AskPmp(router, new byte[] { 0, 1, 0, 0, hi, lo, lease == 0 ? (byte)0 : hi, lease == 0 ? (byte)0 : lo, 0, 0, (byte)(lease >> 8), (byte)lease }, 16);
            return ReadPmp(got, port);
        }

        static string Outside(IPAddress router) => AskPmp(router, new byte[] { 0, 0 }, 12) is { } got ? new IPAddress(got.AsSpan(8, 4)).ToString() : "";
    }
}
